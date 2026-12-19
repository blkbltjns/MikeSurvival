#nullable enable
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
    private readonly Stopwatch _routingTimer = new();
    private readonly int _count;
    private int _finished;
    private long _totalCells;
    private long _finishedCells;
    private long _currentCells;
    private UnifiedSubBasinId? _activeBasinId;
    private bool _simulatingActiveBasin;

    public CacheWarmProgress(
        GpuWatershedCompute gpu,
        List<UnifiedSubBasinDescriptor> basins,
        Func<UnifiedSubBasinDescriptor, bool> likelyCached)
    {
        _gpu = gpu;
        _count = basins.Count;
        foreach (UnifiedSubBasinDescriptor basin in basins)
        {
            if (!likelyCached(basin) && _expectedMisses.Add(basin.Id))
                _totalCells += basin.InBasinCellCount;
        }
        Report(0.0, $"Checking {_count} watersheds, {_expectedMisses.Count} expected to need simulation");
    }

    public void BeginSimulation(UnifiedSubBasinDescriptor basin)
    {
        _activeBasinId = basin.Id;
        _simulatingActiveBasin = true;
        _currentCells = basin.InBasinCellCount;
        if (_expectedMisses.Add(basin.Id))
            _totalCells += _currentCells;
        _gpu.RoutingBatchCompleted += BatchCompleted;
        Report(0.0, $"Watershed {_finished + 1}/{_count} - preparing water and snow");
    }

    private void BatchCompleted(UnifiedSubBasinId id, int minutes, int total)
    {
        if (!_simulatingActiveBasin || _activeBasinId != id || total <= 0)
            return;

        // Start the Stage-2 routing rate timer on the first completed routing batch so Stage-1
        // spin-up and CPU grid setup never inflate the Stage-2 ETA estimate.
        if (!_routingTimer.IsRunning)
            _routingTimer.Start();

        double frac = Math.Clamp((double)minutes / total, 0.0, 1.0);
        Report(_currentCells * frac,
            $"Watershed {_finished + 1}/{_count} - {minutes}/{total} simulation minutes");
    }

    public void FinishBasin(UnifiedSubBasinDescriptor basin)
    {
        bool simulated = _simulatingActiveBasin && _activeBasinId == basin.Id;
        if (simulated)
        {
            _gpu.RoutingBatchCompleted -= BatchCompleted;
            _routingTimer.Stop();
            _simulatingActiveBasin = false;
            _activeBasinId = null;
            _expectedMisses.Remove(basin.Id);
            _finishedCells += _currentCells;
        }
        else if (_expectedMisses.Remove(basin.Id))
        {
            _totalCells = Math.Max(0, _totalCells - basin.InBasinCellCount);
        }

        _finished++;
        Report(0.0, $"Watershed {_finished}/{_count} - {(simulated ? "simulated" : "loaded from cache")}");
    }

    private void Report(double partialCells, string stage)
    {
        // [D] Estimate Stage-2 routing work in equivalent full-basin cells, excluding cache reads and Stage-1 setup.
        double done = _finishedCells + partialCells;
        double routingSeconds = _routingTimer.Elapsed.TotalSeconds;
        long remainingSeconds = done > 0.0 && done < _totalCells && routingSeconds > 0.0
            ? (long)Math.Ceiling(routingSeconds * (_totalCells - done) / done)
            : -1;
        int percent = _totalCells > 0
            ? Math.Clamp((int)(100.0 * done / _totalCells), 0, 100)
            : (_count > 0 ? Math.Clamp(100 * _finished / _count, 0, 100) : 0);
        string etaText = remainingSeconds >= 0 ? $"ETA {remainingSeconds}s" : "ETA --";
        GD.Print($"[Main] Cache progress {percent}% ({etaText}) {stage}");
    }

    public void Dispose()
    {
        _gpu.RoutingBatchCompleted -= BatchCompleted;
        _routingTimer.Stop();
    }
}
