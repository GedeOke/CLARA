"""Train CLARA's single-scale YOLO head from manually annotated local recordings.

Run from repository root with the environment in datasets/home/requirements.txt.
The local captures stay private. Coordinates are pixel centers and box sizes at 1280x720.
"""

from pathlib import Path
import json
import argparse
from home_data import LABELS, crop_patch, dataset
import numpy as np
import onnx
import torch
from torch import nn
from torch.nn import functional as F


# Each valid-convolution crop corresponds to one cell of the stride-eight grid.
def block(a, b, stride):
    return [nn.Conv2d(a, b, 3, stride, bias=False), nn.BatchNorm2d(b), nn.SiLU()]


class HomeYolo(nn.Module):
    def __init__(self, wide, context=False, large=False):
        super().__init__()
        radius = 47 if large else 39 if context else 31 if wide else 23
        self.body = nn.Sequential(
            *block(3, 12, 2),
            *block(12, 24, 2),
            *block(24, 40, 2),
            *block(40, 48, 1),
            *block(48, 64, 1),
            *(block(64, 64, 1) if wide or context else []),
            *(block(64, 64, 1) if context else []),
            *(block(64, 64, 1) if large else []),
            nn.Conv2d(64, 10, 1),
        )
        grid = torch.arange(radius, 1280 - radius, 8)
        self.register_buffer(
            "centers", torch.cartesian_prod(grid, grid).flip(1).float()
        )

    def forward(self, x):
        p = self.body(x).permute(0, 2, 3, 1).reshape(1, -1, 10)
        return torch.cat(
            [
                self.centers + p[:, :, :2].tanh() * 8,
                48 * p[:, :, 2:4].clamp(-2, 2).exp(),
                p[:, :, 4:5].sigmoid(),
                p[:, :, 5:].softmax(-1),
            ],
            2,
        )


def train():
    torch.set_num_threads(2)
    torch.manual_seed(17)
    rng = np.random.default_rng(17)
    parser = argparse.ArgumentParser()
    parser.add_argument("--steps", type=int, default=1800)
    parser.add_argument("--wide", action="store_true")
    parser.add_argument("--output", type=Path, default=Path("logs/home-candidate.onnx"))
    parser.add_argument("--context", action="store_true")
    parser.add_argument("--large", action="store_true", help="Context model with 95px crops and flip augmentation")
    parser.add_argument("--balanced", action="store_true",
                        help="Balance close and distant storage examples and augment wall orientation")
    args = parser.parse_args()
    args.context |= args.large or args.balanced
    if not args.output.resolve().is_relative_to(Path("logs").resolve()) or args.output.suffix != ".onnx":
        parser.error("Write candidates to a private .onnx under logs/")
    records, frames = zip(*dataset("train"))
    targets = [(i, *box) for i, r in enumerate(records) for box in r["boxes"]]
    groups = [[b for b in targets if b[1] == k] for k in range(len(LABELS))]
    close = [b for b in groups[3] if b[4] >= 80]
    distant = [b for b in groups[3] if b[4] < 80]
    positive = [i for i, r in enumerate(records) if r["boxes"]]
    drawers = [i for i, r in enumerate(records) if any(b[0] == 0 for b in r["boxes"])]
    if not all(groups):
        raise ValueError("Training requires examples for all five classes")
    if args.steps <= 0:
        parser.error("--steps must be positive")
    net = HomeYolo(args.wide, args.context, args.large)
    extent = 47 if args.large else 39 if args.context else 31 if args.wide else 23
    opt = torch.optim.AdamW(net.parameters(), lr=0.003)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(opt, args.steps)
    for step in range(args.steps):
        batch, labels, boxes = [], [], []
        for j in range(64):
            if j < 32:
                # Give sparse storage and wall examples seven extra draws in context mode.
                group = groups[3 + j % 2 if args.context and j >= 25 else j % 5]
                if args.balanced and group is groups[3] and close and distant:
                    group = close if rng.random() < 0.5 else distant
                i, k, x, y, w, h = group[rng.integers(len(group))]
                dx, dy = rng.integers(-5, 6, 2)
                scale = rng.uniform(0.9, 1.1)
                labels.append(k)
                boxes.append(
                    [dx / 8, dy / 8, np.log(w * scale / 48), np.log(h * scale / 48)]
                )
                x, y = x - dx, y - dy
            else:
                while True:
                    i = (
                        rng.integers(len(frames))
                        if j % 4 == 0
                        else rng.choice(positive)
                    )
                    x, y = rng.integers([90, 70], [1240, 675])
                    if j % 6 == 0:
                        i = rng.choice(drawers)
                        x, y = rng.integers([992, 112], [1230, 642])
                    if all(
                        abs(x - u) > max(10, w * 0.4) or abs(y - v) > max(10, h * 0.4)
                        for _, u, v, w, h in records[i]["boxes"]
                    ):
                        break
                scale = 1.0
            radius = round(extent / scale)
            patch = crop_patch(frames[i], x, y, radius, extent)
            if j < 32 and ((args.large and k in (3, 4)) or (args.balanced and k == 4)) and rng.random() < 0.5:
                patch = patch[:, ::-1]
                boxes[-1][0] *= -1
            batch.append(patch)
        x = torch.from_numpy(np.stack(batch)).permute(0, 3, 1, 2).float() / 255
        x = (
            x * (0.9 + 0.2 * torch.rand(64, 1, 1, 1)) + 0.012 * torch.randn_like(x)
        ).clamp(0, 1)
        p = net.body(x).flatten(1)
        score = F.binary_cross_entropy_with_logits(
            p[:, 4], (torch.arange(64) < 32).float()
        )
        cls = F.cross_entropy(p[:32, 5:], torch.tensor(labels))
        reg = F.mse_loss(
            torch.cat([p[:32, :2].tanh(), p[:32, 2:4]], 1), torch.tensor(boxes).float()
        )
        loss = score + cls + 4 * reg
        opt.zero_grad()
        loss.backward()
        opt.step()
        schedule.step()
        if step % 100 == 99:
            print(step + 1, round(loss.item(), 4), flush=True)
    net.eval()
    path = args.output
    path.parent.mkdir(parents=True, exist_ok=True)
    torch.onnx.export(net, torch.zeros(1, 3, 1280, 1280), path, opset_version=18, dynamo=True, external_data=False)
    model = onnx.load(path)
    onnx.helper.set_model_props(
        model, {"clara.labels": json.dumps(LABELS), "clara.format": "home-grid"}
    )
    onnx.checker.check_model(model)
    onnx.save(model, path)


if __name__ == "__main__":
    train()
