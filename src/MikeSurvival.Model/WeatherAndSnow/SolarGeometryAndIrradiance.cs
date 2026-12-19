namespace MikeSurvival.Model;

/// <summary>
/// Shared 40 deg N Colorado Front Range solar geometry, clear-sky atmospheric transmission,
/// and overcast direct/diffuse shortwave decomposition (Hock 1999; Duffie &amp; Beckman 2013;
/// Kasten &amp; Czeplak 1980).
/// </summary>
internal static class SolarGeometryAndIrradiance
{
    private static readonly Fraction DaysPerYear = Fraction.Of(365.0);
    private static readonly Fraction TwoPi = Fraction.Of(2.0) * Fraction.Pi;
    private static readonly Fraction DegToRad = Fraction.Pi / Fraction.Of(180.0);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction ClearSkyTransmissivity = Fraction.Of(0.75);
    private static readonly Fraction MinAirmassSinAltitude = Fraction.Of(0.08);
    private static readonly Fraction ClearSkyTotalToDirectRatio = Fraction.Of(1.14); // 1.00 direct + 0.14 diffuse at cloud = 0
    private static readonly Fraction OvercastCloudLossCoeff = Fraction.Of(0.74);     // Kasten & Czeplak (1980): 0.26 at cloud = 1
    private static readonly Fraction OvercastCloudExponent = Fraction.Of(3.4);
    private static readonly TempC MinSolarAirTempC = TempC.C(-200.0);

    /// <summary>
    /// Computes the unit vector pointing toward the sun (+X East, +Y Up, +Z South) and
    /// Earth-Sun orbital eccentricity correction factor for 40 deg N Colorado latitude.
    /// </summary>
    internal static void ComputeSolarDirectionAndEccentricity(
        Fraction dayOfYear,
        Fraction hourOfDay,
        out Fraction sunDirXFrac,
        out Fraction sunDirYFrac,
        out Fraction sunDirZFrac,
        out Fraction eccentricityFactor)
    {
        Fraction latRad = RockiesWeatherModel.LatitudeDegrees * DegToRad;
        Fraction declDeg = Fraction.Of(23.44) * (TwoPi * (Fraction.Of(284.0) + dayOfYear) / DaysPerYear).Sin();
        Fraction declRad = declDeg * DegToRad;
        Fraction hourAngleRad = (hourOfDay - Fraction.Of(12.0)) * Fraction.Of(15.0) * DegToRad;

        Fraction sinLat = latRad.Sin();
        Fraction cosLat = latRad.Cos();
        Fraction sinDec = declRad.Sin();
        Fraction cosDec = declRad.Cos();
        Fraction sinHa = hourAngleRad.Sin();
        Fraction cosHa = hourAngleRad.Cos();

        // +X = East, +Y = Up, +Z = South.
        Fraction x = -cosDec * sinHa;
        Fraction y = sinLat * sinDec + cosLat * cosDec * cosHa;
        Fraction z = sinLat * cosDec * cosHa - cosLat * sinDec;

        Fraction invLen = Fraction.One / (x * x + y * y + z * z).Sqrt();
        sunDirXFrac = x * invLen;
        sunDirYFrac = y * invLen;
        sunDirZFrac = z * invLen;
        eccentricityFactor = Fraction.One + Fraction.Of(0.033) * (TwoPi * dayOfYear / DaysPerYear).Cos();
    }

    /// <summary>
    /// Clear-sky beam normal irradiance at <paramref name="stationPressureKpa"/> and solar elevation sine.
    /// </summary>
    internal static IrradianceWPerM2 ComputeClearSkyDirectWPerM2(
        PressureKpa stationPressureKpa,
        Fraction sinSolarAltitude,
        Fraction eccentricityFactor)
    {
        if (sinSolarAltitude <= Fraction.Zero)
            return IrradianceWPerM2.Zero;

        Fraction pressureRatio = (stationPressureKpa.Kpa() / EnvironmentState.StandardSeaLevelPressureKpa.Kpa())
            .LimitTo(Fraction.Of(0.20), Fraction.Of(1.15));
        Fraction airMassExp = pressureRatio / Fraction.Max(MinAirmassSinAltitude, sinSolarAltitude);
        Fraction clearDirect = RockiesWeatherModel.SolarConstantWPerM2.WPerM2()
            * eccentricityFactor
            * ClearSkyTransmissivity.Pow(airMassExp);
        return IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, clearDirect));
    }

    /// <summary>
    /// Cloud-attenuated direct normal and isotropic diffuse horizontal shortwave components.
    /// Total horizontal irradiance follows Kasten &amp; Czeplak (1980) (<c>1 - 0.74 * c^3.4</c>) while the
    /// direct beam scales by <c>(1 - c)^2</c>, so solid overcast (<c>c = 1</c>) delivers isotropic diffuse light.
    /// </summary>
    internal static void ComputeHorizontalShortwave(
        PressureKpa stationPressureKpa,
        Fraction sinSolarAltitude,
        Fraction eccentricityFactor,
        Fraction cloudCoverFrac,
        out IrradianceWPerM2 directNormalWPerM2,
        out IrradianceWPerM2 diffuseHorizontalWPerM2)
    {
        if (sinSolarAltitude <= Fraction.Zero)
        {
            directNormalWPerM2 = IrradianceWPerM2.Zero;
            diffuseHorizontalWPerM2 = IrradianceWPerM2.Zero;
            return;
        }

        Fraction clearDirect = ComputeClearSkyDirectWPerM2(stationPressureKpa, sinSolarAltitude, eccentricityFactor).WPerM2();
        Fraction cloud = cloudCoverFrac.Limit01();
        Fraction oneMinusCloud = Fraction.One - cloud;
        Fraction directFactor = oneMinusCloud * oneMinusCloud;
        Fraction totalTrans = (Fraction.One - OvercastCloudLossCoeff * cloud.Pow(OvercastCloudExponent)).Limit01();

        Fraction directNormal = clearDirect * totalTrans * directFactor;
        Fraction diffuseHorizontal = clearDirect * sinSolarAltitude * totalTrans * (ClearSkyTotalToDirectRatio - directFactor);

        directNormalWPerM2 = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, directNormal));
        diffuseHorizontalWPerM2 = IrradianceWPerM2.WPerM2(Fraction.Max(Fraction.Zero, diffuseHorizontal));
    }

    /// <summary>
    /// Projects cloud-attenuated direct normal and diffuse horizontal shortwave irradiance onto a terrain slope normal.
    /// </summary>
    internal static (IrradianceWPerM2 Direct, IrradianceWPerM2 Diffuse) ProjectShortwaveOntoSlope(
        IrradianceWPerM2 directNormalWPerM2,
        IrradianceWPerM2 diffuseHorizontalWPerM2,
        Fraction sunDirXFrac,
        Fraction sunDirYFrac,
        Fraction sunDirZFrac,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        if (sunDirYFrac <= Fraction.Zero)
            return (IrradianceWPerM2.Zero, IrradianceWPerM2.Zero);

        Fraction nx = normalXFrac;
        Fraction ny = normalYFrac;
        Fraction nz = normalZFrac;
        Fraction lenSq = nx * nx + ny * ny + nz * nz;
        if (lenSq <= Fraction.Of(1e-12))
            return (IrradianceWPerM2.Zero, IrradianceWPerM2.Zero);

        if ((lenSq - Fraction.One).Abs() > Fraction.Of(1e-4))
        {
            Fraction invLen = Fraction.One / lenSq.Sqrt();
            nx = nx * invLen;
            ny = ny * invLen;
            nz = nz * invLen;
        }

        Fraction cosInc = Fraction.Max(Fraction.Zero, nx * sunDirXFrac + ny * sunDirYFrac + nz * sunDirZFrac);
        Fraction skyViewFrac = HalfFrac * (Fraction.One + ny.LimitTo(Fraction.Of(-1.0), Fraction.One));
        return (directNormalWPerM2 * cosInc, diffuseHorizontalWPerM2 * skyViewFrac);
    }

    /// <summary>
    /// Computes incident direct and diffuse shortwave irradiance on a terrain slope using standard sea-level pressure
    /// scaled hydrostatically to <paramref name="elevAslMeters"/> and mean orbital distance.
    /// </summary>
    internal static (IrradianceWPerM2 Direct, IrradianceWPerM2 Diffuse) ComputeSlopeIrradiance(
        Fraction sunDirXFrac,
        Fraction sunDirYFrac,
        Fraction sunDirZFrac,
        Meter elevAslMeters,
        TempC airTempC,
        Fraction cloudCoverFrac,
        Fraction normalXFrac,
        Fraction normalYFrac,
        Fraction normalZFrac)
    {
        if (sunDirYFrac <= Fraction.Zero)
            return (IrradianceWPerM2.Zero, IrradianceWPerM2.Zero);

        TempC clampedTempC = TempC.Max(airTempC, MinSolarAirTempC);
        PressureKpa stationPressureKpa = RockiesWeatherModel.ComputeStationPressureKpa(
            EnvironmentState.StandardSeaLevelPressureKpa, elevAslMeters, clampedTempC);
        ComputeHorizontalShortwave(
            stationPressureKpa, sunDirYFrac, Fraction.One, cloudCoverFrac,
            out IrradianceWPerM2 directNormal, out IrradianceWPerM2 diffuseHorizontal);
        return ProjectShortwaveOntoSlope(
            directNormal, diffuseHorizontal,
            sunDirXFrac, sunDirYFrac, sunDirZFrac,
            normalXFrac, normalYFrac, normalZFrac);
    }

    /// <summary>
    /// Computes both slope-projected and horizontal shortwave irradiance using live station pressure and orbital eccentricity.
    /// </summary>
    internal static (IrradianceWPerM2 DirectSlope, IrradianceWPerM2 DiffuseSlope, IrradianceWPerM2 DirectNormal, IrradianceWPerM2 DiffuseHorizontal)
        ComputeSlopeAndHorizontalIrradiance(
            Fraction sunDirXFrac,
            Fraction sunDirYFrac,
            Fraction sunDirZFrac,
            PressureKpa stationPressureKpa,
            Fraction eccentricityFactor,
            Fraction cloudCoverFrac,
            Fraction normalXFrac,
            Fraction normalYFrac,
            Fraction normalZFrac)
    {
        if (sunDirYFrac <= Fraction.Zero)
            return (IrradianceWPerM2.Zero, IrradianceWPerM2.Zero, IrradianceWPerM2.Zero, IrradianceWPerM2.Zero);

        ComputeHorizontalShortwave(
            stationPressureKpa, sunDirYFrac, eccentricityFactor, cloudCoverFrac,
            out IrradianceWPerM2 directNormal, out IrradianceWPerM2 diffuseHorizontal);
        (IrradianceWPerM2 directSlope, IrradianceWPerM2 diffuseSlope) = ProjectShortwaveOntoSlope(
            directNormal, diffuseHorizontal,
            sunDirXFrac, sunDirYFrac, sunDirZFrac,
            normalXFrac, normalYFrac, normalZFrac);
        return (directSlope, diffuseSlope, directNormal, diffuseHorizontal);
    }
}
