---
name: godot-visual-iteration-loop
description: >-
  Autonomously improve or verify any Godot scene in MikeSurvival. Use for
  private captures, visual diagnosis, warm shader and mesh comparisons,
  repeated camera views and independent screenshot reviews.
---

# Private Godot session

Follow the [shared visual workflow](./workflow.md) for each change, including
[blind review](./workflow.md#blind-review). For a user watching the window,
use [live tuning](../live-godot-visual-tuning/SKILL.md).

1. Use the [launch and resource checks](./launch.md) to open one private,
   windowed instance at the working view. Verify the actual viewport,
   streaming and relevant world publication before comparing images.
2. Choose the simplest applicable path. For an ordinary shader comparison,
   use [warm_pair.py](./warm_pair.py) with the
   [reversible pair instructions](./warm-pair.md). For precise camera
   matching, terrain mesh changes or multiple views, use
   [frozen multi-view replay](./visual-replay.md) via
   [visual_replay.py](./visual_replay.py). For other resources consult
   the [bridge API](../live-godot-visual-tuning/bridge-api.md).
   For a solver hypothesis, the [recorded reach](./recorded-creek.md)
   illustrates how to isolate and verify a physical mechanism.
3. Send new captures for review as they arrive. The optional
   [queue](./review-queue.md) accepts replay results and individual files.
   Restore trials and close only the owned instance before rebuilding.
   Verify selected changes in ordinary play.
