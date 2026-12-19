using System;

namespace MikeSurvival.Model;

public enum WaterInputKind { Earth, Obstacle, Liquid, Fill }

/// <summary>One world column's share of an explicit action.</summary>
public readonly struct WaterColumnInput
{
    public WaterInputKind Kind { get; }
    public Meter XMeters { get; }
    public Meter ZMeters { get; }
    public Meter DeltaMeters { get; }
    public Meter? TargetAslMeters { get; }
    public Fraction CoverageFrac { get; }

    private WaterColumnInput(
        WaterInputKind kind,
        Meter xMeters,
        Meter zMeters,
        Meter deltaMeters,
        Meter? targetAslMeters,
        Fraction coverageFrac)
    {
        Kind = kind;
        XMeters = xMeters;
        ZMeters = zMeters;
        DeltaMeters = deltaMeters;
        TargetAslMeters = targetAslMeters;
        CoverageFrac = coverageFrac;
    }

    public static WaterColumnInput EarthDelta(Meter xMeters, Meter zMeters, Meter deltaMeters)
        => new(WaterInputKind.Earth, xMeters, zMeters, deltaMeters, null, Fraction.One);

    public static WaterColumnInput ObstacleDelta(Meter xMeters, Meter zMeters, Meter deltaMeters)
        => new(WaterInputKind.Obstacle, xMeters, zMeters, deltaMeters, null, Fraction.One);

    public static WaterColumnInput LiquidDelta(Meter xMeters, Meter zMeters, Meter deltaMeters)
        => new(WaterInputKind.Liquid, xMeters, zMeters, deltaMeters, null, Fraction.One);

    public static WaterColumnInput FillToSurfaceAsl(Meter xMeters, Meter zMeters, Meter targetAslMeters, Fraction coverageFrac)
        => new(WaterInputKind.Fill, xMeters, zMeters, Meter.Zero, targetAslMeters, coverageFrac.Limit01());
}

public sealed class WaterInputUnavailableException : InvalidOperationException
{
    public WaterInputUnavailableException() : base("A water interaction needs its entire footprint at one published time.") { }
}

/// <summary>Integrated wetted cross-section survey normal to local surface flow.</summary>
public readonly struct WettedCrossSectionSample
{
    public bool Available { get; }
    public bool Truncated { get; }
    public Meter WidthMeters { get; }
    public AreaM2 AreaM2 { get; }
    public Meter MeanDepthMeters { get; }
    public Meter PeakDepthMeters { get; }
    public SpeedMps MeanSpeedMps { get; }
    public DischargeM3PerSec FluxM3PerSec { get; }
    public Fraction FlowDirXFrac { get; }
    public Fraction FlowDirZFrac { get; }

    public WettedCrossSectionSample(
        bool available,
        bool truncated,
        Meter widthMeters,
        AreaM2 areaM2,
        Meter meanDepthMeters,
        Meter peakDepthMeters,
        SpeedMps meanSpeedMps,
        DischargeM3PerSec fluxM3PerSec,
        Fraction flowDirXFrac,
        Fraction flowDirZFrac)
    {
        Available = available;
        Truncated = truncated;
        WidthMeters = widthMeters;
        AreaM2 = areaM2;
        MeanDepthMeters = meanDepthMeters;
        PeakDepthMeters = peakDepthMeters;
        MeanSpeedMps = meanSpeedMps;
        FluxM3PerSec = fluxM3PerSec;
        FlowDirXFrac = flowDirXFrac;
        FlowDirZFrac = flowDirZFrac;
    }

    public static WettedCrossSectionSample Unavailable => default;
}

/// <summary>Read-only presentation view of published watershed routing state.</summary>
public interface ILiveWaterView
{
    int PublicationRevision { get; }
    bool HasSurfaceWater(Meter xMeters, Meter zMeters);
    Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters);
    /// <summary>Stage is absent when the interpolation stencil is dry.</summary>
    bool TrySampleColumn(Meter xMeters, Meter zMeters, out Meter bedDeltaMeters, out Meter? waterSurfaceAslMeters,
        out Fraction soilSaturationFrac, out SpeedMps currentSpeedMps, out Fraction flowDirXFrac, out Fraction flowDirZFrac);
    bool TrySampleBedDeltaMeters(Meter xMeters, Meter zMeters, out Meter deltaMeters);
    void MeasureSection(Meter xMeters, Meter zMeters, Fraction dirXFrac, Fraction dirZFrac,
        out Meter widthMeters, out DischargeM3PerSec dischargeM3PerSec);
    WaterControlReader? CaptureWaterControls();
}
