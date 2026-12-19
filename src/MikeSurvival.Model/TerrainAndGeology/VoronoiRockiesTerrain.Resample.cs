using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

public sealed partial class VoronoiRockiesTerrain
{
    // --- L3 -> L2 Hermite Voronoi Mesh Resampling ---

    private readonly struct VoronoiMeshView
    {
        public readonly int GridW;
        public readonly int GridH;
        public readonly Fraction[] NodeX;
        public readonly Fraction[] NodeZ;
        public readonly Fraction[] ElevM;
        public readonly Fraction[] GradX;
        public readonly Fraction[] GradZ;
        public readonly Fraction[] DrainAreaM2;
        public readonly Fraction[] DischargeM3s;
        public readonly Fraction[] TarnDepthM;
        public readonly Fraction[] TarnSurfaceAslM;
        public readonly int[] TriV0;
        public readonly int[] TriV1;
        public readonly int[] TriV2;

        public VoronoiMeshView(
            int gridW, int gridH,
            Fraction[] nodeX, Fraction[] nodeZ, Fraction[] elevM, Fraction[] gradX, Fraction[] gradZ,
            Fraction[] drainAreaM2, Fraction[] dischargeM3s, Fraction[] tarnDepthM, Fraction[] tarnSurfaceAslM,
            int[] triV0, int[] triV1, int[] triV2)
        {
            GridW = gridW;
            GridH = gridH;
            NodeX = nodeX;
            NodeZ = nodeZ;
            ElevM = elevM;
            GradX = gradX;
            GradZ = gradZ;
            DrainAreaM2 = drainAreaM2;
            DischargeM3s = dischargeM3s;
            TarnDepthM = tarnDepthM;
            TarnSurfaceAslM = tarnSurfaceAslM;
            TriV0 = triV0;
            TriV1 = triV1;
            TriV2 = triV2;
        }
    }

    private void ResampleWindowOntoL2Pages(
        long winMinIx, long winMinIz,
        long l2MinX, long l2MaxX, long l2MinZ, long l2MaxZ,
        bool[] nowFrozen,
        in VoronoiMeshView mesh)
    {
        if (l2MinX > l2MaxX || l2MinZ > l2MaxZ) return;

        int gridW = mesh.GridW;
        int gridH = mesh.GridH;

        // Build 2D prefix sum of nowFrozen so checking all 6x6 = 36 L3 stencil nodes is O(1).
        int pW = gridW + 1;
        var prefix = new int[pW * (gridH + 1)];
        for (int iz = 0; iz < gridH; iz++)
        {
            int srcRow = iz * gridW;
            int curRow = (iz + 1) * pW;
            int prevRow = iz * pW;
            int rowSum = 0;
            for (int ix = 0; ix < gridW; ix++)
            {
                if (nowFrozen[srcRow + ix]) rowSum++;
                prefix[curRow + ix + 1] = prefix[prevRow + ix + 1] + rowSum;
            }
        }

        long minPageX = WorldGrid.FloorDiv(l2MinX, L2PageSide);
        long maxPageX = WorldGrid.FloorDiv(l2MaxX, L2PageSide);
        long minPageZ = WorldGrid.FloorDiv(l2MinZ, L2PageSide);
        long maxPageZ = WorldGrid.FloorDiv(l2MaxZ, L2PageSide);

        var workPages = new List<(long PageX, long PageZ, L2Page? Existing)>(
            (int)((maxPageX - minPageX + 1L) * (maxPageZ - minPageZ + 1L)));

        for (long pageZ = minPageZ; pageZ <= maxPageZ; pageZ++)
        {
            for (long pageX = minPageX; pageX <= maxPageX; pageX++)
            {
                if (_l2Pages.TryGetValue((pageX, pageZ), out L2Page? existing))
                {
                    if (!existing.IsFull)
                        workPages.Add((pageX, pageZ, existing));
                }
                else
                {
                    workPages.Add((pageX, pageZ, null));
                }
            }
        }

        if (workPages.Count == 0) return;

        Fraction resampleSpacing = ResampleGridSpacingMeters.Meters();
        var createdPages = new L2Page?[workPages.Count];
        VoronoiMeshView localMesh = mesh;

        Parallel.For(0, workPages.Count, wi =>
        {
            (long pageX, long pageZ, L2Page? page) = workPages[wi];
            bool isNew = page == null;
            long baseX = pageX * L2PageSide;
            long baseZ = pageZ * L2PageSide;
            int lx0 = l2MinX > baseX ? (int)(l2MinX - baseX) : 0;
            int lx1 = l2MaxX < baseX + L2PageSide - 1L ? (int)(l2MaxX - baseX) : L2PageSide - 1;
            int lz0 = l2MinZ > baseZ ? (int)(l2MinZ - baseZ) : 0;
            int lz1 = l2MaxZ < baseZ + L2PageSide - 1L ? (int)(l2MaxZ - baseZ) : L2PageSide - 1;

            int added = 0;
            for (int localL2Z = lz0; localL2Z <= lz1; localL2Z++)
            {
                long worldL2Z = baseZ + localL2Z;
                int baseQz = (int)(WorldGrid.FloorDiv(worldL2Z, L2PerL3Axis) - winMinIz);
                if (baseQz < 2 || baseQz > gridH - 4) continue;

                Fraction pz = Fraction.Of(worldL2Z) * resampleSpacing;
                int pz0 = (baseQz - 2) * pW;
                int pz1 = (baseQz + 4) * pW;
                int pRow = localL2Z * L2PageSide;

                for (int localL2X = lx0; localL2X <= lx1; localL2X++)
                {
                    int idx = pRow + localL2X;
                    if (page != null && page.HasSample[idx]) continue;

                    long worldL2X = baseX + localL2X;
                    int baseQx = (int)(WorldGrid.FloorDiv(worldL2X, L2PerL3Axis) - winMinIx);
                    if (baseQx < 2 || baseQx > gridW - 4) continue;

                    // Require all 6x6 = 36 L3 vertices + 1-ring around this L2 sample to be permanently frozen.
                    int x0 = baseQx - 2;
                    int x1 = baseQx + 4;
                    int frozen36 = prefix[pz1 + x1] - prefix[pz0 + x1] - prefix[pz1 + x0] + prefix[pz0 + x0];
                    if (frozen36 != 36) continue;

                    // Lazily allocate a new L2Page only once at least one fully frozen sample lands in it.
                    page ??= new L2Page(pageX, pageZ);

                    Fraction px = Fraction.Of(worldL2X) * resampleSpacing;
                    SampleVoronoiMeshPoint(
                        in localMesh, baseQx, baseQz, px, pz,
                        out Meter hOut, out AreaM2 aOut, out DischargeM3PerSec qOut,
                        out Meter tdOut, out Meter tsOut);

                    page.ElevationAslMeters[idx] = hOut;
                    page.DrainageAreaM2[idx] = aOut;
                    page.DischargeM3PerSec[idx] = qOut;
                    page.TarnDepthMeters[idx] = tdOut;
                    page.TarnSurfaceAslMeters[idx] = tsOut;
                    Volatile.Write(ref page.HasSample[idx], true);
                    added++;
                }
            }

            if (added > 0 && page != null)
            {
                Volatile.Write(ref page.SampleCount, page.SampleCount + added);
                if (isNew)
                    createdPages[wi] = page;
            }
        });

        // Publish brand-new L2 pages only after all their fields & SampleCount are populated.
        for (int wi = 0; wi < createdPages.Length; wi++)
        {
            if (createdPages[wi] is { } page)
                _l2Pages.TryAdd((page.Px, page.Pz), page);
        }
    }

    private static void SampleVoronoiMeshPoint(
        in VoronoiMeshView mesh, int baseQx, int baseQz, Fraction px, Fraction pz,
        out Meter hOut, out AreaM2 aOut, out DischargeM3PerSec qOut, out Meter tdOut, out Meter tsOut)
    {
        if (TrySampleVoronoiQuad(in mesh, baseQx, baseQz, px, pz, out hOut, out aOut, out qOut, out tdOut, out tsOut))
            return;

        for (int dz = -1; dz <= 1; dz++)
        {
            int qz = baseQz + dz;
            if ((uint)qz >= (uint)(mesh.GridH - 1)) continue;
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dz == 0) continue;
                int qx = baseQx + dx;
                if ((uint)qx >= (uint)(mesh.GridW - 1)) continue;
                if (TrySampleVoronoiQuad(in mesh, qx, qz, px, pz, out hOut, out aOut, out qOut, out tdOut, out tsOut))
                    return;
            }
        }

        int fallbackIdx = baseQz * mesh.GridW + baseQx;
        hOut = Meter.Meters(mesh.ElevM[fallbackIdx]);
        aOut = AreaM2.SquareMeters(Fraction.Max(F0, mesh.DrainAreaM2[fallbackIdx]));
        qOut = DischargeM3PerSec.M3PerSec(Fraction.Max(F0, mesh.DischargeM3s[fallbackIdx]));
        tdOut = Meter.Meters(Fraction.Max(F0, mesh.TarnDepthM[fallbackIdx]));
        tsOut = Meter.Meters(mesh.TarnSurfaceAslM[fallbackIdx]);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySampleVoronoiQuad(
        in VoronoiMeshView mesh, int qx, int qz, Fraction px, Fraction pz,
        out Meter hOut, out AreaM2 aOut, out DischargeM3PerSec qOut, out Meter tdOut, out Meter tsOut)
    {
        int triBase = (qz * (mesh.GridW - 1) + qx) * 2;
        if (TrySampleVoronoiTriangle(in mesh, triBase, px, pz, out hOut, out aOut, out qOut, out tdOut, out tsOut))
            return true;
        return TrySampleVoronoiTriangle(in mesh, triBase + 1, px, pz, out hOut, out aOut, out qOut, out tdOut, out tsOut);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TrySampleVoronoiTriangle(
        in VoronoiMeshView mesh, int triIdx, Fraction px, Fraction pz,
        out Meter hOut, out AreaM2 aOut, out DischargeM3PerSec qOut, out Meter tdOut, out Meter tsOut)
    {
        int v0 = mesh.TriV0[triIdx], v1 = mesh.TriV1[triIdx], v2 = mesh.TriV2[triIdx];
        Fraction x0 = mesh.NodeX[v0], z0 = mesh.NodeZ[v0];
        Fraction x1 = mesh.NodeX[v1], z1 = mesh.NodeZ[v1];
        Fraction x2 = mesh.NodeX[v2], z2 = mesh.NodeZ[v2];

        Fraction det = (z1 - z2) * (x0 - x2) + (x2 - x1) * (z0 - z2);
        if (det.Abs() < TinyEps)
        {
            hOut = tdOut = tsOut = Meter.Zero;
            aOut = AreaM2.Zero;
            qOut = DischargeM3PerSec.Zero;
            return false;
        }

        Fraction invDet = F1 / det;
        Fraction w0 = ((z1 - z2) * (px - x2) + (x2 - x1) * (pz - z2)) * invDet;
        if (w0 < NegBaryEps) { hOut = tdOut = tsOut = Meter.Zero; aOut = AreaM2.Zero; qOut = DischargeM3PerSec.Zero; return false; }
        Fraction w1 = ((z2 - z0) * (px - x2) + (x0 - x2) * (pz - z2)) * invDet;
        if (w1 < NegBaryEps) { hOut = tdOut = tsOut = Meter.Zero; aOut = AreaM2.Zero; qOut = DischargeM3PerSec.Zero; return false; }
        Fraction w2 = F1 - w0 - w1;
        if (w2 < NegBaryEps) { hOut = tdOut = tsOut = Meter.Zero; aOut = AreaM2.Zero; qOut = DischargeM3PerSec.Zero; return false; }

        if (w0 < F0) w0 = F0;
        if (w1 < F0) w1 = F0;
        if (w2 < F0) w2 = F0;
        Fraction wSum = w0 + w1 + w2;
        if (wSum > F0) { w0 /= wSum; w1 /= wSum; w2 /= wSum; }

        Fraction h0 = mesh.ElevM[v0], h1 = mesh.ElevM[v1], h2 = mesh.ElevM[v2];
        Fraction hSmooth = w0 * h0 + w1 * h1 + w2 * h2
            + EdgeHermiteTerm(w0, w1, x0, z0, h0, mesh.GradX[v0], mesh.GradZ[v0], x1, z1, h1, mesh.GradX[v1], mesh.GradZ[v1])
            + EdgeHermiteTerm(w1, w2, x1, z1, h1, mesh.GradX[v1], mesh.GradZ[v1], x2, z2, h2, mesh.GradX[v2], mesh.GradZ[v2])
            + EdgeHermiteTerm(w2, w0, x2, z2, h2, mesh.GradX[v2], mesh.GradZ[v2], x0, z0, h0, mesh.GradX[v0], mesh.GradZ[v0]);

        Fraction minH = Fraction.Min(h0, Fraction.Min(h1, h2));
        Fraction maxH = Fraction.Max(h0, Fraction.Max(h1, h2));
        Fraction clampedH = hSmooth.LimitTo(minH - F2, maxH + F2);
        hOut = Meter.Meters(clampedH);
        aOut = AreaM2.SquareMeters(Fraction.Max(F0, w0 * mesh.DrainAreaM2[v0] + w1 * mesh.DrainAreaM2[v1] + w2 * mesh.DrainAreaM2[v2]));
        qOut = DischargeM3PerSec.M3PerSec(Fraction.Max(F0, w0 * mesh.DischargeM3s[v0] + w1 * mesh.DischargeM3s[v1] + w2 * mesh.DischargeM3s[v2]));

        Fraction td = w0 * mesh.TarnDepthM[v0] + w1 * mesh.TarnDepthM[v1] + w2 * mesh.TarnDepthM[v2];
        Fraction minSupportF = TarnSupportThresholdMeters.Meters();
        if (td > minSupportF)
        {
            Fraction sSurf = F0, sW = F0;
            Fraction minWetF = TarnSupportWeightMinMeters.Meters();
            if (mesh.TarnDepthM[v0] > minWetF) { sSurf += w0 * mesh.TarnSurfaceAslM[v0]; sW += w0; }
            if (mesh.TarnDepthM[v1] > minWetF) { sSurf += w1 * mesh.TarnSurfaceAslM[v1]; sW += w1; }
            if (mesh.TarnDepthM[v2] > minWetF) { sSurf += w2 * mesh.TarnSurfaceAslM[v2]; sW += w2; }
            tdOut = Meter.Meters(td);
            tsOut = sW > F1e_4 ? Meter.Meters(sSurf / sW) : hOut;
        }
        else
        {
            tdOut = Meter.Zero;
            tsOut = hOut;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Fraction EdgeHermiteTerm(
        Fraction wi, Fraction wj,
        Fraction xi, Fraction zi, Fraction hi, Fraction gxi, Fraction gzi,
        Fraction xj, Fraction zj, Fraction hj, Fraction gxj, Fraction gzj)
    {
        Fraction prod = wi * wj;
        if (prod <= F1e_8) return F0;

        Fraction dx = xj - xi;
        Fraction dz = zj - zi;
        Fraction dh = hj - hi;
        Fraction maxTan = dh.Abs() * F1_65 + F1;
        Fraction ti = (gxi * dx + gzi * dz).LimitTo(-maxTan, maxTan);
        Fraction tj = (gxj * dx + gzj * dz).LimitTo(-maxTan, maxTan);
        // Suppress tangent smoothing on a daylighted alpine rock face. Shared
        // edges use the same two vertices regardless of triangle orientation.
        Fraction alpine = ModelMath.SmoothStep(
            GeologyConstants.FrostCrackLowAslMeters.Meters(),
            GeologyConstants.FrostCrackPeakAslMeters.Meters(),
            (hi + hj) * F0_5);
        Fraction smooth = F1;
        if (alpine > F0)
        {
            Fraction grade = dh.Abs() / (dx * dx + dz * dz).Sqrt();
            smooth -= alpine * ModelMath.SmoothStep(F0_35, Fraction.Of(0.70), grade);
        }
        return prod * F0_65 * smooth * (wi * (ti - dh) + wj * (dh - tj));
    }
}
