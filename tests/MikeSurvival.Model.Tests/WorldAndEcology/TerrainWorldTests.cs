namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public class TerrainWorldTests
{
    [Fact]
    public void SamplingDistantTerrainWaterAndCanopyDoesNotExpandStageACoverage()
    {
        using var field = new TerrainField(42);
        long frozenBefore = field.VoronoiTerrain.CachedFrozenL3NodeCount;
        foreach (int cellX in new[] { -350, 370 })
        {
            const int cellZ = -120;
            Meter x = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cellX);
            Meter z = WorldGrid.CoordCenterMeters(WorldGridLevel.L3, cellZ);
            _ = field.SampleHorizonElevationMeters(x, z);
            _ = field.SampleHorizonSurfaceAt(x, z);
            _ = field.VoronoiTerrain.IsKnownHorizonTarn(x, z);
            _ = field.SampleFarCanopySummary(cellX, cellZ, useHorizonElevation: true);
        }
        Assert.Equal(frozenBefore, field.VoronoiTerrain.CachedFrozenL3NodeCount);
        Assert.Equal(0, field.VoronoiTerrain.PendingSolveQueueCount);
    }

    [Fact]
    public void TerrainWorldIsFrameRateInvariantForSameElapsedSpan()
    {
        using TerrainField fieldA = TestTerrainCache.CreateWithCachedStageB();
        using TerrainField fieldB = TestTerrainCache.CreateWithCachedStageB();
        using var worldA = new TerrainWorld(fieldA, WorldSeconds.Seconds(0.25));
        using var worldB = new TerrainWorld(fieldB, WorldSeconds.Seconds(0.25));

        SpeedMps pace = SpeedMps.Create(Meter.Create(1.5), Second.Create(1.0));
        worldA.SetMovement(pace, Fraction.Of(0.3), Fraction.Of(-0.95), LoadKg.Zero, LoadKg.Zero);
        worldB.SetMovement(pace, Fraction.Of(0.3), Fraction.Of(-0.95), LoadKg.Zero, LoadKg.Zero);

        for (int i = 0; i < 60; i++)
            worldA.Advance(Second.Create(0.5));
        for (int i = 0; i < 600; i++)
            worldB.Advance(Second.Create(0.05));

        Assert.Equal(worldA.State.PositionXMeters.Meters().ToDisplayDouble(),
            worldB.State.PositionXMeters.Meters().ToDisplayDouble(), precision: 5);
        Assert.Equal(worldA.State.PositionZMeters.Meters().ToDisplayDouble(),
            worldB.State.PositionZMeters.Meters().ToDisplayDouble(), precision: 5);
        Assert.Equal(worldA.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(),
            worldB.Body.State.ReserveLegsPct.Percent().ToDisplayDouble(), precision: 5);
    }
}
