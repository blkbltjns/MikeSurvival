namespace MikeSurvival.Model;

/// <summary>
/// Ambient thermal conditions surrounding the survivor. Defaults to a mild,
/// calm outdoor day (20 °C, 0.3 m/s breeze, 50% RH, dry) where baseline hiking
/// clothing holds core temperature steady at rest and sheds brisk-walk heat.
/// </summary>
public sealed record EnvironmentState
{
    /// <summary>[V] Standard sea-level barometric pressure (kPa; ISA): 101.325.</summary>
    public static readonly PressureKpa StandardSeaLevelPressureKpa = PressureKpa.Kpa(101.325);

    private PressureKpa? _stationPressureKpa;

    public TempC AmbientTempC { get; init; } = TempC.C(20.0);
    public SpeedMps WindSpeedMps { get; init; } = SpeedMps.Mps(Fraction.Of(0.3));
    /// <summary>Relative humidity as a fraction in [0, 1].</summary>
    public Fraction RelativeHumidityFrac { get; init; } = Fraction.Of(0.50);
    /// <summary>Incident solar load in W/m² (0 at night/overcast, up to ~800 clear midday).</summary>
    public Fraction SolarRadiationWPerM2 { get; init; } = Fraction.Zero;
    /// <summary>Rain or wet-snow intensity in [0, 1]; wets outer clothing.</summary>
    public Fraction PrecipitationFrac { get; init; } = Fraction.Zero;
    /// <summary>Site elevation above sea level (m). Defaults to sea level (0 m);
    /// true-scale Colorado Front Range Rockies terrain spans ~2,450–4,450 m ASL.</summary>
    public Meter ElevationAslMeters { get; init; } = Meter.Zero;
    /// <summary>Barometric station pressure (kPa). Defaults to standard sea-level pressure
    /// (101.325 kPa) at 0 m ASL or ISA hypsometric pressure derived from <see cref="ElevationAslMeters"/>
    /// when not explicitly overridden.</summary>
    public PressureKpa StationPressureKpa
    {
        get => _stationPressureKpa
            ?? (ElevationAslMeters == Meter.Zero
                ? StandardSeaLevelPressureKpa
                : StandardBarometricPressureAtAsl(ElevationAslMeters));
        init => _stationPressureKpa = value;
    }

    /// <summary>Standard International Atmosphere (ISA) barometric pressure at
    /// <paramref name="elevationAslMeters"/>: P(h) = 101.325 * (1 - 2.25577e-5 * h)^5.25588 kPa.</summary>
    public static PressureKpa StandardBarometricPressureAtAsl(Meter elevationAslMeters)
    {
        Fraction hMeters = elevationAslMeters.Meters().LimitTo(Fraction.Of(-500.0), Fraction.Of(11000.0));
        Fraction baseTerm = Fraction.Max(Fraction.Of(0.1), Fraction.One - Fraction.Of(2.25577e-5) * hMeters);
        return PressureKpa.Kpa(StandardSeaLevelPressureKpa.Kpa() * baseTerm.Pow(Fraction.Of(5.25588)));
    }

    public static EnvironmentState TemperateDefault { get; } = new();
}

/// <summary>
/// Clothing thermal insulation, wind resistance, waterproofness, and live
/// wetness state. 1 clo = 0.155 m²·K/W (Gagge 1941).
/// </summary>
public sealed class ClothingState
{
    /// <summary>[V] Baseline outdoor trail kit (~0.95 clo: long shirt, hiking pants,
    /// light breathable layer, boots; ISO 9920).</summary>
    public static readonly ThermalInsulationClo DefaultDryInsulation = ThermalInsulationClo.Clo(0.95);

    /// <summary>Baseline dry insulation as a plain clo figure.</summary>
    public static readonly Fraction DefaultDryClo = DefaultDryInsulation.InsulationClo();

    /// <summary>Dry intrinsic insulation in clo (0 = naked, 0.55 = light summer,
    /// 0.95 = trail kit, 2.2 = insulated winter shell, 3.4 = arctic parka).</summary>
    public ThermalInsulationClo DryInsulation { get; set; } = DefaultDryInsulation;

    /// <summary>Dry intrinsic insulation as a plain clo figure.</summary>
    public Fraction DryInsulationClo
    {
        get => DryInsulation.InsulationClo();
        set => DryInsulation = ThermalInsulationClo.Clo(value.Max(Fraction.Zero));
    }

    /// <summary>Wind resistance in [0, 1] (0 = open knit, 0.9 = hardshell).</summary>
    public Fraction WindproofFrac { get; set; } = Fraction.Of(0.30);

    /// <summary>Rain resistance in [0, 1] (0 = cotton, 0.85 = waterproof shell).</summary>
    public Fraction WaterproofFrac { get; set; } = Fraction.Of(0.15);

    /// <summary>Current moisture saturation in [0, 1] (0 = dry, 1 = soaked).</summary>
    public Fraction WetnessFrac { get; set; } = Fraction.Zero;

    /// <summary>Effective insulation in clo after wind/walking bellows pumping
    /// and wetness loss (Havenith 1999 / ISO 7933: combined wind+movement cuts
    /// permeable clo up to 50-60%; soaking cuts up to 65%).</summary>
    public ThermalInsulationClo EffectiveInsulation(SpeedMps RelativeAirSpeedMps)
        => ApplyInsulationLosses(DryInsulation, WindCutFor(RelativeAirSpeedMps), WetnessFrac);

    internal Fraction WindCutFor(SpeedMps RelativeAirSpeedMps)
    {
        Fraction AirMps = RelativeAirSpeedMps.Mps().Max(Fraction.Zero);
        return (Fraction.One - WindproofFrac.Limit01())
            * (Fraction.Of(0.05) * AirMps).Min(Fraction.Of(0.50));
    }

    internal static ThermalInsulationClo ApplyInsulationLosses(
        ThermalInsulationClo Dry, Fraction WindCut, Fraction WetnessFrac)
    {
        Fraction WetCut = Fraction.Of(0.65) * WetnessFrac.Limit01();
        ThermalInsulationClo Clo = Dry * ((Fraction.One - WindCut) * (Fraction.One - WetCut));
        return ThermalInsulationClo.Max(Clo, ThermalInsulationClo.Clo(0.05));
    }

    /// <summary>Effective insulation as a plain clo figure.</summary>
    public Fraction EffectiveClo(SpeedMps RelativeAirSpeedMps)
        => EffectiveInsulation(RelativeAirSpeedMps).InsulationClo();

    public ClothingState Clone() => new()
    {
        DryInsulation = DryInsulation,
        WindproofFrac = WindproofFrac,
        WaterproofFrac = WaterproofFrac,
        WetnessFrac = WetnessFrac,
    };

    public void CopyFrom(ClothingState Other)
    {
        DryInsulation = Other.DryInsulation;
        WindproofFrac = Other.WindproofFrac;
        WaterproofFrac = Other.WaterproofFrac;
        WetnessFrac = Other.WetnessFrac;
    }
}
