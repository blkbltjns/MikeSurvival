using System;

namespace MikeSurvival.Model.Tests;

public sealed class RockiesWindFieldTests
{
    /// <summary>Verifies ridge speedup and leeward shelter using Winstral et al. (2002) upwind shelter angle (Sx).</summary>
    [Fact]
    public void RidgeSpeedupAndLeewardShelter_ProduceNegativeShelterAngleOnCrestAndPositiveBehindRidge()
    {
        // North-south Gaussian ridge along x = 0 m, height 120 m, half-width 65 m.
        Meter RidgeElev(Meter xMeters, Meter zMeters)
        {
            double x = xMeters.Meters().ToDisplayDouble();
            double h = 40.0 + 120.0 * Math.Exp(-(x * x) / (65.0 * 65.0));
            return Meter.Create(h);
        }

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(14.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };

        // Prevailing AlpineBlizzard blows from West (-X) toward East (+X).
        weather.SampleSynopticMeanWindVectorAt(
            Meter.Zero, Meter.Zero, RockiesWeatherModel.DefaultBaseElevAslMeters,
            out _, out Fraction synopticWindDirXFrac, out _);
        Assert.True(synopticWindDirXFrac > Fraction.Of(0.6),
            $"Expected westerly wind blowing toward +X, got dirX={synopticWindDirXFrac}.");

        LocalWindSample crest = RockiesWindField.SampleAt(RidgeElev, weather, Meter.Zero, Meter.Zero, Fraction.Zero);
        LocalWindSample lee = RockiesWindField.SampleAt(RidgeElev, weather, Meter.Create(75.0), Meter.Zero, Fraction.Zero);

        Assert.True(crest.UpwindShelterAngleRadians < AngleRad.Radians(-0.05),
            $"Expected negative upwind shelter angle Sx on exposed ridge crest, got {crest.UpwindShelterAngleRadians}.");
        Assert.True(lee.UpwindShelterAngleRadians > AngleRad.Radians(0.10),
            $"Expected positive upwind shelter angle Sx in lee of ridge, got {lee.UpwindShelterAngleRadians}.");
        Assert.True(crest.SpeedMps > lee.SpeedMps * Fraction.Of(1.5),
            $"Expected crest wind ({crest.SpeedMps}) >> leeward sheltered wind ({lee.SpeedMps}).");
        Assert.True(crest.SnowDriftMultiplierFrac.ToDisplayDouble() < 0.85,
            $"Expected windward ridge scour (< 0.85), got {crest.SnowDriftMultiplierFrac}.");
        Assert.True(lee.SnowDriftMultiplierFrac.ToDisplayDouble() > 1.15,
            $"Expected leeward slope drift (> 1.15), got {lee.SnowDriftMultiplierFrac}.");
    }

    /// <summary>Verifies slope-azimuth wind deflection along an angled mountain wall (Ryan 1977).</summary>
    [Fact]
    public void TopographicSlopeDeflection_TurnsWindAlongAngledMountainWall()
    {
        // Planar angled mountain wall rising toward NE (+X, -Z) at ~28 degrees.
        Meter AngledWall(Meter xMeters, Meter zMeters)
        {
            double x = xMeters.Meters().ToDisplayDouble();
            double z = zMeters.Meters().ToDisplayDouble();
            double h = 150.0 + 0.38 * x - 0.38 * z;
            return Meter.Create(h);
        }

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(15.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };

        LocalWindSample deflected = RockiesWindField.SampleAt(AngledWall, weather, Meter.Zero, Meter.Zero, Fraction.Zero);

        weather.SampleAmbientWindVectorAt(
            Meter.Zero, Meter.Zero, RockiesWeatherModel.DefaultBaseElevAslMeters,
            out _, out Fraction synDirXFrac, out Fraction synDirZFrac,
            mode: WindSampleMode.InstantGusted);
        double synopticX = synDirXFrac.ToDisplayDouble();
        double synopticZ = synDirZFrac.ToDisplayDouble();
        double localX = deflected.WindXMps.Mps().ToDisplayDouble();
        double localZ = deflected.WindZMps.Mps().ToDisplayDouble();
        double localSpeedMps = Math.Sqrt(localX * localX + localZ * localZ);
        Assert.True(localSpeedMps > 1.0);
        localX /= localSpeedMps;
        localZ /= localSpeedMps;

        double dot = Math.Clamp(synopticX * localX + synopticZ * localZ, -1.0, 1.0);
        double angleDeg = Math.Acos(dot) * (180.0 / Math.PI);

        // Wall rises toward (+1, -1); wind blowing toward East deflects southward (+Z) parallel to contours.
        Assert.True(angleDeg > 4.0, $"Expected Ryan deflection > 4 deg along angled wall, got {angleDeg:F2} deg.");
        Assert.True(localZ > synopticZ + 0.05,
            $"Expected deflected flow to turn toward contour (+Z), synZ={synopticZ:F3} -> locZ={localZ:F3}.");
    }

    /// <summary>Verifies diurnal upslope/downslope thermal winds and storm damping (Whiteman 2000).</summary>
    [Fact]
    public void DiurnalThermalSlopeWinds_BlowUpslopeMiddayDownslopeNightAndWeakenInStorms()
    {
        // South-facing valley slope rising smoothly toward North (-Z), gradient dh/dz = -0.35.
        Meter SouthFacingSlope(Meter xMeters, Meter zMeters)
        {
            double z = zMeters.Meters().ToDisplayDouble();
            return Meter.Create(120.0 - 0.35 * z);
        }

        var clearMidday = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ClearWarm,
        };

        LocalWindSample middaySample = RockiesWindField.SampleAt(
            SouthFacingSlope, clearMidday, Meter.Zero, Meter.Zero, Fraction.Zero);

        var clearNight = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(2.0))
        {
            Override = RockiesWeatherOverride.FreezingNight,
        };

        LocalWindSample nightSample = RockiesWindField.SampleAt(
            SouthFacingSlope, clearNight, Meter.Zero, Meter.Zero, Fraction.Zero);

        var stormyMidday = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(172.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.SummerMonsoonStorm,
        };

        LocalWindSample stormSample = RockiesWindField.SampleAt(
            SouthFacingSlope, stormyMidday, Meter.Zero, Meter.Zero, Fraction.Zero);

        double middayThermalMps = middaySample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();
        double nightThermalMps = nightSample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();
        double stormThermalMps = stormSample.ThermalSlopeSpeedMps.Mps().ToDisplayDouble();

        Assert.True(middayThermalMps > 0.75, $"Expected positive upslope (anabatic) flow at sunny midday, got {middayThermalMps:F2} m/s.");
        Assert.True(nightThermalMps < -0.75, $"Expected negative downslope (katabatic) flow on clear night, got {nightThermalMps:F2} m/s.");
        Assert.True(Math.Abs(stormThermalMps) < middayThermalMps * 0.25,
            $"Expected overcast/storm synoptic wind to damp thermal slope flow: storm={stormThermalMps:F2} vs clear={middayThermalMps:F2}.");
    }

    /// <summary>Verifies sub-canopy exponential wind attenuation under dense conifer cover (Cionco 1978).</summary>
    [Fact]
    public void CanopyWindAttenuation_ReducesWindSpeedUnderDenseConiferCoverBelowFortyPercent()
    {
        Meter FlatValley(Meter xMeters, Meter zMeters) => Meter.Create(30.0);

        var weather = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(45.0),
            startHourOfDay: HourOfDay.Hours(13.0))
        {
            Override = RockiesWeatherOverride.AlpineBlizzard,
        };

        LocalWindSample open = RockiesWindField.SampleAt(FlatValley, weather, Meter.Zero, Meter.Zero, Fraction.Zero);
        LocalWindSample denseCanopy = RockiesWindField.SampleAt(FlatValley, weather, Meter.Zero, Meter.Zero, Fraction.One);

        double ratio = (denseCanopy.SpeedMps / open.SpeedMps).ToDisplayDouble();
        Assert.True(ratio < 0.40, $"Expected dense conifer canopy attenuation < 0.40x of open wind, got {ratio:F3}.");
        Assert.Equal(LocalWindCharacter.Sheltered, denseCanopy.Character);
    }

    [Fact]
    public void SampleAt_LocalElevationsAbove1500m_ConvertUsing2400mValleyDatum()
    {
        var chinook = new RockiesWeatherModel(
            seed: 42,
            baseElevAslMeters: RockiesWeatherModel.DefaultBaseElevAslMeters,
            startDayOfYear: Fraction.Of(20.0),
            startHourOfDay: HourOfDay.Hours(12.0))
        {
            Override = RockiesWeatherOverride.ChinookWindstorm,
        };

        // Local elevations > 1,500 m must still convert via the 2,400 m valley datum when elevationsAreAsl is false
        // (1,600 m local = 4,000 m ASL, matching explicit 4,000 m ASL and exceeding 1,600 m ASL).
        Meter PlateauLocal1600(Meter xMeters, Meter zMeters) => Meter.Create(1600.0);
        Meter PlateauAsl4000(Meter xMeters, Meter zMeters) => Meter.Create(4000.0);

        LocalWindSample local1600 = RockiesWindField.SampleAt(PlateauLocal1600, chinook, Meter.Zero, Meter.Zero, Fraction.Zero, elevationsAreAsl: false);
        LocalWindSample asl4000 = RockiesWindField.SampleAt(PlateauAsl4000, chinook, Meter.Zero, Meter.Zero, Fraction.Zero, elevationsAreAsl: true);
        LocalWindSample asl1600 = RockiesWindField.SampleAt(PlateauLocal1600, chinook, Meter.Zero, Meter.Zero, Fraction.Zero, elevationsAreAsl: true);

        Assert.Equal(asl4000.SpeedMps.Mps().ToDisplayDouble(), local1600.SpeedMps.Mps().ToDisplayDouble(), 6);
        Assert.True(local1600.SpeedMps > asl1600.SpeedMps * Fraction.Of(1.5),
            $"Expected 1,600 m local (= 4,000 m ASL) wind ({local1600.SpeedMps}) >> 1,600 m ASL wind ({asl1600.SpeedMps}).");
    }
}
