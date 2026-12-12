using System;
using System.Collections.Generic;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>
/// Stage B channel-regime invariants (watershed-carving-design.md 4A): the bankfull parabolic section conserves its
/// cross-section area on the 2 m grid, the shared finalizer keeps one water stage and wets a cell only where
/// eta &gt; bed inside the channel footprint (no flood-fill of flat benches when a channel is under-incised), and the
/// resulting <c>WaterAt</c> footprint of every stream of the solved fixture basin is bounded by that geometry.
/// </summary>
public sealed class StageBChannelRegimeTests
{
    private static readonly Meter Dx = StageBPhysicsConstants.CellSizeMeters;

    [Theory]
    [InlineData(0.8)]
    [InlineData(2.7)]
    [InlineData(7.1)]
    [InlineData(12.0)]
    public void CellMeanBankfullDepth_SummedAcrossTheSection_ConservesParabolaArea(double widthM)
    {
        Meter width = Meter.Create(widthM);
        Meter centerDepth = Meter.Create(0.6);
        double areaOnGrid = 0.0;
        for (int k = -12; k <= 12; k++)
        {
            Meter d = HydrologyField.CellMeanBankfullDepth(width, centerDepth, Dx, Dx * Fraction.Of(k));
            areaOnGrid += d.Meters().ToDisplayDouble() * Dx.Meters().ToDisplayDouble();
        }

        double parabolaArea = 2.0 / 3.0 * widthM * 0.6;
        Assert.Equal(parabolaArea, areaOnGrid, 9);
    }

    /// <summary>
    /// A 1 m3/s bankfull channel on a 2 % valley, carved (a) to its bankfull conveyance section and (b) far too shallow,
    /// run through the real finalizer: water must stay on the channel footprint in both cases, with a single stage.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.15)]
    public void Finalizer_WetCellsAreEtaAboveBedInsideChannelFootprint_EvenWhenChannelIsUnderIncised(double carveScale)
    {
        const int w = 64;
        const int h = 100;
        const double valleySlope = 0.02;
        const double bankfullQ = 1.0;
        TerrainField terrain = TestTerrainCache.CreateFastStageA();
        Meter dx = Dx;
        double dxM = dx.Meters().ToDisplayDouble();

        // Bankfull section solved exactly as the finalizer / shader solve it.
        HydrologyField.SolveOpenChannelHydraulics(
            DischargeM3PerSec.M3PerSec(Fraction.Of(bankfullQ)),
            ChannelSlope.Ratio(Fraction.Of(valleySlope)),
            out Meter secWidth, out _, out Meter secCenter, out _, out _, out _);

        int channelX = w / 2;
        var inBasin = new bool[w * h];
        var surf = new Meter[w * h];
        var tread = new Meter[w * h];
        var regolith = new Meter[w * h];
        var bedrock = new Meter[w * h];
        var d50 = new Meter[w * h];
        var erod = new Fraction[w * h];
        var fracW = new Fraction[w * h];
        var bankfullQArr = new DischargeM3PerSec[w * h];
        for (int gz = 0; gz < h; gz++)
        {
            for (int gx = 0; gx < w; gx++)
            {
                int i = gz * w + gx;
                inBasin[i] = gx >= 1 && gx < w - 1 && gz >= 1 && gz < h - 1;
                Meter t = Meter.Create(300.0 - valleySlope * gz * dxM);
                tread[i] = t;
                Meter r = Meter.Create(Math.Abs(gx - channelX) * dxM);
                Meter carve = HydrologyField.CellMeanBankfullDepth(secWidth, secCenter, dx, r) * Fraction.Of(carveScale);
                surf[i] = t - carve;
                regolith[i] = Meter.Create(1.0);
                bedrock[i] = surf[i] - regolith[i];
                d50[i] = Meter.Create(0.02);
                erod[i] = Fraction.One;
                fracW[i] = Fraction.Zero;
            }
        }

        UnifiedSubBasinId upstream = UnifiedSubBasinId.FromRaw(7L);
        UnifiedSubBasinId self = UnifiedSubBasinId.FromRaw(9L);
        var basin = new UnifiedSubBasinDescriptor(
            self, UnifiedSubBasinId.None,
            Meter.Create(0.0), Meter.Create(0.0), w, h, dx,
            AreaM2.SquareMeters(w * h * dxM * dxM), AreaM2.SquareMeters(w * h * dxM * dxM),
            inBasinCellCount: (w - 2) * (h - 2),
            pourPointCellX: channelX, pourPointCellZ: h - 3,
            minElevAslMeters: Meter.Create(2700.0), maxElevAslMeters: Meter.Create(2700.0), pourPointElevAslMeters: Meter.Create(2700.0),
            upstreamSubBasinIds: new[] { upstream },
            upstreamEntryCells: new[] { new UnifiedUpstreamEntryCell(channelX, 4, upstream) });
        var input = new StageBSubBasinInput(
            basin, terrain.VoronoiTerrain, terrain.Geology, terrain.ValleyDatumAslMeters,
            new Dictionary<UnifiedSubBasinId, DischargeM3PerSec>
            {
                [upstream] = DischargeM3PerSec.M3PerSec(Fraction.Of(bankfullQ)),
            });

        StageBSubBasinOutput o = StageBSubBasinSolver.FinalizeFromSolvedFields(
            input, surf, regolith, bedrock, d50, erod, fracW, bankfullQArr, tread, inBasin);

        int sectionsChecked = 0;
        double cellHalfDiag = dxM * Math.Sqrt(2.0) * 0.5;
        for (int gz = 24; gz < h - 12; gz++)
        {
            // The D8 thalweg of this row (the carved channel, possibly shifted one cell by Priority-Flood flats).
            int thalwegX = -1;
            for (int gx = 2; gx < w - 2; gx++)
                if (o.IsThalweg[gz * w + gx] && Math.Abs(gx - channelX) <= 2) { thalwegX = gx; break; }
            Assert.True(thalwegX >= 0, $"row {gz}: no thalweg near the carved channel");

            double baseQ = o.BaseDischargeM3PerSec[gz * w + thalwegX].CubicMetersPerSec().ToDisplayDouble();
            double baseWidth = StageBPhysicsConstants.HeyThorneWidthCoeff.ToDisplayDouble() * Math.Sqrt(baseQ);
            double reach = baseWidth * 0.5 + cellHalfDiag;

            double stageMin = double.MaxValue, stageMax = double.MinValue;
            int wetCells = 0;
            for (int gx = 1; gx < w - 1; gx++)
            {
                int i = gz * w + gx;
                if (o.IsStandingPond[i]) continue;
                double depth = o.WaterDepthMeters[i].Meters().ToDisplayDouble();
                if (depth <= 0.0) continue;
                wetCells++;

                double eta = (o.SurfaceElevLocalMeters[i] + o.WaterDepthMeters[i]).Meters().ToDisplayDouble();
                Assert.True(eta > o.SurfaceElevLocalMeters[i].Meters().ToDisplayDouble(), "wet cell must have eta above its bed");
                stageMin = Math.Min(stageMin, eta);
                stageMax = Math.Max(stageMax, eta);

                // Footprint: centre within b + dx*sqrt(2)/2 of the (row-local) channel axis cell.
                double lateral = Math.Abs(gx - thalwegX) * dxM;
                Assert.True(lateral <= reach + dxM, $"row {gz}: wet cell {lateral:F1} m from the thalweg exceeds footprint {reach:F2} m (carveScale {carveScale})");
            }

            Assert.InRange(wetCells, 1, 3);
            // One continuous stage across the section (valley slope can shift it by at most the row-to-row drop).
            Assert.True(stageMax - stageMin <= valleySlope * dxM * 2.0 + 1e-6,
                $"row {gz}: stage spread {stageMax - stageMin:F3} m across the section");
            sectionsChecked++;
        }

        Assert.True(sectionsChecked > 50);
    }

    /// <summary>
    /// Coupled with the cached solved fixture basin: for every sampled stream reach, every <c>WaterAt</c> wet sample has
    /// stage at or above the bed at that point, and lies within the channel half-width plus two grid cells of the
    /// nearest stream (no flood-filled bench).
    /// </summary>
    [Fact]
    public void WaterAt_AcrossFixtureStreams_IsWetOnlyWhereEtaExceedsBedAndStaysNearTheChannel()
    {
        TerrainField terrain = TestTerrainCache.CreateWithCachedStageB();
        IReadOnlyList<(Meter XMeters, Meter ZMeters)> centers = TestTerrainCache.SampleOriginBasinStreamCenterlines(terrain);
        Assert.NotEmpty(centers);

        int stride = Math.Max(1, centers.Count / 10);
        int wetSamples = 0;
        int reaches = 0;
        double dxM = Dx.Meters().ToDisplayDouble();
        for (int ci = 0; ci < centers.Count && reaches < 10; ci += stride)
        {
            reaches++;
            (Meter cx, Meter cz) = centers[ci];
            for (int oz = -16; oz <= 16; oz++)
            {
                for (int ox = -16; ox <= 16; ox++)
                {
                    Meter x = cx + Meter.Create(ox * 0.5);
                    Meter z = cz + Meter.Create(oz * 0.5);
                    WaterSample ws = terrain.WaterAt(x, z);
                    if (!ws.IsSubmerged) continue;
                    wetSamples++;

                    Meter bed = terrain.ElevationAt(x, z);
                    Assert.True(ws.WaterSurfaceMeters >= bed - Meter.Create(1e-6),
                        $"wet sample at ({x}, {z}) has stage {ws.WaterSurfaceMeters} below bed {bed}");

                    NearestStreamSample nearest = terrain.Hydrology.FindNearestStream(x, z, Meter.Create(40.0));
                    Assert.True(nearest.Found, $"wet sample at ({x}, {z}) has no stream within 40 m");
                    double reach = nearest.ChannelWidthMeters.Meters().ToDisplayDouble() * 0.5 + 2.0 * dxM;
                    Assert.True(nearest.DistanceMeters.Meters().ToDisplayDouble() <= reach,
                        $"wet sample at ({x}, {z}) is {nearest.DistanceMeters} from the nearest stream (> {reach:F1} m)");
                }
            }
        }

        Assert.True(wetSamples > 0, "expected the fixture streams to carry water");
    }
}
