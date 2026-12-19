# AGENTS.md — src/MikeSurvival.Model/Body

- Represent `0..100` physiological percentages with dedicated percentage unit structs rather than `Fraction`, and keep breathing rate strictly separate from heart-rate `Bpm`.
- Keep physiological stepping step-size-invariant and rate-consistent: prefer analytical closed forms or unbounded substeps over capped fixed loops, apply each rate-limited transition once per tick across sub-stepped paths, and route zero-credited-speed ticks to standing/rest rules.
- Preserve physiological conservation and reachability: split thermal/fluid pools strictly by live mass and concentration, cap recovery targets at reachable ceilings, and gate all voluntary actions on live sleep state.
- Expose clinical threshold constants once from their owning physiology types so `World` stepping and vitals evaluation never diverge.
- Keep status prose (`FeltProse`) deterministic from canonical discrete state bands (never hash raw floats), scoping each organ, limb, or carry-refusal message strictly to the physiological signal and load it describes.
- Delete uncalled movement pipelines and redundant pass-through wrappers rather than letting dead physiology code drift from design.
