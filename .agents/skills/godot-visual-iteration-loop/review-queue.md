# Optional private review queue

For multiple photos [review_queue.py](./review_queue.py) keeps a private
SQLite file and Markdown index outside the checkout. Use one dedicated
directory per task. Run with a neutral system temp location so a path
cannot give away the subject. From the repository root, add a completed
batch or list the individual originals. Claim only as many as you can
assign immediately.

```powershell
$tool = ".agents/skills/godot-visual-iteration-loop/review_queue.py"
$queue = Join-Path $private "reviews"
python -B $tool add --queue $queue --result "$round/result.json"
# Alternatively
python -B $tool add --queue $queue --images $first $second
python -B $tool next --queue $queue --limit 2
```

Each line from `next` is a single bare neutral path. No output means
no unclaimed images. The orchestrator assigns one fresh reviewer per
line under the [exact blind protocol](./workflow.md#blind-review).
Never forward the command, batch, index, original path or queue contents.

Save each full reply with its unique reviewer ID. Use `--response` for
literal text or `--response-file` for a UTF-8 file.

```powershell
python -B $tool record --queue $queue --image $neutral --reviewer $reviewerId --response-file $reply
```

If dispatch failed, `retry --queue $queue --image $neutral` returns an
unreviewed image to the queue. `index --queue $queue` refreshes the private
`index.md`. Re-adding identical bytes keeps the original review. Only JPEG
files are accepted (PNGs are rejected by `review_queue.py`); keep the
original JPEGs available for the duration of the task.
