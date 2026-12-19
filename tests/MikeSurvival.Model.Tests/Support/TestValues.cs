namespace MikeSurvival.Model.Tests;

/// <summary>Shared typed test-value constructors and short-form act helpers.</summary>
public static class TestValues
{
    /// <summary>A pace in meters per second.</summary>
    public static SpeedMps Mps(double metersPerSecond)
        => SpeedMps.Create(Meter.Create(metersPerSecond), Second.Create(1.0));

    /// <summary>A carried load in kilograms.</summary>
    public static LoadKg Kg(double kilograms)
        => LoadKg.Kg(kilograms);

    /// <summary>Performs the instantaneous jump act and returns the result.</summary>
    public static PerformResult Jump(Body body)
        => body.Perform(new Jump(), new SimContext());
}
