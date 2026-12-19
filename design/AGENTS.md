# AGENTS.md — design

- Update the owning `design/*.md` document before changing any public contract, physical formula, shader contract, or cache/save format version.
- Keep each specification in one canonical owning document and cross-link from other docs; never duplicate tables, formulas, or bibliographies across files.
- Verify every internal link, anchor, backticked code symbol, shader filename, CLI flag, asset path, and format version matches the live codebase.
- Write clear plain English for newcomers: expand domain acronyms on first use, pair specialized science terms with brief plain-English glosses, use American English and plain decimals/everyday units (never scientific notation or raw LaTeX), and keep planning docs concise rather than run-on code inventories.
- Mark unanchorable choices with plain `[D]` (never wrapped in backticks).
- Keep cross-domain terminology unambiguous: reserve `SWE` strictly for snow water equivalent (use `shallow-water` / `SurfaceFlow` for water flow), `W0..W5` for adaptive water tiers, and `L0..L9` exclusively for `WorldGrid` levels.
