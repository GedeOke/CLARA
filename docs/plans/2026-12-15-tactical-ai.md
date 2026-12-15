# CLARA Tactical AI Implementation Plan

**Goal** Run local inference on recorded and live battle frames with inspectable recommendations.
**Architecture** Use the existing Core and CLI projects, an optional CPU model and one shared analysis pipeline. Keep observation independent of device input.
**Tech stack** .NET 10, OpenCvSharp, ONNX Runtime CPU, xUnit.
**Spec** The requested YOLO, OpenCV, ONNX, ByteTrack, DBSCAN, utility and heatmap upgrade, with shadow mode as the initial validation path.

## Constraints
Keep screenshots and externally licensed model weights local. Never interpret COCO classes as village labels. Track only observed classes. Reject stale decisions across scene changes.

## Milestones
- [x] Assert preprocessing, output contracts and suppression on fixtures. Implement CPU inference and replay real local frames.
- [x] Test identity, missed detections, clustering, scoring and resets. Implement tracking and spatial analysis.
- [x] Exercise the same pipeline from the CLI on replay and read-only live captures. Measure latency, inspect annotated frames, run all tests and package.
