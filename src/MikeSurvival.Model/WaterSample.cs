namespace MikeSurvival.Model;

/// <summary>Hydrologic state at a single world coordinate, carrying typed quantities only.</summary>
public readonly struct WaterSample
{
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
        Meter WaterSurfaceMeters,
        Meter WaterDepthMeters,
        Meter ChannelWidthMeters,
        Meter BedCarveMeters,
        SpeedMps CurrentSpeedMps,
        DischargeM3PerSec DischargeM3PerSec,
        Fraction FlowDirX,
        Fraction FlowDirZ,
        Fraction WetnessFrac,
        ChannelSlope SlopeFrac,
        FroudeNumber FroudeNumber)
    {
        this.WaterSurfaceMeters = WaterSurfaceMeters;
        this.WaterDepthMeters = WaterDepthMeters;
        this.ChannelWidthMeters = ChannelWidthMeters;
        this.BedCarveMeters = BedCarveMeters;
        this.CurrentSpeedMps = CurrentSpeedMps;
        this.DischargeM3PerSec = DischargeM3PerSec;
        this.FlowDirX = FlowDirX;
        this.FlowDirZ = FlowDirZ;
        this.WetnessFrac = WetnessFrac;
        this.SlopeFrac = SlopeFrac;
        this.FroudeNumber = FroudeNumber;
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
