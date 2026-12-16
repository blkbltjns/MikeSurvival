using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MikeSurvival.Model.Tests;

public sealed class ForestNeighborhoodTests
{
    // One row of publicly owned pages and one private upstream contributor.
    private static UnifiedSubBasinDescriptor Drainage(int sx, int sz, int count)
    {
        long x = sx * WorldGrid.L3PerL7Axis, z = sz * WorldGrid.L3PerL7Axis;
        var pages = Enumerable.Range(0, count).Select(i => (x + i, z)).Append((x - 41, z)).ToArray();
        var area = AreaM2.SquareMeters(2916 * pages.Length);
        return new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(x, z),
            Meter.Create((x - 41) * 54 - 27), Meter.Create(z * 54 - 27), 27 * (count + 41), 27,
            WorldGrid.L0Meters, area, area, pages.Length * 729, 27 * 41, 0,
            Meter.Create(2300), Meter.Create(2800), Meter.Create(2300),
            x - 41, x + count - 1, z, z, x - 41, z, pages, x, z);
    }

    [Fact]
    public void NeighborsPrepareWhileCenterIsBusyAndRetainTheirExactForestsOnEntry()
    {
        using var window = new EcoBaselineWindow();
        int samples = 0;
        var field = new EcohydrologyField(20260412, (_, _) =>
        {
            Interlocked.Increment(ref samples);
            return EcoClimatePhysics.NorthSubalpine;
        }) { HistoricalWindow = window };
        var jobs = (from x in Enumerable.Range(-1, 3)
                    from z in Enumerable.Range(-1, 3)
                    select (x, z, basin: Drainage(x, z, x == 0 && z == 0 ? 28 : 2))).ToArray();

        window.Focus(0, 0);
        foreach (var job in jobs) window.Request(field, job.basin);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            foreach (var job in jobs) window.Request(field, job.basin);
            return jobs.All(j => window.Progress(j.x, j.z).Completed > 0);
        }, TimeSpan.FromSeconds(12)));
        Assert.True(window.Progress(0, 0).Completed < 28);
        window.WaitForIdle();
        Assert.Equal(44, jobs.Sum(j => window.Progress(j.x, j.z).Completed));
        long bytes = window.StoredBytes;
        Assert.True(bytes > 0);
        Assert.False(field.HasCell(-41, 0));
        Assert.True(field.TryGetCellSummary(-81, 0, out var prepared));

        int sampleCount = samples;
        var reads = new EcohydrologySubCellState[16];
        Parallel.For(0, reads.Length, i => reads[i] = field.EnsureMaterialized(-81, 0));
        Assert.Equal(sampleCount, samples);
        var cell = reads[0];
        Assert.All(reads, view => Assert.Same(cell, view));
        var expected = new EcohydrologyField(20260412, (_, _) => EcoClimatePhysics.NorthSubalpine)
            .GetOrSpinUpCell(-81, 0);
        Assert.Equal(expected.ToCompactedSummary(), prepared);
        Assert.Equal(expected.ToCompactedSummary(), cell.ToCompactedSummary());
        Assert.Equal(expected.SoilSaturationFrac, cell.SoilSaturationFrac);
        Assert.Equal(expected.Trees, cell.Trees);
        Assert.Equal(expected.FallenLogs, cell.FallenLogs);
        Assert.Equal(expected.Shrubs, cell.Shrubs);
        Assert.Equal(expected.Sticks, cell.Sticks);
        Assert.Equal(expected.Stumps, cell.Stumps);

        var tree = cell.Trees!.First(t => !t.IsDead);
        var stamp = new PlayerFellingStamp(cell.LastUpdatedWorldTime + WorldSeconds.Seconds(30),
            tree.StableId, AngleRad.Degrees(30));
        Assert.True(field.ApplyPlayerFelling(-81, 0, stamp));
        var edited = cell.DeepClone();
        window.Focus(1, 0);
        Assert.True(window.StoredBytes < bytes);
        Assert.False(field.HasCell(-81, 81));
        Assert.True(field.HasCell(81, 0));
        Assert.Same(cell, field.EnsureMaterialized(-81, 0));
        window.Focus(0, 0);
        foreach (var job in jobs) window.Request(field, job.basin);
        window.WaitForIdle();
        var returned = field.EnsureMaterialized(-81, 0);
        Assert.Equal(edited.Trees, returned.Trees);
        Assert.Equal(edited.FallenLogs, returned.FallenLogs);
        Assert.Equal(edited.Stumps, returned.Stumps);
        Assert.Equal(edited.LastUpdatedWorldTime, returned.LastUpdatedWorldTime);
    }

    [Fact]
    public async Task MovingOntoAnInFlightNeighborJoinsItsOnePhysicalInitialization()
    {
        using var started = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var window = new EcoBaselineWindow();
        int expectedSamples = 0;
        var reference = new EcohydrologyField(20260412, (_, _) =>
        {
            Interlocked.Increment(ref expectedSamples);
            return EcoClimatePhysics.NorthSubalpine;
        }).GetOrSpinUpCell(81, 0);

        int samples = 0;
        var field = new EcohydrologyField(20260412, (_, _) =>
        {
            if (Interlocked.Increment(ref samples) == 1)
            {
                started.Set();
                if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
            return EcoClimatePhysics.NorthSubalpine;
        }) { HistoricalWindow = window };
        var neighbor = Drainage(1, 0, 1);
        window.Focus(0, 0);
        window.Request(field, neighbor);
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        window.Focus(1, 0);
        window.Request(field, neighbor);
        var held = field.Acquire((81, 0), out _);
        Assert.NotNull(held);
        var reader = Task.Run(() => field.GetOrSpinUpCell(81, 0));
        try
        {
            // Worker, test observer, then foreground caller all hold this job.
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref held.Users) == 3,
                TimeSpan.FromSeconds(5)));
            window.Focus(0, 0);
            window.Request(field, neighbor);
        }
        finally
        {
            field.Release((81, 0), held);
            resume.Set();
        }
        var result = await reader;
        window.WaitForIdle();
        Assert.Equal((1, 1), window.Progress(1, 0));
        Assert.Equal(expectedSamples, samples);
        Assert.Equal(reference.Trees, result.Trees);
        Assert.Equal(reference.FallenLogs, result.FallenLogs);
        Assert.Same(result, field.EnsureMaterialized(81, 0));
    }

    [Fact]
    public void ReanchoringSupersedesOlderBaselinesAndEvictedJobsCannotPublish()
    {
        using var window = new EcoBaselineWindow();
        var field = new EcohydrologyField(20260412, (_, _) => EcoClimatePhysics.NorthSubalpine)
            { HistoricalWindow = window };
        window.Focus(4, 0);
        window.Request(field, Drainage(4, 0, 4));
        var start = WorldTimeSeconds.FromDays(-50);
        field.ReanchorWeather(start);
        window.WaitForIdle();
        Assert.Equal(start, field.EnsureMaterialized(324, 0).LastUpdatedWorldTime);
        window.Focus(3, 0);
        window.Request(field, Drainage(2, 0, 7));
        window.Focus(-1, -1);
        window.WaitForIdle();
        Assert.Equal(0L, window.StoredBytes);
        Assert.Equal((0, 0), window.Progress(2, 0));
        Assert.False(field.HasCell(162, 0));
    }

    [Fact]
    public void TruncatedInactivePopulationsCannotBeMaterialized()
    {
        var field = new EcohydrologyField(20260412, (_, _) => EcoClimatePhysics.NorthSubalpine);
        var cell = field.GetOrSpinUpCell(0, 0);
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 4096, FileOptions.DeleteOnClose))
        {
            var page = EcoBaselineWindow.Record.Store(new EcohydrologyField.Prepared(cell), file);
            file.SetLength(file.Length - 1);
            Assert.Throws<EndOfStreamException>(() => page.Load(file));
        }
        Assert.False(File.Exists(path));
    }
}
