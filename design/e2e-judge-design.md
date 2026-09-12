# E2E Judge Tests — Design

`tests/MikeSurvival.E2E.Judge.Tests` runs the built harness end to end and
asks an LLM judge whether the output is physiologically plausible. The judge
is a member of the real test suite: a substantive "not plausible" verdict
fails the test.

## Scenarios

Two scenarios, one test each. Each test runs the built harness binary
(`harness/MikeSurvival.Harness/bin/<config>/net10.0/`, built from its csproj
first if missing) with the working directory set to a fresh temp directory,
so the harness writes its artifacts there and nothing lands in the repo.
The temp directory is deleted afterward.

- **Diaries.** The harness runs with no arguments and regenerates
  `artifacts/plausibility/diaries.md`. The judge reads the survivor's day
  logs — the hill walk, the loaded training day, the two-day loaded climb,
  and the three consecutive march days — and returns one verdict per day
  heading. The file's own header block stays out of what the judge sees;
  the prompt carries the criteria and the output contract. The scenario
  description states the clock plainly: the world clock runs 1:1, and while
  the survivor sleeps the clock advances faster so the night passes without
  waiting, but it is still a real night of about eight slept hours. The
  judge judges recovery rates as physiology — recovery during sleep follows
  real physiology for eight hours of sleep, and there is no design
  allowance.

The climb day's debug table is not judged: it is a fixed-pace stress probe
whose inputs never vary, and a table of constant rows reads as a robot day
no matter how the body behind it behaves. The probe stays a development
tool; the judged artifact is the diary.

## The judge

One OpenAI-compatible chat-completions call per scenario, temperature 0,
completion budget `max_tokens` 16384, and reasoning bounded at 1024
(`"reasoning": {"max_tokens": 1024}`) — the endpoint mandates reasoning
and rejects the disable switch, and unbounded reasoning runs a judged call
for minutes; the budget covers the reasoning and the verdict behind it,
and a starved reply is caught by the reasoning-but-no-content error. The
criteria and the verdict schema are
the plausibility panel's, per the diary header and the entries the panel
files in `artifacts/plausibility/verdicts-judge-*.json`: one entry per day
— `day`, `plausible`, `implausibleElements`, `notes` — ruling on whether a
human could do the day at these weights, on this food, at these paces,
with this recovery. The test asserts every day plausible and that every
day heading was judged; a failing verdict prints the judge's reasons
verbatim in the assertion message. Transport errors — connection failure,
timeout, a response stream breaking mid-read — retry once; a reply that
carries reasoning but no content is a plain error naming exactly that,
and anything else is the test's result.

## Configuration

Three environment variables, all required; the client sends bearer auth
and never prints a value.

- `MIKESURVIVAL_JUDGE_BASEURL` — an OpenAI-compatible root, e.g.
  `https://openrouter.ai/api/v1` or `https://api.deepseek.com`.
- `MIKESURVIVAL_JUDGE_APIKEY`
- `MIKESURVIVAL_JUDGE_MODEL`

## Gating

Both judged tests carry `[Trait("Category", "LlmJudge")]` and skip with a
one-line message naming the missing variables when any of the three is
unset, so the suite is green offline. The unit tests run without a
network: the request shape against a stub handler (URL, bearer header,
temperature 0, completion budget, reasoning bound, system/user roles),
transport-retry behavior (connection failure, stream break mid-read, HTTP
status not retried), the reasoning-but-no-content reply, verdict parsing
over canned replies (clean array, JSON wrapped in prose, object wrapper,
malformed), the skip gate itself, and the artifact cut. The judged tests
never read a credential value beyond sending it; presence checks only.

## Cost

Two judged calls per full run of the suite, at temperature 0.
