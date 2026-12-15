using System;
using System.Collections.Generic;
using System.Diagnostics;
using Godot;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

/// <summary>Build console diagnostics only. The loader still validates each cache in full.</summary>
internal sealed class CacheWarmProgress : IDisposable
{
    private readonly GpuWatershedCompute _gpu;
    private readonly HashSet<UnifiedSubBasinId> _expectedMisses = new();
    private readonly Stopwatch _simulation = new();
    private readonly int _count;
    private int _finished;
    private long _totalCells, _finishedCells, _currentCells;

    public CacheWarmProgress(GpuWatershedCompute gpu, List<UnifiedSubBasinDescriptor> basins,
        Func<UnifiedSubBasinDescriptor, bool> likelyCached)
    {
        _gpu = gpu;
        _count = basins.Count;
        foreach (var basin in basins)
            if (!likelyCached(basin) && _expectedMisses.Add(basin.Id))
                _totalCells += basin.InBasinCellCount;
        Report(0, $"Checking {_count} watersheds, {_expectedMisses.Count} expected to need simulation");
    }

    public void BeginSimulation(UnifiedSubBasinDescriptor basin)
    {
        _currentCells = basin.InBasinCellCount;
        if (_expectedMisses.Add(basin.Id)) _totalCells += _currentCells;
        _simulation.Start();
        _gpu.RoutingBatchCompleted += BatchCompleted;
        Report(0, $"Watershed {_finished + 1}/{_count} - preparing water and snow");
    }

    private void BatchCompleted(UnifiedSubBasinId id, int minutes, int total)
    {
        Report((double)_currentCells * minutes / total,
            $"Watershed {_finished + 1}/{_count} - {minutes}/{total} simulation minutes");
    }

    public void FinishBasin(UnifiedSubBasinDescriptor basin)
    {
        bool simulated = _simulation.IsRunning;
        if (simulated)
        {
            _gpu.RoutingBatchCompleted -= BatchCompleted;
            _simulation.Stop();
            _finishedCells += _currentCells;
        }
        else if (_expectedMisses.Contains(basin.Id))
            _totalCells -= basin.InBasinCellCount;
        _finished++;
        Report(0, $"Watershed {_finished}/{_count} - {(simulated ? "simulated" : "loaded from cache")}");
    }

    private void Report(double partialCells, string stage)
    {
        // [D] Estimate simulation work in equivalent full-basin cells. Exclude cache reads from the rate.
        double done = _finishedCells + partialCells;
        long remaining = done > 0 && done < _totalCells
            ? (long)Math.Ceiling(_simulation.Elapsed.TotalSeconds * (_totalCells - done) / done) : -1;
        int percent = _totalCells > 0 ? (int)(100 * done / _totalCells) : 100 * _finished / _count;
        GD.Print($"[Main] Cache progress {percent} {remaining} {stage}");
    }

    public void Dispose() => _gpu.RoutingBatchCompleted -= BatchCompleted;
}
