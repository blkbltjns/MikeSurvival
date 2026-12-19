using System;
using System.Diagnostics;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    private enum StageBPacingPhase
    {
        Creep = 0,
        RiverSweep = 1,
        GravityRelax = 2,
    }

    // Tracks whether this solve currently holds a background terrain job slot on the shared GPU budget.
    private sealed class BackgroundJobLease(WatershedGpuBudget? budget) : IDisposable
    {
        private bool _isActive;

        public void EnterBackground()
        {
            if (_isActive || budget is null)
                return;
            budget.BeginBackgroundTerrainJob();
            _isActive = true;
        }

        public void LeaveBackground()
        {
            if (!_isActive || budget is null)
                return;
            _isActive = false;
            budget.EndBackgroundTerrainJob();
        }

        public void Dispose() => LeaveBackground();
    }

    // Re-evaluates execution mode and disposal cancellation at every checkpoint and batch boundary,
    // maintaining separate adaptive dispatch limits per workload phase while in background mode.
    private sealed class SolvePacer(
        VulkanComputeDevice vk,
        WatershedGpuBudget? budget,
        Func<StageBBackgroundMode>? modeProvider,
        Func<bool> isDisposed,
        BackgroundJobLease backgroundLease)
    {
        private const double TargetBackgroundSliceMs = 1.8;
        private const double MinElapsedSampleMs = 0.05;
        private const int InitialPhaseBatchLimit = 8;
        private const int MaxPhaseBatchLimit = 128;

        private readonly int[] _phaseLimits =
        [
            InitialPhaseBatchLimit,
            InitialPhaseBatchLimit,
            InitialPhaseBatchLimit,
        ];

        private StageBPacingPhase _currentPhase = StageBPacingPhase.RiverSweep;
        private int _dispatchCount;
        private long _batchStartTicks;

        public bool Cancelled { get; private set; }

        public void BeginBatch(StageBPacingPhase phase)
        {
            _currentPhase = phase;
            _dispatchCount = 0;
            _batchStartTicks = Stopwatch.GetTimestamp();
        }

        public bool ShouldSplitBatch()
        {
            if (Cancelled)
                return true;
            if (isDisposed())
            {
                Cancelled = true;
                return true;
            }
            if (!vk.Background)
                return false;

            int phaseIndex = (int)_currentPhase;
            if (++_dispatchCount <= _phaseLimits[phaseIndex])
                return false;

            // Re-poll execution mode before paying for a mid-pass flush: if the job was just
            // promoted to foreground, uncap immediately and continue without splitting.
            if (modeProvider is not null)
            {
                StageBBackgroundMode current = modeProvider();
                switch (current)
                {
                    case StageBBackgroundMode.Cancel:
                        Cancelled = true;
                        return true;
                    case StageBBackgroundMode.PromoteToForeground:
                        vk.Background = false;
                        backgroundLease.LeaveBackground();
                        return false;
                    case StageBBackgroundMode.ContinueBackground:
                        return true;
                    default:
                        throw new ArgumentOutOfRangeException(
                            nameof(current),
                            current,
                            "Unknown Stage B background execution mode.");
                }
            }
            return true;
        }

        public bool CompleteBatch(bool splitByBudget)
        {
            if (vk.Background && _dispatchCount > 0)
            {
                double elapsedMs = Stopwatch.GetElapsedTime(_batchStartTicks).TotalMilliseconds;
                int phaseIndex = (int)_currentPhase;
                int currentLimit = _phaseLimits[phaseIndex];
                if (splitByBudget && _dispatchCount > 1)
                {
                    double next = (_dispatchCount - 1) * TargetBackgroundSliceMs / Math.Max(MinElapsedSampleMs, elapsedMs);
                    _phaseLimits[phaseIndex] = (int)Math.Clamp(next, 1, Math.Min(MaxPhaseBatchLimit, currentLimit * 2));
                }
                else if (!splitByBudget && elapsedMs > TargetBackgroundSliceMs)
                {
                    // Short natural final passes should not pull the batch limit downward unless
                    // the smaller natural batch itself exceeded the 1.8 ms background slice target.
                    double next = _dispatchCount * TargetBackgroundSliceMs / Math.Max(MinElapsedSampleMs, elapsedMs);
                    _phaseLimits[phaseIndex] = (int)Math.Clamp(next, 1, currentLimit);
                }
            }
            return WaitForCheckpoint();
        }

        public bool WaitForCheckpoint()
        {
            if (Cancelled)
            {
                vk.Background = false;
                return false;
            }
            if (isDisposed())
            {
                Cancelled = true;
                vk.Background = false;
                return false;
            }
            if (modeProvider is null)
                return true;

            while (true)
            {
                if (isDisposed())
                {
                    Cancelled = true;
                    vk.Background = false;
                    return false;
                }

                StageBBackgroundMode current = modeProvider();
                switch (current)
                {
                    case StageBBackgroundMode.Cancel:
                        Cancelled = true;
                        vk.Background = false;
                        return false;

                    case StageBBackgroundMode.PromoteToForeground:
                        vk.Background = false;
                        backgroundLease.LeaveBackground();
                        return true;

                    case StageBBackgroundMode.ContinueBackground:
                        backgroundLease.EnterBackground();
                        try
                        {
                            budget?.ThrowIfForegroundNeedsMemory();
                        }
                        catch
                        {
                            vk.Background = false;
                            throw;
                        }
                        if (isDisposed())
                        {
                            Cancelled = true;
                            vk.Background = false;
                            return false;
                        }
                        vk.Background = true;
                        if (budget is null || budget.AdmitBackground())
                            return true;
                        Thread.Sleep(2);
                        break;

                    default:
                        vk.Background = false;
                        throw new ArgumentOutOfRangeException(
                            nameof(current),
                            current,
                            "Unknown Stage B background execution mode.");
                }
            }
        }
    }
}
