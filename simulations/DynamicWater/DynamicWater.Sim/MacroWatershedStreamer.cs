using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DynamicWater.Sim;

/// <summary>Lazy streaming state for a 1 km x 1 km macro-cell.</summary>
public enum MacroCellState : byte
{
    Undiscovered = 0,
    TopographyOnly = 1,
    HydrologyCarved = 2
}

/// <summary>Static geology, elevation, and runoff sample at a macro sub-grid coordinate.</summary>
public readonly struct MacroSubCellTopography
{
    public double RawBedElevMeters { get; }
    public double RockTensileStrengthMpa { get; }
    public double FractureWeaknessFrac { get; }
    public double BedrockErodibilityFactor { get; }
    public double AnnualRunoffRateMps { get; }

    public MacroSubCellTopography(
        double rawBedElevMeters,
        double rockTensileStrengthMpa,
        double fractureWeaknessFrac,
        double bedrockErodibilityFactor,
        double annualRunoffRateMps)
    {
        RawBedElevMeters = rawBedElevMeters;
        RockTensileStrengthMpa = rockTensileStrengthMpa;
        FractureWeaknessFrac = fractureWeaknessFrac;
        BedrockErodibilityFactor = bedrockErodibilityFactor;
        AnnualRunoffRateMps = annualRunoffRateMps;
    }
}

/// <summary>
/// Deterministic 16 km x 12 km Rockies mountain range topography (256 x 192 coarse sub-cells at 62.5 m spacing)
/// featuring a curved central Continental Divide, two detached higher peaks on opposite flanks,
/// closed fill-and-spill alpine tarns, noisy 1 km seam bumps, and granite vs. fractured fault bands.
/// </summary>
public sealed class MacroRangeTopography
{
    public const int DefaultMacroCellsX = 16;
    public const int DefaultMacroCellsZ = 12;
    public const int SubCellsPerMacroAxis = 16;
    public const double MacroCellSizeMeters = 1000.0;
    public const double SubCellSizeMeters = MacroCellSizeMeters / SubCellsPerMacroAxis; // 62.5 m
    public const double SubCellAreaM2 = SubCellSizeMeters * SubCellSizeMeters; // 3906.25 m^2

    private readonly double _phaseA;
    private readonly double _phaseB;
    private readonly double _phaseC;

    public int Seed { get; }
    public int MacroCellsX { get; }
    public int MacroCellsZ { get; }
    public int WorldSubCellsX => MacroCellsX * SubCellsPerMacroAxis;
    public int WorldSubCellsZ => MacroCellsZ * SubCellsPerMacroAxis;
    public double WidthMeters => MacroCellsX * MacroCellSizeMeters;
    public double LengthMeters => MacroCellsZ * MacroCellSizeMeters;

    public int EastDetachedPeakCellX { get; }
    public int EastDetachedPeakCellZ { get; }
    public double EastDetachedPeakXMeters { get; }
    public double EastDetachedPeakZMeters { get; }

    public int WestDetachedPeakCellX { get; }
    public int WestDetachedPeakCellZ { get; }
    public double WestDetachedPeakXMeters { get; }
    public double WestDetachedPeakZMeters { get; }

    public int EastTarnCellX { get; }
    public int EastTarnCellZ { get; }
    public double EastTarnXMeters { get; }
    public double EastTarnZMeters { get; }

    public int WestTarnCellX { get; }
    public int WestTarnCellZ { get; }
    public double WestTarnXMeters { get; }
    public double WestTarnZMeters { get; }

    public MacroRangeTopography(int seed = 20260418)
    {
        Seed = seed;
        MacroCellsX = DefaultMacroCellsX;
        MacroCellsZ = DefaultMacroCellsZ;

        _phaseA = HashUnit(seed, 11) * Math.PI * 2.0;
        _phaseB = HashUnit(seed, 23) * Math.PI * 2.0;
        _phaseC = HashUnit(seed, 37) * Math.PI * 2.0;

        EastDetachedPeakXMeters = 11400.0;
        EastDetachedPeakZMeters = 3350.0;
        EastDetachedPeakCellX = (int)(EastDetachedPeakXMeters / MacroCellSizeMeters); // 11
        EastDetachedPeakCellZ = (int)(EastDetachedPeakZMeters / MacroCellSizeMeters); // 3

        WestDetachedPeakXMeters = 3600.0;
        WestDetachedPeakZMeters = 7250.0;
        WestDetachedPeakCellX = (int)(WestDetachedPeakXMeters / MacroCellSizeMeters); // 3
        WestDetachedPeakCellZ = (int)(WestDetachedPeakZMeters / MacroCellSizeMeters); // 7

        EastTarnXMeters = 9420.0;
        EastTarnZMeters = 8450.0;
        EastTarnCellX = (int)(EastTarnXMeters / MacroCellSizeMeters); // 9
        EastTarnCellZ = (int)(EastTarnZMeters / MacroCellSizeMeters); // 8

        WestTarnXMeters = 5580.0;
        WestTarnZMeters = 3550.0;
        WestTarnCellX = (int)(WestTarnXMeters / MacroCellSizeMeters); // 5
        WestTarnCellZ = (int)(WestTarnZMeters / MacroCellSizeMeters); // 3
    }

    public double GetDivideCenterXMeters(double zMeters)
    {
        double v = Clamp(zMeters / LengthMeters, 0.0, 1.0);
        return 8000.0
             + 720.0 * Math.Sin(2.0 * Math.PI * v + _phaseA * 0.35)
             + 260.0 * Math.Cos(4.0 * Math.PI * v + _phaseB * 0.25);
    }

    public MacroSubCellTopography SampleSubCell(int worldSubX, int worldSubZ)
    {
        double xMeters = (worldSubX + 0.5) * SubCellSizeMeters;
        double zMeters = (worldSubZ + 0.5) * SubCellSizeMeters;
        return SampleAtMeters(xMeters, zMeters);
    }

    public MacroSubCellTopography SampleAtMeters(double xMeters, double zMeters)
    {
        double x = Clamp(xMeters, 0.0, WidthMeters);
        double z = Clamp(zMeters, 0.0, LengthMeters);

        double divideX = GetDivideCenterXMeters(z);
        double dxDiv = x - divideX;
        double absDxDiv = Math.Abs(dxDiv);

        // North-south Continental Divide (~3,700 - 3,900 m ASL) tapering toward north/south passes.
        double v = z / LengthMeters;
        double endTaper = 0.60 + 0.40 * Math.Sin(Math.PI * v);
        double spineModulation = 65.0 * Math.Sin(z * 0.00125 + _phaseC) + 32.0 * Math.Cos(z * 0.0029 + _phaseA);
        double spineAmp = 1140.0 * endTaper + spineModulation;
        double baseElevMeters = 2620.0 + spineAmp * Math.Exp(-(dxDiv * dxDiv) / (2.0 * 3000.0 * 3000.0));

        // Steady foothills descent (~440 m drop from divide flanks to east/west range edges) so valleys drain cleanly.
        double outwardFrac = Clamp((absDxDiv - 300.0) / 7700.0, 0.0, 1.0);
        baseElevMeters -= 440.0 * Math.Pow(outwardFrac, 0.85);

        // Glacial valleys and interfluve spurs radiating East and West from the divide.
        double valleyT = Clamp((absDxDiv - 300.0) / 2200.0, 0.0, 1.0);
        double valleyCarveWeight = valleyT * valleyT * (3.0 - 2.0 * valleyT);
        if (dxDiv >= 0.0)
        {
            double northValley = 240.0 * Math.Exp(-((z - 4500.0) * (z - 4500.0)) / (2.0 * 950.0 * 950.0));
            double southValley = 225.0 * Math.Exp(-((z - 8450.0) * (z - 8450.0)) / (2.0 * 1000.0 * 1000.0));
            double northEdgeValley = 130.0 * Math.Exp(-((z - 1200.0) * (z - 1200.0)) / (2.0 * 800.0 * 800.0));
            baseElevMeters -= valleyCarveWeight * (northValley + southValley + northEdgeValley);
        }
        else
        {
            double northWestValley = 215.0 * Math.Exp(-((z - 3550.0) * (z - 3550.0)) / (2.0 * 1000.0 * 1000.0));
            double southWestValley = 240.0 * Math.Exp(-((z - 8500.0) * (z - 8500.0)) / (2.0 * 950.0 * 950.0));
            double southEdgeValley = 125.0 * Math.Exp(-((z - 10800.0) * (z - 10800.0)) / (2.0 * 800.0 * 800.0));
            baseElevMeters -= valleyCarveWeight * (northWestValley + southWestValley + southEdgeValley);
        }

        // Subtle organic ridge/slope roughness away from seams.
        baseElevMeters += 14.0 * Math.Sin(x * 0.0019 + _phaseA) * Math.Cos(z * 0.0021 + _phaseB);
        baseElevMeters += 7.0 * Math.Cos(x * 0.0043 - z * 0.0039 + _phaseC);

        // Two detached higher horn peaks on opposite sides of the divide (> 3,950 m ASL).
        double dEastPeakSq = DistSq(x, z, EastDetachedPeakXMeters, EastDetachedPeakZMeters);
        double eastSaddleMoat = 155.0 * Math.Exp(-DistSq(x, z, 9850.0, 3350.0) / (2.0 * 600.0 * 600.0));
        double eastPeakBoost = 920.0 * Math.Exp(-dEastPeakSq / (2.0 * 540.0 * 540.0))
                             + 295.0 * Math.Exp(-dEastPeakSq / (2.0 * 240.0 * 240.0));
        baseElevMeters += eastPeakBoost - eastSaddleMoat;

        double dWestPeakSq = DistSq(x, z, WestDetachedPeakXMeters, WestDetachedPeakZMeters);
        double westSaddleMoat = 150.0 * Math.Exp(-DistSq(x, z, 5550.0, 7250.0) / (2.0 * 600.0 * 600.0));
        double westPeakBoost = 950.0 * Math.Exp(-dWestPeakSq / (2.0 * 540.0 * 540.0))
                             + 285.0 * Math.Exp(-dWestPeakSq / (2.0 * 240.0 * 240.0));
        baseElevMeters += westPeakBoost - westSaddleMoat;

        // Closed alpine tarns (cirque depressions bounded by moraine lips & lateral cirque walls).
        baseElevMeters += EvaluateAlpineTarnDeltaMeters(x, z, EastTarnXMeters, EastTarnZMeters, spillSignX: 1.0);
        baseElevMeters += EvaluateAlpineTarnDeltaMeters(x, z, WestTarnXMeters, WestTarnZMeters, spillSignX: -1.0);

        // Deliberate noisy terrain bumps along 1 km macro-cell seams to stress-test sub-basin pruning.
        double distSeamX = Math.Abs(x - Math.Round(x / MacroCellSizeMeters) * MacroCellSizeMeters);
        double distSeamZ = Math.Abs(z - Math.Round(z / MacroCellSizeMeters) * MacroCellSizeMeters);
        double seamMask = Math.Max(
            Math.Exp(-(distSeamX * distSeamX) / (72.0 * 72.0)),
            Math.Exp(-(distSeamZ * distSeamZ) / (72.0 * 72.0)));
        double seamNoise = 0.62 * Math.Sin(x * 0.047 + z * 0.039 + _phaseA)
                         + 0.38 * Math.Cos(x * 0.079 - z * 0.067 + _phaseB);
        baseElevMeters += 14.5 * seamMask * seamNoise;

        // Lithology: crystalline granite dikes (~13-15 MPa) vs host gneiss (~8.8 MPa) vs fault bands (~2-3 MPa).
        EvaluateMacroLithology(x, z, out double tensileStrengthMpa, out double fractureWeaknessFrac);
        double erodibility = GeologySample.ComputeBedrockErodibilityFactor(tensileStrengthMpa, fractureWeaknessFrac);

        // Caine (1996) / Niwot Ridge elevation-dependent Rockies spring-snowmelt + storm runoff rate (m/s).
        double elevFrac = Clamp((baseElevMeters - 2600.0) / 1450.0, 0.0, 1.0);
        double runoffRateMps = (0.085 + 0.265 * Math.Pow(elevFrac, 1.25)) * 1e-6; // 0.085 - 0.35 m^3/s per km^2

        return new MacroSubCellTopography(
            rawBedElevMeters: baseElevMeters,
            rockTensileStrengthMpa: tensileStrengthMpa,
            fractureWeaknessFrac: fractureWeaknessFrac,
            bedrockErodibilityFactor: erodibility,
            annualRunoffRateMps: runoffRateMps);
    }

    private static double EvaluateAlpineTarnDeltaMeters(
        double xMeters,
        double zMeters,
        double centerXMeters,
        double centerZMeters,
        double spillSignX)
    {
        double dx = (xMeters - centerXMeters) * spillSignX; // positive toward downstream spillway
        double dz = zMeters - centerZMeters;
        double rSq = dx * dx + dz * dz;

        // Deep scooped tarn bowl inside the macro-cell.
        double basinScoop = -75.0 * Math.Exp(-rSq / (2.0 * 190.0 * 190.0));

        // High lateral cirque walls on the flanks (|dz| ~ 340 m) and upstream backwall (dx < -150 m)
        // so the tarn can only spill over the moraine lip on the +dx side.
        double flankWall = 115.0 * Math.Exp(-((Math.Abs(dz) - 340.0) * (Math.Abs(dz) - 340.0)) / (2.0 * 130.0 * 130.0))
                         * Math.Exp(-(dx * dx) / (2.0 * 380.0 * 380.0));
        double backWall = dx < -120.0
            ? 95.0 * Math.Exp(-((dx + 310.0) * (dx + 310.0)) / (2.0 * 150.0 * 150.0)) * Math.Exp(-(dz * dz) / (2.0 * 340.0 * 340.0))
            : 0.0;

        // Downstream moraine sill around dx = +310 m with a spillway notch along dz = 0.
        double moraineRidge = 110.0 * Math.Exp(-((dx - 310.0) * (dx - 310.0)) / (2.0 * 105.0 * 105.0))
                            * Math.Exp(-(dz * dz) / (2.0 * 360.0 * 360.0));
        double spillwayNotch = -30.0 * Math.Exp(-((dx - 310.0) * (dx - 310.0)) / (2.0 * 105.0 * 105.0))
                             * Math.Exp(-(dz * dz) / (2.0 * 75.0 * 75.0));

        return basinScoop + flankWall + backWall + moraineRidge + spillwayNotch;
    }

    private void EvaluateMacroLithology(
        double xMeters,
        double zMeters,
        out double tensileStrengthMpa,
        out double fractureWeaknessFrac)
    {
        double ribA = GaussianBandMask(xMeters, zMeters, 3200.0, 0.0, 5600.0, 12000.0, 420.0);
        double ribB = GaussianBandMask(xMeters, zMeters, 10200.0, 0.0, 12400.0, 12000.0, 450.0);
        double ribMask = Math.Max(ribA, ribB);

        double faultA = GaussianBandMask(xMeters, zMeters, 1200.0, 2600.0, 14800.0, 9200.0, 340.0);
        double faultB = GaussianBandMask(xMeters, zMeters, 1800.0, 9600.0, 14200.0, 3100.0, 320.0);
        double faultC = GaussianBandMask(xMeters, zMeters, 6600.0, 500.0, 9600.0, 11500.0, 290.0);
        double faultIntensity = Clamp(Math.Max(faultA, Math.Max(faultB, faultC)) * 0.92, 0.0, 0.94);

        double hostStrengthMpa = 8.9 + 0.65 * Math.Sin(xMeters * 0.0009 + _phaseA) * Math.Cos(zMeters * 0.0011 + _phaseB);
        double intactStrengthMpa = hostStrengthMpa + 5.6 * ribMask;
        tensileStrengthMpa = Clamp(intactStrengthMpa * (1.0 - 0.76 * faultIntensity), 1.8, 15.0);

        double baseJointingFrac = 0.05 + 0.04 * (0.5 + 0.5 * Math.Sin(xMeters * 0.0013 + zMeters * 0.0011 + _phaseC));
        fractureWeaknessFrac = Clamp(baseJointingFrac + faultIntensity * (1.0 - baseJointingFrac), 0.0, 1.0);
    }

    private static double GaussianBandMask(
        double px,
        double pz,
        double ax,
        double az,
        double bx,
        double bz,
        double halfWidthMeters)
    {
        double abx = bx - ax;
        double abz = bz - az;
        double lenSq = abx * abx + abz * abz;
        double t = lenSq > 1e-9 ? Clamp(((px - ax) * abx + (pz - az) * abz) / lenSq, 0.0, 1.0) : 0.0;
        double cx = ax + t * abx;
        double cz = az + t * abz;
        double dx = px - cx;
        double dz = pz - cz;
        double ratioSq = (dx * dx + dz * dz) / (halfWidthMeters * halfWidthMeters);
        return Math.Exp(-ratioSq);
    }

    private static double DistSq(double x0, double z0, double x1, double z1)
    {
        double dx = x0 - x1;
        double dz = z0 - z1;
        return dx * dx + dz * dz;
    }

    private static double HashUnit(int seed, int salt)
    {
        unchecked
        {
            uint x = (uint)(seed * 747796405) ^ (uint)(salt * 2891336453u) ^ 0x9E3779B9u;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = ((x >> 16) ^ x) * 0x45d9f3bu;
            x = (x >> 16) ^ x;
            return (x & 0x00FFFFFFu) / 16777216.0;
        }
    }

    private static double Clamp(double value, double min, double max)
        => value < min ? min : (value > max ? max : value);
}

/// <summary>Live streaming statistics and performance telemetry for <see cref="MacroWatershedStreamer"/>.</summary>
public readonly struct MacroStreamerStats
{
    public int TotalMacroCells { get; }
    public int TopographyModeledCells { get; }
    public int HydrologyCarvedCells { get; }
    public int UndiscoveredCells { get; }
    public int LastDiscoveryNewlyTopographyCells { get; }
    public int LastDiscoveryNewlyCarvedCells { get; }
    public int LastDiscoveryNewlyCarvedSubCells { get; }
    public int LastDiscoveryReusedCarvedSubCells { get; }
    public double LastTargetDischargeM3PerSec { get; }
    public int DetachedPeaksCapturedCount { get; }
    public int ActiveLakeSpillwaysCount { get; }
    public double LastDiscoveryMs { get; }

    public MacroStreamerStats(
        int totalMacroCells,
        int topographyModeledCells,
        int hydrologyCarvedCells,
        int undiscoveredCells,
        int lastDiscoveryNewlyTopographyCells,
        int lastDiscoveryNewlyCarvedCells,
        int lastDiscoveryNewlyCarvedSubCells,
        int lastDiscoveryReusedCarvedSubCells,
        double lastTargetDischargeM3PerSec,
        int detachedPeaksCapturedCount,
        int activeLakeSpillwaysCount,
        double lastDiscoveryMs)
    {
        TotalMacroCells = totalMacroCells;
        TopographyModeledCells = topographyModeledCells;
        HydrologyCarvedCells = hydrologyCarvedCells;
        UndiscoveredCells = undiscoveredCells;
        LastDiscoveryNewlyTopographyCells = lastDiscoveryNewlyTopographyCells;
        LastDiscoveryNewlyCarvedCells = lastDiscoveryNewlyCarvedCells;
        LastDiscoveryNewlyCarvedSubCells = lastDiscoveryNewlyCarvedSubCells;
        LastDiscoveryReusedCarvedSubCells = lastDiscoveryReusedCarvedSubCells;
        LastTargetDischargeM3PerSec = lastTargetDischargeM3PerSec;
        DetachedPeaksCapturedCount = detachedPeaksCapturedCount;
        ActiveLakeSpillwaysCount = activeLakeSpillwaysCount;
        LastDiscoveryMs = lastDiscoveryMs;
    }
}

/// <summary>Full-map reference Priority-Flood + D8 hydrology solution for exact verification.</summary>
public sealed class MacroGroundTruthResult
{
    public int MacroCellsX { get; }
    public int MacroCellsZ { get; }
    public int WorldSubCellsX { get; }
    public int WorldSubCellsZ { get; }
    public double[] RawBedElevMeters { get; }
    public double[] FilledSurfaceElevMeters { get; }
    public double[] LakeSurfaceElevMeters { get; }
    public double[] LakeDepthMeters { get; }
    public double[] DischargeM3PerSec { get; }
    public double[] CarvedBedDeltaMeters { get; }
    public int[] DownstreamSubIdx { get; }

    internal MacroGroundTruthResult(
        int macroCellsX,
        int macroCellsZ,
        int worldSubCellsX,
        int worldSubCellsZ,
        double[] rawBedElevMeters,
        double[] filledSurfaceElevMeters,
        double[] lakeSurfaceElevMeters,
        double[] lakeDepthMeters,
        double[] dischargeM3PerSec,
        double[] carvedBedDeltaMeters,
        int[] downstreamSubIdx)
    {
        MacroCellsX = macroCellsX;
        MacroCellsZ = macroCellsZ;
        WorldSubCellsX = worldSubCellsX;
        WorldSubCellsZ = worldSubCellsZ;
        RawBedElevMeters = rawBedElevMeters;
        FilledSurfaceElevMeters = filledSurfaceElevMeters;
        LakeSurfaceElevMeters = lakeSurfaceElevMeters;
        LakeDepthMeters = lakeDepthMeters;
        DischargeM3PerSec = dischargeM3PerSec;
        CarvedBedDeltaMeters = carvedBedDeltaMeters;
        DownstreamSubIdx = downstreamSubIdx;
    }

    public double GetMacroCellMaxDischargeM3PerSec(int cellX, int cellZ)
    {
        if ((uint)cellX >= (uint)MacroCellsX || (uint)cellZ >= (uint)MacroCellsZ)
            throw new ArgumentOutOfRangeException(nameof(cellX));

        int sub0X = cellX * MacroRangeTopography.SubCellsPerMacroAxis;
        int sub0Z = cellZ * MacroRangeTopography.SubCellsPerMacroAxis;
        double maxQ = 0.0;
        for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis; lz++)
        {
            int row = (sub0Z + lz) * WorldSubCellsX + sub0X;
            for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
            {
                double q = DischargeM3PerSec[row + lx];
                if (q > maxQ)
                    maxQ = q;
            }
        }
        return maxQ;
    }
}

/// <summary>
/// Lazy Uphill Edge-Connected Macro Watershed Streaming Simulator over a 16 km x 12 km Rockies range.
/// Discovers exact upstream sub-basins on demand across macro-cell boundaries using Priority-Flood
/// depression filling and reverse-D8 tracing with interior sub-basin pruning.
/// </summary>
public sealed class MacroWatershedStreamer
{
    private const double PriorityFloodEpsilonMeters = 1e-4;
    private const double LakeProbeMaxDepthMeters = 85.0;
    private const double CarvedChannelIncisionScale = 0.24;
    private const double CriticalStreamPower = 0.012;
    private const double MaxCarvedIncisionMeters = 45.0;

    private static readonly int[] Dx8 = { 1, 1, 0, -1, -1, -1, 0, 1 };
    private static readonly int[] Dz8 = { 0, 1, 1, 1, 0, -1, -1, -1 };
    private static readonly double[] Dist8Meters =
    {
        MacroRangeTopography.SubCellSizeMeters,
        MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0),
        MacroRangeTopography.SubCellSizeMeters,
        MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0),
        MacroRangeTopography.SubCellSizeMeters,
        MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0),
        MacroRangeTopography.SubCellSizeMeters,
        MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0)
    };

    private readonly MacroCellState[] _cellStates;
    private readonly bool[] _subHasTopo;
    private readonly bool[] _subIsCarved;
    private readonly double[] _rawBedElevMeters;
    private readonly double[] _rockStrengthMpa;
    private readonly double[] _fractureWeaknessFrac;
    private readonly double[] _bedrockErodibility;
    private readonly double[] _localRunoffM3PerSec;

    private readonly double[] _filledSurfaceElevMeters;
    private readonly double[] _lakeSurfaceElevMeters;
    private readonly double[] _lakeDepthMeters;
    private readonly double[] _dischargeM3PerSec;
    private readonly double[] _carvedBedDeltaMeters;
    private readonly int[] _downstreamSubIdx;

    // Scratch buffers reused across DiscoverCell calls.
    private readonly double[] _workFilledElevMeters;
    private readonly double[] _workLakeSurfaceElevMeters;
    private readonly int[] _workDownstreamIdx;
    private readonly bool[] _workVisited;
    private readonly bool[] _workContributing;
    private readonly int[] _workReverseHead;
    private readonly int[] _workReverseNext;
    private readonly List<int> _loadedCells = new(192);
    private readonly List<int> _loadedSubIndices = new(49152);
    private readonly List<int> _newlyContributingSubs = new(16384);
    private readonly MinHeap _heap = new(8192);
    private readonly Queue<int> _bfsQueue = new(8192);

    public MacroRangeTopography Topography { get; }
    public int MacroCellsX => Topography.MacroCellsX;
    public int MacroCellsZ => Topography.MacroCellsZ;
    public int TotalMacroCells => MacroCellsX * MacroCellsZ;
    public int WorldSubCellsX => Topography.WorldSubCellsX;
    public int WorldSubCellsZ => Topography.WorldSubCellsZ;
    public int TotalSubCells => WorldSubCellsX * WorldSubCellsZ;
    public int? LastTargetCellX { get; private set; }
    public int? LastTargetCellZ { get; private set; }
    public MacroStreamerStats LastStats { get; private set; }

    public MacroWatershedStreamer(int seed = 20260418)
        : this(new MacroRangeTopography(seed))
    {
    }

    public MacroWatershedStreamer(MacroRangeTopography topography)
    {
        Topography = topography ?? throw new ArgumentNullException(nameof(topography));

        int cellCount = TotalMacroCells;
        int subCount = TotalSubCells;

        _cellStates = new MacroCellState[cellCount];
        _subHasTopo = new bool[subCount];
        _subIsCarved = new bool[subCount];
        _rawBedElevMeters = new double[subCount];
        _rockStrengthMpa = new double[subCount];
        _fractureWeaknessFrac = new double[subCount];
        _bedrockErodibility = new double[subCount];
        _localRunoffM3PerSec = new double[subCount];

        _filledSurfaceElevMeters = new double[subCount];
        _lakeSurfaceElevMeters = new double[subCount];
        _lakeDepthMeters = new double[subCount];
        _dischargeM3PerSec = new double[subCount];
        _carvedBedDeltaMeters = new double[subCount];
        _downstreamSubIdx = new int[subCount];

        _workFilledElevMeters = new double[subCount];
        _workLakeSurfaceElevMeters = new double[subCount];
        _workDownstreamIdx = new int[subCount];
        _workVisited = new bool[subCount];
        _workContributing = new bool[subCount];
        _workReverseHead = new int[subCount];
        _workReverseNext = new int[subCount];

        Reset();
    }

    public void Reset()
    {
        Array.Clear(_cellStates, 0, _cellStates.Length);
        Array.Clear(_subHasTopo, 0, _subHasTopo.Length);
        Array.Clear(_subIsCarved, 0, _subIsCarved.Length);
        Array.Clear(_rawBedElevMeters, 0, _rawBedElevMeters.Length);
        Array.Clear(_rockStrengthMpa, 0, _rockStrengthMpa.Length);
        Array.Clear(_fractureWeaknessFrac, 0, _fractureWeaknessFrac.Length);
        Array.Clear(_bedrockErodibility, 0, _bedrockErodibility.Length);
        Array.Clear(_localRunoffM3PerSec, 0, _localRunoffM3PerSec.Length);
        Array.Clear(_filledSurfaceElevMeters, 0, _filledSurfaceElevMeters.Length);
        Array.Clear(_lakeSurfaceElevMeters, 0, _lakeSurfaceElevMeters.Length);
        Array.Clear(_lakeDepthMeters, 0, _lakeDepthMeters.Length);
        Array.Clear(_dischargeM3PerSec, 0, _dischargeM3PerSec.Length);
        Array.Clear(_carvedBedDeltaMeters, 0, _carvedBedDeltaMeters.Length);
        Array.Fill(_downstreamSubIdx, -1);

        _loadedCells.Clear();
        LastTargetCellX = null;
        LastTargetCellZ = null;
        LastStats = ComputeStats(0, 0, 0, 0, 0.0, 0.0);
    }

    public MacroCellState GetCellState(int cellX, int cellZ)
    {
        ValidateCellCoords(cellX, cellZ);
        return _cellStates[cellZ * MacroCellsX + cellX];
    }

    public bool IsSubCellCarved(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _subIsCarved[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellRawBedElevMeters(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _rawBedElevMeters[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellFilledSurfaceElevMeters(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _filledSurfaceElevMeters[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellLakeSurfaceElevMeters(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _lakeSurfaceElevMeters[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellLakeDepthMeters(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _lakeDepthMeters[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellDischargeM3PerSec(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _dischargeM3PerSec[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellCarvedBedDeltaMeters(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _carvedBedDeltaMeters[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellRockStrengthMpa(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _rockStrengthMpa[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetSubCellFractureWeaknessFrac(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _fractureWeaknessFrac[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public int GetSubCellDownstreamIndex(int worldSubX, int worldSubZ)
    {
        ValidateSubCoords(worldSubX, worldSubZ);
        return _downstreamSubIdx[worldSubZ * WorldSubCellsX + worldSubX];
    }

    public double GetMacroCellMaxDischargeM3PerSec(int cellX, int cellZ)
    {
        ValidateCellCoords(cellX, cellZ);
        int sub0X = cellX * MacroRangeTopography.SubCellsPerMacroAxis;
        int sub0Z = cellZ * MacroRangeTopography.SubCellsPerMacroAxis;
        double maxQ = 0.0;
        for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis; lz++)
        {
            int row = (sub0Z + lz) * WorldSubCellsX + sub0X;
            for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
            {
                double q = _dischargeM3PerSec[row + lx];
                if (q > maxQ)
                    maxQ = q;
            }
        }
        return maxQ;
    }

    /// <summary>
    /// Materializes cheap topography (<see cref="MacroCellState.TopographyOnly"/>) for a single macro-cell
    /// without computing hydrology or fluvial carving.
    /// </summary>
    public bool BuildTopography(int cellX, int cellZ)
    {
        ValidateCellCoords(cellX, cellZ);
        int cellIdx = cellZ * MacroCellsX + cellX;
        if (_cellStates[cellIdx] != MacroCellState.Undiscovered)
            return false;

        _cellStates[cellIdx] = MacroCellState.TopographyOnly;
        _loadedCells.Add(cellIdx);

        int sub0X = cellX * MacroRangeTopography.SubCellsPerMacroAxis;
        int sub0Z = cellZ * MacroRangeTopography.SubCellsPerMacroAxis;
        for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis; lz++)
        {
            int wz = sub0Z + lz;
            int row = wz * WorldSubCellsX;
            for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
            {
                int wx = sub0X + lx;
                int subIdx = row + wx;
                MacroSubCellTopography sample = Topography.SampleSubCell(wx, wz);

                _subHasTopo[subIdx] = true;
                _rawBedElevMeters[subIdx] = sample.RawBedElevMeters;
                _filledSurfaceElevMeters[subIdx] = sample.RawBedElevMeters;
                _lakeSurfaceElevMeters[subIdx] = sample.RawBedElevMeters;
                _lakeDepthMeters[subIdx] = 0.0;
                _rockStrengthMpa[subIdx] = sample.RockTensileStrengthMpa;
                _fractureWeaknessFrac[subIdx] = sample.FractureWeaknessFrac;
                _bedrockErodibility[subIdx] = sample.BedrockErodibilityFactor;
                _localRunoffM3PerSec[subIdx] = sample.AnnualRunoffRateMps * MacroRangeTopography.SubCellAreaM2;
            }
        }
        return true;
    }

    /// <summary>
    /// Discovers and carves the exact upstream edge-connected watershed feeding <paramref name="cellX"/>, <paramref name="cellZ"/>,
    /// reusing any already-carved upstream sub-cells and pruning unrelated valleys via interior D8 sub-basin checks.
    /// </summary>
    public MacroStreamerStats DiscoverCell(int cellX, int cellZ)
    {
        ValidateCellCoords(cellX, cellZ);
        var sw = Stopwatch.StartNew();

        LastTargetCellX = cellX;
        LastTargetCellZ = cellZ;

        int newlyTopoCells = 0;
        if (BuildTopography(cellX, cellZ))
            newlyTopoCells++;

        int targetSub0X = cellX * MacroRangeTopography.SubCellsPerMacroAxis;
        int targetSub0Z = cellZ * MacroRangeTopography.SubCellsPerMacroAxis;

        // Check if every sub-cell in Target is already HydrologyCarved.
        bool targetNeedsWork = false;
        for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis && !targetNeedsWork; lz++)
        {
            int row = (targetSub0Z + lz) * WorldSubCellsX + targetSub0X;
            for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
            {
                if (!_subIsCarved[row + lx])
                {
                    targetNeedsWork = true;
                    break;
                }
            }
        }

        if (!targetNeedsWork)
        {
            sw.Stop();
            double cachedQ = GetMacroCellMaxDischargeM3PerSec(cellX, cellZ);
            LastStats = ComputeStats(0, 0, 0, 0, cachedQ, sw.Elapsed.TotalMilliseconds);
            return LastStats;
        }

        _newlyContributingSubs.Clear();
        int reusedCarvedSubCells = 0;

        // Wave-based Priority-Flood + reverse-D8 expansion over only contributing boundary edges.
        while (true)
        {
            BuildLoadedSubIndicesList();
            RunLocalPriorityFloodOnLoaded();
            ComputeLoadedD8AndReverseGraph();

            Array.Clear(_workContributing, 0, _workContributing.Length);
            _bfsQueue.Clear();
            reusedCarvedSubCells = 0;

            for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis; lz++)
            {
                int wz = targetSub0Z + lz;
                int row = wz * WorldSubCellsX + targetSub0X;
                for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
                {
                    int subIdx = row + lx;
                    if (_subIsCarved[subIdx])
                        continue;

                    _workContributing[subIdx] = true;
                    _bfsQueue.Enqueue(subIdx);
                }
            }

            List<int> cellsToLoad = ExpandUpstreamAndFindBorderNeighbors(ref reusedCarvedSubCells);
            if (cellsToLoad.Count == 0)
                break;

            for (int i = 0; i < cellsToLoad.Count; i++)
            {
                int cIdx = cellsToLoad[i];
                int cx = cIdx % MacroCellsX;
                int cz = cIdx / MacroCellsX;
                if (BuildTopography(cx, cz))
                    newlyTopoCells++;
            }
        }

        // Collect newly discovered contributing sub-cells and sort strictly high-to-low by filled elevation.
        for (int i = 0; i < _loadedSubIndices.Count; i++)
        {
            int subIdx = _loadedSubIndices[i];
            if (_workContributing[subIdx] && !_subIsCarved[subIdx])
                _newlyContributingSubs.Add(subIdx);
        }

        _newlyContributingSubs.Sort((a, b) =>
        {
            int cmp = _workFilledElevMeters[b].CompareTo(_workFilledElevMeters[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        // Cache routing & lake surface heights, then accumulate runoff and carve high-to-low.
        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int s = _newlyContributingSubs[i];
            _filledSurfaceElevMeters[s] = _workFilledElevMeters[s];
            _lakeSurfaceElevMeters[s] = _workLakeSurfaceElevMeters[s];
            _lakeDepthMeters[s] = Math.Max(0.0, _workLakeSurfaceElevMeters[s] - _rawBedElevMeters[s]);
            _downstreamSubIdx[s] = _workDownstreamIdx[s];
            _dischargeM3PerSec[s] = _localRunoffM3PerSec[s];
        }

        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int s = _newlyContributingSubs[i];

            // Pull cached inflow from any already-carved immediate upstream neighbors.
            int sx = s % WorldSubCellsX;
            int sz = s / WorldSubCellsX;
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;
                int nIdx = nz * WorldSubCellsX + nx;
                if (_subIsCarved[nIdx] && _downstreamSubIdx[nIdx] == s)
                    _dischargeM3PerSec[s] += _dischargeM3PerSec[nIdx];
            }

            // Route our accumulated Q downstream to any newly carved downstream neighbor.
            int dnIdx = _downstreamSubIdx[s];
            if (dnIdx >= 0 && _workContributing[dnIdx] && !_subIsCarved[dnIdx])
                _dischargeM3PerSec[dnIdx] += _dischargeM3PerSec[s];
        }

        // Compute fluvial carving delta only on newly discovered contributing sub-cells.
        int newlyCarvedCells = 0;
        for (int i = 0; i < _newlyContributingSubs.Count; i++)
        {
            int s = _newlyContributingSubs[i];
            _subIsCarved[s] = true;

            int sx = s % WorldSubCellsX;
            int sz = s / WorldSubCellsX;
            int cx = sx / MacroRangeTopography.SubCellsPerMacroAxis;
            int cz = sz / MacroRangeTopography.SubCellsPerMacroAxis;
            int cellIdx = cz * MacroCellsX + cx;
            if (_cellStates[cellIdx] != MacroCellState.HydrologyCarved)
            {
                _cellStates[cellIdx] = MacroCellState.HydrologyCarved;
                newlyCarvedCells++;
            }

            double q = _dischargeM3PerSec[s];
            double lakeDepth = _lakeDepthMeters[s];
            int dnIdx = _downstreamSubIdx[s];

            if (lakeDepth > 0.05 || dnIdx < 0)
            {
                _carvedBedDeltaMeters[s] = 0.0;
                continue;
            }

            int dnx = dnIdx % WorldSubCellsX;
            int dnz = dnIdx / WorldSubCellsX;
            double distMeters = (dnx != sx && dnz != sz)
                ? MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0)
                : MacroRangeTopography.SubCellSizeMeters;

            double slope = Math.Max(0.0, (_filledSurfaceElevMeters[s] - _filledSurfaceElevMeters[dnIdx]) / distMeters);
            double streamPower = Math.Sqrt(Math.Max(0.0, q)) * slope;
            double excessPower = Math.Max(0.0, streamPower - CriticalStreamPower);
            double incisionMeters = CarvedChannelIncisionScale * excessPower * Math.Sqrt(_bedrockErodibility[s]) * 100.0;
            _carvedBedDeltaMeters[s] = -Math.Min(MaxCarvedIncisionMeters, incisionMeters);
        }

        sw.Stop();
        double targetQ = GetMacroCellMaxDischargeM3PerSec(cellX, cellZ);
        LastStats = ComputeStats(
            newlyTopoCells,
            newlyCarvedCells,
            _newlyContributingSubs.Count,
            reusedCarvedSubCells,
            targetQ,
            sw.Elapsed.TotalMilliseconds);
        return LastStats;
    }

    /// <summary>
    /// Solves Priority-Flood + D8 runoff accumulation + fluvial carving simultaneously over all 192 macro-cells
    /// as the exact mathematical reference for unit tests and HUD ground-truth verification.
    /// </summary>
    public MacroGroundTruthResult SolveFullMapGroundTruth()
    {
        int subCount = TotalSubCells;
        var rawBed = new double[subCount];
        var filled = new double[subCount];
        var lakeSurface = new double[subCount];
        var lakeDepth = new double[subCount];
        var discharge = new double[subCount];
        var carvedDelta = new double[subCount];
        var downstream = new int[subCount];
        var erodibility = new double[subCount];
        var visited = new bool[subCount];

        for (int sz = 0; sz < WorldSubCellsZ; sz++)
        {
            int row = sz * WorldSubCellsX;
            for (int sx = 0; sx < WorldSubCellsX; sx++)
            {
                int idx = row + sx;
                MacroSubCellTopography sample = Topography.SampleSubCell(sx, sz);
                rawBed[idx] = sample.RawBedElevMeters;
                discharge[idx] = sample.AnnualRunoffRateMps * MacroRangeTopography.SubCellAreaM2;
                erodibility[idx] = sample.BedrockErodibilityFactor;
                downstream[idx] = -1;
            }
        }

        // Barnes (2014) Priority-Flood + epsilon seeded on world boundary.
        var heap = new MinHeap(4096);
        for (int sz = 0; sz < WorldSubCellsZ; sz++)
        {
            for (int sx = 0; sx < WorldSubCellsX; sx++)
            {
                if (sx == 0 || sx == WorldSubCellsX - 1 || sz == 0 || sz == WorldSubCellsZ - 1)
                {
                    int idx = sz * WorldSubCellsX + sx;
                    visited[idx] = true;
                    filled[idx] = rawBed[idx];
                    lakeSurface[idx] = rawBed[idx];
                    heap.Push(idx, filled[idx]);
                }
            }
        }

        while (heap.Count > 0)
        {
            heap.Pop(out int curIdx, out double curFilled);
            double curLakeSurface = lakeSurface[curIdx];
            int cx = curIdx % WorldSubCellsX;
            int cz = curIdx / WorldSubCellsX;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;
                int nIdx = nz * WorldSubCellsX + nx;
                if (visited[nIdx])
                    continue;

                visited[nIdx] = true;
                double rawN = rawBed[nIdx];
                double minNext = curFilled + PriorityFloodEpsilonMeters;
                if (rawN <= minNext)
                {
                    filled[nIdx] = minNext;
                    lakeSurface[nIdx] = Math.Max(rawN, curLakeSurface);
                }
                else
                {
                    filled[nIdx] = rawN;
                    lakeSurface[nIdx] = rawN;
                }
                lakeDepth[nIdx] = Math.Max(0.0, lakeSurface[nIdx] - rawN);
                heap.Push(nIdx, filled[nIdx]);
            }
        }

        // Steepest-descent D8 downstream links.
        for (int sz = 0; sz < WorldSubCellsZ; sz++)
        {
            int row = sz * WorldSubCellsX;
            for (int sx = 0; sx < WorldSubCellsX; sx++)
            {
                int idx = row + sx;
                if (sx == 0 || sx == WorldSubCellsX - 1 || sz == 0 || sz == WorldSubCellsZ - 1)
                {
                    downstream[idx] = -1;
                    continue;
                }

                downstream[idx] = PickSteepestDownstream(sx, sz, filled[idx], filled, isLoadedCheck: null);
            }
        }

        // Sort strictly high-to-low by filled surface elevation and accumulate Q + carve.
        var order = new int[subCount];
        for (int i = 0; i < subCount; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int cmp = filled[b].CompareTo(filled[a]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });

        for (int i = 0; i < subCount; i++)
        {
            int s = order[i];
            int dn = downstream[s];
            if (dn >= 0)
                discharge[dn] += discharge[s];

            if (lakeDepth[s] > 0.05 || dn < 0)
            {
                carvedDelta[s] = 0.0;
                continue;
            }

            int sx = s % WorldSubCellsX;
            int sz = s / WorldSubCellsX;
            int dnx = dn % WorldSubCellsX;
            int dnz = dn / WorldSubCellsX;
            double distMeters = (dnx != sx && dnz != sz)
                ? MacroRangeTopography.SubCellSizeMeters * Math.Sqrt(2.0)
                : MacroRangeTopography.SubCellSizeMeters;
            double slope = Math.Max(0.0, (filled[s] - filled[dn]) / distMeters);
            double streamPower = Math.Sqrt(Math.Max(0.0, discharge[s])) * slope;
            double excessPower = Math.Max(0.0, streamPower - CriticalStreamPower);
            double incisionMeters = CarvedChannelIncisionScale * excessPower * Math.Sqrt(erodibility[s]) * 100.0;
            carvedDelta[s] = -Math.Min(MaxCarvedIncisionMeters, incisionMeters);
        }

        return new MacroGroundTruthResult(
            MacroCellsX,
            MacroCellsZ,
            WorldSubCellsX,
            WorldSubCellsZ,
            rawBed,
            filled,
            lakeSurface,
            lakeDepth,
            discharge,
            carvedDelta,
            downstream);
    }

    public double ComputeMaxRelativeDischargeErrorFrac(MacroGroundTruthResult groundTruth)
    {
        if (groundTruth is null)
            throw new ArgumentNullException(nameof(groundTruth));

        double maxRelErr = 0.0;
        for (int idx = 0; idx < _subIsCarved.Length; idx++)
        {
            if (!_subIsCarved[idx])
                continue;

            double qSim = _dischargeM3PerSec[idx];
            double qTruth = groundTruth.DischargeM3PerSec[idx];
            if (qTruth > 1e-6)
            {
                double rel = Math.Abs(qSim - qTruth) / qTruth;
                if (rel > maxRelErr)
                    maxRelErr = rel;
            }
        }
        return maxRelErr;
    }

    private void BuildLoadedSubIndicesList()
    {
        _loadedSubIndices.Clear();
        for (int i = 0; i < _loadedCells.Count; i++)
        {
            int cIdx = _loadedCells[i];
            int cx = cIdx % MacroCellsX;
            int cz = cIdx / MacroCellsX;
            int sub0X = cx * MacroRangeTopography.SubCellsPerMacroAxis;
            int sub0Z = cz * MacroRangeTopography.SubCellsPerMacroAxis;
            for (int lz = 0; lz < MacroRangeTopography.SubCellsPerMacroAxis; lz++)
            {
                int row = (sub0Z + lz) * WorldSubCellsX + sub0X;
                for (int lx = 0; lx < MacroRangeTopography.SubCellsPerMacroAxis; lx++)
                    _loadedSubIndices.Add(row + lx);
            }
        }
    }

    private void RunLocalPriorityFloodOnLoaded()
    {
        _heap.Clear();
        for (int i = 0; i < _loadedSubIndices.Count; i++)
        {
            int idx = _loadedSubIndices[i];
            _workVisited[idx] = false;
            _workFilledElevMeters[idx] = _rawBedElevMeters[idx];
            _workLakeSurfaceElevMeters[idx] = _rawBedElevMeters[idx];
        }

        // Seed Priority-Flood on world edges and any loaded sub-cell touching an Undiscovered neighbor.
        for (int i = 0; i < _loadedSubIndices.Count; i++)
        {
            int idx = _loadedSubIndices[i];
            int sx = idx % WorldSubCellsX;
            int sz = idx / WorldSubCellsX;
            bool isBoundary = sx == 0 || sx == WorldSubCellsX - 1 || sz == 0 || sz == WorldSubCellsZ - 1;
            if (!isBoundary)
            {
                for (int d = 0; d < 8; d++)
                {
                    int nx = sx + Dx8[d];
                    int nz = sz + Dz8[d];
                    if (!_subHasTopo[nz * WorldSubCellsX + nx])
                    {
                        isBoundary = true;
                        break;
                    }
                }
            }

            if (isBoundary)
            {
                _workVisited[idx] = true;
                _workFilledElevMeters[idx] = _rawBedElevMeters[idx];
                _workLakeSurfaceElevMeters[idx] = _rawBedElevMeters[idx];
                _heap.Push(idx, _workFilledElevMeters[idx]);
            }
        }

        while (_heap.Count > 0)
        {
            _heap.Pop(out int curIdx, out double curFilled);
            double curLakeSurface = _workLakeSurfaceElevMeters[curIdx];
            int cx = curIdx % WorldSubCellsX;
            int cz = curIdx / WorldSubCellsX;

            for (int d = 0; d < 8; d++)
            {
                int nx = cx + Dx8[d];
                int nz = cz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;
                int nIdx = nz * WorldSubCellsX + nx;
                if (!_subHasTopo[nIdx] || _workVisited[nIdx])
                    continue;

                _workVisited[nIdx] = true;
                double rawN = _rawBedElevMeters[nIdx];
                double minNext = curFilled + PriorityFloodEpsilonMeters;
                if (rawN <= minNext)
                {
                    _workFilledElevMeters[nIdx] = minNext;
                    _workLakeSurfaceElevMeters[nIdx] = Math.Max(rawN, curLakeSurface);
                }
                else
                {
                    _workFilledElevMeters[nIdx] = rawN;
                    _workLakeSurfaceElevMeters[nIdx] = rawN;
                }
                _heap.Push(nIdx, _workFilledElevMeters[nIdx]);
            }
        }
    }

    private void ComputeLoadedD8AndReverseGraph()
    {
        for (int i = 0; i < _loadedSubIndices.Count; i++)
        {
            int idx = _loadedSubIndices[i];
            _workReverseHead[idx] = -1;
            _workReverseNext[idx] = -1;
            _workDownstreamIdx[idx] = -1;
        }

        for (int i = 0; i < _loadedSubIndices.Count; i++)
        {
            int idx = _loadedSubIndices[i];
            int sx = idx % WorldSubCellsX;
            int sz = idx / WorldSubCellsX;
            if (sx == 0 || sx == WorldSubCellsX - 1 || sz == 0 || sz == WorldSubCellsZ - 1)
                continue;

            int dn = PickSteepestDownstream(sx, sz, _workFilledElevMeters[idx], _workFilledElevMeters, _subHasTopo);
            _workDownstreamIdx[idx] = dn;
            if (dn >= 0)
            {
                _workReverseNext[idx] = _workReverseHead[dn];
                _workReverseHead[dn] = idx;
            }
        }
    }

    private List<int> ExpandUpstreamAndFindBorderNeighbors(ref int reusedCarvedSubCells)
    {
        var cellsToLoad = new List<int>();
        var seenCells = new HashSet<int>();

        while (_bfsQueue.Count > 0)
        {
            int cur = _bfsQueue.Dequeue();
            int sx = cur % WorldSubCellsX;
            int sz = cur / WorldSubCellsX;

            // 1) Any active contributing pixel touching an Undiscovered neighbor triggers cheap TopographyOnly on that neighbor.
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;

                int nIdx = nz * WorldSubCellsX + nx;
                if (!_subHasTopo[nIdx])
                {
                    int nCellIdx = (nz / MacroRangeTopography.SubCellsPerMacroAxis) * MacroCellsX
                                 + (nx / MacroRangeTopography.SubCellsPerMacroAxis);
                    if (seenCells.Add(nCellIdx))
                        cellsToLoad.Add(nCellIdx);
                }
            }

            // 2) Walk reverse-D8 upstream edges inside the currently loaded region.
            for (int up = _workReverseHead[cur]; up >= 0; up = _workReverseNext[up])
            {
                if (_subIsCarved[up])
                {
                    reusedCarvedSubCells++;
                    continue;
                }

                if (!_workContributing[up])
                {
                    _workContributing[up] = true;
                    _bfsQueue.Enqueue(up);
                }
            }

            // 3) Cross-border fill-and-spill lake closure check:
            // If an active saddle/spillway pixel borders a lower loaded pixel whose own downhill path hits
            // an Undiscovered macro-cell border within lake-depth tolerance, expand TopographyOnly into that neighbor
            // so the lake depression closes cleanly across macro-cell seams.
            double curFilled = _workFilledElevMeters[cur];
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;
                int nIdx = nz * WorldSubCellsX + nx;
                if (!_subHasTopo[nIdx] || _workContributing[nIdx])
                    continue;

                double rawN = _rawBedElevMeters[nIdx];
                if (rawN < curFilled && curFilled - rawN <= LakeProbeMaxDepthMeters)
                {
                    CheckPotentialBorderLakeLeak(nIdx, curFilled, cellsToLoad, seenCells);
                }
            }
        }

        return cellsToLoad;
    }

    private void CheckPotentialBorderLakeLeak(
        int startSubIdx,
        double spillwayElevMeters,
        List<int> cellsToLoad,
        HashSet<int> seenCells)
    {
        // Follow steepest descent inside Loaded from startSubIdx to see if it exits to an Undiscovered border
        // without dropping far below spillwayElevMeters (indicating a lake basin crossing a cell seam).
        int cur = startSubIdx;
        int steps = 0;
        while (steps++ < 32)
        {
            int sx = cur % WorldSubCellsX;
            int sz = cur / WorldSubCellsX;
            for (int d = 0; d < 8; d++)
            {
                int nx = sx + Dx8[d];
                int nz = sz + Dz8[d];
                if ((uint)nx >= (uint)WorldSubCellsX || (uint)nz >= (uint)WorldSubCellsZ)
                    continue;
                int nIdx = nz * WorldSubCellsX + nx;
                if (!_subHasTopo[nIdx])
                {
                    // Reached an unloaded border while still within plausible lake depth of the spillway.
                    if (spillwayElevMeters - _rawBedElevMeters[cur] <= LakeProbeMaxDepthMeters)
                    {
                        int nCellIdx = (nz / MacroRangeTopography.SubCellsPerMacroAxis) * MacroCellsX
                                     + (nx / MacroRangeTopography.SubCellsPerMacroAxis);
                        if (seenCells.Add(nCellIdx))
                            cellsToLoad.Add(nCellIdx);
                    }
                    return;
                }
            }

            int dn = _workDownstreamIdx[cur];
            if (dn < 0 || dn == cur)
                return;
            if (spillwayElevMeters - _rawBedElevMeters[dn] > LakeProbeMaxDepthMeters)
                return;
            cur = dn;
        }
    }

    private static int PickSteepestDownstream(
        int sx,
        int sz,
        double centerFilledElevMeters,
        double[] filledElevMeters,
        bool[]? isLoadedCheck)
    {
        int worldX = MacroRangeTopography.DefaultMacroCellsX * MacroRangeTopography.SubCellsPerMacroAxis;
        int worldZ = MacroRangeTopography.DefaultMacroCellsZ * MacroRangeTopography.SubCellsPerMacroAxis;

        int bestIdx = -1;
        double bestSlope = 0.0;
        for (int d = 0; d < 8; d++)
        {
            int nx = sx + Dx8[d];
            int nz = sz + Dz8[d];
            if ((uint)nx >= (uint)worldX || (uint)nz >= (uint)worldZ)
                continue;
            int nIdx = nz * worldX + nx;
            if (isLoadedCheck != null && !isLoadedCheck[nIdx])
                continue;

            double drop = centerFilledElevMeters - filledElevMeters[nIdx];
            if (drop <= 0.0)
                continue;

            double slope = drop / Dist8Meters[d];
            if (slope > bestSlope)
            {
                bestSlope = slope;
                bestIdx = nIdx;
            }
        }
        return bestIdx;
    }

    private MacroStreamerStats ComputeStats(
        int newlyTopoCells,
        int newlyCarvedCells,
        int newlyCarvedSubCells,
        int reusedCarvedSubCells,
        double targetDischargeM3PerSec,
        double discoveryMs)
    {
        int topoOnly = 0;
        int carved = 0;
        int undiscovered = 0;

        for (int i = 0; i < _cellStates.Length; i++)
        {
            switch (_cellStates[i])
            {
                case MacroCellState.Undiscovered: undiscovered++; break;
                case MacroCellState.TopographyOnly: topoOnly++; break;
                case MacroCellState.HydrologyCarved: carved++; break;
            }
        }

        int detachedPeaksCaptured = 0;
        if (IsPeakAreaCarved(Topography.EastDetachedPeakXMeters, Topography.EastDetachedPeakZMeters))
            detachedPeaksCaptured++;
        if (IsPeakAreaCarved(Topography.WestDetachedPeakXMeters, Topography.WestDetachedPeakZMeters))
            detachedPeaksCaptured++;

        int activeLakeSpillways = 0;
        if (IsTarnActive(Topography.EastTarnXMeters, Topography.EastTarnZMeters))
            activeLakeSpillways++;
        if (IsTarnActive(Topography.WestTarnXMeters, Topography.WestTarnZMeters))
            activeLakeSpillways++;

        return new MacroStreamerStats(
            TotalMacroCells,
            topoOnly,
            carved,
            undiscovered,
            newlyTopoCells,
            newlyCarvedCells,
            newlyCarvedSubCells,
            reusedCarvedSubCells,
            targetDischargeM3PerSec,
            detachedPeaksCaptured,
            activeLakeSpillways,
            discoveryMs);
    }

    private bool IsPeakAreaCarved(double xMeters, double zMeters)
    {
        int sx = Math.Clamp((int)(xMeters / MacroRangeTopography.SubCellSizeMeters), 0, WorldSubCellsX - 1);
        int sz = Math.Clamp((int)(zMeters / MacroRangeTopography.SubCellSizeMeters), 0, WorldSubCellsZ - 1);
        return _subIsCarved[sz * WorldSubCellsX + sx];
    }

    private bool IsTarnActive(double xMeters, double zMeters)
    {
        int sx0 = Math.Clamp((int)(xMeters / MacroRangeTopography.SubCellSizeMeters), 0, WorldSubCellsX - 1);
        int sz0 = Math.Clamp((int)(zMeters / MacroRangeTopography.SubCellSizeMeters), 0, WorldSubCellsZ - 1);
        for (int dz = -2; dz <= 2; dz++)
        {
            int sz = sz0 + dz;
            if ((uint)sz >= (uint)WorldSubCellsZ) continue;
            for (int dx = -2; dx <= 2; dx++)
            {
                int sx = sx0 + dx;
                if ((uint)sx >= (uint)WorldSubCellsX) continue;
                int idx = sz * WorldSubCellsX + sx;
                if (_subIsCarved[idx] && _lakeDepthMeters[idx] > 0.5)
                    return true;
            }
        }
        return false;
    }

    private void ValidateCellCoords(int cellX, int cellZ)
    {
        if ((uint)cellX >= (uint)MacroCellsX)
            throw new ArgumentOutOfRangeException(nameof(cellX));
        if ((uint)cellZ >= (uint)MacroCellsZ)
            throw new ArgumentOutOfRangeException(nameof(cellZ));
    }

    private void ValidateSubCoords(int worldSubX, int worldSubZ)
    {
        if ((uint)worldSubX >= (uint)WorldSubCellsX)
            throw new ArgumentOutOfRangeException(nameof(worldSubX));
        if ((uint)worldSubZ >= (uint)WorldSubCellsZ)
            throw new ArgumentOutOfRangeException(nameof(worldSubZ));
    }

    private sealed class MinHeap
    {
        private int[] _indices;
        private double[] _keys;

        public int Count { get; private set; }

        public MinHeap(int capacity)
        {
            int cap = Math.Max(16, capacity);
            _indices = new int[cap];
            _keys = new double[cap];
        }

        public void Clear() => Count = 0;

        public void Push(int index, double key)
        {
            if (Count == _indices.Length)
            {
                int newCap = _indices.Length * 2;
                Array.Resize(ref _indices, newCap);
                Array.Resize(ref _keys, newCap);
            }

            int pos = Count++;
            while (pos > 0)
            {
                int parent = (pos - 1) >> 1;
                if (_keys[parent] <= key)
                    break;
                _indices[pos] = _indices[parent];
                _keys[pos] = _keys[parent];
                pos = parent;
            }
            _indices[pos] = index;
            _keys[pos] = key;
        }

        public void Pop(out int index, out double key)
        {
            index = _indices[0];
            key = _keys[0];
            Count--;
            if (Count == 0)
                return;

            int lastIdx = _indices[Count];
            double lastKey = _keys[Count];
            int pos = 0;
            int half = Count >> 1;
            while (pos < half)
            {
                int left = (pos << 1) + 1;
                int right = left + 1;
                int smallest = (right < Count && _keys[right] < _keys[left]) ? right : left;
                if (lastKey <= _keys[smallest])
                    break;
                _indices[pos] = _indices[smallest];
                _keys[pos] = _keys[smallest];
                pos = smallest;
            }
            _indices[pos] = lastIdx;
            _keys[pos] = lastKey;
        }
    }
}
