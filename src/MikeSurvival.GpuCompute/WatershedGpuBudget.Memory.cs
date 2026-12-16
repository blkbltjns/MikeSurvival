using System;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>Device-local allocations for all watershed contexts sharing this budget.
/// Driver budget and usage are a sample of process-wide pressure on the storage heap.</summary>
public readonly record struct WatershedMemory(
    long LocalBytes, long PendingBytes, long PeakLocalBytes, long PlannedBytes,
    long HeapBytes, long BudgetBytes, long UsageBytes, long HeadroomBytes,
    long LastRequestedBytes, long Deferrals, bool HasDriverBudget)
{
    public long AvailableBytes => Math.Max(0L, (HasDriverBudget ? BudgetBytes - Math.Max(UsageBytes, LocalBytes) : HeapBytes - LocalBytes)
        - HeadroomBytes - PendingBytes - PlannedBytes);
}

public sealed partial class WatershedGpuBudget
{
    private readonly object _memoryLock = new();
    private WatershedMemory _memory;
    private int _workspaces;
    private int _reclaiming;

    internal void OpenWorkspace()
    {
        lock (_memoryLock)
        {
            CheckReclamation();
            ++_workspaces;
        }
    }

    internal void CloseWorkspace()
    {
        lock (_memoryLock)
        {
            --_workspaces;
            Monitor.PulseAll(_memoryLock);
        }
    }

    internal void CheckReclamation()
    {
        if (Volatile.Read(ref _reclaiming) != 0)
            throw DeferMemory(0, "An active watershed requires the speculative workspace.");
    }

    internal void PlanForeground(long bytes, bool hostPressure)
    {
        lock (_memoryLock)
        {
            bool reclaim = hostPressure || bytes > _memory.AvailableBytes;
            _memory = _memory with { PlannedBytes = _memory.PlannedBytes + bytes };
            if (!reclaim || _workspaces == 0) return;
            ++_reclaiming;
            try
            {
                // Only an already-open workspace can be holding storage needed
                // here. Monitor.Wait releases the ledger for frees and close.
                while (_workspaces != 0) Monitor.Wait(_memoryLock);
            }
            catch
            {
                _memory = _memory with { PlannedBytes = _memory.PlannedBytes - bytes };
                throw;
            }
            finally { --_reclaiming; }
        }
    }

    public WatershedMemory Memory { get { lock (_memoryLock) return _memory; } }

    internal void PlanMemory(long delta)
    {
        lock (_memoryLock)
            _memory = _memory with { PlannedBytes = _memory.PlannedBytes + delta };
    }

    internal void SampleHeap(long heap, long budget, long usage, bool supported)
    {
        lock (_memoryLock)
            _memory = _memory with {
                HeapBytes = heap, BudgetBytes = budget, UsageBytes = usage, HasDriverBudget = supported,
                HeadroomBytes = Math.Min(1L << 30, heap / 10)
            };
    }

    internal void CheckMemory(long bytes, bool background, bool reserve)
    {
        lock (_memoryLock)
        {
            var m = _memory;
            if (background && bytes > m.AvailableBytes)
                throw DeferMemory(bytes, $"Watershed requests {bytes} local bytes with {m.LocalBytes} committed, " +
                    $"{m.PendingBytes} pending, {m.AvailableBytes} available, Vulkan budget/usage {m.BudgetBytes}/{m.UsageBytes}.");
            if (reserve)
                _memory = m with { PendingBytes = m.PendingBytes + bytes };
            else
                _memory = m with { LastRequestedBytes = bytes };
        }
    }

    internal StageBDeferredException DeferMemory(long bytes, string reason)
    {
        lock (_memoryLock)
            _memory = _memory with { LastRequestedBytes = bytes, Deferrals = _memory.Deferrals + 1 };
        return new StageBDeferredException(reason);
    }

    internal void CompleteAllocation(long bytes, bool success)
    {
        lock (_memoryLock)
        {
            var m = _memory;
            long total = m.LocalBytes + (success ? bytes : 0);
            _memory = m with {
                PendingBytes = m.PendingBytes - bytes, LocalBytes = total, PeakLocalBytes = Math.Max(m.PeakLocalBytes, total)
            };
        }
    }

    internal void ReleaseMemory(long bytes)
    {
        lock (_memoryLock)
            _memory = _memory with { LocalBytes = _memory.LocalBytes - bytes };
    }
}
