using System;

namespace MikeSurvival.Model.Tests;

public class HydrologyFieldTests
{
    [Fact]
    public void OpenChannelHydraulicsGuardsInvalidUnitsAndConservesContinuityAcrossSlopes()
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

        double[] discharges = { 0.010, 0.015, 0.032, 0.08, 0.15, 0.35, 0.80, 2.5, 10.0, 25.0 };
        double[] slopes = { 0.0005, 0.002, 0.005, 0.02, 0.08, 0.25, 0.60 };

        foreach (double qVal in discharges)
        {
            DischargeM3PerSec q = DischargeM3PerSec.M3PerSec(qVal);
            SpeedMps prevSpeed = SpeedMps.Zero;
            FroudeNumber prevFroude = FroudeNumber.Zero;

            foreach (double sVal in slopes)
            {
                HydrologyField.SolveOpenChannelHydraulics(
                    q, ChannelSlope.Ratio(sVal),
                    out Meter width, out Meter meanDepth, out Meter centerDepth,
                    out SpeedMps speed, out ManningRoughness roughness, out FroudeNumber froude);

                DischargeM3PerSec qReconstructed = DischargeM3PerSec.FromContinuity(width, meanDepth, speed);
                double relErr = Math.Abs(qReconstructed.CubicMetersPerSec().ToDisplayDouble() - qVal) / qVal;
                double frVal = froude.Number().ToDisplayDouble();

                Assert.True(relErr < 0.001,
                    $"Continuity error {relErr:P4} at Q={qVal} m^3/s, S={sVal:P2} (W={width}, D={meanDepth}, V={speed}).");
                Assert.True(centerDepth == meanDepth * Fraction.Of(1.5));
                Assert.True(roughness > ManningRoughness.Of(0.008) && roughness < ManningRoughness.Of(0.35),
                    $"Manning roughness {roughness} out of range at Q={qVal}, S={sVal:P2}.");
                Assert.True(frVal > 0.0 && double.IsFinite(frVal));
                if (sVal <= 0.005)
                    Assert.True(frVal < 0.85, $"Gentle glide S={sVal:P2} should stay subcritical (got Fr={frVal:0.00}).");
                Assert.True(speed >= prevSpeed, $"Steeper slope S={sVal:P2} lowered speed ({speed} vs {prevSpeed}).");
                Assert.True(froude >= prevFroude, $"Steeper slope S={sVal:P2} lowered Froude ({froude} vs {prevFroude}).");

                prevSpeed = speed;
                prevFroude = froude;
            }
        }
    }
}
