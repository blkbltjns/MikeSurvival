# AGENTS.md — src/MikeSurvival.Units

- Keep `MikeSurvival.Units` a zero-dependency `netstandard2.1` assembly of `readonly struct` `[Unit]` types with non-public raw `Value`, `IComparable<T>`, and invariant-culture ASCII `ToString()`.
- Add a dedicated `[Unit]` struct whenever a new physical dimension arises rather than smuggling dimensional quantities through `Fraction`; consolidate multi-scale forms of one dimension into one struct with scale accessors.
- Provide symmetric conversion pairs on every unit (`<Unit>()` returning `Fraction`, `To<Unit>()` returning a typed struct), and remove zero-caller factories or dead unit structs rather than accumulating unused API surface.
- Name units and fields with full, truthful American-English suffixes (`Meters`, `Liters`, `SpeedMps`, `LoadKg`, `ReservePct`, `Seconds`), avoiding double suffixes, type-name shadowing, and anonymous value-based constant names.
- Compare exact raw values in `Min`, `Max`, and `LimitTo` on every unit struct so sub-epsilon floors never invert; use exact IEEE-754 comparisons on sub-micro rates and fall back cleanly to exact comparisons above fixed-decimal rounding limits so transitivity and hash parity hold across all magnitudes.
- Guard all constructors, divisions, logarithms, powers, and integer casts for finiteness and domain bounds (with non-throwing `IsNaN()`/`IsFinite()`), while keeping finite-checked subtraction non-throwing where callers compute signed physical differences.
