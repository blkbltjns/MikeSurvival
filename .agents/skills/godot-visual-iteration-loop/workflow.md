# Visual iteration for any scene

One author owns the running scene, the change and its rollback. The
orchestrator keeps a slot free for fresh reviewers. Parallelize a separate
investigation only if its result can change the next decision. Keep the
working state, source keys, hypotheses and reports private to the task.

## Choose one visible problem

1. Inspect the unmodified scene at normal viewing size. Compare privately
   with relevant real photographs, including user references and matching
   [local material](../../../references/colorado/). Send the original
   for [blind review](#blind-review). Work on the user's priority first.
   Otherwise choose the most conspicuous, recurring discrepancy that a
   credible change could address. Keep other observations for later.
2. Predict one observable difference and what would disprove the cause.
   Trace the visible surface to its actual resource and simulated inputs.
   Distinguish incorrect presentation from missing or incorrect physics.
   Use the smallest reversible diagnostic that can separate competing
   explanations. A critic's impression is evidence of appearance only.

## Compare and decide

- Keep one warm session. Use one working view and the least expensive
  controlled test. Hold camera transform, lens, viewport, scale, temporal
  settings, asset mode, world inputs and lighting constant. Record actual
  values and launch settings next to the original JPEGs. Allow streaming
  and frame history to settle. For moving or noisy scenes, repeat an
  unchanged view to estimate variation. If drift can explain the effect,
  mark the comparison inconclusive and reacquire it.
- Change one cause at a time. Inspect matched full frames first. Crops and
  diagnostic overrides can explain why a result changed. Never pass them
  off as normal play. Show the first meaningful pair promptly, labelled
  trial or integrated, with what improved and what remains. Send new
  images for review immediately. Continue useful work while reviewers respond.
- Keep a candidate when the predicted improvement is visible, physical
  evidence supports it and there is no comparable regression. Check it
  from another viewpoint or condition held out of tuning, and in motion
  when relevant. Restore failed or imperceptible trials. Repeated complaints
  or failed predictions mean revisit the cause or test a competing one.
  Track a verified correctness fix separately if its visual effect is small.
  Continue while progress is possible within the user's priorities and budget.

## Blind review

For every new screenshot, including rechecks, give one fresh reviewer
(new subagent with a neutral `Role`, never resumed) just one byte-identical
image in an otherwise empty neutral folder, or its bare path, and exactly this
question.

> Tell me what doesn’t look realistic.

No other words, clues, requested format, prior views, mentions of a recheck,
comparison key, goals, reference photos or code. Never reuse a reviewer or
bundle images. Reuse a review only for identical bytes. The author evaluates
the reports after the fact. Silence on a prior concern is inconclusive.

A single photo needs only a neutral copy and a fresh reviewer. For a batch,
use the optional [private queue](./review-queue.md) to deduplicate images,
reserve one per available reviewer and save replies. Preserve original
links for the user. Keep review metadata separate from the public report.

## Integrate and verify

- Keep world evolution independent of the camera. Never adjust weather,
  placement or simulation inputs for appearance. A physical correction
  needs scientific evidence and a test of
  the physical outcome. Prototype major solver or performance changes on
  a small isolated case first. Update design before production code.
- Apply selected changes to the responsible source and assets. Restore
  temporary overrides, release private replay sessions and respect window
  ownership. Build `dotnet build godot/MikeSurvival.Godot.csproj` and inspect
  a fresh ordinary launch at the recorded settings. Review the production
  frame too. Use [targeted tests](../../../design/dev-plan.md#test-selection)
  for simulation changes. Measure steady performance separately from loading.
- Lead the report with the best matched full-frame comparison. State the
  visible result, outstanding problem and next discriminating test. Link
  every reviewed original directly or in a linked gallery. Keep one short
  current decision in private notes and put logs and rejected trials behind
  it. Verification of one change does not establish photographic realism.
