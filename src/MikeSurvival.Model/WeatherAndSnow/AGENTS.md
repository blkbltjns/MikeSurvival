# AGENTS.md — src/MikeSurvival.Model/WeatherAndSnow

- Share one canonical equation path between water-year spin-up tables and live stepping, excluding transient live-only convective perturbations from baseline regional tables so spin-up matches live advance.
- Keep sampling numerically and spatially consistent: evaluate substep wind at midpoint time, evaluate centers and stencils on the same elevation surface, expose atomic multi-field weather snapshots (`ReadClockState`, dual-elevation reads), and keep sampling overloads minimal and cohesive.
- Synchronize visual snow-displacement density atomically across CPU and GPU clipmap boundaries so LOD/clipmap edges never form height cliffs, while physical snow support, sinkage, and hydrology use seasonal bulk density.
- Pad spatial neighborhood queries by the full maximum obstacle extent so features straddling cell seams are never dropped.
- Preserve full `SplitMix64` bit-avalanche mixing across spatial/temporal hashes and shift front-cycle windows by spatial travel delay so weather patterns never anchor to `(0, 0)`.
- Keep public weather APIs typed with domain `[Unit]` structs and plain-English names (`Upslope`/`Downslope`, `SnowpackTable`, `VaporRounding`), preserving author citations in comments rather than identifiers.
