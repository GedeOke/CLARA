"""Aggregate observed loot by flank. Exclude partial observations from rates."""

import argparse
import json
from pathlib import Path


def summarize(rows):
    seen = set()
    groups = {}
    for row in rows:
        key = (row["session"], row["raid"])
        if key in seen:
            raise ValueError(f"Duplicate raid {key}")
        seen.add(key)
        for strategy in ("all", row["strategy"]):
            group = groups.setdefault(strategy, dict(
                raids=0, partial=0, gold=0, elixir=0, dark=0, seconds=0.0
            ))
            group["raids"] += 1
            if row["partial"] or row["seconds"] <= 0:
                group["partial"] += 1
                continue
            group["seconds"] += row["seconds"]
            group["gold"] += row["loot"]["Gold"]
            group["elixir"] += row["loot"]["Elixir"]
            group["dark"] += row["loot"]["DarkElixir"]
    for group in groups.values():
        seconds = group["seconds"]
        total = group["gold"] + group["elixir"]
        group["combined_per_hour"] = round(total * 3600 / seconds) if seconds else None
    return groups


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("input", type=Path)
    args = parser.parse_args()
    with args.input.open(encoding="utf-8") as records:
        print(json.dumps(summarize(json.loads(line) for line in records), indent=2))
