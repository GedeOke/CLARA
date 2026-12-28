"""Build a private, self-contained, versioned dataset archive. Run from the repo root."""

import argparse
import itertools
import json
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

import numpy as np
import cv2

from home_data import dataset, LABELS, MANIFEST


def check_views(views, threshold=8):
    for (a, x), (b, y) in itertools.combinations(views, 2):
        if a["split"] == b["split"]:
            continue
        if np.abs(x - y).mean() < threshold:
            raise ValueError(f"Similar views across splits: {a['file']}, {b['file']}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--zip", type=Path)
    args = parser.parse_args()
    views, counts = [], {}
    for split in ("train", "val", "test"):
        totals = np.zeros(len(LABELS), int)
        groups = set()
        n = 0
        for r, frame in dataset(split):
            view = cv2.resize(frame[90:620, 130:1150], (128, 72), interpolation=cv2.INTER_AREA)
            views.append((r, np.asarray(view, dtype=np.float32)))
            groups.add(r["group"])
            n += 1
            for box in r["boxes"]:
                totals[box[0]] += 1
        counts[split] = dict(
            frames=n, groups=len(groups), labels=dict(zip(LABELS, totals.tolist()))
        )
    check_views(views)
    print(json.dumps(counts, indent=2))
    if not args.zip:
        return
    args.zip.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(args.zip, "x", compression=ZIP_DEFLATED, compresslevel=1) as z:
        for src in [
            MANIFEST,
            "datasets/home/README.md",
            "datasets/home/requirements.txt",
            "scripts/train-home.py",
            "scripts/home_data.py",
            "scripts/pack_home.py",
            "scripts/test_home_data.py",
        ]:
            z.write(src)
        for r, _ in views:
            z.write(r["file"])
        z.writestr("datasets/home/counts.json", json.dumps(counts, indent=2))


if __name__ == "__main__":
    main()
