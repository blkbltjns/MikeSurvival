using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// The body: the model's public API, stepping one <see cref="BodyState"/>.
///
/// <see cref="BodyState"/> holds the persisted state and internal projections
/// (accessible to tests, harness, and WalkSim through InternalsVisibleTo).
/// This class exposes one <see cref="Perform"/> overload per act, each lowering
/// to the internal tick core <see cref="TakeStep"/>, and <see cref="GetStatus"/>
/// for composite plain-English status readouts.
///
/// A refusal is an ordinary result value, not an exception: the initiation
/// force gate checks the demand the act drains against the carrying group's
/// usable strength. A refused attempt advances no world time and changes no state.
/// </summary>
public sealed partial class Body
{
    private readonly BodyState _state;

    public Body() : this(new BodyState())
    {
    }

    /// <summary>Runs a body over existing state — a restored save, a test's
    /// constructed state, or a session's body.</summary>
    internal Body(BodyState state)
    {
        _state = state;
    }

    /// <summary>The state this body runs and mutates.</summary>
    internal BodyState State => _state;

    /// <summary>Updates dry clothing insulation and wind/water resistance while
    /// preserving current moisture saturation (clearing wetness when unclothed at
    /// or below 0.01 clo).</summary>
    public void SetClothing(
        ThermalInsulationClo dryInsulation, Fraction windproofFrac, Fraction waterproofFrac)
    {
        _state.Clothing.DryInsulationClo = dryInsulation;
        _state.Clothing.WindproofFrac = windproofFrac.Limit01();
        _state.Clothing.WaterproofFrac = waterproofFrac.Limit01();
        if (dryInsulation <= ThermalState.MinClothedInsulationClo)
            _state.Clothing.WetnessFrac = Fraction.Zero;
    }

    /// <summary>World-frozen persistence of the underlying body state.</summary>
    public Dictionary<string, object> ToDictionary()
        => _state.ToDictionary();

    /// <summary>Restores a body from a previously saved state dictionary.</summary>
    public static Body FromDictionary(Dictionary<string, object> saved)
        => new Body(BodyState.FromDictionary(saved));

    /// <summary>Smallest pace that counts as moving.</summary>
    private static readonly SpeedMps MovingEpsilonMps =
        SpeedMps.Mps(Fraction.Of(1e-6));

    /// <summary>Smallest hand load that activates the hand-carry act.</summary>
    internal static readonly LoadKg CarryEpsilonKg =
        LoadKg.Kg(Fraction.Of(1e-6));

    // --- composite status readout

    /// <summary>Composite status readout assembled at the moment of asking:
    /// deterministic felt lines, out-of-fuel flag, exhaustion flags, heaviest
    /// one-hand carry, capability summary, and thermal/hydration/cardio/vital readouts.</summary>
    public BodyStatus GetStatus()
    {
        var (status, warning) = _state.EvaluateVitals();
        return new BodyStatus(
            LegsFelt: LegsFeltLine(includeBreath: true),
            ArmsFelt: _state.CappedFeltLineOf(GroupKind.Arms, includeBreath: false),
            BackFelt: _state.CappedFeltLineOf(GroupKind.Back, includeBreath: false),
            Hunger: HungerWord(),
            OutOfFuel: _state.IsOutOfFuel,
            Flags: FlagsLine(),
            HeaviestOneHandCarryKg: _state.HeaviestOneHandCarryKg,
            Capability: _state.CapabilityReport(),
            ThermalFelt: _state.Thermal.ThermalFeltWord(),
            HydrationFelt: _state.Hydration.HydrationFeltWord(),
            CardioFelt: _state.Cardio.CardioFeltWord(),
            VitalStatus: status,
            VitalWarning: warning);
    }

    /// <summary>Deterministic legs felt line with acute now-state overrides
    /// (out-of-fuel and exhaustion). Pass <paramref name="includeBreath"/> = false
    /// for HUD readouts that display breathing separately.</summary>
    internal string LegsFeltLine(bool includeBreath = true)
    {
        if (_state.IsOutOfFuel)
            return FeltProse.OutOfFuelLine(_state.ExhaustedOf(GroupKind.Legs));
        if (_state.ExhaustedOf(GroupKind.Legs))
            return "legs worn out — the pace is held to what they can hold";

        return _state.CappedFeltLineOf(GroupKind.Legs, includeBreath);
    }

    /// <summary>Plain-English hunger word driven by empty stomach, fasting hours,
    /// and liver/muscle glycogen depletion. Suppressed during acute thermal or peak
    /// cardiovascular stress where sympathetic drive overrides appetite. [D]</summary>
    private string? HungerWord()
    {
        if (_state.FoodOnBoardKcal > EnergyKcal.Kcal(Fraction.Of(50.0))) return null;

        WorldHours fastHours = _state.Nutrition.HoursSinceMeal;
        GlycogenPct storePct = _state.GlycogenStorePct;
        GlycogenPct liverPct = _state.Nutrition.LiverGlycogenPct;

        // Severe starvation/depletion still reads even under acute stress.
        if (storePct <= GlycogenPct.Pct(25.0)
            || (liverPct <= GlycogenPct.Pct(10.0) && fastHours >= WorldHours.Hours(24.0)))
            return "very hungry — weak and hollow";

        // Acute thermal or peak cardiovascular stress suppresses mild/moderate hunger.
        if (_state.Thermal.CoreTempC < TempC.C(35.5)
            || _state.Thermal.LastShiveringWatts > PowerW.W(Fraction.Of(100.0))
            || _state.Thermal.CoreTempC >= TempC.C(39.2)
            || _state.Cardio.HeartRateBpm >= RateBpm.Bpm(155.0))
            return null;

        if (liverPct <= GlycogenPct.Pct(10.0) && fastHours >= WorldHours.Hours(12.0))
            return "gnawing hunger";
        if (fastHours >= WorldHours.Hours(6.0) || storePct <= GlycogenPct.Pct(45.0))
            return "hungry";
        return null;
    }

    /// <summary>Exhaustion flags in plain English.</summary>
    private string FlagsLine()
    {
        var parts = new List<string>();
        foreach (GroupKind group in BodyState.AllGroups)
        {
            if (_state.ExhaustedOf(group))
                parts.Add($"{group.ToString().ToLowerInvariant()} exhausted");
        }
        return parts.Count == 0
            ? "none — no group exhausted"
            : string.Join("; ", parts);
    }
}

/// <summary>Result of a <see cref="Body.Perform"/> call: performed or refused.</summary>
public sealed record PerformResult(
    bool Performed,
    string RefusalReason,
    SpeedMps CreditedPaceMps,
    Snapshot? Tick)
{
    internal static PerformResult Refused(string reason)
        => new(false, reason, SpeedMps.Zero, null);
}

/// <summary>Composite status readout assembled at the moment of asking.</summary>
public sealed record BodyStatus(
    string LegsFelt,
    string ArmsFelt,
    string BackFelt,
    string? Hunger,
    bool OutOfFuel,
    string Flags,
    LoadKg HeaviestOneHandCarryKg,
    string Capability,
    string? ThermalFelt = null,
    string? HydrationFelt = null,
    string? CardioFelt = null,
    VitalStatus VitalStatus = VitalStatus.Normal,
    string VitalWarning = "");

/// <summary>Internal per-tick inputs to the physiology pipeline.</summary>
internal sealed class SimInputs
{
    public SpeedMps SpeedMps { get; set; } = SpeedMps.Zero;
    public GradePct GradePct { get; set; } = GradePct.Pct(0.0);
    public LoadKg LoadKg { get; set; } = LoadKg.Zero;
    public FoodFraction FoodFrac { get; set; } = FoodFraction.Full;
    public bool AmbientHydration { get; set; } = true;
    public EnvironmentState Environment { get; set; } = EnvironmentState.TemperateDefault;
    public TerrainMultiplier? OverrideTerrainMultiplier { get; set; } = null;
    public bool OverrideTerrainIncludesLoadSinkage { get; set; } = false;
    public SpeedMps? OverrideMaxSpeedMps { get; set; } = null;
    public bool Sleeping { get; set; } = false;
    public string SurfaceName { get; set; } = "grass";
    /// <summary>Mass carried in one hand. Above zero activates hand-carry power
    /// splitting and carry-pace capping.</summary>
    public LoadKg HandCarryKg { get; set; } = LoadKg.Zero;
    /// <summary>In-world hour of day (circadian phase). Null means neutral 1.0.</summary>
    public HourOfDay? HourOfDay { get; set; } = null;
    /// <summary>Optional single force demand spread across groups by watt share when
    /// <see cref="DemandPerGroupPct"/> is unset.</summary>
    public DemandPct DemandPct { get; set; } = DemandPct.Zero;
    /// <summary>Explicit per-group force demands for multi-group acts.</summary>
    public (DemandPct Legs, DemandPct Arms, DemandPct Back)? DemandPerGroupPct { get; set; } = null;
}

/// <summary>Tick output snapshot for inspection and recording.</summary>
public sealed class Snapshot
{
    /// <summary>Mean anaerobic reserve across all three muscle groups.</summary>
    public ReserveTankPct ReservePct { get; init; }
    public GlycogenPct GlycogenStorePct { get; init; }
    public MuscleDamagePct MuscleDamagePct { get; init; }
    public ReserveTankPct CeilingPct { get; init; }
    public PowerW EffortWatts { get; init; }
    public PowerW CriticalPowerWatts { get; init; }
    /// <summary>Effective horizontal speed after pace caps (m/s); 0 at rest.</summary>
    public SpeedMps SpeedMps { get; init; }
    /// <summary>Whether any muscle group drew on its anaerobic reserve this tick.</summary>
    public bool Drained { get; init; }
    /// <summary>Per-group drain flags indexed by <see cref="GroupKind"/>.</summary>
    public bool[] DrainedByArray { get; init; } = new bool[3];
    /// <summary>Per-group drain flags keyed by <see cref="GroupKind"/>.</summary>
    public Dictionary<GroupKind, bool> DrainedBy
    {
        get
        {
            var byGroup = new Dictionary<GroupKind, bool>();
            foreach (GroupKind group in BodyState.AllGroups)
                byGroup[group] = DrainedByArray[(int)group];
            return byGroup;
        }
    }
    public bool Exhausted { get; init; }
    public ReserveTankPct[] ReservePerGroupPct { get; init; } = new ReserveTankPct[3];
}
