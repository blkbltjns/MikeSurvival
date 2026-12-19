namespace MikeSurvival.Model;

/// <summary>Hydrologic state at a single world coordinate, carrying typed quantities only.</summary>
public readonly struct WaterSample
{
    /// <summary>Water surface elevation in local meters relative to the terrain's valley datum (not ASL).</summary>
    public Meter WaterSurfaceMeters { get; }
    public Meter WaterDepthMeters { get; }
    public Meter ChannelWidthMeters { get; }
    public Meter BedCarveMeters { get; }
    public SpeedMps CurrentSpeedMps { get; }
    public DischargeM3PerSec DischargeM3PerSec { get; }
    public Fraction FlowDirX { get; }
    public Fraction FlowDirZ { get; }
    public Fraction WetnessFrac { get; }
    public ChannelSlope SlopeFrac { get; }
    public FroudeNumber FroudeNumber { get; }

    public bool IsSubmerged => WaterDepthMeters.Meters() > Fraction.Zero;

    public WaterSample(
        Meter waterSurfaceMeters,
        Meter waterDepthMeters,
        Meter channelWidthMeters,
        Meter bedCarveMeters,
        SpeedMps currentSpeedMps,
        DischargeM3PerSec dischargeM3PerSec,
        Fraction flowDirX,
        Fraction flowDirZ,
        Fraction wetnessFrac,
        ChannelSlope slopeFrac,
        FroudeNumber froudeNumber)
    {
        WaterSurfaceMeters = waterSurfaceMeters;
        WaterDepthMeters = waterDepthMeters;
        ChannelWidthMeters = channelWidthMeters;
        BedCarveMeters = bedCarveMeters;
        CurrentSpeedMps = currentSpeedMps;
        DischargeM3PerSec = dischargeM3PerSec;
        FlowDirX = flowDirX;
        FlowDirZ = flowDirZ;
        WetnessFrac = wetnessFrac;
        SlopeFrac = slopeFrac;
        FroudeNumber = froudeNumber;
    }

    public static WaterSample Dry(Meter terrainElevationMeters, Meter bedCarveMeters = default)
        => new WaterSample(
            terrainElevationMeters,
            Meter.Zero,
            Meter.Zero,
            bedCarveMeters,
            SpeedMps.Zero,
            DischargeM3PerSec.Zero,
            Fraction.Zero,
            Fraction.Zero,
            Fraction.Zero,
            ChannelSlope.Zero,
            FroudeNumber.Zero);
}
