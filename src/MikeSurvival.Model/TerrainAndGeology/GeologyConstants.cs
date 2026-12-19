namespace MikeSurvival.Model;

/// <summary>
/// Shared alpine geology and cryosphere elevation anchors referenced by both
/// Stage A regional terrain generation and Stage B basin evolution.
/// </summary>
public static class GeologyConstants
{
    public static readonly Meter FrostCrackLowAslMeters = Meter.Create(2800.0);
    public static readonly Meter FrostCrackPeakAslMeters = Meter.Create(3350.0);
}
