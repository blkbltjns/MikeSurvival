# E2E Judge Tests — Design

`tests/MikeSurvival.E2E.Judge.Tests` runs the built harness end to end and puts
its generated day logs before an LLM physiology-plausibility judge. A
substantive failing verdict fails the test with the judge's reasons printed
verbatim.

## Scenarios

Each test runs the built harness binary
(`harness/MikeSurvival.Harness/bin/<config>/net10.0/`, built from its csproj
first if missing) with the working directory set to its own fresh temp
directory, so the harness writes its artifacts there and nothing lands in the
repo. The temp directory is deleted afterward.

- **`DiariesJudgeTests`** — runs the harness with no arguments to regenerate
  `artifacts/plausibility/diaries.md` (hill walk, loaded training day, two-day
  loaded climb, and three consecutive march days) and sends the day logs to
  the physiology judge.
- **`VitalsJudgeTests`** — runs the harness with `vitals` to regenerate
  `artifacts/plausibility/vitals-diaries.md` (hot desert march and dehydration,
  cold uphill rain soak with dusk shivering wake-interrupt and sheltered
  rewarming, and a two-day fast on water and electrolytes) and sends the field
  logs to the physiology judge.
- **`ShortTimescaleJudgeTests`** — runs the harness with `short` to regenerate
  `artifacts/plausibility/short-diaries.md` (seconds-to-minutes uphill snow
  pack climb, all-out flat sprint to $W'$ exhaustion with HRR60 and breathing
  EPOC recovery, and acute 0 °C wet gale shivering onset) and sends the
  short-timescale logs to the physiology judge.
- **`AgentRunJudgeTests`** — lets the LLM driver run the unloaded survivor over
  the golden route and sends the diary to the physiology judge.

Each file's header block stays out of what the judge sees. The scenario
description states the clock plainly: the world clock runs 1:1, and while the
survivor sleeps the clock advances faster so the night passes without waiting,
representing a real night of about eight slept hours. Recovery rates and vitals
trajectories are judged strictly as physiology with no design allowance.

## The judge call

Each judged test makes one OpenAI-compatible chat-completions call at
temperature 0, `max_tokens` 32768, and medium reasoning effort (`"medium"`).
The verdict schema is one entry per day — `day`, `plausible`,
`implausibleElements`, `notes`. Transport errors (connection failure, timeout,
mid-read stream break) and empty replies retry once; a substantive verdict
comes back as-is.

## Configuration and gating

The endpoint and model are fixed in code (`https://openrouter.ai/api/v1`,
`google/gemini-4-hydrogen`). The API key lives in the gitignored keys file
`secrets/api-keys.env` (`OPENROUTER_API_KEY`), required and never printed.
All judged tests carry `[Trait("Category", "LlmJudge")]` and skip cleanly when
the keys file or `OPENROUTER_API_KEY` is missing, while client retry and JSON
verdict-parsing unit tests run offline.
