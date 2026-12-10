using System;

namespace DynamicWater.Sim;

/// <summary>
/// Natural uncarved Colorado Rockies alpine headwall and bowl (64 m x 48 m) with NO pre-cut stream channel.
/// Runoff from snowmelt, rain, and subsurface seepage discovers branching rills, confluences, and meanders organically.
/// Local elevation (~3.5 m valley floor to ~26.5 m upper ridges) maps onto a compressed watershed-relief band
/// (3,020 m to 3,580 m ASL) so subalpine melt and alpine snowline behavior both fit inside the 64 m x 48 m sandbox
/// while terrain slopes remain 1:1.
/// </summary>
public sealed class UncarvedWatershedTerrain
{
    public const double DomainWidthMeters = 64.0;
    public const double DomainDepthMeters = 48.0;

    public const double MinLocalElevMeters = 3.5;
    public const double MaxLocalElevMeters = 26.5;
    public const double MinAslMeters = 3020.0;
    public const double MaxAslMeters = 3580.0;

    private readonly int _seed;

    public UncarvedWatershedTerrain(int seed = 101)
    {
        _seed = seed;
    }

    /// <summary>
    /// Maps local sandbox elevation (m) to effective Rockies ASL elevation (3,020 m - 3,580 m).
    /// Compressed watershed-relief scale so subalpine melt and alpine snowline coexist at 1:1 terrain slopes.
    /// </summary>
    public double SampleEffectiveAslMeters(double localElevMeters)
    {
        double frac = Math.Clamp((localElevMeters - MinLocalElevMeters) / (MaxLocalElevMeters - MinLocalElevMeters), 0.0, 1.0);
        return MinAslMeters + frac * (MaxAslMeters - MinAslMeters);
    }

    /// <summary>Evaluates total initial ground elevation (bedrock + soil) in meters.</summary>
    public double SampleElevationMeters(double xMeters, double zMeters)
    {
        double tx = Math.Clamp(xMeters / DomainWidthMeters, 0.0, 1.0);
        double dz = (zMeters - 24.0) / 24.0; // -1 at north wall, +1 at south wall

        // Broad concave alpine bowl sloping from west headwall (~19 m center, ~25 m ridge shoulders)
        // down to east valley floor (~3.6-4.5 m) with NO pre-carved channel.
        double headwall = 3.6 + 15.6 * Math.Pow(1.0 - tx, 1.45);

        // Curved north & south mountain shoulders that funnel watershed runoff toward the central valley floor
        // and open gently toward the east outlet (natural <= 30 deg slopes below soil angle of repose).
        double shoulderTaper = 1.0 - 0.58 * SmoothStep(0.32, 1.0, tx);
        double ridgeProfile = 4.6 * dz * dz + 1.2 * Math.Pow(Math.Abs(dz), 3.0);
        double shoulders = ridgeProfile * shoulderTaper;

        // Natural multi-octave undulations so snowmelt discovers branching rills and confluences organically.
        double macroLobes = 0.72 * Fbm(xMeters * 0.075, zMeters * 0.085, octaves: 3);
        double mediumRills = 0.30 * Fbm(xMeters * 0.21 + 11.3, zMeters * 0.23 - 5.7, octaves: 3);
        double fineRough = 0.08 * Fbm(xMeters * 0.65 - 3.1, zMeters * 0.65 + 7.9, octaves: 2);

        // Subtle crest along x = 0 so headwall snowmelt drains cleanly eastward (+X) instead of pooling against west wall.
        double westLip = xMeters < 1.5 ? (1.5 - xMeters) * 0.35 : 0.0;

        return headwall + shoulders + macroLobes + mediumRills + fineRough + westLip;
    }

    /// <summary>
    /// Samples initial two-layer ground structure:
    /// thin soil on upper ridges (0.25-0.55 m), thicker alluvium in lower valley (1.2-2.2 m),
    /// and 3 buried shallow bedrock ribs/sills (0.15-0.30 m soil cover) that surface as rocky steps when carved.
    /// </summary>
    public void SampleInitialBedrockAndSoil(
        double xMeters,
        double zMeters,
        out double bedrockElevMeters,
        out double soilThicknessMeters)
    {
        double totalElev = SampleElevationMeters(xMeters, zMeters);
        double tx = Math.Clamp(xMeters / DomainWidthMeters, 0.0, 1.0);
        double absDz = Math.Abs(zMeters - 24.0) / 24.0;

        double valleyAlluviumMask = SmoothStep(0.18, 0.85, tx) * (1.0 - SmoothStep(0.18, 0.72, absDz));
        double noiseMod = 0.5 + 0.5 * Fbm(xMeters * 0.14 + 21.0, zMeters * 0.14 - 13.0, octaves: 2);

        // Thin regolith on steep ridges (0.25-0.55 m) transitioning to deeper valley alluvium (1.25-2.15 m).
        double ridgeSoil = 0.25 + 0.30 * noiseMod;
        double valleySoil = 1.25 + 0.90 * noiseMod;
        double soil = ridgeSoil + (valleySoil - ridgeSoil) * valleyAlluviumMask;

        // Three buried oblique bedrock ribs/sills so fluvial carving naturally uncovers steps & plunge pools.
        double sill1 = Math.Exp(-Math.Pow((xMeters + 0.28 * (zMeters - 24.0) - 24.0) / 3.2, 2.0));
        double sill2 = Math.Exp(-Math.Pow((xMeters - 0.32 * (zMeters - 24.0) - 39.0) / 3.4, 2.0));
        double sill3 = Math.Exp(-Math.Pow((xMeters + 0.18 * (zMeters - 24.0) - 52.0) / 3.0, 2.0));
        double sillMask = Math.Clamp(Math.Max(sill1, Math.Max(sill2, sill3)), 0.0, 1.0);
        double sillCover = 0.17 + 0.11 * noiseMod;
        soil = soil * (1.0 - 0.85 * sillMask) + sillCover * (0.85 * sillMask);

        soilThicknessMeters = Math.Clamp(soil, 0.15, 2.25);
        bedrockElevMeters = totalElev - soilThicknessMeters;
    }

    /// <summary>
    /// Samples peak May 1 spring snowpack SWE (0.28-0.42 m lower bowl scaling to 0.50-0.65 m on upper slopes),
    /// modulated by terrain curvature (thinner on convex wind-scoured ridges) and aspect (deeper on north-facing slopes).
    /// </summary>
    public double SampleInitialSnowSweMeters(double xMeters, double zMeters)
    {
        const double step = 1.0;
        double hC = SampleElevationMeters(xMeters, zMeters);
        double hL = SampleElevationMeters(xMeters - step, zMeters);
        double hR = SampleElevationMeters(xMeters + step, zMeters);
        double hN = SampleElevationMeters(xMeters, zMeters - step);
        double hS = SampleElevationMeters(xMeters, zMeters + step);

        double elevFrac = Math.Clamp((hC - MinLocalElevMeters) / (MaxLocalElevMeters - MinLocalElevMeters), 0.0, 1.0);
        double baseSwe = 0.32 + 0.26 * elevFrac;

        // Aspect: nz < 0 is north-facing (holds deeper snow); nz > 0 is south-facing (early spring thinning).
        double dHdZ = (hS - hN) / (2.0 * step);
        double dHdX = (hR - hL) / (2.0 * step);
        double invNorm = 1.0 / Math.Sqrt(1.0 + dHdX * dHdX + dHdZ * dHdZ);
        double nz = -dHdZ * invNorm;
        double aspectMod = -0.07 * nz;

        // Curvature: positive Laplacian = concave hollow (wind drift accumulation); negative = convex crest (scoured).
        double laplacian = (hL + hR + hN + hS - 4.0 * hC) / (step * step);
        double curvMod = Math.Clamp(laplacian * 0.25, -0.09, 0.10);

        double snowNoise = 0.03 * Fbm(xMeters * 0.18 - 7.4, zMeters * 0.18 + 3.2, octaves: 2);
        return Math.Clamp(baseSwe + aspectMod + curvMod + snowNoise, 0.18, 0.68);
    }

    private double Fbm(double x, double z, int octaves)
    {
        double sum = 0.0;
        double amp = 0.5;
        double freq = 1.0;
        double norm = 0.0;
        for (int i = 0; i < octaves; i++)
        {
            sum += amp * ValueNoise(x * freq, z * freq, _seed + i * 7919);
            norm += amp;
            amp *= 0.5;
            freq *= 2.07;
        }
        return (sum / Math.Max(1e-9, norm)) * 2.0 - 1.0;
    }

    private static double ValueNoise(double x, double z, int seed)
    {
        int ix = (int)Math.Floor(x);
        int iz = (int)Math.Floor(z);
        double fx = x - ix;
        double fz = z - iz;
        double ux = fx * fx * (3.0 - 2.0 * fx);
        double uz = fz * fz * (3.0 - 2.0 * fz);

        double a = Hash01(ix, iz, seed);
        double b = Hash01(ix + 1, iz, seed);
        double c = Hash01(ix, iz + 1, seed);
        double d = Hash01(ix + 1, iz + 1, seed);

        return (a + (b - a) * ux) + ((c + (d - c) * ux) - (a + (b - a) * ux)) * uz;
    }

    private static double Hash01(int ix, int iz, int seed)
    {
        unchecked
        {
            uint h = (uint)seed;
            h ^= (uint)ix * 374761393u;
            h = (h << 13) | (h >> 19);
            h ^= (uint)iz * 668265263u;
            h *= 1274126177u;
            h ^= h >> 16;
            return (h & 0x00FFFFFFu) / 16777216.0;
        }
    }

    private static double SmoothStep(double e0, double e1, double x)
    {
        double u = Math.Clamp((x - e0) / (e1 - e0), 0.0, 1.0);
        return u * u * (3.0 - 2.0 * u);
    }
}
