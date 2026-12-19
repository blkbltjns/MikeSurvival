using MikeSurvival.GpuCompute;
using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class NaturalBedloadTests(ITestOutputHelper output)
{
    private const int Width = 64;
    private const double AlluviumDepthMeters = 0.25;

    private sealed record ReachFixture(
        UnifiedBasinStaticGrid Grid,
        UnifiedCell2mDynamic[] InitialWater);

    private static ReachFixture CreateAlluvialReachFixture()
    {
        UnifiedSubBasinDescriptor descriptor = WatershedExperiment.CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(1, 1),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: Width,
            gridHeight: Width,
            minElevAslMeters: Meter.Create(2846),
            maxElevAslMeters: Meter.Create(2850),
            pourPointElevAslMeters: Meter.Create(2850),
            pourPointCellX: 60,
            pourPointCellZ: 60);
        UnifiedCell2mStatic[] cells = Enumerable.Repeat(
            WatershedExperiment.Bed(2850, regolithDepthMeters: 0, d50Meters: 0.0021),
            Width * Width).ToArray();
        var water = new UnifiedCell2mDynamic[cells.Length];

        // Separate, closed 104 m reaches share the same sediment and water
        // stock. A 1% gradient only in the first reach supplies energy.
        foreach (int row in new[] { 12, 42 })
        {
            for (int x = 6; x < 58; ++x)
            {
                int i = row * Width + x;
                cells[i] = WatershedExperiment.Bed(
                    row == 12 ? 2848 - 0.02 * (x - 6) : 2847,
                    regolithDepthMeters: AlluviumDepthMeters,
                    d50Meters: 0.0021);
                water[i] = WatershedExperiment.Store(surfaceDepthMeters: 0.30);
            }
        }

        return new ReachFixture(new UnifiedBasinStaticGrid(descriptor, cells), water);
    }

    [Fact]
    public void UneditedAlluvialReach_TransfersOnlyAvailableMaterialAndPreservesSolidsAcrossTiles()
    {
        ReachFixture fixture = CreateAlluvialReachFixture();
        UnifiedSubBasinDescriptor desc = fixture.Grid.Descriptor;
        using var gpu = new GpuWatershedCompute();
        gpu.LoadSubBasin(fixture.Grid, fixture.InitialWater);
        RockiesWeatherModel weather = WatershedExperiment.SummerNoon();
        gpu.PublishResidentHydrology();

        Meter gaugeZMeters = desc.CellCenterWorldZMeters(12) + Meter.Create(0.125);
        Meter[] sampleXs = Enumerable.Range(6, 52)
            .Select(i => desc.CellCenterWorldXMeters(i) + Meter.Create(0.125))
            .ToArray();

        void CheckPublishedBed()
        {
            bool moved = false;
            foreach (Meter xMeters in sampleXs)
            {
                Assert.True(gpu.TrySampleBedDeltaMeters(xMeters, gaugeZMeters, out Meter changeMeters));
                moved |= changeMeters != Meter.Zero;
                Assert.True(changeMeters >= Meter.Create(-AlluviumDepthMeters));
            }
            Assert.True(moved);
        }

        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Zero);
        gpu.PublishResidentHydrology();
        double deposited = 0;
        double eroded = 0;
        Meter row12Z = desc.CellCenterWorldZMeters(12);
        Meter row42Z = desc.CellCenterWorldZMeters(42);
        for (int x = 6; x < 58; ++x)
        {
            Meter cellX = desc.CellCenterWorldXMeters(x);
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(cellX, row12Z, out Meter dz));
            Assert.True(gpu.TrySampleMeanBedDeltaMeters(cellX, row42Z, out Meter still));
            Assert.Equal(Meter.Zero, still);
            double change = dz.Meters().ToDisplayDouble();
            Assert.True(change >= -AlluviumDepthMeters);
            eroded += Math.Max(0, -change) * WatershedExperiment.ParentCellSolidAreaM2;
            deposited += Math.Max(0, change) * WatershedExperiment.ParentCellSolidAreaM2;
        }
        output.WriteLine($"Eroded {eroded} m^3, deposited {deposited} m^3.");
        Assert.True(eroded > 0.001);
        Assert.InRange(Math.Abs(eroded - deposited) / eroded, 0, 1e-5);

        // Once the flood has dispersed, repeat observations still have
        // to reflect the published bed even where motion has ceased.
        CheckPublishedBed();
        gpu.AdvanceCanonicalMinutes(1, weather, WorldTimeSeconds.Seconds(60));
        gpu.PublishResidentHydrology();
        CheckPublishedBed();
    }
}
