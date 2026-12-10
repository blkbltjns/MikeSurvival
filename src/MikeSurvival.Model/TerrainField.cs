using System;

namespace MikeSurvival.Model;

/// <summary>Macro-scale mountain range layout used by <see cref="TerrainField"/>.</summary>
public enum TerrainTopographyProfile
{
    RepeatingMassifs = 0,
    ContinentalDivideSpine = 1,
}

/// <summary>
/// Unbounded, deterministic procedural wilderness geology field: computes
/// continuous elevation, slope, aspect, and surface classification for any
/// (X, Z) coordinate from a world seed with zero pregeneration. Uses
/// domain-warped ridged multifractal mountain chains, carved drainage valleys,
/// winding valley-contour trails, and aspect-aware snowlines so both the body
/// simulation and any streaming 3D shell read identical ground forever.
/// </summary>
public sealed class TerrainField
{
    // Geological macro-relief scales (Colorado Front Range open-valley mountain ranges).
    private static readonly Fraction WaterTableElevMeters = Fraction.Of(4.0);
    private static readonly Fraction DomainWarpFreqPerMeter = Fraction.Of(0.00085);
    private static readonly Fraction DomainWarpAmpMeters = Fraction.Of(260.0);
    private static readonly Fraction TrunkCanyonPhaseOffsetMeters = Fraction.Of(340.0);
    private static readonly Fraction TrunkCanyonWaveFreqRadPerMeter = Fraction.Of(Math.PI / 1400.0);
    private static readonly Fraction TrunkAlongValleyFreqPerMeter = Fraction.Of(0.00115);
    private static readonly Fraction TrunkFloorMinElevMeters = Fraction.Of(3.2);
    private static readonly Fraction TrunkFloorWaveAmpMeters = Fraction.Of(4.8);
    private static readonly Fraction TrunkValleyRiseMeters = Fraction.Of(36.0);
    private static readonly Fraction MajorValleyCellMeters = Fraction.Of(1900.0);
    private static readonly Fraction MajorValleyOffsetXMeters = Fraction.Of(420.0);
    private static readonly Fraction MajorValleyOffsetZMeters = Fraction.Of(310.0);
    private static readonly Fraction MajorValleyBenchMeters = Fraction.Of(24.0);
    private static readonly Fraction TributaryValleyCellMeters = Fraction.Of(680.0);
    private static readonly Fraction TributaryValleyOffsetXMeters = Fraction.Of(210.0);
    private static readonly Fraction TributaryValleyOffsetZMeters = Fraction.Of(540.0);
    private static readonly Fraction MassifReliefMeters = Fraction.Of(290.0);
    private static readonly Fraction CirqueMinElevMeters = Fraction.Of(55.0);
    private static readonly Fraction CirqueFullElevMeters = Fraction.Of(115.0);
    private static readonly Fraction CirqueFadeStartElevMeters = Fraction.Of(165.0);
    private static readonly Fraction CirqueMaxElevMeters = Fraction.Of(235.0);
    private static readonly Fraction CirqueDepthMeters = Fraction.Of(15.0);

    // Alpine strata, low granite outcrops, high-alpine spires/couloirs, and surface thresholds.
    private static readonly Fraction AlpineCragMinElevMeters = Fraction.Of(68.0);
    private static readonly Fraction AlpineCragFullElevMeters = Fraction.Of(132.0);
    private static readonly Fraction LowOutcropMinElevMeters = Fraction.Of(8.5);
    private static readonly Fraction LowOutcropFullElevMeters = Fraction.Of(16.0);
    private static readonly Fraction LowOutcropMaxElevMeters = Fraction.Of(108.0);
    private static readonly Fraction HighAlpineCragMinElevMeters = Fraction.Of(110.0);
    private static readonly Fraction HighAlpineCragFullElevMeters = Fraction.Of(195.0);
    private static readonly Fraction StrataWarpAmpMeters = Fraction.Of(18.0);
    private static readonly Fraction MajorStrataSpacingMeters = Fraction.Of(16.0);
    private static readonly Fraction MajorStrataAmpMeters = Fraction.Of(2.4);
    private static readonly Fraction MinorStrataSpacingMeters = Fraction.Of(6.0);
    private static readonly Fraction MinorStrataAmpMeters = Fraction.Of(1.1);
    private static readonly Fraction LowLedgeSpacingMeters = Fraction.Of(5.8);
    private static readonly Fraction LowLedgeAmpMeters = Fraction.Of(1.45);
    private static readonly Fraction SpirePrimaryAmpMeters = Fraction.Of(24.0);
    private static readonly Fraction SpireSecondaryAmpMeters = Fraction.Of(6.5);
    private static readonly Fraction CouloirDepthMeters = Fraction.Of(8.0);
    private static readonly Fraction HighCragOffsetMeters = Fraction.Of(4.0);
    private static readonly Fraction TrailMinAboveWaterMeters = Fraction.Of(2.4);
    private static readonly Fraction TrailMaxElevMeters = Fraction.Of(115.0);
    private static readonly Fraction TrailMaxSlopePct = Fraction.Of(16.5);
    private static readonly Fraction TrailMaxLocalSlopePct = Fraction.Of(18.0);
    private static readonly Meter FFluvialClearanceMaxCarveMeters = Meter.Create(0.05);
    private static readonly Fraction FFluvialClearanceMaxWetnessFrac = Fraction.Of(0.25);
    private static readonly Fraction FFluvialClearanceWidthMult = Fraction.Of(1.45);
    private static readonly Fraction SnowLineBaseElevMeters = Fraction.Of(205.0);
    private static readonly Fraction SnowLineNorthDropMeters = Fraction.Of(28.0);
    private static readonly Fraction SnowLineNoiseAmpMeters = Fraction.Of(14.0);
    private static readonly Fraction SnowMaxSlopePct = Fraction.Of(24.0);
    private static readonly Fraction SnowMaxLocalSlopePct = Fraction.Of(28.0);
    private static readonly Fraction BedrockMinElevMeters = Fraction.Of(175.0);
    private static readonly Fraction TalusMinElevMeters = Fraction.Of(125.0);
    private static readonly Fraction MudMaxAboveWaterMeters = Fraction.Of(1.2);
    private static readonly Fraction SandMaxAboveWaterMeters = Fraction.Of(1.5);
    private static readonly Fraction MinElevationMeters = Fraction.Of(0.5);
    private static readonly Fraction GradientCoarseStepMeters = Fraction.Of(4.0);
    private static readonly Fraction GradientFineStepMeters = Fraction.Of(1.5);
    private static readonly Fraction GradeSampleStepMeters = Fraction.One;
    private static readonly Fraction MaxReportedGradePct = Fraction.Of(65.0);

    private static readonly Fraction F0_00018 = Fraction.Of(0.00018);
    private static readonly Fraction F0_0024 = Fraction.Of(0.0024);
    private static readonly Fraction F0_0026 = Fraction.Of(0.0026);
    private static readonly Fraction F0_0035 = Fraction.Of(0.0035);
    private static readonly Fraction F0_0042 = Fraction.Of(0.0042);
    private static readonly Fraction F0_0062 = Fraction.Of(0.0062);
    private static readonly Fraction F0_0075 = Fraction.Of(0.0075);
    private static readonly Fraction F0_008 = Fraction.Of(0.008);
    private static readonly Fraction F0_0085 = Fraction.Of(0.0085);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_012 = Fraction.Of(0.012);
    private static readonly Fraction F0_015 = Fraction.Of(0.015);
    private static readonly Fraction F0_016 = Fraction.Of(0.016);
    private static readonly Fraction F0_018 = Fraction.Of(0.018);
    private static readonly Fraction F0_0185 = Fraction.Of(0.0185);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_022 = Fraction.Of(0.022);
    private static readonly Fraction F0_028 = Fraction.Of(0.028);
    private static readonly Fraction F0_046 = Fraction.Of(0.046);
    private static readonly Fraction F0_05 = Fraction.Of(0.05);
    private static readonly Fraction F0_052 = Fraction.Of(0.052);
    private static readonly Fraction F0_06 = Fraction.Of(0.06);
    private static readonly Fraction F0_08 = Fraction.Of(0.08);
    private static readonly Fraction F0_095 = Fraction.Of(0.095);
    private static readonly Fraction F0_10 = Fraction.Of(0.10);
    private static readonly Fraction F0_110 = Fraction.Of(0.110);
    private static readonly Fraction F0_125 = Fraction.Of(0.125);
    private static readonly Fraction F0_13 = Fraction.Of(0.13);
    private static readonly Fraction F0_14 = Fraction.Of(0.14);
    private static readonly Fraction F0_15 = Fraction.Of(0.15);
    private static readonly Fraction F0_18 = Fraction.Of(0.18);
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_22 = Fraction.Of(0.22);
    private static readonly Fraction F0_24 = Fraction.Of(0.24);
    private static readonly Fraction F0_25 = Fraction.Of(0.25);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F0_31 = Fraction.Of(0.31);
    private static readonly Fraction F0_32 = Fraction.Of(0.32);
    private static readonly Fraction F0_34 = Fraction.Of(0.34);
    private static readonly Fraction F0_35 = Fraction.Of(0.35);
    private static readonly Fraction F0_38 = Fraction.Of(0.38);
    private static readonly Fraction F0_44 = Fraction.Of(0.44);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_46 = Fraction.Of(0.46);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_52 = Fraction.Of(0.52);
    private static readonly Fraction F0_54 = Fraction.Of(0.54);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F0_62 = Fraction.Of(0.62);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_66 = Fraction.Of(0.66);
    private static readonly Fraction F0_68 = Fraction.Of(0.68);
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
    private static readonly Fraction F0_78 = Fraction.Of(0.78);
    private static readonly Fraction F0_82 = Fraction.Of(0.82);
    private static readonly Fraction F0_84 = Fraction.Of(0.84);
    private static readonly Fraction F0_86 = Fraction.Of(0.86);
    private static readonly Fraction F0_88 = Fraction.Of(0.88);
    private static readonly Fraction F0_90 = Fraction.Of(0.90);
    private static readonly Fraction F1_1 = Fraction.Of(1.1);
    private static readonly Fraction F1_15 = Fraction.Of(1.15);
    private static readonly Fraction F1_2 = Fraction.Of(1.2);
    private static readonly Fraction F1_25 = Fraction.Of(1.25);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1_7 = Fraction.Of(1.7);
    private static readonly Fraction F1_8 = Fraction.Of(1.8);
    private static readonly Fraction F1_9 = Fraction.Of(1.9);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_03 = Fraction.Of(2.03);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F2_8 = Fraction.Of(2.8);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F3_1 = Fraction.Of(3.1);
    private static readonly Fraction F3_3 = Fraction.Of(3.3);
    private static readonly Fraction F3_4 = Fraction.Of(3.4);
    private static readonly Fraction F4_2 = Fraction.Of(4.2);
    private static readonly Fraction F4_3 = Fraction.Of(4.3);
    private static readonly Fraction F4_7 = Fraction.Of(4.7);
    private static readonly Fraction F5_7 = Fraction.Of(5.7);
    private static readonly Fraction F5_9 = Fraction.Of(5.9);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F6_1 = Fraction.Of(6.1);
    private static readonly Fraction F6_3 = Fraction.Of(6.3);
    private static readonly Fraction F6_7 = Fraction.Of(6.7);
    private static readonly Fraction F7_1 = Fraction.Of(7.1);
    private static readonly Fraction F8_2 = Fraction.Of(8.2);
    private static readonly Fraction F9 = Fraction.Of(9.0);
    private static readonly Fraction F9_1 = Fraction.Of(9.1);
    private static readonly Fraction F9_8 = Fraction.Of(9.8);
    private static readonly Fraction F10 = Fraction.Of(10.0);
    private static readonly Fraction F11_2 = Fraction.Of(11.2);
    private static readonly Fraction F11_4 = Fraction.Of(11.4);
    private static readonly Fraction F11_7 = Fraction.Of(11.7);
    private static readonly Fraction F14 = Fraction.Of(14.0);
    private static readonly Fraction F15 = Fraction.Of(15.0);
    private static readonly Fraction F16 = Fraction.Of(16.0);
    private static readonly Fraction F19_3 = Fraction.Of(19.3);
    private static readonly Fraction F22_5 = Fraction.Of(22.5);
    private static readonly Fraction F23 = Fraction.Of(23.0);
    private static readonly Fraction F25 = Fraction.Of(25.0);
    private static readonly Fraction F29 = Fraction.Of(29.0);
    private static readonly Fraction F32 = Fraction.Of(32.0);
    private static readonly Fraction F34 = Fraction.Of(34.0);
    private static readonly Fraction F36 = Fraction.Of(36.0);
    private static readonly Fraction F46 = Fraction.Of(46.0);
    private static readonly Fraction F50 = Fraction.Of(50.0);
    private static readonly Fraction F67_5 = Fraction.Of(67.5);
    private static readonly Fraction F70 = Fraction.Of(70.0);
    private static readonly Fraction F75 = Fraction.Of(75.0);
    private static readonly Fraction F90 = Fraction.Of(90.0);
    private static readonly Fraction F95 = Fraction.Of(95.0);
    private static readonly Fraction F100 = Fraction.Of(100.0);
    private static readonly Fraction F120 = Fraction.Of(120.0);
    private static readonly Fraction F112_5 = Fraction.Of(112.5);
    private static readonly Fraction F157_5 = Fraction.Of(157.5);
    private static readonly Fraction F202_5 = Fraction.Of(202.5);
    private static readonly Fraction F247_5 = Fraction.Of(247.5);
    private static readonly Fraction F292_5 = Fraction.Of(292.5);
    private static readonly Fraction F337_5 = Fraction.Of(337.5);
    private static readonly Fraction F360 = Fraction.Of(360.0);
    private static readonly Fraction F500 = Fraction.Of(500.0);
    private static readonly Fraction F1100 = Fraction.Of(1100.0);
    private static readonly Fraction F1800 = Fraction.Of(1800.0);
    private static readonly Fraction F3600 = Fraction.Of(3600.0);
    private static readonly Fraction F5500 = Fraction.Of(5500.0);
    private static readonly Fraction F9000 = Fraction.Of(9000.0);
    private static readonly Fraction FRadToDeg = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FCrestSmooth = Fraction.Of(0.015);
    private static readonly Fraction FCrestSmoothSqrt = Fraction.Of(Math.Sqrt(0.015));
    private static readonly Fraction FCrestInvDenom = Fraction.Of(1.0 / (1.0 - Math.Sqrt(0.015)));
    private static readonly Fraction FFbm2W0 = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FFbm2W1 = Fraction.Of(1.0 / 3.0);
    private const double HashScaleDouble = 1.0 / (1UL << 53);

    /// <summary>Elevation of valley drainage water tables, in metres.</summary>
    public Meter WaterLevelMeters { get; }

    /// <summary>World seed governing all geological noise and surface patterns.</summary>
    public int Seed { get; }

    /// <summary>Macro topography layout (repeating massifs or central Continental Divide spine).</summary>
    public TerrainTopographyProfile TopographyProfile { get; }

    /// <summary>Front Range structural geology, regolith thickness, and buried lag-boulder catalog.</summary>
    public RockiesGeologyField Geology { get; }

    /// <summary>Lazy uphill edge-connected 1 km macro watershed solver coupled to geology.</summary>
    public MacroWatershedGrid MacroWatershed { get; }

    /// <summary>Lazy macro-tile hydrology solver coupled directly to this terrain's geology.</summary>
    public HydrologyField Hydrology { get; }

    /// <summary>3-tier two-layer (regolith + bedrock) fluvial erosion-to-equilibrium solver.</summary>
    public LocalFluvialErosionField LocalFluvialErosion { get; }

    /// <summary>Sparse active-block 2D shallow-water solver coupled to <see cref="Hydrology"/> for local obstacles and bed edits.</summary>
    public DynamicWaterField DynamicWater { get; }

    private readonly Fraction _waterLevelM;
    private readonly int _seedWarpX;
    private readonly int _seedWarpZ;
    private readonly int _seedRidge;
    private readonly int _seedValley;
    private readonly int _seedDetail;
    private readonly int _seedMoisture;
    private readonly int _seedTrail;

    public TerrainField(
        int Seed = 20260412,
        TerrainTopographyProfile topographyProfile = TerrainTopographyProfile.RepeatingMassifs)
    {
        this.Seed = Seed;
        TopographyProfile = topographyProfile;
        _waterLevelM = WaterTableElevMeters;
        WaterLevelMeters = Meter.Meters(_waterLevelM);
        _seedWarpX = MixSeed(Seed, 11);
        _seedWarpZ = MixSeed(Seed, 29);
        _seedRidge = MixSeed(Seed, 71);
        _seedValley = MixSeed(Seed, 103);
        _seedDetail = MixSeed(Seed, 139);
        _seedMoisture = MixSeed(Seed, 173);
        _seedTrail = MixSeed(Seed, 211);
        Geology = new RockiesGeologyField(Seed, SampleStaticElevationMeters);
        MacroWatershed = new MacroWatershedGrid(
            RawElevationAt,
            Geology,
            bounds: null,
            sampleEffectiveAslMeters: (xM, zM) => Geology.SampleEffectiveAslMeters(RawElevationAt(xM, zM)));
        Hydrology = new HydrologyField(this);
        LocalFluvialErosion = new LocalFluvialErosionField(this);
        DynamicWater = new DynamicWaterField(this, Geology, MacroWatershed);
    }

    /// <summary>Ground height above datum at horizontal coordinates (X, Z), including carved stream channels.</summary>
    public Meter ElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Uncarved geological elevation before hydrology channel carving.</summary>
    public Meter RawElevationAt(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleRawHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Hydrologic water sample (tarn, lake, rill, creek, river, depth, velocity, wetness) at (X, Z).</summary>
    public WaterSample WaterAt(Meter XMeters, Meter ZMeters)
    {
        if (DynamicWater.HasActiveBlocks && DynamicWater.TrySampleWater(XMeters, ZMeters, out WaterSample dynSample))
            return dynSample;
        return SampleStaticWater(XMeters, ZMeters);
    }

    /// <summary>Signed macro-valley Fastscape bed delta (metres, &lt;= 0) at (X, Z) for ContinentalDivideSpine, or 0 otherwise.</summary>
    public Meter SampleMacroCarveOffsetMeters(Meter xMeters, Meter zMeters)
        => TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine
            ? MacroWatershed.SampleCarvedBedDeltaMeters(xMeters, zMeters)
            : Meter.Zero;

    /// <summary>Static carved elevation before dynamic bed edits (used by <see cref="DynamicWaterField"/>).</summary>
    internal Meter SampleStaticElevationMeters(Meter XMeters, Meter ZMeters)
        => Meter.Meters(SampleStaticHeight(XMeters.Meters(), ZMeters.Meters()));

    /// <summary>Ensures macro watershed Fastscape carving is materialized around (X, Z).</summary>
    public void EnsureMacroWatershedAt(Meter xMeters, Meter zMeters)
        => MacroWatershed.DiscoverAtWorld(xMeters, zMeters);

    internal WaterSample SampleStaticWater(Meter XMeters, Meter ZMeters)
    {
        SampleStaticCell(XMeters, ZMeters, out _, out WaterSample hydroSample);
        return hydroSample;
    }

    /// <summary>Single-pass static terrain elevation and hydrology readout without dynamic overrides.</summary>
    internal void SampleStaticCell(Meter XMeters, Meter ZMeters, out Meter staticBedMeters, out WaterSample hydroSample)
    {
        LocalFluvialSample fluvial = LocalFluvialErosion.SampleAtFastHydrology(XMeters, ZMeters);
        staticBedMeters = fluvial.SurfaceElevMeters;
        Meter macroDelta = SampleMacroCarveOffsetMeters(XMeters, ZMeters);

        bool hasLake = Hydrology.TrySampleStandingLakeAt(
            XMeters, ZMeters, staticBedMeters, macroDelta, fluvial.BedCarveMeters,
            out WaterSample lakeSample, out Fraction lakeShoreWetness);

        if (hasLake && (!fluvial.IsSubmerged || lakeSample.WaterSurfaceMeters >= fluvial.WaterSurfaceMeters - Meter.Create(0.25)))
        {
            hydroSample = lakeSample;
            return;
        }

        WaterSample streamOrDry = LocalFluvialErosion.ToWaterSample(in fluvial, staticBedMeters);
        if (!streamOrDry.IsSubmerged && lakeShoreWetness > streamOrDry.WetnessFrac)
        {
            hydroSample = new WaterSample(
                WaterKind.None,
                streamOrDry.WaterSurfaceMeters,
                Meter.Zero,
                Meter.Zero,
                streamOrDry.BedCarveMeters,
                SpeedMps.Zero,
                DischargeM3PerSec.Zero,
                Fraction.Zero,
                Fraction.Zero,
                lakeShoreWetness,
                ChannelSlope.Zero,
                FroudeNumber.Zero);
            return;
        }

        hydroSample = streamOrDry;
    }

    /// <summary>True when (X, Z) lies on the backcountry trail corridor, even where wet banks override SurfaceAt to gravel.</summary>
    public bool IsTrailAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        if (trailWave >= F0_0024)
            return false;
        Fraction h = SampleHeight(x, z);
        if (h <= _waterLevelM + TrailMinAboveWaterMeters || h >= TrailMaxElevMeters)
            return false;
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradientCoarseStepMeters);
        Fraction slopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * F100;
        if (slopePct >= TrailMaxSlopePct)
            return false;
        (Fraction localDhDx, Fraction localDhDz) = SampleGradient(x, z, GradeSampleStepMeters);
        Fraction local1mSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * F100;
        if (local1mSlopePct >= TrailMaxLocalSlopePct)
            return false;
        (Fraction fineDhDx, Fraction fineDhDz) = SampleGradient(x, z, GradientFineStepMeters);
        Fraction fineSlopePct = (fineDhDx * fineDhDx + fineDhDz * fineDhDz).Sqrt() * F100;
        return fineSlopePct < TrailMaxLocalSlopePct;
    }

    /// <summary>
    /// Returns true when a circular footprint at (X, Z) clears active flowing channels,
    /// carved stream beds, and wet riparian margins.
    /// </summary>
    public bool IsClearOfFluvialChannel(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
    {
        Fraction r = footprintRadiusMeters.Meters().LimitTo(Fraction.Zero, FMaxElev);
        WaterSample ws = WaterAt(xMeters, zMeters);
        return IsClearOfFluvialChannelWithSample(xMeters, zMeters, in ws, r);
    }

    private bool IsClearOfFluvialChannelWithSample(Meter xMeters, Meter zMeters, in WaterSample ws, Fraction footprintRadiusFrac)
    {
        if (ws.IsSubmerged
            || ws.BedCarveMeters > FFluvialClearanceMaxCarveMeters
            || ws.WetnessFrac > FFluvialClearanceMaxWetnessFrac)
        {
            return false;
        }

        Meter searchRadius = Meter.Meters(F16 + footprintRadiusFrac);
        NearestStreamSample nearest = Hydrology.FindNearestStream(xMeters, zMeters, searchRadius);
        if (!nearest.Found)
            return true;

        Fraction halfW = (nearest.ChannelWidthMeters.Meters() * F0_5)
            .Max(HydrologyField.MinResolvableBedHalfWidthFraction);
        Fraction minClearance = halfW * FFluvialClearanceWidthMult + footprintRadiusFrac;
        return nearest.DistanceMeters.Meters() >= minClearance;
    }

    /// <summary>Ground surface name at (X, Z), keyed to the body's terrain table:
    /// grass, dirt, rock, snow, gravel, road, sand, or mud.</summary>
    public string SurfaceAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        SampleEffectiveSiteState(XMeters, ZMeters, x, z, out Fraction h, out WaterSample water);
        return ClassifyAtSampled(XMeters, ZMeters, x, z, h, in water, out _);
    }

    /// <summary>Single-pass site evaluation returning carved elevation, water sample,
    /// surface classification, and 1 m ground steepness without re-evaluating raw height
    /// or hydrology redundantly.</summary>
    internal void SampleSite(
        Meter XMeters,
        Meter ZMeters,
        out Meter ElevationMeters,
        out GradePct SteepnessPct,
        out WaterSample Water,
        out string Surface)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        SampleEffectiveSiteState(XMeters, ZMeters, x, z, out Fraction h, out Water);
        ElevationMeters = Meter.Meters(h);
        Surface = ClassifyAtSampled(XMeters, ZMeters, x, z, h, in Water, out Fraction oneMeterSlopePct);
        if (oneMeterSlopePct < Fraction.Zero)
        {
            (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradeSampleStepMeters);
            oneMeterSlopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * F100;
        }
        SteepnessPct = GradePct.Percent(oneMeterSlopePct.LimitTo(Fraction.Zero, MaxReportedGradePct));
    }

    private void SampleEffectiveSiteState(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        out Fraction heightMeters,
        out WaterSample water)
    {
        SampleStaticCell(xMeters, zMeters, out Meter staticBedM, out WaterSample staticWater);
        Fraction h = staticBedM.Meters();
        if (DynamicWater.HasBedEdits)
            h = (h + DynamicWater.SampleBedDeltaMeters(xMeters, zMeters).Meters()).LimitTo(MinElevationMeters, FMaxElev);
        heightMeters = h;
        water = (DynamicWater.HasActiveBlocks && DynamicWater.TrySampleWater(xMeters, zMeters, out WaterSample dynSample))
            ? dynSample
            : staticWater;
    }

    private string ClassifyAtSampled(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        Fraction h,
        in WaterSample water,
        out Fraction oneMeterSlopePct)
    {
        oneMeterSlopePct = Fraction.Of(-1.0);
        if (water.IsSubmerged || water.WetnessFrac > F0_32)
        {
            if (h >= F32 || water.Kind is WaterKind.Creek or WaterKind.Rill or WaterKind.River)
                return "gravel";
            (Fraction dhdxW, Fraction dhdzW) = SampleGradient(x, z, GradientCoarseStepMeters);
            Fraction slopePctW = (dhdxW * dhdxW + dhdzW * dhdzW).Sqrt() * F100;
            if (slopePctW >= F9)
                return "gravel";
            if (!water.IsSubmerged && water.WetnessFrac < F0_82 && slopePctW < F14)
                return "sand";
            return "mud";
        }
        (Fraction wx, Fraction wz) = DomainWarp(x, z);
        Fraction distFromChannel = SampleChannelDistance(wx, wz);
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradientCoarseStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        (Fraction localDhDx, Fraction localDhDz) = SampleGradient(x, z, GradientFineStepMeters);
        Fraction localSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * F100;
        (Fraction step1DhDx, Fraction step1DhDz) = SampleGradient(x, z, GradeSampleStepMeters);
        oneMeterSlopePct = (step1DhDx * step1DhDx + step1DhDz * step1DhDz).Sqrt() * F100;
        // -Z is North: positive dh/dz means slope faces North (shaded, colder).
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        return ClassifySurface(xMeters, zMeters, x, z, h, slopePct, localSlopePct, oneMeterSlopePct, northFacing, distFromChannel, in water);
    }

    /// <summary>Signed ground grade facing a horizontal travel vector (DirX, DirZ):
    /// positive climbing, negative descending.</summary>
    public GradePct GradeAlong(Meter XMeters, Meter ZMeters, Fraction DirX, Fraction DirZ)
    {
        Fraction len = (DirX * DirX + DirZ * DirZ).Sqrt();
        if (len < F1e_6)
            return GradePct.Pct(0.0);
        Fraction dx = DirX / len;
        Fraction dz = DirZ / len;

        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction hAhead = SampleHeight(x + dx * GradeSampleStepMeters, z + dz * GradeSampleStepMeters);
        Fraction hBehind = SampleHeight(x - dx * GradeSampleStepMeters, z - dz * GradeSampleStepMeters);
        Fraction gradePct = ((hAhead - hBehind) / (F2 * GradeSampleStepMeters) * F100)
            .LimitTo(-MaxReportedGradePct, MaxReportedGradePct);
        return GradePct.Percent(gradePct);
    }

    /// <summary>Steepest local slope magnitude at (X, Z), always non-negative.</summary>
    public GradePct SteepnessPctAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);
        Fraction slopePct = ((dhdx * dhdx + dhdz * dhdz).Sqrt() * F100)
            .LimitTo(Fraction.Zero, MaxReportedGradePct);
        return GradePct.Percent(slopePct);
    }

    /// <summary>Local terrain partial derivatives (dY/dX, dY/dZ) for normals and posture.</summary>
    public (Fraction DhDx, Fraction DhDz) GradientAt(Meter XMeters, Meter ZMeters)
        => SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);

    /// <summary>Plain-English compass aspect of the slope at (X, Z) ("north-facing", "level", etc.).</summary>
    public string AspectAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepMeters);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        if (slope < F0_05) return "level";
        // Downhill direction is (-dhdx, -dhdz); -Z is North, +X is East.
        Fraction angle = Fraction.Atan2(-dhdx, dhdz); // 0 = North (-Z), +pi/2 = East (+X)
        Fraction deg = angle * FRadToDeg + F360;
        deg = deg - (deg / F360).Floor() * F360;
        if (deg < F22_5 || deg >= F337_5) return "north-facing";
        if (deg < F67_5) return "northeast-facing";
        if (deg < F112_5) return "east-facing";
        if (deg < F157_5) return "southeast-facing";
        if (deg < F202_5) return "south-facing";
        if (deg < F247_5) return "southwest-facing";
        if (deg < F292_5) return "west-facing";
        return "northwest-facing";
    }

    internal Fraction SampleRawHeightFraction(Fraction x, Fraction z)
        => SampleRawHeight(x, z);

    /// <summary>Exact geological elevation at integer-metre lattice coordinates (used by macro-tile grid &amp; rim sweeps).</summary>
    internal Fraction SampleRawHeightAtGridMeters(int xMeters, int zMeters)
        => SampleRawHeight(Fraction.Of(xMeters), Fraction.Of(zMeters));

    private (Fraction DhDx, Fraction DhDz) SampleGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleHeight(x + stepMeters, z);
        Fraction hx0 = SampleHeight(x - stepMeters, z);
        Fraction hz1 = SampleHeight(x, z + stepMeters);
        Fraction hz0 = SampleHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction Wx, Fraction Wz) DomainWarp(Fraction x, Fraction z)
    {
        Fraction xWarp = x * DomainWarpFreqPerMeter;
        Fraction zWarp = z * DomainWarpFreqPerMeter;
        Fraction warpX = (Fbm2(xWarp, zWarp, _seedWarpX) - F0_5) * DomainWarpAmpMeters;
        Fraction warpZ = (Fbm2(xWarp + F19_3, zWarp - F11_7, _seedWarpZ) - F0_5) * DomainWarpAmpMeters;
        return (x + warpX, z + warpZ);
    }

    private Fraction WorleyEdgeDist(Fraction x, Fraction z, Fraction cellMeters, int seed, out Fraction peakHeightScale)
    {
        Fraction gx = x / cellMeters;
        Fraction gz = z / cellMeters;
        int ix = gx.FloorToInt();
        int iz = gz.FloorToInt();
        Fraction d1Sq = FMaxElev;
        Fraction d2Sq = FMaxElev;
        long bestCx = ix;
        long bestCz = iz;
        for (int dz = -1; dz <= 1; dz++)
        {
            long cz = (long)iz + dz;
            for (int dx = -1; dx <= 1; dx++)
            {
                long cx = (long)ix + dx;
                Fraction px = Fraction.Of(cx) + F0_20 + F0_60 * Fraction.Of(Hash01Raw(cx, cz, seed));
                Fraction pz = Fraction.Of(cz) + F0_20 + F0_60 * Fraction.Of(Hash01Raw(cx, cz, seed + 19));
                Fraction ddx = gx - px;
                Fraction ddz = gz - pz;
                Fraction distSq = ddx * ddx + ddz * ddz;
                if (distSq < d1Sq)
                {
                    d2Sq = d1Sq;
                    d1Sq = distSq;
                    bestCx = cx;
                    bestCz = cz;
                }
                else if (distSq < d2Sq)
                {
                    d2Sq = distSq;
                }
            }
        }
        peakHeightScale = F0_62 + F0_38 * Fraction.Of(Hash01Raw(bestCx, bestCz, seed + 43));
        return d2Sq.Sqrt() - d1Sq.Sqrt();
    }

    private Fraction SampleChannelDistance(Fraction wx, Fraction wz)
    {
        Fraction uCoord = wx * F0_62 + wz * F0_78 + TrunkCanyonPhaseOffsetMeters;
        Fraction trunkFactor = F0_5 - F0_5 * (uCoord * TrunkCanyonWaveFreqRadPerMeter).Cos();
        Fraction vMajor = WorleyEdgeDist(wx + MajorValleyOffsetXMeters, wz - MajorValleyOffsetZMeters, MajorValleyCellMeters, _seedValley, out _);
        return (trunkFactor * F1_5).Min(vMajor);
    }

    private Fraction SampleStaticHeight(Fraction x, Fraction z)
        => LocalFluvialErosion.SampleErodedElevationMeters(Meter.Meters(x), Meter.Meters(z)).Meters();

    private Fraction SampleHeight(Fraction x, Fraction z)
    {
        Fraction h = SampleStaticHeight(x, z);
        if (DynamicWater.HasBedEdits)
        {
            Fraction delta = DynamicWater.SampleBedDeltaMeters(Meter.Meters(x), Meter.Meters(z)).Meters();
            h = (h + delta).LimitTo(MinElevationMeters, FMaxElev);
        }
        return h;
    }

    private Fraction SampleRawHeight(Fraction x, Fraction z)
    {
        (Fraction wx, Fraction wz) = DomainWarp(x, z);

        Fraction uCoord = wx * F0_62 + wz * F0_78 + TrunkCanyonPhaseOffsetMeters;
        Fraction vCoord = wx * -F0_78 + wz * F0_62;
        Fraction trunkFactor = F0_5 - F0_5 * (uCoord * TrunkCanyonWaveFreqRadPerMeter).Cos();

        Fraction vMajor = WorleyEdgeDist(wx + MajorValleyOffsetXMeters, wz - MajorValleyOffsetZMeters, MajorValleyCellMeters, _seedValley, out Fraction peakScale);
        Fraction vTrib = WorleyEdgeDist(wx - TributaryValleyOffsetXMeters, wz + TributaryValleyOffsetZMeters, TributaryValleyCellMeters, _seedValley + 77, out _);

        Fraction uMajor = ModelMath.SmoothStep(Fraction.Zero, F0_72, vMajor);
        Fraction uTrib = ModelMath.SmoothStep(Fraction.Zero, F0_55, vTrib);
        Fraction canyonWall = ModelMath.SmoothStep(F0_012, F0_24, trunkFactor);
        Fraction distFromChannel = (trunkFactor * F1_5).Min(vMajor);

        Fraction massif = uMajor.Pow(F1_25) * (F0_46 + F0_54 * uTrib.Pow(F1_15)) * canyonWall * peakScale;

        Fraction r1 = RidgeOctave(wx * F0_0026 + F7_1, wz * F0_0026 - F3_4, _seedRidge + 17);
        Fraction r2 = RidgeOctave(wx * F0_0062 - F4_2, wz * F0_0062 + F9_8, _seedRidge + 31);
        Fraction ridgeDetail = F0_72 + F0_22 * r1 + F0_06 * r2;

        Fraction alongWave = F0_5 + F0_5 * (vCoord * TrunkAlongValleyFreqPerMeter + F1_1).Sin();
        Fraction trunkFloor = TrunkFloorMinElevMeters + TrunkFloorWaveAmpMeters * alongWave;
        Fraction valleyBase = trunkFloor + TrunkValleyRiseMeters * trunkFactor.Pow(F0_88)
            + MajorValleyBenchMeters * ModelMath.SmoothStep(Fraction.Zero, F0_45, vMajor) * (F0_35 + F0_65 * uTrib) * canyonWall;
        Fraction massifScale = Fraction.One;
        Fraction outerProminence = Fraction.Zero;
        if (TopographyProfile == TerrainTopographyProfile.ContinentalDivideSpine)
        {
            SampleContinentalDivideEnvelope(x, z, out massifScale, out Fraction outerPeakWeight);
            if (outerPeakWeight > Fraction.Zero)
                outerProminence = outerPeakWeight * F120 * ModelMath.SmoothStep(F0_015, F0_08, distFromChannel) * canyonWall;
        }
        Fraction withValley = valleyBase + massif * MassifReliefMeters * ridgeDetail * massifScale + outerProminence;

        if (withValley > CirqueMinElevMeters && withValley < CirqueMaxElevMeters)
        {
            Fraction cirqueMask = ModelMath.SmoothStep(CirqueMinElevMeters, CirqueFullElevMeters, withValley)
                * (Fraction.One - ModelMath.SmoothStep(CirqueFadeStartElevMeters, CirqueMaxElevMeters, withValley));
            Fraction cirque = -CirqueDepthMeters * ModelMath.SmoothStep(F0_66, F0_90, Fbm2(wx * F0_0042 + F11_2, wz * F0_0042 - F6_7, _seedDetail + 211)) * cirqueMask;
            withValley = withValley + cirque;
        }

        // Short-circuit alpine & outcrop strata whenever their elevation/valley masks are identically zero.
        bool needAlpine = withValley > AlpineCragMinElevMeters;
        bool needLowOutcrop = withValley > LowOutcropMinElevMeters && withValley < LowOutcropMaxElevMeters && distFromChannel > F0_022;
        Fraction alpineCrags = Fraction.Zero;
        Fraction lowOutcrops = Fraction.Zero;
        if (needAlpine || needLowOutcrop)
        {
            Fraction strataWarp = (Fbm2(x * F0_0075, z * F0_0075, _seedRidge + 73) - F0_5) * StrataWarpAmpMeters;
            Fraction dipCoord = withValley + F0_13 * x - F0_10 * z + strataWarp;
            Fraction rib0 = RidgeOctave(x * F0_046 + F3_1, z * F0_046 - F5_7, _seedDetail + 173);

            if (needAlpine)
            {
                Fraction alpineValleyClear = ModelMath.SmoothStep(F0_015, F0_06, distFromChannel) * ModelMath.SmoothStep(F0_02, F0_14, vTrib);
                Fraction alpineMask = ModelMath.SmoothStep(AlpineCragMinElevMeters, AlpineCragFullElevMeters, withValley) * alpineValleyClear;
                Fraction majorStrata = SawtoothLedge(dipCoord / MajorStrataSpacingMeters, F0_15, F0_55) * MajorStrataAmpMeters;
                Fraction minorStrata = SawtoothLedge(dipCoord / MinorStrataSpacingMeters, F0_18, F0_54) * MinorStrataAmpMeters;
                Fraction rib1 = RidgeOctave(x * F0_110 - F2_4, z * F0_110 + F4_3, _seedDetail + 197);
                Fraction rockRibs = rib0.Pow(F1_7) * F3 + rib1 * rib1 * F1_2 - Fraction.One;
                Fraction joint = (Fbm2(x * F0_028 + F11_4, z * F0_028 - F8_2, _seedDetail + 223) - F0_5).Abs();
                Fraction cleft = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_10, joint)) * -F2;
                alpineCrags = (majorStrata + minorStrata + rockRibs + cleft) * alpineMask;
            }

            if (needLowOutcrop)
            {
                Fraction lowOutcropElevMask = ModelMath.SmoothStep(LowOutcropMinElevMeters, LowOutcropFullElevMeters, withValley)
                    * (Fraction.One - ModelMath.SmoothStep(AlpineCragMinElevMeters, LowOutcropMaxElevMeters, withValley));
                Fraction valleyWallMask = ModelMath.SmoothStep(F0_022, F0_095, distFromChannel);
                Fraction outcropPatch = F0_45 + F0_55 * ModelMath.SmoothStep(F0_28, F0_68, Fbm2(x * F0_018 + F4_7, z * F0_018 - F9_1, _seedRidge + 193));
                Fraction shoulderWeight = lowOutcropElevMask * valleyWallMask * outcropPatch;
                Fraction lowLedge = SawtoothLedge(dipCoord / LowLedgeSpacingMeters, F0_34, F0_54) * LowLedgeAmpMeters;
                Fraction lowRib = (rib0.Pow(F1_9) - F0_22) * F0_55;
                lowOutcrops = (lowLedge + lowRib) * shoulderWeight;
            }
        }

        // High-alpine sawtooth spires and deep vertical couloirs (standing on peaks/ridges, scoured clear of valley floors).
        Fraction highCrags = Fraction.Zero;
        if (withValley > HighAlpineCragMinElevMeters)
        {
            Fraction highValleyClear = ModelMath.SmoothStep(F0_015, F0_08, distFromChannel) * ModelMath.SmoothStep(F0_02, F0_14, vTrib);
            Fraction highAlpineMask = ModelMath.SmoothStep(HighAlpineCragMinElevMeters, HighAlpineCragFullElevMeters, withValley) * highValleyClear;
            Fraction spire0 = RidgeOctave(wx * F0_0085 + F4_2, wz * F0_0085 - F7_1, _seedRidge + 109).Pow(F1_8) * SpirePrimaryAmpMeters;
            Fraction spire1Raw = RidgeOctave(wx * F0_0185 - F6_3, wz * F0_0185 + F2_8, _seedRidge + 137);
            Fraction spire1 = spire1Raw * spire1Raw * SpireSecondaryAmpMeters;
            Fraction couloir = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, F0_22, (Fbm2(wx * F0_012 - F3_3, wz * F0_012 + F5_9, _seedValley + 89) - F0_5).Abs())) * -CouloirDepthMeters;
            highCrags = (spire0 + spire1 + couloir - HighCragOffsetMeters) * highAlpineMask;
        }

        // Sub-30 m micro-relief: woodland hills & hollows, hummocks, tussocks, and fine bumpiness.
        Fraction microMask = F0_14 + F0_86 * ModelMath.SmoothStep(F0_015, F0_14, distFromChannel);
        Fraction knolls = (Fbm2(x * F0_052, z * F0_052, _seedDetail + 67) - F0_5) * F2_4 * microMask;
        Fraction hummocks = (ValueNoise(x * F0_125, z * F0_125, _seedDetail + 79) - F0_5) * F1_1 * microMask;
        Fraction tussocks = (ValueNoise(x * F0_31, z * F0_31, _seedDetail + 113) - F0_5) * F0_52 * microMask;
        Fraction ripples = (ValueNoise(x * F0_60, z * F0_60, _seedDetail + 149) - F0_5) * F0_18;

        return (withValley + alpineCrags + lowOutcrops + highCrags + knolls + hummocks + tussocks + ripples)
            .LimitTo(Fraction.One, FMaxElev);
    }

    private string ClassifySurface(
        Meter xMeters,
        Meter zMeters,
        Fraction x,
        Fraction z,
        Fraction h,
        Fraction slopePct,
        Fraction localSlopePct,
        Fraction oneMeterSlopePct,
        Fraction northFacing,
        Fraction distFromChannel,
        in WaterSample water)
    {
        // Winding valley-contour backcountry trail (narrow packed granite-grit footpath, never cutting across steep banks or stream beds).
        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        if (trailWave < F0_0024
            && h > _waterLevelM + TrailMinAboveWaterMeters
            && h < TrailMaxElevMeters
            && slopePct < TrailMaxSlopePct
            && localSlopePct < TrailMaxLocalSlopePct
            && oneMeterSlopePct < TrailMaxLocalSlopePct
            && IsClearOfFluvialChannelWithSample(xMeters, zMeters, in water, Fraction.Zero))
            return "road";

        // Aspect-aware alpine snowline: shaded north-facing slopes hold snow lower than sunny south faces,
        // restricted to high alpine bowls and concave gullies so steep granite spires remain exposed rock.
        Fraction snowNoise = (ValueNoise(x * F0_010, z * F0_010, _seedMoisture + 19) - F0_5) * SnowLineNoiseAmpMeters;
        Fraction snowLine = SnowLineBaseElevMeters - SnowLineNorthDropMeters * northFacing + snowNoise;
        if (h >= snowLine && slopePct < SnowMaxSlopePct && localSlopePct < SnowMaxLocalSlopePct)
            return "snow";

        // Exposed bedrock on towering fractured alpine cliff faces, high ridges, and steep low/mid escarpments.
        Fraction alpineBlend = ModelMath.SmoothStep(CirqueMinElevMeters, F95, h);
        Fraction rockSlopeThresholdPct = ModelMath.Lerp(F46, F34, alpineBlend);
        Fraction rockLocalThresholdPct = ModelMath.Lerp(F50, F25, ModelMath.SmoothStep(F70, F95, h));
        Fraction gravelSlopeThresholdPct = ModelMath.Lerp(F29, F23, alpineBlend);

        if (h >= BedrockMinElevMeters
            || slopePct >= rockSlopeThresholdPct
            || (h >= F90 && localSlopePct >= F25)
            || (slopePct >= F36 && localSlopePct >= rockLocalThresholdPct))
            return "rock";

        // Talus / scree transition band below rocky slopes and subalpine aprons so rock never snaps straight to dirt.
        if (h >= TalusMinElevMeters
            || slopePct >= gravelSlopeThresholdPct
            || (h < F75 && slopePct >= F25 && localSlopePct >= F32))
            return "gravel";

        // Valley drainage floor: wet mud in narrow low riparian floodplains, sandy creek bars in the thalweg.
        if (h <= _waterLevelM + MudMaxAboveWaterMeters && distFromChannel < F0_028)
            return "mud";
        if (h < _waterLevelM + SandMaxAboveWaterMeters && distFromChannel < F0_008 && slopePct < F15)
            return "sand";

        // Damp conifer forest floor vs woodland meadows/openings.
        Fraction moisture = Fbm2(x * F0_016, z * F0_016, _seedMoisture);
        if (slopePct >= F14 || moisture < F0_44)
            return "dirt";

        return "grass";
    }

    private void SampleContinentalDivideEnvelope(
        Fraction x,
        Fraction z,
        out Fraction massifScale,
        out Fraction outerPeakWeight)
    {
        Fraction spineCenterX = (Fbm2(z * F0_00018 + F7_1, F3_4, _seedWarpX + 51) - F0_5) * F1800;
        Fraction distFromSpine = (x - spineCenterX).Abs();
        Fraction spineT = (distFromSpine / F9000).Limit01();
        Fraction spineWeight = Fraction.One - ModelMath.SmoothStep(Fraction.Zero, Fraction.One, spineT);
        Fraction baseScale = F0_22 + F0_90 * spineWeight;

        outerPeakWeight = Fraction.Zero;
        if (spineWeight < F0_84)
        {
            Fraction gx = x / F3600;
            Fraction gz = z / F3600;
            int ix = gx.FloorToInt();
            int iz = gz.FloorToInt();
            for (int dz = -1; dz <= 1; dz++)
            {
                long cz = (long)iz + dz;
                for (int dx = -1; dx <= 1; dx++)
                {
                    long cx = (long)ix + dx;
                    if (Hash01Raw(cx, cz, _seedRidge + 313) >= 0.24)
                        continue;

                    Fraction px = (Fraction.Of(cx) + F0_25 + F0_5 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 317))) * F3600;
                    if (px.Abs() < F5500)
                        continue;

                    Fraction pz = (Fraction.Of(cz) + F0_25 + F0_5 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 331))) * F3600;
                    Fraction radius = F1100 + F500 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 347));
                    Fraction ddx = x - px;
                    Fraction ddz = z - pz;
                    Fraction distSq = ddx * ddx + ddz * ddz;
                    if (distSq >= radius * radius)
                        continue;

                    Fraction amp = F0_78 + F0_28 * Fraction.Of(Hash01Raw(cx, cz, _seedRidge + 359));
                    Fraction w = (Fraction.One - ModelMath.SmoothStep(Fraction.Zero, radius, distSq.Sqrt())) * amp;
                    if (w > outerPeakWeight)
                        outerPeakWeight = w;
                }
            }
        }

        massifScale = baseScale.Max(F0_22 + F0_90 * outerPeakWeight);
    }

    private static Fraction SawtoothLedge(Fraction u, Fraction edge0, Fraction edge1)
    {
        Fraction p = u - u.Floor();
        return ModelMath.SmoothStep(edge0, edge1, p) - p;
    }

    private static Fraction RidgeOctave(Fraction x, Fraction z, int seed)
    {
        Fraction n = ValueNoise(x, z, seed) * F2 - Fraction.One;
        Fraction absSmooth = (n * n + FCrestSmooth).Sqrt() - FCrestSmoothSqrt;
        Fraction r = (Fraction.One - absSmooth * FCrestInvDenom).Limit01();
        return r * r;
    }

    private static Fraction Fbm2(Fraction x, Fraction z, int seed)
        => ValueNoise(x, z, seed) * FFbm2W0
         + ValueNoise(x * F2_03, z * F2_03, seed + 37) * FFbm2W1;

    private static Fraction ValueNoise(Fraction x, Fraction z, int seed)
    {
        int x0 = x.FloorToInt();
        int z0 = z.FloorToInt();
        Fraction fx = x - Fraction.Of(x0);
        Fraction fz = z - Fraction.Of(z0);
        Fraction u = Fade(fx);
        Fraction v = Fade(fz);

        double v00 = Hash01Raw(x0, z0, seed);
        double v10 = Hash01Raw(x0 + 1, z0, seed);
        double v01 = Hash01Raw(x0, z0 + 1, seed);
        double v11 = Hash01Raw(x0 + 1, z0 + 1, seed);

        Fraction a = Fraction.Of(v00) + Fraction.Of(v10 - v00) * u;
        Fraction b = Fraction.Of(v01) + Fraction.Of(v11 - v01) * u;
        return a + (b - a) * v;
    }

    private static Fraction Fade(Fraction t) => t * t * t * (t * (t * F6 - F15) + F10);

    private static double Hash01Raw(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            return (ModelMath.SplitMix64(h) >> 11) * HashScaleDouble;
        }
    }

    private static int MixSeed(int seed, int salt)
    {
        unchecked
        {
            int h = seed ^ (salt * 374761393);
            h = (h ^ (h >> 13)) * 1274126177;
            return h ^ (h >> 16);
        }
    }
}
