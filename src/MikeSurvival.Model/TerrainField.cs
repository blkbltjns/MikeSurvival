using System;

namespace MikeSurvival.Model;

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
    private static readonly Fraction F0_00055 = Fraction.Of(0.00055);
    private static readonly Fraction F0_0011 = Fraction.Of(0.0011);
    private static readonly Fraction F0_0014 = Fraction.Of(0.0014);
    private static readonly Fraction F0_0024 = Fraction.Of(0.0024);
    private static readonly Fraction F0_0031 = Fraction.Of(0.0031);
    private static readonly Fraction F0_0035 = Fraction.Of(0.0035);
    private static readonly Fraction F0_0068 = Fraction.Of(0.0068);
    private static readonly Fraction F0_0075 = Fraction.Of(0.0075);
    private static readonly Fraction F0_008 = Fraction.Of(0.008);
    private static readonly Fraction F0_0085 = Fraction.Of(0.0085);
    private static readonly Fraction F0_010 = Fraction.Of(0.010);
    private static readonly Fraction F0_012 = Fraction.Of(0.012);
    private static readonly Fraction F0_014 = Fraction.Of(0.014);
    private static readonly Fraction F0_016 = Fraction.Of(0.016);
    private static readonly Fraction F0_018 = Fraction.Of(0.018);
    private static readonly Fraction F0_0185 = Fraction.Of(0.0185);
    private static readonly Fraction F0_02 = Fraction.Of(0.02);
    private static readonly Fraction F0_022 = Fraction.Of(0.022);
    private static readonly Fraction F0_028 = Fraction.Of(0.028);
    private static readonly Fraction F0_03 = Fraction.Of(0.03);
    private static readonly Fraction F0_038 = Fraction.Of(0.038);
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
    private static readonly Fraction F0_165 = Fraction.Of(0.165);
    private static readonly Fraction F0_18 = Fraction.Of(0.18);
    private static readonly Fraction F0_20 = Fraction.Of(0.20);
    private static readonly Fraction F0_22 = Fraction.Of(0.22);
    private static readonly Fraction F0_28 = Fraction.Of(0.28);
    private static readonly Fraction F0_31 = Fraction.Of(0.31);
    private static readonly Fraction F0_32 = Fraction.Of(0.32);
    private static readonly Fraction F0_34 = Fraction.Of(0.34);
    private static readonly Fraction F0_35 = Fraction.Of(0.35);
    private static readonly Fraction F0_44 = Fraction.Of(0.44);
    private static readonly Fraction F0_45 = Fraction.Of(0.45);
    private static readonly Fraction F0_5 = Fraction.Of(0.5);
    private static readonly Fraction F0_52 = Fraction.Of(0.52);
    private static readonly Fraction F0_54 = Fraction.Of(0.54);
    private static readonly Fraction F0_55 = Fraction.Of(0.55);
    private static readonly Fraction F0_60 = Fraction.Of(0.60);
    private static readonly Fraction F0_65 = Fraction.Of(0.65);
    private static readonly Fraction F0_68 = Fraction.Of(0.68);
    private static readonly Fraction F0_72 = Fraction.Of(0.72);
    private static readonly Fraction F0_82 = Fraction.Of(0.82);
    private static readonly Fraction F1_2 = Fraction.Of(1.2);
    private static readonly Fraction F1_24 = Fraction.Of(1.24);
    private static readonly Fraction F1_4 = Fraction.Of(1.4);
    private static readonly Fraction F1_45 = Fraction.Of(1.45);
    private static readonly Fraction F1_5 = Fraction.Of(1.5);
    private static readonly Fraction F1_55 = Fraction.Of(1.55);
    private static readonly Fraction F1_65 = Fraction.Of(1.65);
    private static readonly Fraction F1_7 = Fraction.Of(1.7);
    private static readonly Fraction F1_8 = Fraction.Of(1.8);
    private static readonly Fraction F1_9 = Fraction.Of(1.9);
    private static readonly Fraction F2 = Fraction.Of(2.0);
    private static readonly Fraction F2_03 = Fraction.Of(2.03);
    private static readonly Fraction F2_03Sq = Fraction.Of(2.03 * 2.03);
    private static readonly Fraction F2_2 = Fraction.Of(2.2);
    private static readonly Fraction F2_4 = Fraction.Of(2.4);
    private static readonly Fraction F2_5 = Fraction.Of(2.5);
    private static readonly Fraction F2_6 = Fraction.Of(2.6);
    private static readonly Fraction F2_8 = Fraction.Of(2.8);
    private static readonly Fraction F3 = Fraction.Of(3.0);
    private static readonly Fraction F3_1 = Fraction.Of(3.1);
    private static readonly Fraction F3_3 = Fraction.Of(3.3);
    private static readonly Fraction F3_4 = Fraction.Of(3.4);
    private static readonly Fraction F3_8 = Fraction.Of(3.8);
    private static readonly Fraction F4 = Fraction.Of(4.0);
    private static readonly Fraction F4_2 = Fraction.Of(4.2);
    private static readonly Fraction F4_3 = Fraction.Of(4.3);
    private static readonly Fraction F4_7 = Fraction.Of(4.7);
    private static readonly Fraction F5_2 = Fraction.Of(5.2);
    private static readonly Fraction F5_7 = Fraction.Of(5.7);
    private static readonly Fraction F5_8 = Fraction.Of(5.8);
    private static readonly Fraction F5_9 = Fraction.Of(5.9);
    private static readonly Fraction F6 = Fraction.Of(6.0);
    private static readonly Fraction F6_1 = Fraction.Of(6.1);
    private static readonly Fraction F6_3 = Fraction.Of(6.3);
    private static readonly Fraction F6_5 = Fraction.Of(6.5);
    private static readonly Fraction F7_1 = Fraction.Of(7.1);
    private static readonly Fraction F8_2 = Fraction.Of(8.2);
    private static readonly Fraction F8_5 = Fraction.Of(8.5);
    private static readonly Fraction F8_6 = Fraction.Of(8.6);
    private static readonly Fraction F9 = Fraction.Of(9.0);
    private static readonly Fraction F9_1 = Fraction.Of(9.1);
    private static readonly Fraction F9_5 = Fraction.Of(9.5);
    private static readonly Fraction F9_8 = Fraction.Of(9.8);
    private static readonly Fraction F10 = Fraction.Of(10.0);
    private static readonly Fraction F11 = Fraction.Of(11.0);
    private static readonly Fraction F11_4 = Fraction.Of(11.4);
    private static readonly Fraction F11_7 = Fraction.Of(11.7);
    private static readonly Fraction F14 = Fraction.Of(14.0);
    private static readonly Fraction F15 = Fraction.Of(15.0);
    private static readonly Fraction F16 = Fraction.Of(16.0);
    private static readonly Fraction F16_5 = Fraction.Of(16.5);
    private static readonly Fraction F18 = Fraction.Of(18.0);
    private static readonly Fraction F19_3 = Fraction.Of(19.3);
    private static readonly Fraction F20 = Fraction.Of(20.0);
    private static readonly Fraction F22_5 = Fraction.Of(22.5);
    private static readonly Fraction F23 = Fraction.Of(23.0);
    private static readonly Fraction F24 = Fraction.Of(24.0);
    private static readonly Fraction F25 = Fraction.Of(25.0);
    private static readonly Fraction F28 = Fraction.Of(28.0);
    private static readonly Fraction F29 = Fraction.Of(29.0);
    private static readonly Fraction F32 = Fraction.Of(32.0);
    private static readonly Fraction F34 = Fraction.Of(34.0);
    private static readonly Fraction F35 = Fraction.Of(35.0);
    private static readonly Fraction F36 = Fraction.Of(36.0);
    private static readonly Fraction F46 = Fraction.Of(46.0);
    private static readonly Fraction F50 = Fraction.Of(50.0);
    private static readonly Fraction F55 = Fraction.Of(55.0);
    private static readonly Fraction F65 = Fraction.Of(65.0);
    private static readonly Fraction F67_5 = Fraction.Of(67.5);
    private static readonly Fraction F68 = Fraction.Of(68.0);
    private static readonly Fraction F70 = Fraction.Of(70.0);
    private static readonly Fraction F75 = Fraction.Of(75.0);
    private static readonly Fraction F90 = Fraction.Of(90.0);
    private static readonly Fraction F95 = Fraction.Of(95.0);
    private static readonly Fraction F100 = Fraction.Of(100.0);
    private static readonly Fraction F108 = Fraction.Of(108.0);
    private static readonly Fraction F110 = Fraction.Of(110.0);
    private static readonly Fraction F112_5 = Fraction.Of(112.5);
    private static readonly Fraction F115 = Fraction.Of(115.0);
    private static readonly Fraction F125 = Fraction.Of(125.0);
    private static readonly Fraction F132 = Fraction.Of(132.0);
    private static readonly Fraction F157_5 = Fraction.Of(157.5);
    private static readonly Fraction F175 = Fraction.Of(175.0);
    private static readonly Fraction F195 = Fraction.Of(195.0);
    private static readonly Fraction F202_5 = Fraction.Of(202.5);
    private static readonly Fraction F205 = Fraction.Of(205.0);
    private static readonly Fraction F210 = Fraction.Of(210.0);
    private static readonly Fraction F247_5 = Fraction.Of(247.5);
    private static readonly Fraction F265 = Fraction.Of(265.0);
    private static readonly Fraction F292_5 = Fraction.Of(292.5);
    private static readonly Fraction F337_5 = Fraction.Of(337.5);
    private static readonly Fraction F360 = Fraction.Of(360.0);
    private static readonly Fraction FRadToDeg = Fraction.Of(180.0 / Math.PI);
    private static readonly Fraction F1e_6 = Fraction.Of(1e-6);
    private static readonly Fraction FMaxElev = Fraction.Of(1e9);
    private static readonly Fraction FCrestSmooth = Fraction.Of(0.015);
    private static readonly Fraction FCrestSmoothSqrt = Fraction.Of(Math.Sqrt(0.015));
    private static readonly Fraction FCrestInvDenom = Fraction.Of(1.0 / (1.0 - Math.Sqrt(0.015)));
    private static readonly Fraction FFbm2W0 = Fraction.Of(2.0 / 3.0);
    private static readonly Fraction FFbm2W1 = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction FFbm3W0 = Fraction.Of(4.0 / 7.0);
    private static readonly Fraction FFbm3W1 = Fraction.Of(2.0 / 7.0);
    private static readonly Fraction FFbm3W2 = Fraction.Of(1.0 / 7.0);
    private const double HashScaleDouble = 1.0 / (1UL << 53);

    private static readonly Fraction GradeSampleStepM = Fraction.One;
    private static readonly Fraction MaxReportedGradeFrac = F65;

    /// <summary>Elevation of valley drainage water tables, in metres.</summary>
    public Meter WaterLevelMeters { get; }

    /// <summary>World seed governing all geological noise and surface patterns.</summary>
    public int Seed { get; }

    /// <summary>Lazy macro-tile hydrology solver coupled directly to this terrain's geology.</summary>
    public HydrologyField Hydrology { get; }

    private readonly Fraction _waterLevelM;
    private readonly int _seedWarpX;
    private readonly int _seedWarpZ;
    private readonly int _seedCont;
    private readonly int _seedRidge;
    private readonly int _seedValley;
    private readonly int _seedDetail;
    private readonly int _seedMoisture;
    private readonly int _seedTrail;

    public TerrainField(int Seed = 20260412)
    {
        this.Seed = Seed;
        _waterLevelM = F4;
        WaterLevelMeters = Meter.Meters(_waterLevelM);
        _seedWarpX = MixSeed(Seed, 11);
        _seedWarpZ = MixSeed(Seed, 29);
        _seedCont = MixSeed(Seed, 47);
        _seedRidge = MixSeed(Seed, 71);
        _seedValley = MixSeed(Seed, 103);
        _seedDetail = MixSeed(Seed, 139);
        _seedMoisture = MixSeed(Seed, 173);
        _seedTrail = MixSeed(Seed, 211);
        Hydrology = new HydrologyField(this);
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
        Fraction raw = SampleRawHeight(XMeters.Meters(), ZMeters.Meters());
        return Hydrology.SampleAtRaw(XMeters, ZMeters, Meter.Meters(raw));
    }

    /// <summary>True when (X, Z) lies on the backcountry trail corridor, even where wet banks override SurfaceAt to gravel.</summary>
    public bool IsTrailAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        if (trailWave >= F0_0024)
            return false;
        Fraction rawH = SampleRawHeight(x, z);
        if (rawH <= _waterLevelM + F2_4 || rawH >= F115)
            return false;
        (Fraction dhdx, Fraction dhdz) = SampleRawGradient(x, z, F4);
        Fraction slopePct = (dhdx * dhdx + dhdz * dhdz).Sqrt() * F100;
        return slopePct < F16_5;
    }

    /// <summary>Ground surface name at (X, Z), keyed to the body's terrain table:
    /// grass, dirt, rock, snow, gravel, road, sand, or mud.</summary>
    public string SurfaceAt(Meter XMeters, Meter ZMeters)
    {
        Fraction x = XMeters.Meters();
        Fraction z = ZMeters.Meters();
        Fraction rawH = SampleRawHeight(x, z);
        WaterSample water = Hydrology.SampleAtRaw(XMeters, ZMeters, Meter.Meters(rawH));
        return ClassifyAtSampled(x, z, rawH, water);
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
        Fraction rawH = SampleRawHeight(x, z);
        Water = Hydrology.SampleAtRaw(XMeters, ZMeters, Meter.Meters(rawH));
        Fraction h = (rawH - Water.BedCarveMeters.Meters()).LimitTo(F0_5, FMaxElev);
        ElevationMeters = Meter.Meters(h);
        Surface = ClassifyAtSampled(x, z, rawH, Water);
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, GradeSampleStepM);
        Fraction slopePct = ((dhdx * dhdx + dhdz * dhdz).Sqrt() * F100)
            .LimitTo(Fraction.Zero, MaxReportedGradeFrac);
        SteepnessPct = GradePct.Percent(slopePct);
    }

    private string ClassifyAtSampled(Fraction x, Fraction z, Fraction rawH, WaterSample water)
    {
        if (water.IsSubmerged || water.WetnessFrac > F0_32)
        {
            if (rawH >= F32 || water.Kind is WaterKind.Creek or WaterKind.Rill or WaterKind.River)
                return "gravel";
            (Fraction dhdxW, Fraction dhdzW) = SampleGradient(x, z, F4);
            Fraction slopePctW = (dhdxW * dhdxW + dhdzW * dhdzW).Sqrt() * F100;
            if (slopePctW >= F9)
                return "gravel";
            if (!water.IsSubmerged && water.WetnessFrac < F0_82 && slopePctW < F14)
                return "sand";
            return "mud";
        }
        Fraction h = (rawH - water.BedCarveMeters.Meters()).LimitTo(F0_5, FMaxElev);
        (Fraction wx, Fraction wz) = DomainWarp(x, z);
        Fraction distFromChannel = SampleChannelDistance(wx, wz);
        (Fraction dhdx, Fraction dhdz) = SampleGradient(x, z, F4);
        Fraction slope = (dhdx * dhdx + dhdz * dhdz).Sqrt();
        Fraction slopePct = slope * F100;
        (Fraction localDhDx, Fraction localDhDz) = SampleGradient(x, z, F1_5);
        Fraction localSlopePct = (localDhDx * localDhDx + localDhDz * localDhDz).Sqrt() * F100;
        // -Z is North: positive dh/dz means slope faces North (shaded, colder).
        Fraction northFacing = slope > F0_02 ? dhdz / slope : Fraction.Zero;
        return ClassifySurface(x, z, h, slopePct, localSlopePct, northFacing, distFromChannel);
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
        Fraction hAhead = SampleHeight(x + dx * GradeSampleStepM, z + dz * GradeSampleStepM);
        Fraction hBehind = SampleHeight(x - dx * GradeSampleStepM, z - dz * GradeSampleStepM);
        Fraction gradePct = ((hAhead - hBehind) / (F2 * GradeSampleStepM) * F100)
            .LimitTo(-MaxReportedGradeFrac, MaxReportedGradeFrac);
        return GradePct.Percent(gradePct);
    }

    /// <summary>Steepest local slope magnitude at (X, Z), always non-negative.</summary>
    public GradePct SteepnessPctAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepM);
        Fraction slopePct = ((dhdx * dhdx + dhdz * dhdz).Sqrt() * F100)
            .LimitTo(Fraction.Zero, MaxReportedGradeFrac);
        return GradePct.Percent(slopePct);
    }

    /// <summary>Local terrain partial derivatives (dY/dX, dY/dZ) for normals and posture.</summary>
    public (Fraction DhDx, Fraction DhDz) GradientAt(Meter XMeters, Meter ZMeters)
        => SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepM);

    /// <summary>Plain-English compass aspect of the slope at (X, Z) ("north-facing", "level", etc.).</summary>
    public string AspectAt(Meter XMeters, Meter ZMeters)
    {
        (Fraction dhdx, Fraction dhdz) = SampleGradient(XMeters.Meters(), ZMeters.Meters(), GradeSampleStepM);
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
        => Fraction.Of(SampleRawHeightDouble(xMeters, zMeters));

    private double SampleRawHeightDouble(double x, double z)
    {
        double x0011 = x * 0.0011;
        double z0011 = z * 0.0011;
        double warpX = (Fbm2Double(x0011, z0011, _seedWarpX) - 0.5) * 210.0;
        double warpZ = (Fbm2Double(x0011 + 19.3, z0011 - 11.7, _seedWarpZ) - 0.5) * 210.0;
        double wx = x + warpX;
        double wz = z + warpZ;

        double continental = Fbm3Double(wx * 0.00055, wz * 0.00055, _seedCont);
        double mountainMask = SmoothStepDouble(0.28, 0.68, continental);

        double r0 = RidgeOctaveDouble(wx * 0.0014, wz * 0.0014, _seedRidge);
        double r1 = RidgeOctaveDouble(wx * 0.0031 + 7.1, wz * 0.0031 - 3.4, _seedRidge + 17);
        double r2 = RidgeOctaveDouble(wx * 0.0068 - 4.2, wz * 0.0068 + 9.8, _seedRidge + 31);
        double ridgeField = r0 * 0.72 + (r1 * (0.35 + 0.65 * r0)) * 0.22 + (r2 * r0) * 0.06;

        double hills = Fbm3Double(x * 0.0024, z * 0.0024, _seedDetail) * 35.0;
        double micro = (ValueNoiseDouble(x * 0.038, z * 0.038, _seedDetail + 53) - 0.5) * 1.4;

        double rawElevation = 6.0 + hills + Math.Pow(ridgeField, 1.45) * (75.0 + 265.0 * mountainMask) + micro;

        double distFromChannel = Math.Abs(Fbm2Double(wx * 0.0011 - 5.2, wz * 0.0011 + 8.6, _seedValley) - 0.5);
        double climb = SmoothStepDouble(0.014, 0.165, distFromChannel);
        double uProfile = Math.Pow(climb, 1.65);
        double floorBlend = 0.03 + 0.08 * mountainMask;
        double valleyFloor = 2.5 + 6.5 * mountainMask + 20.0 * SmoothStepDouble(0.0, 0.165, distFromChannel);
        double withValley = valleyFloor + (rawElevation - valleyFloor) * (floorBlend + (1.0 - floorBlend) * uProfile);

        bool needAlpine = withValley > 68.0;
        bool needLowOutcrop = withValley > 8.5 && withValley < 108.0 && distFromChannel > 0.022;
        double alpineCrags = 0.0;
        double lowOutcrops = 0.0;
        if (needAlpine || needLowOutcrop)
        {
            double strataWarp = (Fbm2Double(x * 0.0075, z * 0.0075, _seedRidge + 73) - 0.5) * 18.0;
            double dipCoord = withValley + 0.13 * x - 0.10 * z + strataWarp;
            double rib0 = RidgeOctaveDouble(x * 0.046 + 3.1, z * 0.046 - 5.7, _seedDetail + 173);

            if (needAlpine)
            {
                double alpineMask = SmoothStepDouble(68.0, 132.0, withValley);
                double majorStrata = SawtoothLedgeDouble(dipCoord / 9.5, 0.20, 0.44) * 5.2;
                double minorStrata = SawtoothLedgeDouble(dipCoord / 3.8, 0.18, 0.54) * 1.55;
                double rib1 = RidgeOctaveDouble(x * 0.110 - 2.4, z * 0.110 + 4.3, _seedDetail + 197);
                double rockRibs = Math.Pow(rib0, 1.7) * 5.2 + rib1 * rib1 * 2.2 - 1.5;
                double joint = Math.Abs(Fbm2Double(x * 0.028 + 11.4, z * 0.028 - 8.2, _seedDetail + 223) - 0.5);
                double cleft = (1.0 - SmoothStepDouble(0.0, 0.08, joint)) * -3.4;
                alpineCrags = (majorStrata + minorStrata + rockRibs + cleft) * alpineMask;
            }

            if (needLowOutcrop)
            {
                double lowOutcropElevMask = SmoothStepDouble(8.5, 16.0, withValley) * (1.0 - SmoothStepDouble(68.0, 108.0, withValley));
                double valleyWallMask = SmoothStepDouble(0.022, 0.095, distFromChannel);
                double outcropPatch = 0.45 + 0.55 * SmoothStepDouble(0.28, 0.68, Fbm2Double(x * 0.018 + 4.7, z * 0.018 - 9.1, _seedRidge + 193));
                double shoulderWeight = lowOutcropElevMask * valleyWallMask * outcropPatch;
                double lowLedge = SawtoothLedgeDouble(dipCoord / 5.8, 0.34, 0.54) * 1.45;
                double lowRib = (Math.Pow(rib0, 1.9) - 0.22) * 0.55;
                lowOutcrops = (lowLedge + lowRib) * shoulderWeight;
            }
        }

        double highCrags = 0.0;
        if (withValley > 110.0)
        {
            double highAlpineMask = SmoothStepDouble(110.0, 195.0, withValley);
            double spire0 = Math.Pow(RidgeOctaveDouble(wx * 0.0085 + 4.2, wz * 0.0085 - 7.1, _seedRidge + 109), 1.8) * 24.0;
            double spire1Raw = RidgeOctaveDouble(wx * 0.0185 - 6.3, wz * 0.0185 + 2.8, _seedRidge + 137);
            double spire1 = spire1Raw * spire1Raw * 11.0;
            double couloir = (1.0 - SmoothStepDouble(0.0, 0.14, Math.Abs(Fbm2Double(wx * 0.012 - 3.3, wz * 0.012 + 5.9, _seedValley + 89) - 0.5))) * -14.0;
            highCrags = (spire0 + spire1 + couloir - 6.0) * highAlpineMask;
        }

        double knolls = (Fbm2Double(x * 0.052, z * 0.052, _seedDetail + 67) - 0.5) * 2.6;
        double hummocks = (ValueNoiseDouble(x * 0.125, z * 0.125, _seedDetail + 79) - 0.5) * 1.24;
        double tussocks = (ValueNoiseDouble(x * 0.31, z * 0.31, _seedDetail + 113) - 0.5) * 0.52;
        double ripples = (ValueNoiseDouble(x * 0.60, z * 0.60, _seedDetail + 149) - 0.5) * 0.18;

        return Math.Max(1.0, withValley + alpineCrags + lowOutcrops + highCrags + knolls + hummocks + tussocks + ripples);
    }

    private static double SawtoothLedgeDouble(double u, double edge0, double edge1)
    {
        double p = u - Math.Floor(u);
        return SmoothStepDouble(edge0, edge1, p) - p;
    }

    private static double RidgeOctaveDouble(double x, double z, int seed)
    {
        double n = ValueNoiseDouble(x, z, seed) * 2.0 - 1.0;
        const double crestSmooth = 0.015;
        double crestSqrt = Math.Sqrt(crestSmooth);
        double absSmooth = Math.Sqrt(n * n + crestSmooth) - crestSqrt;
        double r = Math.Max(0.0, 1.0 - absSmooth / (1.0 - crestSqrt));
        return r * r;
    }

    private static double Fbm2Double(double x, double z, int seed)
        => ValueNoiseDouble(x, z, seed) * (2.0 / 3.0)
         + ValueNoiseDouble(x * 2.03, z * 2.03, seed + 37) * (1.0 / 3.0);

    private static double Fbm3Double(double x, double z, int seed)
        => ValueNoiseDouble(x, z, seed) * (4.0 / 7.0)
         + ValueNoiseDouble(x * 2.03, z * 2.03, seed + 37) * (2.0 / 7.0)
         + ValueNoiseDouble(x * (2.03 * 2.03), z * (2.03 * 2.03), seed + 74) * (1.0 / 7.0);

    private static double ValueNoiseDouble(double x, double z, int seed)
    {
        long x0 = (long)Math.Floor(x);
        long z0 = (long)Math.Floor(z);
        double fx = x - x0;
        double fz = z - z0;
        double u = fx * fx * fx * (fx * (fx * 6.0 - 15.0) + 10.0);
        double v = fz * fz * fz * (fz * (fz * 6.0 - 15.0) + 10.0);

        double v00 = Hash01Raw(x0, z0, seed);
        double v10 = Hash01Raw(x0 + 1, z0, seed);
        double v01 = Hash01Raw(x0, z0 + 1, seed);
        double v11 = Hash01Raw(x0 + 1, z0 + 1, seed);

        double a = v00 + (v10 - v00) * u;
        double b = v01 + (v11 - v01) * u;
        return a + (b - a) * v;
    }

    private static double SmoothStepDouble(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private (Fraction DhDx, Fraction DhDz) SampleGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleHeight(x + stepMeters, z);
        Fraction hx0 = SampleHeight(x - stepMeters, z);
        Fraction hz1 = SampleHeight(x, z + stepMeters);
        Fraction hz0 = SampleHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction DhDx, Fraction DhDz) SampleRawGradient(Fraction x, Fraction z, Fraction stepMeters)
    {
        Fraction hx1 = SampleRawHeight(x + stepMeters, z);
        Fraction hx0 = SampleRawHeight(x - stepMeters, z);
        Fraction hz1 = SampleRawHeight(x, z + stepMeters);
        Fraction hz0 = SampleRawHeight(x, z - stepMeters);
        Fraction twoStep = F2 * stepMeters;
        return ((hx1 - hx0) / twoStep, (hz1 - hz0) / twoStep);
    }

    private (Fraction Wx, Fraction Wz) DomainWarp(Fraction x, Fraction z)
    {
        Fraction x0011 = x * F0_0011;
        Fraction z0011 = z * F0_0011;
        Fraction warpX = (Fbm2(x0011, z0011, _seedWarpX) - F0_5) * F210;
        Fraction warpZ = (Fbm2(x0011 + F19_3, z0011 - F11_7, _seedWarpZ) - F0_5) * F210;
        return (x + warpX, z + warpZ);
    }

    private Fraction SampleChannelDistance(Fraction wx, Fraction wz)
        => (Fbm2(wx * F0_0011 - F5_2, wz * F0_0011 + F8_6, _seedValley) - F0_5).Abs();

    private Fraction SampleHeight(Fraction x, Fraction z)
    {
        Fraction raw = SampleRawHeight(x, z);
        Fraction carve = Hydrology.SampleBedCarveMeters(Meter.Meters(x), Meter.Meters(z), Meter.Meters(raw)).Meters();
        return (raw - carve).LimitTo(F0_5, FMaxElev);
    }

    private Fraction SampleRawHeight(Fraction x, Fraction z)
    {
        // Domain warp creates folded tectonic ridges and natural curving valleys.
        (Fraction wx, Fraction wz) = DomainWarp(x, z);

        // Continental highland envelope (0 = broad valley basin, 1 = alpine massif).
        Fraction continental = Fbm3(wx * F0_00055, wz * F0_00055, _seedCont);
        Fraction mountainMask = SmoothStep(F0_28, F0_68, continental);

        // Ridged multifractal spine (sharp ridges, towering 180-320 m alpine walls).
        Fraction r0 = RidgeOctave(wx * F0_0014, wz * F0_0014, _seedRidge);
        Fraction r1 = RidgeOctave(wx * F0_0031 + F7_1, wz * F0_0031 - F3_4, _seedRidge + 17);
        Fraction r2 = RidgeOctave(wx * F0_0068 - F4_2, wz * F0_0068 + F9_8, _seedRidge + 31);
        Fraction ridgeField = r0 * F0_72 + (r1 * (F0_35 + F0_65 * r0)) * F0_22 + (r2 * r0) * F0_06;

        // Rolling foothills & mid-valley benches (~35 m).
        Fraction hills = Fbm3(x * F0_0024, z * F0_0024, _seedDetail) * F35;
        Fraction micro = (ValueNoise(x * F0_038, z * F0_038, _seedDetail + 53) - F0_5) * F1_4;

        Fraction rawElevation = F6 + hills + ridgeField.Pow(F1_45) * (F75 + F265 * mountainMask) + micro;

        // Dendritic V/U-shaped valley channel carving: broad forested valley bottoms (6-28 m)
        // with U-shaped lower forested slopes transitioning into steep 140-280 m alpine walls.
        Fraction distFromChannel = SampleChannelDistance(wx, wz);
        Fraction climb = SmoothStep(F0_014, F0_165, distFromChannel);
        Fraction uProfile = climb.Pow(F1_65);
        Fraction floorBlend = F0_03 + F0_08 * mountainMask;
        Fraction valleyFloor = F2_5 + F6_5 * mountainMask + F20 * SmoothStep(Fraction.Zero, F0_165, distFromChannel);
        Fraction withValley = Lerp(valleyFloor, rawElevation, floorBlend + (Fraction.One - floorBlend) * uProfile);

        // Short-circuit alpine & outcrop strata whenever their elevation/valley masks are identically zero.
        bool needAlpine = withValley > F68;
        bool needLowOutcrop = withValley > F8_5 && withValley < F108 && distFromChannel > F0_022;
        Fraction alpineCrags = Fraction.Zero;
        Fraction lowOutcrops = Fraction.Zero;
        if (needAlpine || needLowOutcrop)
        {
            Fraction strataWarp = (Fbm2(x * F0_0075, z * F0_0075, _seedRidge + 73) - F0_5) * F18;
            Fraction dipCoord = withValley + F0_13 * x - F0_10 * z + strataWarp;
            Fraction rib0 = RidgeOctave(x * F0_046 + F3_1, z * F0_046 - F5_7, _seedDetail + 173);

            if (needAlpine)
            {
                Fraction alpineMask = SmoothStep(F68, F132, withValley);
                Fraction majorStrata = SawtoothLedge(dipCoord / F9_5, F0_20, F0_44) * F5_2;
                Fraction minorStrata = SawtoothLedge(dipCoord / F3_8, F0_18, F0_54) * F1_55;
                Fraction rib1 = RidgeOctave(x * F0_110 - F2_4, z * F0_110 + F4_3, _seedDetail + 197);
                Fraction rockRibs = rib0.Pow(F1_7) * F5_2 + rib1 * rib1 * F2_2 - F1_5;
                Fraction joint = (Fbm2(x * F0_028 + F11_4, z * F0_028 - F8_2, _seedDetail + 223) - F0_5).Abs();
                Fraction cleft = (Fraction.One - SmoothStep(Fraction.Zero, F0_08, joint)) * -F3_4;
                alpineCrags = (majorStrata + minorStrata + rockRibs + cleft) * alpineMask;
            }

            if (needLowOutcrop)
            {
                Fraction lowOutcropElevMask = SmoothStep(F8_5, F16, withValley) * (Fraction.One - SmoothStep(F68, F108, withValley));
                Fraction valleyWallMask = SmoothStep(F0_022, F0_095, distFromChannel);
                Fraction outcropPatch = F0_45 + F0_55 * SmoothStep(F0_28, F0_68, Fbm2(x * F0_018 + F4_7, z * F0_018 - F9_1, _seedRidge + 193));
                Fraction shoulderWeight = lowOutcropElevMask * valleyWallMask * outcropPatch;
                Fraction lowLedge = SawtoothLedge(dipCoord / F5_8, F0_34, F0_54) * F1_45;
                Fraction lowRib = (rib0.Pow(F1_9) - F0_22) * F0_55;
                lowOutcrops = (lowLedge + lowRib) * shoulderWeight;
            }
        }

        // High-alpine sawtooth spires and deep vertical couloirs.
        Fraction highCrags = Fraction.Zero;
        if (withValley > F110)
        {
            Fraction highAlpineMask = SmoothStep(F110, F195, withValley);
            Fraction spire0 = RidgeOctave(wx * F0_0085 + F4_2, wz * F0_0085 - F7_1, _seedRidge + 109).Pow(F1_8) * F24;
            Fraction spire1Raw = RidgeOctave(wx * F0_0185 - F6_3, wz * F0_0185 + F2_8, _seedRidge + 137);
            Fraction spire1 = spire1Raw * spire1Raw * F11;
            Fraction couloir = (Fraction.One - SmoothStep(Fraction.Zero, F0_14, (Fbm2(wx * F0_012 - F3_3, wz * F0_012 + F5_9, _seedValley + 89) - F0_5).Abs())) * -F14;
            highCrags = (spire0 + spire1 + couloir - F6) * highAlpineMask;
        }

        // Sub-30 m micro-relief: woodland hills & hollows, hummocks, tussocks, and fine bumpiness.
        Fraction knolls = (Fbm2(x * F0_052, z * F0_052, _seedDetail + 67) - F0_5) * F2_6;
        Fraction hummocks = (ValueNoise(x * F0_125, z * F0_125, _seedDetail + 79) - F0_5) * F1_24;
        Fraction tussocks = (ValueNoise(x * F0_31, z * F0_31, _seedDetail + 113) - F0_5) * F0_52;
        Fraction ripples = (ValueNoise(x * F0_60, z * F0_60, _seedDetail + 149) - F0_5) * F0_18;

        return (withValley + alpineCrags + lowOutcrops + highCrags + knolls + hummocks + tussocks + ripples)
            .LimitTo(Fraction.One, FMaxElev);
    }

    private string ClassifySurface(Fraction x, Fraction z, Fraction h, Fraction slopePct, Fraction localSlopePct, Fraction northFacing, Fraction distFromChannel)
    {
        // Winding valley-contour backcountry trail (narrow packed granite-grit footpath, never cutting across wet riverbanks).
        Fraction trailWave = (Fbm2(x * F0_0035 + F2_4, z * F0_0035 - F6_1, _seedTrail) - F0_5).Abs();
        if (trailWave < F0_0024 && h > _waterLevelM + F2_4 && h < F115 && slopePct < F16_5)
            return "road";

        // Aspect-aware alpine snowline: shaded north-facing slopes hold snow lower than sunny south faces,
        // restricted to high alpine bowls and concave gullies so steep granite spires remain exposed rock.
        Fraction snowNoise = (ValueNoise(x * F0_010, z * F0_010, _seedMoisture + 19) - F0_5) * F14;
        Fraction snowLine = F205 - F28 * northFacing + snowNoise;
        if (h >= snowLine && slopePct < F24 && localSlopePct < F28)
            return "snow";

        // Exposed bedrock on towering fractured alpine cliff faces, high ridges, and steep low/mid escarpments.
        Fraction alpineBlend = SmoothStep(F55, F95, h);
        Fraction rockSlopeThresholdPct = Lerp(F46, F34, alpineBlend);
        Fraction rockLocalThresholdPct = Lerp(F50, F25, SmoothStep(F70, F95, h));
        Fraction gravelSlopeThresholdPct = Lerp(F29, F23, alpineBlend);

        if (h >= F175
            || slopePct >= rockSlopeThresholdPct
            || (h >= F90 && localSlopePct >= F25)
            || (slopePct >= F36 && localSlopePct >= rockLocalThresholdPct))
            return "rock";

        // Talus / scree transition band below rocky slopes and subalpine aprons so rock never snaps straight to dirt.
        if (h >= F125
            || slopePct >= gravelSlopeThresholdPct
            || (h < F75 && slopePct >= F25 && localSlopePct >= F32))
            return "gravel";

        // Valley drainage floor: wet mud right at water table, narrow sandy creek bars only in the thalweg.
        if (h <= _waterLevelM + F1_2)
            return "mud";
        if (h < _waterLevelM + F1_5 && distFromChannel < F0_008 && slopePct < F15)
            return "sand";

        // Damp conifer forest floor vs woodland meadows/openings.
        Fraction moisture = Fbm2(x * F0_016, z * F0_016, _seedMoisture);
        if (slopePct >= F14 || moisture < F0_44)
            return "dirt";

        return "grass";
    }

    private static Fraction SawtoothLedge(Fraction u, Fraction edge0, Fraction edge1)
    {
        Fraction p = u - u.Floor();
        return SmoothStep(edge0, edge1, p) - p;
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

    private static Fraction Fbm3(Fraction x, Fraction z, int seed)
        => ValueNoise(x, z, seed) * FFbm3W0
         + ValueNoise(x * F2_03, z * F2_03, seed + 37) * FFbm3W1
         + ValueNoise(x * F2_03Sq, z * F2_03Sq, seed + 74) * FFbm3W2;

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

    private static Fraction SmoothStep(Fraction edge0, Fraction edge1, Fraction x)
    {
        Fraction t = ((x - edge0) / (edge1 - edge0)).Limit01();
        return t * t * (F3 - F2 * t);
    }

    private static Fraction Lerp(Fraction a, Fraction b, Fraction t) => a + (b - a) * t;

    private static double Hash01Raw(long x, long z, int seed)
    {
        unchecked
        {
            ulong h = (ulong)x * 0x9E3779B97F4A7C15UL
                ^ (ulong)z * 0xBF58476D1CE4E5B9UL
                ^ (ulong)(uint)seed * 0x94D049BB133111EBUL;
            h ^= h >> 30;
            h *= 0xBF58476D1CE4E5B9UL;
            h ^= h >> 27;
            h *= 0x94D049BB133111EBUL;
            h ^= h >> 31;
            return (h >> 11) * HashScaleDouble;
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
