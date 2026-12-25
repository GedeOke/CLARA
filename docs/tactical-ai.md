# Tactical analysis on Windows

CLARA runs inference locally with two CPU threads using ONNX Runtime. The CLI has no Python dependency. The release includes the home model. Combat weights are separate. Only load trusted ONNX files.

## Home village

`run` loads `assets/home.onnx` beside the templates directory. It ranks OpenCV matches for collection bubbles, wall rows and upgrade buttons. If the model is absent or fails, CLARA uses template scores. During a run, CLARA compares confident wall and storage positions between home frames. A shift in most anchors triggers a layout review. A pan or zoom can also trigger this signal. No saved coordinate can authorize a tap. Neither determines capacity. CLARA still checks the two resource bars, builder count, price, currency, reserves, confirmation and the resulting balances.

Inspect a normalized screenshot without sending game input.

```powershell
./clara.exe analyze --model assets/home.onnx --input logs/capture.png --render
```

The home model is a custom single-scale YOLO-style network with a stride of eight pixels. It predicts objectness, center offsets, box size and class at each grid location. Home analysis emits independent detections per frame at confidence 0.8 or higher. Its track IDs are local to a frame. The combat tracker and tactical recommendations require the separate combat model.

The training set is small and specific to one village layout, zoom range and English game interface. Confidence scores are not measured accuracy. Similar screens from this account provide regression checks, not an independent benchmark. Do not use these detections alone to authorize payment.

Follow the [home dataset workflow](../datasets/home/README.md) to prepare private captures, validate the splits and train a candidate. The bundled detector uses the wide variant. By default training writes a candidate under `logs` and leaves the packaged weights intact.

## Prepare a local model once

The optional converter targets [keremberke's YOLOv5n Clash of Clans checkpoint](https://huggingface.co/keremberke/yolov5n-clash-of-clans/tree/097e435165535d483e8c3db6b063310c6bedb124). Check the upstream terms before using or distributing weights. Its model card does not specify a redistribution license. The script accepts only this revision's SHA-256 and extracts numeric model parameters and labels. It does not load training code or copy training metadata. Use Python 3.12 from the repository root or extracted release.

```powershell
python -m venv .nuget/model-tools
.nuget/model-tools/Scripts/python.exe -m pip install numpy==1.26.4 onnx==1.17.0
New-Item -ItemType Directory -Force models
Invoke-WebRequest 'https://huggingface.co/keremberke/yolov5n-clash-of-clans/resolve/097e435165535d483e8c3db6b063310c6bedb124/best.pt' -OutFile .nuget/model-tools/best.pt
.nuget/model-tools/Scripts/python.exe scripts/export-village.py .nuget/model-tools/best.pt models/village.onnx
```

Keep your model outside the application directory when updating in place. Model and input paths resolve from the working directory. The CLI resolves the default config from the executable directory.

## Read-only analysis

Run these commands from the extracted release. The first command expects a folder of sequential PNG files.

```powershell
.\clara.exe analyze --model models/village.onnx --input logs/raid --limit 30 --render
.\clara.exe analyze --model models/village.onnx --live --limit 30
```

Use one camera and one session per folder. Use 1280 × 720 captures. Files named rawNN.png take priority over other images in the same folder. Numeric filenames sort naturally. One PNG works for detection. Stable recommendations require at least two observations. The default interval is 250 ms. Set `--interval` to the recording cadence in milliseconds. Replay uses a synthetic clock. Live capture runs at the slower of the requested interval and actual processing time.

The printed output directory contains frames.jsonl with track IDs, confidence, boxes, spell inventory, clusters, recommended targets and latency. Rendering adds object overlays and four PNG maps per frame. Green boxes have repeat evidence. Warmer pixels show greater density, movement in pixels per observation, confidence or absolute density change. Movement includes detector jitter. These files can show account information. Keep them private.

## Adaptive village decisions

With the default Any filter, CLARA deprioritizes a full resource. A filled Dark bar removes the Dark-only shortcut while either primary resource has space. When one primary bar is full the other must meet its own minimum unless usable Dark meets its threshold. The original predicates still apply. At the skip limit CLARA falls back to the configured filter. Explicit GoldAndElixir mode stays unchanged.

CollectorRing scores the legal perimeter by distance from detected defenses and high-confidence storage candidates. Up to half the first batch goes to the preferred quadrant. Enemy storage locations are an estimate from the home network. The model cannot read the amount inside a building. FourSideSpam and the original fallback remain available. Short green bars on the battlefield bias the ranking of already eligible spell targets, most strongly for Freeze. They cannot establish troop identity or authorize a spell by themselves.

Each completed raid appends an estimate to `raids.jsonl` in the configured log directory. Run `python scripts/raid_report.py logs/raids.jsonl` for totals per flank and combined Gold plus Elixir per hour. The rate divides summed observed loot by elapsed time for complete observations, including matchmaking. Partial raids are counted separately. Loot deltas measure enemy counters and can exceed the amount credited to capped storage.

With `--record-frames`, the private `review` directory collects at most 120 samples per run, with 20 slots reserved for wall issues. Each reason has an eight-sample limit and a ten-second cooldown. Look for an original PNG, a crop for HUD failures, paired frames for spell attempts and a pending JSON record. A failed selection can show the selection frame as the second image. Never upload these frames with a release. See [the dataset guide](../datasets/home/README.md) for approval and training.

## Farming integration

`run --ai-model models/village.onnx` runs normal farming and logs tactical observations during active combat. The optional `--cast-spells` flag enables experimental game input. Automated play can lead to an account ban under [Supercell's rules](https://supercell.com/en/safe-and-fair-play/). Use `analyze` for observation without gameplay input.

Use `--max-raids 5` to end a session at the home village after five raids. A positive `--max-steps` provides a separate step limit. With both limits the first one reached wins. The optional `--record-frames` requires a step limit and saves each capture to a new raid folder under the configured log directory. A step may capture several images. Allow enough disk space for hundreds of PNGs and keep the folder private.

A selected spell has an enlarged icon and a white border. CLARA checks the selected appearance and the stock count separately. If a reward hides the first frame after a map tap, the same spell stays blocked until a later combat frame in this raid shows exactly one fewer unit. The log records that result as `SpellConfirmedLater`. A cancelled selection cannot trigger a deferred confirmation.

The spell controller only runs during a CLARA-initiated raid on readable combat frames. It attempts at most one card per eligible poll. A matching selected icon and a fresh combat screen are required before the map tap. Failed selection or an unconfirmed debit blocks further taps on that card. Card depletion needs a visible decrement or a greyed x0. Popups and long gaps discard tracking history. The normal loot and duration limits still take precedence.

## Limits and model contract

This checkpoint covers 16 building classes. Troops, health and effects are outside its training labels. ByteTrack-style association uses Kalman center estimates, Hungarian matching and two confidence bands. DBSCAN groups stable objects within 95 pixels with at least three neighbors including self. Utility scores combine confidence, local density and a movement penalty. Weights are heuristics. A fallback rotates through observed buildings when a specialized target is missing. These 0.30 scores are advisory only. Rage uses an outer building as a proxy and cannot see nearby friendly troops, so this model never auto-casts Rage. The caster requires a tracked building, a score of at least 0.45 and a second detection on the selected frame. The 1800 ms freshness limit includes the initial analysis and card verification. When loot OCR fails, the controller observes only. Verify recommendations visually before enabling input.

Supply a single float32 NCHW input with batch 1 and a fixed square side divisible by 32. The float32 output has shape [1,N,5+C]. Set custom metadata `clara.labels` to a JSON string array. For decoded YOLOv5 use `clara.format=yolov5`, RGB scaled to 0..1 and center boxes in model pixels. For raw YOLOX use `clara.format=yolox-raw`, BGR 0..255, centered padding, strides 8/16/32 and post-sigmoid probabilities. Both formats use padding value 114. Specialized policies recognize ad, inferno, scattershot and eagle. Only the pinned YOLOv5n model has been exercised on recorded villages.
