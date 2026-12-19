using System;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

/// <summary>Device-local allocations for all watershed contexts sharing this budget.
/// Driver budget and usage are a sample of process-wide pressure on the storage heap.</summary>
// Public JSON snapshot contract serialized by Main.LiveBridge.cs — keep property names stable.
public readonly record struct WatershedMemory(
    long LocalBytes,
    long PendingBytes,
    long PeakLocalBytes,
    long PlannedBytes,
    long HeapBytes,
    long BudgetBytes,
    long UsageBytes,
    long HeadroomBytes,
    long LastRequestedBytes,
    long Deferrals,
    bool HasDriverBudget)
{
    public long AvailableBytes => Math.Max(
        0L,
        (HasDriverBudget ? BudgetBytes - Math.Max(UsageBytes, LocalBytes) : HeapBytes - LocalBytes)
        - HeadroomBytes - PendingBytes - PlannedBytes);
}

public sealed partial class WatershedGpuBudget
{
    private readonly object _memoryLock = new();
    private WatershedMemory _memory;
    private int _backgroundTerrainJobs;
    private int _reclaiming;

    internal void BeginBackgroundTerrainJob()
    {
        lock (_memoryLock)
        {
            ThrowIfForegroundNeedsMemory();
            ++_backgroundTerrainJobs;
        }
    }

    internal void EndBackgroundTerrainJob()
    {
        lock (_memoryLock)
        {
            if (_backgroundTerrainJobs > 0)
                --_backgroundTerrainJobs;
            Monitor.PulseAll(_memoryLock);
        }
    }

    internal void ThrowIfForegroundNeedsMemory()
    {
        if (Volatile.Read(ref _reclaiming) != 0)
            throw DeferMemory(0L, "An active watershed requires the background terrain workspace.");
    }

    internal void PlanForeground(long bytes, bool hostPressure)
    {
        lock (_memoryLock)
        {
            bool reclaim = hostPressure || bytes > _memory.AvailableBytes;
            _memory = _memory with { PlannedBytes = _memory.PlannedBytes + bytes };
            if (!reclaim || _backgroundTerrainJobs == 0)
                return;
            ++_reclaiming;
            try
            {
                // Only an already-running background terrain job can hold storage needed
                // here. Monitor.Wait releases the ledger for frees and job completion.
                while (_backgroundTerrainJobs != 0)
                    Monitor.Wait(_memoryLock);
            }
            catch
            {
                _memory = _memory with { PlannedBytes = _memory.PlannedBytes - bytes };
                throw;
            }
            finally
            {
                --_reclaiming;
            }
        }
    }

    public WatershedMemory Memory
    {
        get
        {
            lock (_memoryLock)
                return _memory;
        }
    }

    /// <summary>Adjusts reserved planned foreground bytes as allocations complete or are released.</summary>
    internal void PlanMemory(long deltaBytes)
    {
        lock (_memoryLock)
            _memory = _memory with { PlannedBytes = _memory.PlannedBytes + deltaBytes };
    }

    internal void SampleHeap(long heapBytes, long budgetBytes, long usageBytes, bool supported)
    {
        lock (_memoryLock)
        {
            _memory = _memory with
            {
                HeapBytes = heapBytes,
                BudgetBytes = budgetBytes,
                UsageBytes = usageBytes,
                HasDriverBudget = supported,
                HeadroomBytes = Math.Min(1L << 30, heapBytes / 10L)
            };
        }
    }

    internal void CheckBackgroundMemory(long bytes, bool reserve)
    {
        lock (_memoryLock)
        {
            if (_reclaiming != 0)
                throw DeferMemory(bytes, "An active watershed requires GPU memory currently held for background terrain work.");
            var m = _memory;
            if (bytes > m.AvailableBytes)
            {
                throw DeferMemory(
                    bytes,
                    $"Background GPU job requests {bytes} local bytes with {m.LocalBytes} committed, " +
                    $"{m.PendingBytes} pending, {m.AvailableBytes} available, Vulkan budget/usage {m.BudgetBytes}/{m.UsageBytes}.");
            }
            _memory = reserve
                ? m with { PendingBytes = m.PendingBytes + bytes }
                : m with { LastRequestedBytes = bytes };
        }
    }

    internal void CheckForegroundMemory(long bytes, bool reserve)
    {
        lock (_memoryLock)
        {
            var m = _memory;
            _memory = reserve
                ? m with { PendingBytes = m.PendingBytes + bytes }
                : m with { LastRequestedBytes = bytes };
        }
    }

    internal StageBDeferredException DeferMemory(long bytes, string reason)
    {
        lock (_memoryLock)
        {
            _memory = bytes > 0L
                ? _memory with { LastRequestedBytes = bytes, Deferrals = _memory.Deferrals + 1L }
                : _memory with { Deferrals = _memory.Deferrals + 1L };
        }
        return new StageBDeferredException(reason);
    }

    internal void CompleteAllocation(long bytes, bool success)
    {
        lock (_memoryLock)
        {
            var m = _memory;
            long total = m.LocalBytes + (success ? bytes : 0L);
            _memory = m with
            {
                PendingBytes = m.PendingBytes - bytes,
                LocalBytes = total,
                PeakLocalBytes = Math.Max(m.PeakLocalBytes, total)
            };
        }
    }

    internal void ReleaseMemory(long bytes)
    {
        lock (_memoryLock)
            _memory = _memory with { LocalBytes = _memory.LocalBytes - bytes };
    }
}
