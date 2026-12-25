# CLARA Home dataset

These are local, manually annotated 1280 × 720 Google Play Games recordings of one village. The repository and app release contain coordinates and hashes only. The separate private archive includes the source screenshots. It may reveal player names, balances and account UI. Keep it local.

## Annotation contract

Each line of `annotations.jsonl` contains the PNG path relative to the project root, SHA-256, session group, split, evaluation area and boxes. The area uses left, top, right and bottom coordinates with the last two excluded. A box uses class ID, center X, center Y, width and height in pixels. Training uses sampled positives and background patches. Some objects outside the sampled areas remain unlabeled. These are sparse labels, so treating the rest of each frame as exhaustive negatives can introduce errors.

| ID | Label | What to mark |
|---|---|---|
| 0 | wall_row | Wall text and count in the Builder list |
| 1 | upgrade | Whole hammer payment button for Gold or Elixir |
| 2 | collector | Resource collection bubble above a collector |
| 3 | storage | Gold or Elixir storage building, including low fill states |
| 4 | wall | Visible local span of a continuous wall |

| Split | Frames | Groups | Row | Upgrade | Collector | Storage | Wall |
|---|---:|---:|---:|---:|---:|---:|---:|
| Train | 17 | 15 | 2 | 4 | 95 | 62 | 206 |
| Validation | 3 | 2 | 1 | 0 | 33 | 18 | 20 |
| Test | 13 | 3 | 8 | 14 | 42 | 37 | 44 |

Groups represent recording runs. Visually similar controls repeat because the game uses a fixed HUD. There are no positive upgrade buttons in validation. Check the packaged button fixture and report the held-out results independently. Split integrity checks reject reused hashes, shared groups and pairs across splits whose central 128 × 72 RGB thumbnails have mean absolute difference below 8. This catches close copies but cannot establish independence across villages.

## Review policy

Use full native screenshots from the local review queue. Manually verify the scene and label visible examples, preserving the original recording group. Only add checked records with `"status":"approved"` and the source file's SHA-256 to the manifest. Keep OCR crops and spell pairs for their respective regression tests. The trainer reads the train split only and writes candidates under logs. The shipped weights are never overwritten by training.

## Local workflow

### Benchmark for v1.12.1

Training used 1,800 steps with seed 17. The wide model uses 63 × 63 patches. On validation, its collector and storage F1 scores were 0.970 and 0.882. The compact candidate scored 0.914 and 0.769. The wide model was selected before scoring the test partition. The following scores compare the previous packaged model with the selected candidate on the same 13 test frames.

| Class | Previous F1 | New F1 | True positives | False positives | Missed |
|---|---:|---:|---:|---:|---:|
| Wall row | 0.941 | 1.000 | 8 | 0 | 0 |
| Upgrade | 1.000 | 1.000 | 14 | 0 | 0 |
| Collector | 0.769 | 0.952 | 40 | 2 | 2 |
| Storage | 0.545 | 0.652 | 29 | 23 | 8 |

Wall point coverage rose from 33/44 to 38/44. The action controls come from one recorded wall session with repeated UI positions. Multiple storage boxes can overlap one building at close zoom. Storage predictions are unsuitable for authorizing spending. For the next evaluation, collect independent village layouts, smaller and larger storage buildings, and different Builder list positions.

### Commands

Extract the private archive into an empty folder. Run these commands from its root using Python 3.12 on Windows. Training uses the CPU. Supply an existing home ONNX as the baseline when comparing models.

```powershell
python -m venv .venv
.venv/Scripts/python -m pip install torch==2.5.1 numpy==1.26.4 onnx==1.17.0 onnxruntime==1.20.1 Pillow==11.2.1
.venv/Scripts/python scripts/test_home_data.py
.venv/Scripts/python scripts/pack_home.py
.venv/Scripts/python scripts/train-home.py --output logs/compact.onnx
.venv/Scripts/python scripts/train-home.py --wide --output logs/wide.onnx
.venv/Scripts/python scripts/train-home.py --context --steps 2200 --output logs/dense.onnx
.venv/Scripts/python scripts/home_data.py assets/home.onnx logs/dense.onnx --gate
.venv/Scripts/python scripts/home_data.py logs/compact.onnx logs/wide.onnx --split val --verbose
```

The validation gate requires an improvement in storage F1 or wall coverage and no regression in any class. For classes without positives, it rejects increases in false positives. Context mode uses a 79 × 79 receptive field and draws extra storage and wall patches.

Choose a candidate on validation before using `--split test`. Keep the test partition out of training and model selection. Collect a fresh test group if using these frames to correct training errors. To export a new private archive, pass `--zip logs/private-dataset.zip` to `scripts/pack_home.py`. The packer refuses to overwrite an existing archive.

The evaluator uses RGB letterboxing, confidence 0.8, class-wise NMS at 0.45 and one-to-one matching at IoU ≥ 0.5. Within each evaluation area it counts missed objects, false alarms and duplicates. Wall spans have no unique partition. Their metric is the proportion of annotated points covered by a predicted wall box. This does not measure false positive wall spans. Manual annotation can miss obscured buildings. No score below establishes reliability on another village, another game language or a changed interface.


## 1.13.0 candidate audit

The 79 px context candidate trained for 2,200 steps on the original 16 approved training frames, before the addition of group `dec25-live`. Its SHA-256 is `EC1DE77B52081EBC117EB8C4D75554AA7F545DA484194BAC137FFB37CA33677F`. Additional experiments trained on all 17 training frames. The three validation frames and 13 test frames stayed fixed.

| Candidate | Validation storage F1 | Validation wall coverage |
|---|---:|---:|
| Packaged baseline | 88.2% | 13/20 |
| Context, original data | 94.1% | 13/20 |
| Context, dense wall labels | 85.7% | 16/20 |
| Large, horizontal flips, 2,500 steps | 85.7% | 13/20 |
| Balanced zoom, 3,000 steps | 88.2% | 11/20 |

Only the original context candidate passed validation. On the held-out recordings storage improved from 29 TP, 23 FP, 8 FN to 33 TP, 4 FP, 4 FN (F1 89.2%). Collector F1 rose from 95.2% to 96.4%. Both models found 8/8 wall rows and 14/14 upgrade controls without extra detections. Wall coverage fell from 38/44 to 34/44. The release retains the baseline. Future iterations need independent recordings, including different layouts, storage levels and zoom, before reporting a new test score.
