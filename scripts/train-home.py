"""Train CLARA's single-scale YOLO head from manually annotated local recordings.

Run from repository root with torch 2.5.1, numpy 1.26.4, onnx 1.17.0 and Pillow 11.2.1.
The local captures stay private. Coordinates are pixel centers and box sizes at 1280x720.
"""
from pathlib import Path
import json
import numpy as np
import onnx
from PIL import Image
import torch
from torch import nn
from torch.nn import functional as F

LABELS = ["wall_row", "upgrade", "collector", "storage", "wall"]
# Collector targets are collection bubbles. Wall targets are short visible spans.
TRAIN = {
    "train-start.png": [
        (2, x, y, 28, 29) for x, y in [(498,155),(871,155),(394,234),(975,221),
        (373,314),(893,315),(477,322),(996,327),(415,452),(466,486),(902,485),
        (955,439),(840,522),(632,600),(736,587),(622,65),(747,65)]
    ] + [(3,x,y,48,47) for x,y in [(633,168),(892,270),(508,387),(747,471),
         (479,274),(736,175),(625,477),(867,394)]]
      + [(4,x,y,40,29) for x,y in [(660,124),(713,130),(486,241),(367,385),
          (984,397),(985,317),(602,557),(670,608),(755,571),(604,161)]],
    "wall-c/end.png": [(0,1054,611,80,24),(1,616,596,78,78),(1,712,596,78,78),
        (2,469,155,39,41),(2,716,174,39,41),(2,568,482,39,41),(3,790,323,108,115)]
        + [(4,x,y,49,42) for x,y in [(423,287),(464,317),(628,477),(676,509),
           (722,545),(772,581),(709,133),(546,102),(689,337)]],
    "wall-live1/002-BuilderSuggestionMenu.png": [(0,1054,499,80,24),(2,568,482,39,41),
        (2,691,564,39,41),(2,716,174,39,41),(2,469,155,39,41),(3,790,323,108,115)],
    "wall-d/end.png": [],
}
# Valid convolutions make a 47x47 training crop exactly one cell of the dense grid.
def block(a, b, stride):
    return [nn.Conv2d(a,b,3,stride,bias=False), nn.BatchNorm2d(b), nn.SiLU()]

class HomeYolo(nn.Module):
    def __init__(self):
        super().__init__()
        self.body = nn.Sequential(*block(3,12,2), *block(12,24,2), *block(24,40,2),
                                  *block(40,48,1), *block(48,64,1), nn.Conv2d(64,10,1))
        grid = torch.arange(23, 1280-23, 8)
        self.register_buffer("centers",torch.cartesian_prod(grid, grid).flip(1).float())

    def forward(self, x):
        p = self.body(x).permute(0,2,3,1).reshape(1,-1,10)
        return torch.cat([self.centers + p[:,:,:2].tanh()*8, 48*p[:,:,2:4].clamp(-2,2).exp(),
                          p[:,:,4:5].sigmoid(), p[:,:,5:].softmax(-1)],2)

def train():
    torch.set_num_threads(2)
    torch.manual_seed(17)
    rng = np.random.default_rng(17)
    frames = [np.asarray(Image.open(Path("logs")/f).convert("RGB")) for f in TRAIN]
    targets = [(i,*box) for i,boxes in enumerate(TRAIN.values()) for box in boxes]
    groups = [[b for b in targets if b[1]==k] for k in range(len(LABELS))]
    net = HomeYolo()
    opt = torch.optim.AdamW(net.parameters(),lr=.003)
    schedule = torch.optim.lr_scheduler.CosineAnnealingLR(opt,1000)
    for step in range(1000):
        batch, labels, boxes = [], [], []
        for j in range(64):
            if j < 32:
                group = groups[j%5]
                i,k,x,y,w,h = group[rng.integers(len(group))]
                dx,dy = rng.integers(-5,6,2)
                scale = rng.uniform(.92,1.08)
                labels.append(k)
                boxes.append([dx/8,dy/8,np.log(w*scale/48),np.log(h*scale/48)])
                x,y = x-dx,y-dy
            else:
                i = rng.integers(len(frames))
                x,y = rng.integers([90,70],[1250,679])
                if j%3==0:
                    i = 1
                    x,y = rng.integers([992,112],[1230,581])
                scale = 1.
            radius = round(23/scale)
            patch = frames[i][y-radius:y+radius+1,x-radius:x+radius+1]
            if radius!=23:
                patch = np.asarray(Image.fromarray(patch).resize((47,47)))
            batch.append(patch)
        x = torch.from_numpy(np.stack(batch)).permute(0,3,1,2).float()/255
        x = (x * (.9+.2*torch.rand(64,1,1,1)) + .012*torch.randn_like(x)).clamp(0,1)
        p = net.body(x).flatten(1)
        score = F.binary_cross_entropy_with_logits(p[:,4],(torch.arange(64)<32).float())
        cls = F.cross_entropy(p[:32,5:],torch.tensor(labels))
        reg = F.mse_loss(torch.cat([p[:32,:2].tanh(),p[:32,2:4]],1),torch.tensor(boxes).float())
        loss = score + cls + 4*reg
        opt.zero_grad()
        loss.backward()
        opt.step()
        schedule.step()
        if step%100==99:
            print(step+1,round(loss.item(),4),flush=True)
    net.eval()
    path = Path("assets/home.onnx")
    torch.onnx.export(net, torch.zeros(1,3,1280,1280),path,opset_version=17)
    model = onnx.load(path)
    onnx.helper.set_model_props(model,{"clara.labels":json.dumps(LABELS),"clara.format":"home-grid"})
    onnx.checker.check_model(model)
    onnx.save(model,path)

if __name__ == "__main__":
    train()
