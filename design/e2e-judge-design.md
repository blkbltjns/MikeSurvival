# E2E Judge Tests — Design

`tests/MikeSurvival.E2E.Judge.Tests` runs the built harness end to end and
asks two independent LLM judges whether the output holds up. A substantive
failing verdict from either judge fails the test; the suite is green only
when both pass.

## The two judges

- **The physiology-plausibility judge** — the parameters-and-criteria
  gate. It receives the scenario's parameters (weights, paces, food, the
  clock rule) and the day logs, and rules on physiological plausibility
  with the panel's criteria: could a human do this day — at these weights,
  on this food, at these paces, with this recovery?
- **The naive-reader judge** — reads like a reader, not like the
  simulator's manual. It receives only the
  survivor's felt experience woven through what they did: the narrative
  strip renders the hour-by-hour story (what they did, what they ate,
  their own "How they felt" words) with all
  model-internal meters stripped — no fuel percentages, tank percentages,
  watts or limits, ceilings, damage figures, carry limits, act inventories,
  refusal bookkeeping, or pace-cap mechanics. The recovery-mechanism
  sentence in the march days' preamble ("recovery runs on what was eaten")
  is stripped with them — the naive-reader judge takes the hour-by-hour
  story at face value. Its only question: does this read like
  something a real person would actually experience? What it read in the
  survivor's own words stays: paces, distances, loads, food, the felt
  own words.

Both judges read the regenerated diaries — the artifact the harness
writes end to end. What one judge accepts, the other can still reject.

## Scenarios

The diaries scenario, two judged tests over it. Each test runs the built
harness binary (`harness/MikeSurvival.Harness/bin/<config>/net10.0/`,
built from its csproj first if missing) with the working directory set to
its own fresh temp directory, so the harness writes its artifacts there
and nothing lands in the repo. The temp directory is deleted afterward.

The harness runs with no arguments and regenerates
`artifacts/plausibility/diaries.md` — the hill walk, the loaded training
day, the two-day loaded climb, and the three consecutive march days. The
file's own header block stays out of what either judge sees.

- **The physiology-plausibility judge** reads the day logs with the
  scenario description, which states the clock plainly: the world clock
  runs 1:1, and while the survivor sleeps the clock advances faster so the
  night passes without waiting, but it is still a real night of about
  eight slept hours. The judge judges recovery rates as physiology —
  recovery during sleep follows real physiology for eight hours of sleep,
  and there is no design allowance.
- **The naive-reader judge** reads the narrative strip. Its prompt carries
  no physiology vocabulary and no parameters beyond what the person
  themselves logged; it answers per day whether the log rings true, and
  its off-notes print verbatim when a day fails.

The climb day's debug table is not judged: it is a fixed-pace stress probe
whose inputs never vary, and a table of constant rows reads as a robot day
no matter how the body behind it behaves. The probe stays a development
tool; the judged artifact is the diary.

## The judge call

Each judged test makes one OpenAI-compatible chat-completions call,
temperature 0, completion budget `max_tokens` 16384, and reasoning fixed at
to the model's lowest effort tier through the endpoint's unified
`"reasoning": {"effort": "low"}` parameter. `deepseek-v4-flash-0731`
thinks by default at high effort — thinking big enough to spend the whole
completion budget before any content — and its ladder has three real
tiers, low, high, and max; at effort low the reply carries the verdict
with headroom to spare. The request also pins the serving provider to
`together` with fallbacks off: the endpoint load-balances the model
across providers by price, and the providers that do not bind the
reasoning tier run it at the default high effort, spending the whole
completion budget on thinking before any content.

- The physiology-plausibility judge's criteria and verdict schema are the
  plausibility panel's, per the diary header and the entries the panel
  files in `artifacts/plausibility/verdicts-judge-*.json`: one entry per
  day — `day`, `plausible`, `implausibleElements`, `notes`.
- The naive-reader judge's schema is its own: one entry per day — `day`,
  `feelsReal`, `offNotes` — with the prompt carrying no physiology
  vocabulary and no parameters beyond the story.

Each test asserts its judge's verdict: every day plausible (physiology-plausibility
judge) or every day `feelsReal` (naive-reader judge), every day heading
judged, and a failing verdict prints that judge's reasons verbatim in the
assertion message.
Transport errors — connection failure, timeout, a response stream breaking
mid-read — and empty replies, a reply carrying reasoning but no content,
retry once; a substantive verdict, including "not plausible", comes back
as-is and is the test's result.
Both judges share the same client, the same call shape, and the same
retry and gating machinery; only the prompts, the input rendering, and
the verdict schema differ.

## Configuration

The endpoint and the model are fixed in code: the judges call
`https://openrouter.ai/api/v1` with `deepseek/deepseek-v4-flash-0731`,
reasoning on the lowest effort tier through the endpoint's unified
`reasoning: {effort: "low"}` parameter, and the serving provider fixed at
to `together` with fallbacks off. The API key lives in the
gitignored keys file `secrets/api-keys.env`, read from the field
`OPENROUTER_API_KEY`, required and never printed.

## Gating

Both judged tests carry `[Trait("Category", "LlmJudge")]` and skip with a
one-line message naming the keys file when it is missing or holds no
usable `OPENROUTER_API_KEY`, so the suite is green offline. The unit
tests run without a network: the request shape against a stub handler
(URL, bearer header, temperature 0, completion budget, effort low,
provider pin, system/user roles), retry behavior (connection failure,
stream break mid-read, and empty replies retried once; HTTP status not
retried), the
reasoning-but-no-content reply, verdict parsing over canned replies (clean
array, JSON wrapped in prose, object wrapper, malformed) for both schemas,
the keys-file parsing and the skip behavior itself, and the artifact cut.
The naive-reader tests add the narrative strip over a canned day log (meters
gone, story and felt words intact) and the naive-reader prompt's vocabulary
check (no model meters in the naive reader's framing). The judged tests
never read a credential value beyond sending it; presence checks only.

## Cost

Two judged calls per full run of the suite — one per judge — at
temperature 0.
