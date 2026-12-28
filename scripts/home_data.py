"""Local dataset manifest and CLARA ONNX evaluation at native resolution."""

import argparse
import hashlib
import json
from pathlib import Path
import numpy as np
import cv2

LABELS = ["wall_row", "upgrade", "collector", "storage", "wall"]
MANIFEST = Path("datasets/home/annotations.jsonl")


def check_split(records):
    seen, groups = set(), {}
    for r in records:
        if r.get("status") != "approved":
            raise ValueError("Unapproved annotation")
        if r["split"] not in {"train", "val", "test"}:
            raise ValueError("Unknown split: " + r["split"])
        if (
            r["sha256"] in seen
            or groups.setdefault(r["group"], r["split"]) != r["split"]
        ):
            raise ValueError("Duplicate image or group leakage: " + r["group"])
        seen.add(r["sha256"])


def dataset(split):
    records = [json.loads(line) for line in MANIFEST.read_text().splitlines()]
    check_split(records)
    for r in records:
        if r["split"] != split:
            continue
        path = Path(r["file"])
        if (
            not path.resolve().is_relative_to(Path("logs").resolve())
            or path.suffix.lower() != ".png"
        ):
            raise ValueError(f"Expected a local PNG under logs: {path}")
        data = path.read_bytes()
        if hashlib.sha256(data).hexdigest() != r["sha256"]:
            raise ValueError(f"Changed capture: {path}")
        im = cv2.imdecode(np.frombuffer(data, dtype=np.uint8), cv2.IMREAD_COLOR | cv2.IMREAD_IGNORE_ORIENTATION)
        if im is None or im.shape != (720, 1280, 3):
            raise ValueError(path)
        left, top, right, bottom = r["area"]
        if not (0 <= left < right <= 1280 and 0 <= top < bottom <= 720):
            raise ValueError(f"Invalid evaluation area: {path}")
        for k, x, y, w, h in r["boxes"]:
            if split != "train" and not (left <= x < right and top <= y < bottom):
                raise ValueError(f"Out-of-area annotation in {path}")
            if not (
                0 <= k < len(LABELS)
                and w > 0
                and h > 0
                and w / 2 <= x <= 1280 - w / 2
                and h / 2 <= y <= 720 - h / 2
            ):
                raise ValueError((path, k, x, y, w, h))
        yield r, cv2.cvtColor(im, cv2.COLOR_BGR2RGB)


def crop_patch(frame, x, y, radius, extent):
    h, w = frame.shape[:2]
    size = 2 * radius + 1
    patch = np.full((size, size, 3), 114, dtype=frame.dtype)
    y0, y1 = y - radius, y + radius + 1
    x0, x1 = x - radius, x + radius + 1
    sy0, sy1 = max(0, y0), min(h, y1)
    sx0, sx1 = max(0, x0), min(w, x1)
    if sy0 < sy1 and sx0 < sx1:
        patch[sy0 - y0 : sy1 - y0, sx0 - x0 : sx1 - x0] = frame[sy0:sy1, sx0:sx1]
    if radius != extent:
        patch = cv2.resize(patch, (2 * extent + 1,) * 2, interpolation=cv2.INTER_CUBIC)
    return patch


def iou(a, b):
    _, x, y, w, h = a
    _, u, v, width, height = b
    dx = max(0, min(x + w / 2, u + width / 2) - max(x - w / 2, u - width / 2))
    dy = max(0, min(y + h / 2, v + height / 2) - max(y - h / 2, v - height / 2))
    return dx * dy / (w * h + width * height - dx * dy)


def unmatched(boxes, predictions):
    remaining = list(boxes)
    errors = []
    for p in predictions:
        if remaining:
            best = max(remaining, key=lambda b: iou(b, p))
            if iou(best, p) >= 0.5:
                remaining.remove(best)
                continue
        errors.append(p)
    return errors, remaining


def match(boxes, predictions):
    errors, misses = unmatched(boxes, predictions)
    return len(boxes) - len(misses), len(errors), len(misses)


def decode(session, frame):
    canvas = np.full((1280, 1280, 3), 114, np.float32)
    canvas[280:1000] = frame
    x = canvas.transpose(2, 0, 1)[None] / 255
    rows = session.run(None, {session.get_inputs()[0].name: x})[0][0]
    conf = rows[:, 4] * rows[:, 5:].max(1)
    kept = []
    for i in np.argsort(-conf):
        if conf[i] < 0.8 or len(kept) == 150:
            break
        x, y, w, h = map(float, rows[i, :4])
        left, top = max(0, round(x - w / 2)), max(0, round(y - h / 2 - 280))
        right, bottom = min(1280, round(x + w / 2)), min(720, round(y + h / 2 - 280))
        k = int(rows[i, 5:].argmax())
        p = [k, (left + right) / 2, (top + bottom) / 2, right - left, bottom - top]
        if (
            p[3] >= 3
            and p[4] >= 3
            and all(q[0] != k or iou(p, q) <= 0.45 for q in kept)
        ):
            kept.append(p)
    return kept


def improves(baseline, candidate):
    """Compare the same validation groups. Sparse wall labels measure coverage only."""
    def scores(rows):
        for k, (tp, fp, fn) in enumerate(rows):
            if k == 4:
                yield tp / max(1, tp + fn)
            elif tp + fn == 0:
                yield -fp
            else:
                yield 2 * tp / (2 * tp + fp + fn)

    old, new = list(scores(baseline)), list(scores(candidate))
    return all(b >= a for a, b in zip(old, new)) and any(
        b > a for a, b in zip(old[3:], new[3:])
    )


def evaluate(path, split, verbose):
    import onnxruntime as ort

    opts = ort.SessionOptions()
    opts.intra_op_num_threads = 2
    session = ort.InferenceSession(path, opts, providers=["CPUExecutionProvider"])
    if (
        json.loads(session.get_modelmeta().custom_metadata_map["clara.labels"])
        != LABELS
    ):
        raise ValueError("Unexpected classes")
    counts = np.zeros((5, 3), int)
    for r, im in dataset(split):
        left, top, right, bottom = r["area"]
        preds = [
            p
            for p in decode(session, im)
            if left <= p[1] < right and top <= p[2] < bottom
        ]
        for k in range(5):
            truth = [b for b in r["boxes"] if b[0] == k]
            hits = [p for p in preds if p[0] == k]
            if k == 4:
                # Continuous walls have no unique segmentation. Only score sampled points.
                covered = sum(
                    any(
                        abs(x - p[1]) <= p[3] / 2 and abs(y - p[2]) <= p[4] / 2
                        for p in hits
                    )
                    for _, x, y, _, _ in truth
                )
                counts[k] += [covered, 0, len(truth) - covered]
                continue
            tp, fp, fn = match(truth, hits)
            counts[k] += [tp, fp, fn]
            if verbose and (fp or fn):
                errors, misses = unmatched(truth, hits)
                print(Path(r["file"]).name, LABELS[k], "FP", errors, "FN", misses)
    print(path, split)
    for k, (tp, fp, fn) in enumerate(counts):
        if k == 4:
            print("wall anchors", tp, "/", tp + fn)
        elif tp + fn == 0:
            print(LABELS[k], "no labeled positives, FP", fp)
        else:
            print(
                LABELS[k],
                tp,
                fp,
                fn,
                "P %.3f R %.3f F1 %.3f"
                % (
                    tp / max(1, tp + fp),
                    tp / max(1, tp + fn),
                    2 * tp / max(1, 2 * tp + fp + fn),
                ),
            )
    return counts


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("models", nargs="+")
    p.add_argument("--split", choices=["val", "test"], default="val")
    p.add_argument("--verbose", action="store_true")
    p.add_argument("--gate", action="store_true", help="Compare baseline and candidate on validation")
    args = p.parse_args()
    if args.gate and (args.split != "val" or len(args.models) != 2):
        p.error("--gate requires a baseline and candidate on validation")
    results = [evaluate(model, args.split, args.verbose) for model in args.models]
    if args.gate and not improves(*results):
        raise SystemExit("Keep baseline. No improvement or a class regressed.")
