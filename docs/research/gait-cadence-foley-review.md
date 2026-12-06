# Gait Cadence Variability & Footstep Foley — Primary Literature Review

Primary biomechanics sources governing terrain-dependent walking cadence, step-to-step timing structure, and multi-layer footstep acoustics in the Godot shell (`godot/AudioController.cs`).

## 1. Flat-ground rhythmicity and $1/f$ fractal drift

- **Hausdorff JM, Peng CK, Ladin Z, Wei JY, Goldberger AL (1995)**, *J Appl Physiol* 78(1):349–358 — "Is walking a random walk? Evidence for long-range correlations in stride interval of human gait."
- **Hausdorff JM (2005)**, *J Neuroeng Rehabil* 2:19 — "Gait variability: methods, modeling and meaning."
- **Published findings:**
  - Healthy young adults walking overground on flat, unobstructed pavement exhibit a stride-time coefficient of variation (CV) of **1.5%–3.0%** (~2% typical) `[measured]`.
  - Step-to-step fluctuations are **not** uncorrelated white noise; they follow **$1/f$ (pink-noise) long-range correlations** ($\text{DFA-}\alpha \approx 0.8\text{–}1.0$) `[measured]`. Metronome-paced walking collapses this fractal drift into mechanical white noise.

## 2. Visual foothold selection on natural and rocky terrain

- **Matthis JS, Yates JL, Hayhoe MM (2018)**, *Current Biology* 28(8):1224–1233 (PMC5937949) — "Gaze and the Control of Foot Placement When Walking in Natural Terrain."
- **Published findings:**
  - On **flat** terrain, walkers maintain near-optimal preferred speed (~1.38 m/s) with longer, regular strides and fixate on the ground ~50% of the time `[measured]`.
  - On **medium** and **rough rocky** outdoor trails, walkers fixate on the ground **>90% of the time**, tracking upcoming footholds **~1.5 s (2–3 steps) ahead**, slow down (~0.98 m/s medium, ~0.88 m/s rough), shorten mean step length, and exhibit sharply elevated step-length and step-duration variability as they step around rocks and unstable patches `[measured]`.

## 3. Surface unevenness and outdoor terrain ordering

- **Voloshina AS, Kuo AD, Daley MA, Ferris DP (2013)**, *J Exp Biol* 216(21):3963–3970 — "Biomechanics and energetics of walking on uneven terrain."
  - Walking over modest 2.5 cm terrain irregularities increases **step period variability +26.7%**, **step length variability +22%**, **step width variability +36%**, and metabolic cost ~28%, while decreasing mean step length by **4%** `[measured]`.
- **Kowalsky DB, Rebula JR, Ojeda LV, Adamczyk PG, Kuo AD (2021)**, *PLOS ONE* 16(1):e0244616 — "Human walking in the real world: Interactions between terrain type, gait parameters, and energy expenditure."
  - Across five natural surfaces measured with foot-mounted IMUs, stride variability and energetic cost rise progressively in the order **Sidewalk < Dirt < Gravel < Grass < Woodchips** (+27% net metabolic cost on woodchips vs. sidewalk) `[measured]`.

## 4. Slope, load carriage, and fatigue effects

- **Downhill vs. uphill slopes:** Downhill walking demands eccentric braking and reactive foot placement, producing **higher step-to-step variability (higher CV, lower DFA-$\alpha$)** than level or uphill walking `[measured]`. Both steep inclines and steep declines disrupt automated level-ground rhythm.
- **Load carriage & fatigue:** Prolonged marches and heavy pack loads erode long-range fractal pacing (lower DFA-$\alpha$, elevated step-length and step-time CV) as neuromuscular control and joint stiffness fatigue `[measured]`.

## 5. Model parameter mapping (`godot/AudioController.cs`)

| Surface | Mean Step Length (m) | Base Step CV | Obstacle Pair Prob. | Micro-Detail Layer | Tag |
|---|---|---|---|---|---|
| `road` | 0.73 | 2.5% | 0% | stray `gravel` grit (12%) | `[measured]` CV / `[design choice]` detail |
| `dirt` | 0.70 | 6.5% | 8% | `gravel` grit (28%), dry `leaf` (16%), `splash` in rain | `[estimated]` / `[design choice]` |
| `grass` | 0.68 | 9.5% | 10% | `dirt` underlay (32%), dry `leaf` (22%), `splash` in rain | `[estimated]` / `[design choice]` |
| `sand` | 0.65 | 10.5% | 12% | `dirt` pack (20%), `gravel` grit (18%) | `[estimated]` / `[design choice]` |
| `gravel` | 0.66 | 13.5% | 16% | `rock` click (26%), `dirt` grit (22%) | `[estimated]` / `[design choice]` |
| `snow` | 0.64 | 14.0% | 18% | `sand` powder shift (28%), `dirt` crust (20%) | `[estimated]` / `[design choice]` |
| `mud` | 0.62 | 16.5% | 22% | variable `splash` puddle depth (55%) | `[estimated]` / `[design choice]` |
| `rock` | 0.60 | 18.5% | 24% | `gravel` pebble scuff (38%), `dirt` grit (20%) | `[estimated]` / `[design choice]` |

- **Slow $1/f$ cadence drift:** 3-octave Voss-McCartney pink-noise generator scaling stride spacing by `±3%` across 8–32 steps (`[estimated]` from Hausdorff 1995/2005).
- **Slope & fatigue modifiers:** Downhill (`grade < -3%`) adds `+0.8%` CV per degree/percent below −3% (capped at `+8%`) and firmer heel-braking gain; uphill (`grade > +4%`) adds `+0.4%` CV per % (capped at `+5%`); low leg strength (`< 65%`) or heavy packs (`>= 16 kg`) add up to `+5%` CV (`[estimated]`).
- **Obstacle adjustment pairs:** When triggered, applies either a short placement step (`0.60–0.76×` mean stride) paired with a longer recovery step (`1.12–1.24×`), or a longer reach (`1.20–1.34×`) paired with a compact stabilizing plant (`0.78–0.88×`) (`[design choice]` anchored to Matthis et al. 2018 2–3 step visual lookahead).
- **Per-step acoustic diversity:** Alternating left/right audio buses with subtle stereo pan (`±0.06`), per-step low-pass cutoff modulation (`3.2–11.5 kHz`), subtle left/right weight asymmetry, shuffle-bag sample selection, and staggered (`14–56 ms`) secondary micro-detail & heavy-pack gear-rustle layers (`[design choice]`).
