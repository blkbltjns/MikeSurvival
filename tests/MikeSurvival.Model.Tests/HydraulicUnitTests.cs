using System;

namespace MikeSurvival.Model.Tests;

public class HydraulicUnitTests
{
    [Fact]
    public void HydraulicQuantitiesRejectInvalidInputs()
    {
        // Typed unit guards must reject NaN, infinity, and negative/non-positive invalid inputs.
        Assert.Throws<ArgumentOutOfRangeException>(() => Fraction.Of(-1.0).Sqrt());
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(-0.04));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Create(-0.5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(-1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(-0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.Of(-0.5))));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(double.PositiveInfinity), Meter.Create(0.5), SpeedMps.Mps(Fraction.One)));
    }
}
