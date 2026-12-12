using System;

namespace MikeSurvival.Model.Tests;

public sealed class RockiesWindFieldTests
{
    private static readonly Meter C1ElevMeters = Meter.Create(3022.0);

    [Fact]
    public void RidgeSpeedupAndLeewardShelter_ProduceNegativeSxOnCrestAndPositiveSxBehindRidge()
    {
        // East-west Gaussian ridge centered at x = 0 m, height 120 m, half-width 65 m.
        Meter RidgeElev(Meter xM, Meter zM)
        {
            double x = xM.Meters().ToDisplayDouble();
            double h = 40.0 + 120.0 * Math.Exp(-(x * x) / (65.0 * 65.0));
            return Meter.Create(h);
        }

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(14.0));
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;

        // Prevailing AlpineBlizzard blows from West (-X) toward East (+X).
        Assert.True(weather.SynopticWindDirX > Fraction.Of(0.6),
            $"Expected westerly wind blowing toward +X, got dirX={weather.SynopticWindDirX}");

        LocalWindSample crest = RockiesWindField.SampleAt(RidgeElev, weather, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);
        LocalWindSample lee = RockiesWindField.SampleAt(RidgeElev, weather, Meter.Create(75.0), Meter.Create(0.0), Fraction.Zero);

        Assert.True(crest.ShelterIndexSxRad < AngleRad.Radians(-0.05),
            $"Expected negative Sx on exposed ridge crest, got {crest.ShelterIndexSxRad}");
        Assert.True(lee.ShelterIndexSxRad > AngleRad.Radians(0.10),
            $"Expected positive Sx in lee of ridge, got {lee.ShelterIndexSxRad}");
        Assert.True(crest.SpeedMps > lee.SpeedMps * Fraction.Of(1.5),
            $"Expected crest wind ({crest.SpeedMps}) >> leeward sheltered wind ({lee.SpeedMps})");
        Assert.True(crest.SnowDriftMultiplierFrac.ToDisplayDouble() < 0.85,
            $"Expected windward ridge scour (< 0.85), got {crest.SnowDriftMultiplierFrac}");
        Assert.True(lee.SnowDriftMultiplierFrac.ToDisplayDouble() > 1.15,
            $"Expected leeward slope drift (> 1.15), got {lee.SnowDriftMultiplierFrac}");
    }

    [Fact]
    public void RyanTopographicDeflection_TurnsWindAlongAngledMountainWall()
    {
        // Planar angled mountain wall rising toward NE (+X, -Z) at ~28 degrees.
        Meter AngledWall(Meter xM, Meter zM)
        {
            double x = xM.Meters().ToDisplayDouble();
            double z = zM.Meters().ToDisplayDouble();
            double h = 150.0 + 0.38 * x - 0.38 * z;
            return Meter.Create(h);
        }

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;

        LocalWindSample deflected = RockiesWindField.SampleAt(AngledWall, weather, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);

        double synX = weather.SynopticWindDirX.ToDisplayDouble();
        double synZ = weather.SynopticWindDirZ.ToDisplayDouble();
        double locX = deflected.WindXMps.Mps().ToDisplayDouble();
        double locZ = deflected.WindZMps.Mps().ToDisplayDouble();
        double locLen = Math.Sqrt(locX * locX + locZ * locZ);
        Assert.True(locLen > 1.0);
        locX /= locLen;
        locZ /= locLen;

        double dot = Math.Clamp(synX * locX + synZ * locZ, -1.0, 1.0);
        double angleDeg = Math.Acos(dot) * (180.0 / Math.PI);

        // Wall rises toward (+1, -1); wind blowing toward East deflects southward (+Z) parallel to contours.
        Assert.True(angleDeg > 4.0, $"Expected Ryan deflection > 4 deg along angled wall, got {angleDeg:F2} deg");
        Assert.True(locZ > synZ + 0.05,
            $"Expected deflected flow to turn toward contour (+Z), synZ={synZ:F3} -> locZ={locZ:F3}");
    }

    [Fact]
    public void WhitemanDiurnalSlopeWinds_BlowUpslopeMiddayDownslopeNightAndWeakenInStorms()
    {
        // South-facing valley slope rising smoothly toward North (-Z), gradient dh/dz = -0.35.
        Meter SouthFacingSlope(Meter xM, Meter zM)
        {
            double z = zM.Meters().ToDisplayDouble();
            return Meter.Create(120.0 - 0.35 * z);
        }

        var clearMidday = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        clearMidday.Override = RockiesWeatherOverride.ClearWarm;

        LocalWindSample middaySample = RockiesWindField.SampleAt(
            SouthFacingSlope, clearMidday, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);

        var clearNight = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(2.0));
        clearNight.Override = RockiesWeatherOverride.FreezingNight;

        LocalWindSample nightSample = RockiesWindField.SampleAt(
            SouthFacingSlope, clearNight, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);

        var stormyMidday = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(12.0));
        stormyMidday.Override = RockiesWeatherOverride.SummerMonsoonStorm;

        LocalWindSample stormSample = RockiesWindField.SampleAt(
            SouthFacingSlope, stormyMidday, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);

        double middayThermal = middaySample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();
        double nightThermal = nightSample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();
        double stormThermal = stormSample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();

        Assert.True(middayThermal > 0.75, $"Expected positive upslope anabatic flow at sunny midday, got {middayThermal:F2} m/s");
        Assert.True(nightThermal < -0.75, $"Expected negative downslope katabatic flow on clear night, got {nightThermal:F2} m/s");
        Assert.True(Math.Abs(stormThermal) < middayThermal * 0.25,
            $"Expected overcast/storm synoptic wind to damp thermal slope flow: storm={stormThermal:F2} vs clear={middayThermal:F2}");
    }

    [Fact]
    public void CioncoCanopyAttenuation_ReducesWindSpeedUnderDenseConiferCoverBelowFortyPercent()
    {
        Meter FlatValley(Meter xM, Meter zM) => Meter.Create(30.0);

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: C1ElevMeters,
            startDayOfYear: Fraction.Of(45.0),
            startHourOfDay: HourOfDay.Hours(13.0));
        weather.Override = RockiesWeatherOverride.AlpineBlizzard;

        LocalWindSample open = RockiesWindField.SampleAt(FlatValley, weather, Meter.Create(0.0), Meter.Create(0.0), Fraction.Zero);
        LocalWindSample denseCanopy = RockiesWindField.SampleAt(FlatValley, weather, Meter.Create(0.0), Meter.Create(0.0), Fraction.One);

        double ratio = (denseCanopy.SpeedMps / open.SpeedMps).ToDisplayDouble();
        Assert.True(ratio < 0.40, $"Expected dense conifer canopy attenuation < 0.40x of open wind, got {ratio:F3}");
        Assert.Equal(LocalWindCharacter.Sheltered, denseCanopy.Character);
    }
}
