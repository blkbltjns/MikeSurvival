using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>
/// One corner of a rendered terrain mesh triangle in cell-local meters, together with its
/// barycentric interpolation weight for vertex-accurate snow deformation queries.
/// </summary>
public readonly record struct SnowTriangleCorner(
    float LocalXMeters,
    float LocalZMeters,
    float SnowDepthMeters,
    float Weight);

public partial class TerrainStreamer3D
{
    private const float SnowCornerCellInsetMeters = 1e-4f;

    internal uint SnowGeometryRevision { get; private set; }

    /// <summary>
    /// Builds a low-profile rounded cloven hoof-scrape mesh (flush to terrain) for wildlife tracks.
    /// </summary>
    private static ArrayMesh BuildOrganicTrackMesh()
    {
        var verts = new List<Vector3>(64);
        var normals = new List<Vector3>(64);
        var indices = new List<int>(128);

        void AddToeOval(float cx, float cz, float rx, float rz, float height)
        {
            const int segs = 10;
            int centerIdx = verts.Count;
            verts.Add(new Vector3(cx, height, cz));
            normals.Add(Vector3.Up);
            int ringStart = verts.Count;
            for (int i = 0; i < segs; i++)
            {
                float angle = (i / (float)segs) * MathF.Tau;
                float ca = MathF.Cos(angle);
                float sa = MathF.Sin(angle);
                // Slightly pointed front hoof tip (+Z) and rounded heel (-Z).
                float tipPinch = sa > 0f ? (1.0f - 0.28f * sa) : 1.0f;
                verts.Add(new Vector3(cx + ca * rx * tipPinch, 0.0f, cz + sa * rz));
                normals.Add(new Vector3(ca * 0.35f, 0.94f, sa * 0.35f).Normalized());
            }
            for (int i = 0; i < segs; i++)
            {
                int a = ringStart + i;
                int b = ringStart + ((i + 1) % segs);
                indices.Add(centerIdx);
                indices.Add(a);
                indices.Add(b);
            }
        }

        // Cloven elk/deer hoof print pair: thin (0.006 m) rounded ovals that hug bare soil.
        AddToeOval(-0.020f, 0.0f, 0.017f, 0.044f, 0.006f);
        AddToeOval(0.020f, 0.0f, 0.017f, 0.044f, 0.006f);

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>
    /// Returns the terrain mesh element size in quarter-meter units at (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>):
    /// <c>1</c> for a quarter-meter shoreline square, <c>4 * gridStep</c> for a regular grid square, or <c>0</c> if unloaded.
    /// </summary>
    internal int SnowElement(
        double worldXMeters,
        double worldZMeters,
        out MeshInstance3D owner,
        out ArrayMesh mesh,
        out int west,
        out int north)
    {
        owner = null!;
        mesh = null!;
        west = north = 0;
        if (!_loaded.TryGetValue(CellCoord.FromWorld(Meter.Create(worldXMeters), Meter.Create(worldZMeters)), out LoadedCell? cell)
            || cell.VSide < 2)
        {
            return 0;
        }
        owner = cell.TerrainMesh;
        mesh = cell.NativeTerrain;
        west = (int)Math.Round(cell.MinXMeters);
        north = (int)Math.Round(cell.MinZMeters);
        int localX = Math.Clamp((int)Math.Floor(worldXMeters - west), 0, CellSpanM - 1);
        int localZ = Math.Clamp((int)Math.Floor(worldZMeters - north), 0, CellSpanM - 1);
        if (cell.Shore?.QuarterGrid(localX, localZ) == true)
            return 1;
        return 4 * (CellSpanM / (cell.VSide - 1));
    }

    /// <summary>
    /// Returns the three corners of the rendered terrain triangle covering (<paramref name="worldXMeters"/>, <paramref name="worldZMeters"/>)
    /// in cell-local meters (clamped strictly inside the owning cell so border queries never jump into a neighbor cell)
    /// together with their exact barycentric weights.
    /// </summary>
    public bool TryGetSnowTriangle(
        double worldXMeters,
        double worldZMeters,
        out SnowTriangleCorner a,
        out SnowTriangleCorner b,
        out SnowTriangleCorner c)
    {
        a = b = c = default;
        if (!TryGetDisplaySurface(
                worldXMeters, worldZMeters, out LoadedCell? cell, out _,
                out int i, out int j, out int k, out int l,
                out float wi, out float wj, out float wk, out _,
                out bool fromShoreLookup))
        {
            return false;
        }

        int side = cell.VSide;
        int step = CellSpanM / (side - 1);
        double localX = Math.Clamp(worldXMeters - cell.MinXMeters, 0.0, CellSpanM);
        double localZ = Math.Clamp(worldZMeters - cell.MinZMeters, 0.0, CellSpanM);
        if (!double.IsFinite(localX) || !double.IsFinite(localZ))
            return false;

        if (!fromShoreLookup)
        {
            float fx = Math.Clamp((float)(localX / step) - (i % side), 0f, 1f);
            float fz = Math.Clamp((float)(localZ / step) - (i / side), 0f, 1f);
            float[] grid = cell.GridHeights;
            if (ShouldFlipQuadDiagonalAD(grid[i], grid[j], grid[k], grid[l]))
            {
                if (fz <= fx) { wi = 1f - fx; wj = fx - fz; wk = fz; k = l; }
                else { wi = 1f - fz; wj = fx; wk = fz - fx; j = l; }
            }
            else if (fx + fz <= 1f)
            {
                wi = 1f - fx - fz; wj = fx; wk = fz;
            }
            else
            {
                wi = fx + fz - 1f; wj = 1f - fz; wk = 1f - fx; i = l;
            }
        }

        float maxLocal = CellSpanF - SnowCornerCellInsetMeters;
        SnowTriangleCorner MakeCorner(int index, float weight)
        {
            Vector3 localPos = fromShoreLookup && cell.Shore != null
                ? cell.Shore.Point(index)
                : new Vector3((index % side) * step, 0f, (index / side) * step);
            return new SnowTriangleCorner(
                Math.Clamp(localPos.X, 0f, maxLocal),
                Math.Clamp(localPos.Z, 0f, maxLocal),
                0f,
                weight);
        }

        a = MakeCorner(i, wi);
        b = MakeCorner(j, wj);
        c = MakeCorner(k, wk);
        return true;
    }

    private bool TryGetDisplaySurface(
        double wx, double wz,
        [NotNullWhen(true)] out LoadedCell? cell, out float bareHeightMeters,
        out int i00, out int i10, out int i01, out int i11,
        out float w00, out float w10, out float w01, out float w11,
        out bool fromShoreLookup)
    {
        fromShoreLookup = false;
        CellCoord coord = CellCoord.FromWorld(Meter.Create(wx), Meter.Create(wz));
        if (!_loaded.TryGetValue(coord, out cell)
            || cell.GridHeights == null
            || cell.GridCustom1 == null
            || cell.GridUvs2 == null
            || cell.GridNormals == null
            || cell.VSide < 2
            || cell.LodStepM <= 0)
        {
            bareHeightMeters = 0f;
            i00 = i10 = i01 = i11 = 0;
            w00 = w10 = w01 = w11 = 0f;
            return false;
        }

        int gridStep = CellSpanM / (cell.VSide - 1);
        double localX = wx - cell.MinXMeters;
        double localZ = wz - cell.MinZMeters;
        double fx = localX / gridStep;
        double fz = localZ / gridStep;
        int maxCell = cell.VSide - 2;
        int ix0 = Math.Clamp((int)Math.Floor(fx), 0, maxCell);
        int iz0 = Math.Clamp((int)Math.Floor(fz), 0, maxCell);
        float tx = Math.Clamp((float)(fx - ix0), 0.0f, 1.0f);
        float tz = Math.Clamp((float)(fz - iz0), 0.0f, 1.0f);

        i00 = iz0 * cell.VSide + ix0;
        i10 = i00 + 1;
        i01 = (iz0 + 1) * cell.VSide + ix0;
        i11 = i01 + 1;
        float omx = 1.0f - tx;
        float omz = 1.0f - tz;
        w00 = omx * omz;
        w10 = tx * omz;
        w01 = omx * tz;
        w11 = tx * tz;

        float x = (float)localX;
        float z = (float)localZ;
        if (cell.Shore != null && cell.Shore.Sample(x, z, out bareHeightMeters,
                ref i00, ref i10, ref i01, ref i11, ref w00, ref w10, ref w01, ref w11))
        {
            fromShoreLookup = true;
            return true;
        }

        bareHeightMeters = SampleGridTriangleHeight(cell.GridHeights, cell.VSide, 0f, gridStep, x, z);
        return true;
    }

    /// <summary>
    /// Samples bare terrain height, bare unit normal, and per-vertex snow state (CUSTOM1, CUSTOM3.x + canopy shade)
    /// at world (wx, wz), including actual refined bank and transition triangles.
    /// </summary>
    public bool TrySampleCellSnowAndSurface(
        double wx, double wz,
        out float bareHeightMeters,
        out Vector3 bareNormal,
        out float distToWaterM,
        out float treeWellDeficit,
        out float dripBermGain,
        out float emergentDriftMult,
        out float canopyShade)
        => TrySampleCellSnowAndSurface(
            wx, wz,
            out bareHeightMeters, out bareNormal, out distToWaterM,
            out treeWellDeficit, out dripBermGain, out emergentDriftMult,
            out canopyShade, out _);

    public bool TrySampleCellSnowAndSurface(
        double wx, double wz,
        out float bareHeightMeters,
        out Vector3 bareNormal,
        out float distToWaterM,
        out float treeWellDeficit,
        out float dripBermGain,
        out float emergentDriftMult,
        out float canopyShade,
        out float trunkMeltProx)
    {
        if (!TryGetDisplaySurface(
                wx, wz, out LoadedCell? cell, out bareHeightMeters,
                out int i00, out int i10, out int i01, out int i11,
                out float w00, out float w10, out float w01, out float w11,
                out _))
        {
            bareHeightMeters = 0f;
            bareNormal = Vector3.Up;
            distToWaterM = 6.0f;
            treeWellDeficit = 0.0f;
            dripBermGain = 0.0f;
            emergentDriftMult = 1.0f;
            canopyShade = 0.0f;
            trunkMeltProx = 0.0f;
            return false;
        }

        float[] c1 = cell.GridCustom1;
        Vector3[] nrms = cell.GridNormals;
        Vector3 blended = nrms[i00] * w00 + nrms[i10] * w10 + nrms[i01] * w01 + nrms[i11] * w11;
        bareNormal = blended.LengthSquared() > 1e-8f ? blended.Normalized() : Vector3.Up;

        int k00 = i00 * 4;
        int k10 = i10 * 4;
        int k01 = i01 * 4;
        int k11 = i11 * 4;
        distToWaterM = c1[k00 + 0] * w00 + c1[k10 + 0] * w10 + c1[k01 + 0] * w01 + c1[k11 + 0] * w11;
        treeWellDeficit = c1[k00 + 1] * w00 + c1[k10 + 1] * w10 + c1[k01 + 1] * w01 + c1[k11 + 1] * w11;
        dripBermGain = c1[k00 + 2] * w00 + c1[k10 + 2] * w10 + c1[k01 + 2] * w01 + c1[k11 + 2] * w11;
        emergentDriftMult = c1[k00 + 3] * w00 + c1[k10 + 3] * w10 + c1[k01 + 3] * w01 + c1[k11 + 3] * w11;

        float[]? c3 = cell.GridCustom3;
        trunkMeltProx = c3 != null && c3.Length > k11
            ? c3[k00] * w00 + c3[k10] * w10 + c3[k01] * w01 + c3[k11] * w11
            : 0.0f;

        Vector2[] u2 = cell.GridUvs2;
        canopyShade = u2[i00].Y * w00 + u2[i10].Y * w10 + u2[i01].Y * w01 + u2[i11].Y * w11;
        return true;
    }

    /// <summary>
    /// Samples the rendered bare terrain height (m) at world (wx, wz) using the exact
    /// contour-aligned mesh triangle diagonal of the loaded cell height grid.
    /// </summary>
    public bool TrySampleCellBareHeightMeters(double wx, double wz, out float bareHeightMeters)
        => TryGetDisplaySurface(
            wx, wz, out _, out bareHeightMeters,
            out _, out _, out _, out _,
            out _, out _, out _, out _,
            out _);

    // Linear reflectances [D] from the terrain material means, including
    // meadow ribbons and the soil, gravel, and damp-bank texture tints.
    private static Vector3 GroundReflectance(byte surface) => surface switch
    {
        SurfGrass => new Vector3(0.118f, 0.118f, 0.044f),
        SurfDirt => new Vector3(0.093f, 0.063f, 0.042f),
        SurfGravel => new Vector3(0.179f, 0.158f, 0.141f),
        SurfRoad => new Vector3(0.080f, 0.070f, 0.060f),
        SurfSand => new Vector3(0.051f, 0.043f, 0.032f),
        SurfMud => new Vector3(0.032f, 0.020f, 0.006f),
        _ => new Vector3(0.22f, 0.22f, 0.22f), // granite, including exposed snow-bed rock
    };

    // Projected solid angle of a horizontal patch is h^2 dA / (h^2 + r^2)^2.
    // Align probes to odd-meter L3 origins (54 * c - 27) so 1 m and 2 m grids coincide everywhere.
    // Only read resident terrain and published snow; never request a cell.
    internal bool TryGroundReflection(
        TerrainWorld world,
        double xMeters,
        double zMeters,
        Vector3 toSun,
        out Vector3 skyFactor,
        out Vector3 sunFactor)
    {
        skyFactor = sunFactor = Vector3.Zero;
        const int spacingMeters = 2;
        const float heightSq = 2f * 2f;
        // Centered L3 cells start at odd meter coordinates (54 * c - 27), so 2 m LOD vertices sit on odd meters.
        double xBase = Math.Floor((xMeters - 1.0) / spacingMeters) * spacingMeters + 1.0;
        double zBase = Math.Floor((zMeters - 1.0) / spacingMeters) * spacingMeters + 1.0;
        float total = 0f;
        float beamTrans = (float)RockiesWeatherModel.CanopySolarTransmittanceFrac.ToDisplayDouble();
        float snowDepthPerSwe = 1000f / (float)UnifiedWatershedConstants.SnowDensityKgPerM3.KgPerM3().ToDisplayDouble();

        for (int j = -2; j <= 3; j++)
        {
            for (int i = -2; i <= 3; i++)
            {
                double wx = xBase + i * spacingMeters;
                double wz = zBase + j * spacingMeters;
                float dx = (float)(wx - xMeters);
                float dz = (float)(wz - zMeters);
                float rSq = dx * dx + dz * dz;
                if (rSq >= 36f) continue;

                Meter xm = Meter.Create(wx);
                Meter zm = Meter.Create(wz);
                if (!_loaded.TryGetValue(CellCoord.FromWorld(xm, zm), out LoadedCell? cell)
                    || cell.VSide < 2 || cell.GridSurfaces == null)
                {
                    continue;
                }

                int step = CellSpanM / (cell.VSide - 1);
                if (step != 1 && step != 2) continue;
                int ix = Math.Clamp((int)Math.Round(wx - cell.MinXMeters) / step, 0, cell.VSide - 1);
                int iz = Math.Clamp((int)Math.Round(wz - cell.MinZMeters) / step, 0, cell.VSide - 1);
                int k = iz * cell.VSide + ix;
                Vector3 n = cell.GridNormals[k];
                float crown = cell.GridUvs2[k].Y;
                Vector3 albedo = GroundReflectance(cell.GridSurfaces[k]);

                Meter swe = world.Terrain.TrySampleWatershedSnowSweMeters(xm, zm, out Meter published)
                    ? published
                    : world.Weather.SampleSnowSweMeters(
                        world.Terrain.ValleyDatumAslMeters + Meter.Create(cell.GridHeights[k]),
                        Fraction.Of(n.X), Fraction.Of(n.Y), Fraction.Of(n.Z), Fraction.Of(crown));
                // Same local snow toe, density, and slope shedding as the terrain shader.
                float depthMeters = (float)swe.Meters().ToDisplayDouble() * snowDepthPerSwe;
                float snow = GodotMath.SmoothStep01(0.008f, 0.045f, depthMeters)
                    * GodotMath.SmoothStep01(0.56f, 0.74f, n.Y);
                albedo = albedo.Lerp(new Vector3(0.84f, 0.87f, 0.91f), snow);

                float distanceSq = heightSq + rSq;
                float weight = heightSq / (distanceSq * distanceSq)
                    * (1f - GodotMath.SmoothStep01(4f, 6f, MathF.Sqrt(rSq)));
                // Closed-canopy diffuse sky view from the weather snow bands.
                skyFactor += albedo * (weight * 0.5f * (1f + n.Y) * Mathf.Lerp(1f, 0.48f, crown));
                sunFactor += albedo * (weight * MathF.Max(0f, n.Dot(toSun)) * Mathf.Lerp(1f, beamTrans, crown));
                total += weight;
            }
        }

        if (total == 0f) return false;
        skyFactor /= total;
        sunFactor /= total;
        return true;
    }
}
