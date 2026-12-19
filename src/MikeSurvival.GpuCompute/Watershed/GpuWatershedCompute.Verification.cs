using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    /// <summary>
    /// Direct GPU mass-conservation &amp; physical-invariant self-test (no CPU reference solver).
    /// Verifies relative volumetric mass error &lt; 1e-5 and finite non-negative states.
    /// </summary>
    /// <remarks>Destructive: clears and replaces all currently resident watersheds on this instance.</remarks>
    public GpuInvariantResult VerifyGpuMassConservation()
    {
        const int w = 128, h = 128;
        const float dx = 2.0f;
        const float precipRateMps = 12.0f / 3600000.0f;
        var cells = new UnifiedCell2mStatic[w * h];
        var initDyn = new UnifiedCell2mDynamic[w * h];
        int pourX = w / 2, pourZ = h - 3;

        for (int z = 0; z < h; z++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = z * w + x;
                bool inBasin = x >= 2 && x < w - 2 && z >= 2 && z < h - 2;
                float cx = (x - w * 0.5f) * dx;
                float elev = 2850.0f - z * 0.35f + MathF.Abs(cx) * 0.14f;
                float dxp = (x - w * 0.5f) * dx, dzp = (z - 48) * dx;
                float rp = MathF.Sqrt(dxp * dxp + dzp * dzp);
                if (rp < 16f)
                    elev -= 1.8f * (1f - rp / 16f);

                bool bareRock = x < 28 && z < 60;
                float reg = bareRock ? 0.0f : (0.95f - 0.55f * (z / (float)h));
                float nx = cx >= 0 ? -0.14f : 0.14f;
                float nz = 0.17f;
                float ny = MathF.Sqrt(MathF.Max(1f - nx * nx - nz * nz, 0.01f));
                cells[idx] = new UnifiedCell2mStatic(
                    Meter.Create(elev),
                    Meter.Create(reg),
                    Fraction.Of(nx), Fraction.Of(ny), Fraction.Of(nz),
                    Fraction.Of(bareRock ? 0.0 : 0.45),
                    Fraction.Of(0.72),
                    LeafAreaIndex.Of(Fraction.Of(bareRock ? 0.0 : 3.8)),
                    Meter.Create(1.2),
                    inBasin,
                    Meter.Create(0.008));

                double cap = reg * UnifiedWatershedConstants.ThetaEFrac.ToDisplayDouble();
                bool inChan = Math.Abs(x - w / 2) <= 2 && z >= 20 && inBasin;
                initDyn[idx] = new UnifiedCell2mDynamic(
                    Meter.Create(z < 40 && inBasin ? 0.35 : 0.0),
                    Meter.Create(inBasin ? cap * (z < 55 ? 0.88 : 0.42) : 0.0),
                    Meter.Create(inChan ? 0.22 : 0.0),
                    Meter.Create(0.01),
                    UnitDischargeM2PerSec.Zero,
                    UnitDischargeM2PerSec.Zero,
                    Meter.Zero,
                    Meter.Zero);
            }
        }

        var desc = new UnifiedSubBasinDescriptor(
            UnifiedSubBasinId.FromPourPoint(1L, 1L),
            new UnifiedSubBasinGridBounds(Meter.Zero, Meter.Zero, w, h, UnifiedWatershedConstants.CellSizeMeters),
            AreaM2.SquareMeters((w - 4) * (h - 4) * 4.0),
            (long)(w - 4) * (h - 4),
            pourX,
            pourZ,
            Meter.Create(2800.0),
            Meter.Create(2900.0),
            Meter.Create(2805.0),
            Array.Empty<UnifiedOutletFace>());
        var staticGrid = new UnifiedBasinStaticGrid(desc, cells);

        (GpuDynCell[] gpuOut, GpuStaticCell[] cpuStaticsSnap) = RunOnGpuThread(() =>
        {
            ResidentSubBasin b = LoadSubBasinOnWorker(staticGrid, initDyn, makePrimary: true, clearOthers: true);
            GpuVertParams vp = BuildConstantVertParams(
                w, h, 60.0f,
                precipRateMps: precipRateMps,
                tempRefC: 8.5f,
                refElevAslMeters: 2800.0f,
                solarWm2: 620.0f,
                sunDirX: 0.35f,
                sunDirY: 0.80f,
                sunDirZ: 0.48f,
                windMps: 4.5f,
                vpdKpa: 0.85f,
                climateModeFlags: 0u,
                inBasinTileCount: b.InBasinTileCount);
            byte[] vpBytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref vp, 1)).ToArray();
            GpuStaticCell[] staticsSnap = (GpuStaticCell[])b.CpuStatics.Clone();
            AdvanceCoupledMinute(b, vpBytes, UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute, null);
            GpuDynCell[] outCells = ReadDynamic(b);
            return (outCells, staticsSnap);
        });

        bool allFinite = true;
        double initVol = 0.0, finalVol = 0.0, inRain = 0.0;
        for (int i = 0; i < w * h; i++)
        {
            if ((cpuStaticsSnap[i].PackedBioFlags & InBasinFlagBit) != 0u)
            {
                if (!float.IsFinite(gpuOut[i].SnowWaterEquivMeters) || gpuOut[i].SnowWaterEquivMeters < 0f
                    || !float.IsFinite(gpuOut[i].SoilWater) || gpuOut[i].SoilWater < 0f
                    || !float.IsFinite(gpuOut[i].CanopyStore) || gpuOut[i].CanopyStore < 0f
                    || !float.IsFinite(gpuOut[i].SurfaceDepth) || gpuOut[i].SurfaceDepth < 0f)
                {
                    allFinite = false;
                }
                initVol += (initDyn[i].SnowWaterEquivalentMeters.Meters().ToDisplayDouble()
                          + initDyn[i].SoilWaterMeters.Meters().ToDisplayDouble()
                          + initDyn[i].SurfaceDepthMeters.Meters().ToDisplayDouble()) * 4.0;
                inRain += (double)precipRateMps * 60.0 * 4.0;
                finalVol += ((double)gpuOut[i].SnowWaterEquivMeters + gpuOut[i].SoilWater
                           + gpuOut[i].SurfaceDepth + gpuOut[i].CanopyStore + gpuOut[i].LossAccum) * 4.0;
            }
        }
        double relMassErr = Math.Abs(finalVol - (initVol + inRain)) / Math.Max(initVol + inRain, 1e-9);
        bool passed = allFinite && relMassErr < 1e-5;

        return new GpuInvariantResult
        {
            Passed = passed,
            RelMassErr = relMassErr,
            Summary = $"GPU Watershed Mass Conservation={(passed ? "PASS" : "FAIL")} relMassErr={relMassErr:E2}",
        };
    }

    /// <summary>
    /// Verifies multi-watershed ridgeline clipmap compositing across two adjacent synthetic watersheds
    /// meeting at X = 256 m.
    /// </summary>
    /// <remarks>Destructive: clears and replaces all currently resident watersheds on this instance.</remarks>
    public bool VerifyMultiSubBasinRidgelineClipmap(out int compositedBasins, out int westNonZeroTexels, out int eastNonZeroTexels)
    {
        const int w = 128, h = 128; // 256 m x 256 m each
        const float dx = 2.0f;

        static UnifiedBasinStaticGrid MakeSideBasin(long idRaw, double originX, out UnifiedCell2mDynamic[] initDyn)
        {
            var cells = new UnifiedCell2mStatic[w * h];
            initDyn = new UnifiedCell2mDynamic[w * h];
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = z * w + x;
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Create(2950.0 - z * 0.25),
                        Meter.Create(0.65),
                        Fraction.Zero, Fraction.One, Fraction.Zero,
                        Fraction.Of(0.2), Fraction.Of(0.8),
                        LeafAreaIndex.Of(Fraction.Of(2.0)), Meter.Create(0.8),
                        inBasin: true,
                        Meter.Create(0.008));
                    initDyn[idx] = new UnifiedCell2mDynamic(
                        Meter.Create(0.25),
                        Meter.Create(0.18),
                        Meter.Create(Math.Abs(x - w / 2) <= 3 ? 0.30 : 0.0),
                        Meter.Create(0.01),
                        UnitDischargeM2PerSec.Zero,
                        UnitDischargeM2PerSec.Zero,
                        Meter.Zero,
                        Meter.Zero);
                }
            }
            var desc = new UnifiedSubBasinDescriptor(
                UnifiedSubBasinId.FromPourPoint(idRaw, 1L),
                new UnifiedSubBasinGridBounds(Meter.Create(originX), Meter.Zero, w, h, UnifiedWatershedConstants.CellSizeMeters),
                AreaM2.SquareMeters(w * h * 4.0),
                w * h,
                w / 2,
                h - 2,
                Meter.Create(2900.0),
                Meter.Create(2960.0),
                Meter.Create(2910.0),
                Array.Empty<UnifiedOutletFace>());
            return new UnifiedBasinStaticGrid(desc, cells);
        }

        UnifiedBasinStaticGrid westGrid = MakeSideBasin(101L, 0.0, out UnifiedCell2mDynamic[] westDyn);
        UnifiedBasinStaticGrid eastGrid = MakeSideBasin(102L, w * dx, out UnifiedCell2mDynamic[] eastDyn);

        LiveClipmapSnapshot snap = RunOnGpuThread(() =>
        {
            LoadSubBasinOnWorker(westGrid, westDyn, makePrimary: true, clearOthers: true);
            LoadSubBasinOnWorker(eastGrid, eastDyn, makePrimary: false, clearOthers: false);
            return PackCompositedClipmapOnWorker(
                centerWorldXMeters: w * dx,
                centerWorldZMeters: h * dx * 0.5,
                interpAlpha: 1.0f,
                lastTickMs: 0.0);
        });

        compositedBasins = snap.CompositedBasinCount;
        ReadOnlySpan<ushort> halfs = MemoryMarshal.Cast<byte, ushort>(snap.Rgba16fBytes.AsSpan());
        int westWet = 0, eastWet = 0;
        for (int cy = 0; cy < ClipmapSizePx; cy++)
        {
            for (int cx = 0; cx < ClipmapSizePx; cx++)
            {
                int p = (cy * ClipmapSizePx + cx) * 4;
                float snowM = (float)BitConverter.UInt16BitsToHalf(halfs[p + 0]);
                float waterM = (float)BitConverter.UInt16BitsToHalf(halfs[p + 2]);
                if (snowM > 0.05f && waterM > 0.05f)
                {
                    if (cx < ClipmapSizePx / 2) westWet++;
                    else eastWet++;
                }
            }
        }
        westNonZeroTexels = westWet;
        eastNonZeroTexels = eastWet;
        return compositedBasins == 2 && westWet > 100 && eastWet > 100;
    }
}
