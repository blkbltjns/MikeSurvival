using System;

namespace DynamicWater.Sim;

/// <summary>
/// Bare mountain creek test valley (64 m × 48 m) designed to showcase dynamic shallow-water physics:
/// - Upper steep cobble riffle (x = 0..18 m)
/// - Submerged pour-over boulder shelf (x = 18..21 m) producing a real trough, hydraulic jump, and 3D spray
/// - Mid-valley S-bend with a low side bench and dry hollow at (34 m, 14 m) ready for log diversion or dug trenches
/// - Lower quiet pool and open outflow at x = 64 m
/// </summary>
public static class TestValleyTerrain
{
    public const double DomainWidthMeters = 64.0;
    public const double DomainDepthMeters = 48.0;

    /// <summary>Channel centerline Z coordinate as a function of downstream X (0..64 m).</summary>
    public static double ChannelCenterZ(double xMeters)
        => 24.0 + 3.4 * Math.Sin((xMeters - 8.0) * 0.105) + 1.2 * Math.Sin(xMeters * 0.21);

    /// <summary>Evaluates the unedited bare valley bed height at (X, Z) in metres.</summary>
    public static double SampleElevationMeters(double xMeters, double zMeters)
    {
        // Downstream longitudinal profile: steeper riffle upper half, gentler pool lower half.
        double t = Math.Clamp(xMeters / DomainWidthMeters, 0.0, 1.0);
        double slopeDrop = 4.2 * (1.0 - t) + 0.55 * Math.Exp(-Math.Pow((xMeters - 12.0) / 10.0, 2.0));

        // Main sinuous creek trough (~2.8 m bankfull width, 0.72 m recessed below valley floor).
        double centerZ = ChannelCenterZ(xMeters);
        double distFromChannel = Math.Abs(zMeters - centerZ);
        double channelHalfW = 1.45 + 0.35 * SmoothStep(38.0, 56.0, xMeters);
        double channelIncision = -0.78 * (1.0 - SmoothStep(0.0, channelHalfW + 0.95, distFromChannel));

        // Broad valley floor with gentle rise to side hollow, then steeper valley walls beyond +/-10.5 m.
        double distFromValleyAxis = Math.Abs(zMeters - 24.0);
        double outerWall = Math.Max(0.0, distFromValleyAxis - 10.5);
        double valleyWalls = 0.0025 * distFromValleyAxis * distFromValleyAxis
            + 0.045 * outerWall * outerWall;

        // Dry natural side hollow at (x = 34, z = 14.5) separated from the main creek by a ~0.42 m gravel bar:
        // dropping a log near x = 28..32 or digging a 1 m cut diverts water straight into this depression!
        double dxH = (xMeters - 35.0) / 5.5;
        double dzH = (zMeters - 14.5) / 4.2;
        double hollowDistSq = dxH * dxH + dzH * dzH;
        double sideHollow = -0.72 * Math.Exp(-hollowDistSq);

        // Secondary dry drainage swale continuing downstream from the side hollow toward (52, 16)
        // so once the hollow fills, it spills naturally back toward the lower creek!
        double swaleDist = Math.Abs(zMeters - (14.5 + 0.32 * Math.Max(0.0, xMeters - 35.0)));
        double swaleMask = SmoothStep(33.0, 40.0, xMeters) * (1.0 - SmoothStep(54.0, 62.0, xMeters));
        double sideSwale = -0.34 * Math.Exp(-Math.Pow(swaleDist / 1.8, 2.0)) * swaleMask;

        // Subtle natural cobble micro-undulation so water breaks organically.
        double micro = 0.045 * Math.Sin(xMeters * 0.73 + zMeters * 0.41)
                     + 0.030 * Math.Cos(xMeters * 1.19 - zMeters * 0.97);

        // Mild lip at upstream x = 0 so inflow flows cleanly eastward (+X) instead of spilling backwards.
        double upstreamWall = xMeters < 1.2 ? (1.2 - xMeters) * 0.9 : 0.0;

        return 1.2 + slopeDrop + valleyWalls + channelIncision + sideHollow + sideSwale + micro + upstreamWall;
    }

    /// <summary>Default upstream inflow at x = 2.0 m centered in the upper creek.</summary>
    public static InflowSource DefaultInflow(double dischargeM3PerSec = 0.55)
        => new InflowSource(
            centerXMeters: 2.0,
            centerZMeters: ChannelCenterZ(2.0),
            halfWidthMeters: 1.15,
            dischargeM3PerSec: dischargeM3PerSec);

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }
}
