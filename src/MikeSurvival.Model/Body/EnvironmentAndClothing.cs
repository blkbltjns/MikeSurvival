using System;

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

    public TempC AmbientTempC { get; init; } = TempC.C(20.0);
    public SpeedMps WindSpeedMps { get; init; } = SpeedMps.Mps(Fraction.Of(0.3));
    /// <summary>Relative humidity as a fraction in [0, 1].</summary>
    public Fraction RelativeHumidityFrac { get; init; } = Fraction.Of(0.50);
    /// <summary>Incident solar load in W/m^2 (0 at night/overcast, up to ~800 clear midday).</summary>
    public IrradianceWPerM2 SolarRadiationWPerM2 { get; init; } = IrradianceWPerM2.Zero;
    /// <summary>Rain or wet-snow intensity in [0, 1]; wets outer clothing.</summary>
    public Fraction PrecipitationFrac { get; init; } = Fraction.Zero;
    /// <summary>Site elevation above sea level (m). Defaults to sea level (0 m);
    /// Colorado Front Range terrain spans ~2,450–4,450 m ASL.</summary>
    public Meter ElevationAslMeters { get; init; } = Meter.Zero;

    /// <summary>Optional explicit barometric station pressure override (kPa).
    /// Set to <c>null</c> in a <c>with</c>-expression to recompute pressure from
    /// <see cref="ElevationAslMeters"/> via standard-atmosphere altitude pressure.</summary>
    public PressureKpa? StationPressureOverrideKpa { get; init; }

    /// <summary>Barometric station pressure (kPa). Returns
    /// <see cref="StationPressureOverrideKpa"/> when set; otherwise derives
    /// standard-atmosphere altitude pressure from <see cref="ElevationAslMeters"/>.</summary>
    public PressureKpa StationPressureKpa
    {
        get => StationPressureOverrideKpa
            ?? (ElevationAslMeters == Meter.Zero
                ? StandardSeaLevelPressureKpa
                : StandardBarometricPressureAtAsl(ElevationAslMeters));
        init => StationPressureOverrideKpa = value;
    }

    /// <summary>Standard-atmosphere altitude barometric pressure (ISA) at
    /// <paramref name="elevationAslMeters"/>:
    /// P(h) = 101.325 * (1 - 0.0000225577 * h)^5.25588 kPa.</summary>
    public static PressureKpa StandardBarometricPressureAtAsl(Meter elevationAslMeters)
    {
        Fraction hMeters = elevationAslMeters.Meters().LimitTo(Fraction.Of(-500.0), Fraction.Of(11000.0));
        Fraction baseTerm = Fraction.Max(Fraction.Of(0.1), Fraction.One - Fraction.Of(2.25577e-5) * hMeters);
        return PressureKpa.Kpa(StandardSeaLevelPressureKpa.Kpa() * baseTerm.Pow(Fraction.Of(5.25588)));
    }

    public static EnvironmentState TemperateDefault { get; } = new();

    public bool Equals(EnvironmentState? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return AmbientTempC == other.AmbientTempC
            && WindSpeedMps == other.WindSpeedMps
            && RelativeHumidityFrac == other.RelativeHumidityFrac
            && SolarRadiationWPerM2 == other.SolarRadiationWPerM2
            && PrecipitationFrac == other.PrecipitationFrac
            && ElevationAslMeters == other.ElevationAslMeters
            && StationPressureKpa == other.StationPressureKpa;
    }

    public override int GetHashCode()
        => HashCode.Combine(
            AmbientTempC,
            WindSpeedMps,
            RelativeHumidityFrac,
            SolarRadiationWPerM2,
            PrecipitationFrac,
            ElevationAslMeters,
            StationPressureKpa);
}

/// <summary>
/// Clothing thermal insulation, wind resistance, waterproofness, and live
/// wetness state. 1 clo = 0.155 m^2*K/W (Gagge 1941).
/// </summary>
public sealed class ClothingState
{
    /// <summary>[V] Baseline outdoor trail kit (~0.95 clo: long shirt, hiking pants,
    /// light breathable layer, boots; ISO 9920).</summary>
    public static readonly ThermalInsulationClo DefaultDryInsulationClo = ThermalInsulationClo.Clo(0.95);

    /// <summary>Dry intrinsic insulation in clo (0 = naked, 0.55 = light summer,
    /// 0.95 = trail kit, 2.2 = insulated winter shell, 3.4 = arctic parka).</summary>
    public ThermalInsulationClo DryInsulationClo { get; set; } = DefaultDryInsulationClo;

    /// <summary>Wind resistance in [0, 1] (0 = open knit, 0.9 = hardshell).</summary>
    public Fraction WindproofFrac { get; set; } = Fraction.Of(0.30);

    /// <summary>Rain resistance in [0, 1] (0 = cotton, 0.85 = waterproof shell).</summary>
    public Fraction WaterproofFrac { get; set; } = Fraction.Of(0.15);

    /// <summary>Current moisture saturation in [0, 1] (0 = dry, 1 = soaked).</summary>
    public Fraction WetnessFrac { get; set; } = Fraction.Zero;

    internal Fraction WindCutFor(SpeedMps relativeAirSpeedMps)
    {
        Fraction airMps = relativeAirSpeedMps.Mps().Max(Fraction.Zero);
        return (Fraction.One - WindproofFrac.Limit01())
            * (Fraction.Of(0.05) * airMps).Min(Fraction.Of(0.50));
    }

    internal static ThermalInsulationClo ApplyInsulationLosses(
        ThermalInsulationClo dryClo, Fraction windCut, Fraction wetnessFrac)
    {
        Fraction wetCut = Fraction.Of(0.65) * wetnessFrac.Limit01();
        ThermalInsulationClo effectiveClo = dryClo * ((Fraction.One - windCut) * (Fraction.One - wetCut));
        ThermalInsulationClo floorClo = ThermalInsulationClo.Min(dryClo, ThermalInsulationClo.Clo(0.05));
        return ThermalInsulationClo.Max(effectiveClo, floorClo);
    }

    public void CopyFrom(ClothingState other)
    {
        DryInsulationClo = other.DryInsulationClo;
        WindproofFrac = other.WindproofFrac;
        WaterproofFrac = other.WaterproofFrac;
        WetnessFrac = other.WetnessFrac;
    }
}
