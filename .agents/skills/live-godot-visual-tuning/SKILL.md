---
name: live-godot-visual-tuning
description: >-
  Tune a MikeSurvival Godot scene while the user watches and steers a
  visible window. Use the local live bridge for reversible previews,
  feedback and independent screenshot review.
---

# User-visible Godot session

Use the [shared visual workflow](../godot-visual-iteration-loop/workflow.md)
including [blind review](../godot-visual-iteration-loop/workflow.md#blind-review).
For unattended sessions use the [private launcher](../godot-visual-iteration-loop/SKILL.md).

1. Connect to the user's visible window or follow the
   [visible launch guide](./visible-launch.md). Assign one
   tuning agent to the bridge. Leave camera, pause and shutdown under the
   user's control. Never quit or kill their instance.
2. Inspect `GET /status` and use the [bridge API](./bridge-api.md)
   to preview one reversible change. Save original values first. If the
   camera is stationary and stderr is redirected, see
   [warm_pair.py](../godot-visual-iteration-loop/warm_pair.py) and its
   [requirements](../godot-visual-iteration-loop/warm-pair.md). For
   [frozen multi-view replay](../godot-visual-iteration-loop/visual-replay.md)
   use a separate private session only. Never freeze the user's game.
3. Show each meaningful change immediately and incorporate the user's
   feedback. Let them inspect movement and different light. If the view
   changes, reacquire a baseline before making a controlled claim.
4. Restore temporary edits and remove only staged props you own by ID.
   Save selected assets and integrate the chosen change. Build after
   the user closes the window or use isolated build outputs. Verify a
   fresh ordinary launch.
