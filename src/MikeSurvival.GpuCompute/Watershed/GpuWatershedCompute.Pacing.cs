using System;
using System.Diagnostics;
using System.Threading;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public TimeSpan LastRoutingWait { get; private set; }
    public int LastPacedSubmissions { get; private set; }

    // One pacing controller for a live minute or a single unpaced watershed.
    // Wall time influences only queue submission batching — no shader reads these values.
    private sealed class LiveRoutingPacer(
        GpuWatershedCompute owner,
        long deadlineTicks,
        long remainingSteps,
        LivePublisher? display)
    {
        // [D] Keep paced packets short (~4 ms, capped at 48 steps) so graphics frames stay responsive,
        // while unpaced catch-up runs larger batches (~100 ms, capped at 256 steps) to avoid driver TDR.
        private const double PacedTargetMs = 4.0;
        private const double UnpacedTargetMs = 100.0;
        private const int MaxPacedPacketSteps = 48;
        private const int MaxUnpacedPacketSteps = 256;
        private const int InitialUnpacedProbeSteps = 16;

        public LivePublisher? Display => display;
        public bool IsUnpaced => deadlineTicks == 0L || _cancelled;
        private double TargetMilliseconds => IsUnpaced ? UnpacedTargetMs : PacedTargetMs;
        private int MaxPacketSteps => IsUnpaced ? MaxUnpacedPacketSteps : MaxPacedPacketSteps;

        private long _startedTicks;
        private int _packetSteps;
        private int _targetSteps;
        private bool _cancelled;

        public TimeSpan WaitTime { get; private set; }
        public int Submissions { get; private set; }

        public void BeginBasin()
        {
            _packetSteps = 0;
            // Preserve the initial single-step timing probe when paced, and 16-step probe when unpaced.
            _targetSteps = deadlineTicks == 0L ? InitialUnpacedProbeSteps : 1;
            WaitTime = TimeSpan.Zero;
            Submissions = 0;
            _startedTicks = Stopwatch.GetTimestamp();
        }

        public void BeginBlock()
        {
            _packetSteps = 0;
            _startedTicks = Stopwatch.GetTimestamp();
        }

        public void EndBlockSynced()
        {
            if (_packetSteps <= 0)
                return;
            long nowTicks = Stopwatch.GetTimestamp();
            double costMs = Math.Max(0.05, Stopwatch.GetElapsedTime(_startedTicks, nowTicks).TotalMilliseconds);
            remainingSteps = Math.Max(0L, remainingSteps - _packetSteps);
            _targetSteps = (int)Math.Clamp(TargetMilliseconds * _packetSteps / costMs, 1.0, MaxPacketSteps);
            _packetSteps = 0;
            _startedTicks = nowTicks;
        }

        public void Extend(int additionalSteps)
        {
            remainingSteps += additionalSteps;
            _packetSteps = 0;
            _startedTicks = Stopwatch.GetTimestamp();
        }

        public void Skip(int skippedSteps)
        {
            remainingSteps = Math.Max(0L, remainingSteps - skippedSteps);
            _packetSteps = 0;
            _startedTicks = Stopwatch.GetTimestamp();
        }

        public void RecordExecutedStep()
        {
            ++_packetSteps;
        }

        public bool IsYieldDue(bool finalStep)
        {
            return !finalStep && _packetSteps >= _targetSteps;
        }

        public void YieldToGraphics()
        {
            Submissions++;
            long nowTicks = Stopwatch.GetTimestamp();
            int executedSteps = Math.Max(1, _packetSteps);
            double costMs = Math.Max(0.05, Stopwatch.GetElapsedTime(_startedTicks, nowTicks).TotalMilliseconds);
            double budgetMs = !IsUnpaced
                ? Stopwatch.GetElapsedTime(_startedTicks, deadlineTicks).TotalMilliseconds
                  * executedSteps / Math.Max(1L, remainingSteps)
                : 0.0;

            remainingSteps = Math.Max(0L, remainingSteps - _packetSteps);
            _targetSteps = (int)Math.Clamp(TargetMilliseconds * executedSteps / costMs, 1.0, MaxPacketSteps);
            _packetSteps = 0;
            _startedTicks = nowTicks;

            if (IsUnpaced)
                return;

            lock (owner._queueLock)
            {
                if (nowTicks >= deadlineTicks
                    || Volatile.Read(ref owner._disposed) != 0
                    || owner._syncQueue.Count != 0
                    || (owner._hasPendingLiveRequest && owner._pendingLiveRequest.DeltaMinutes > 0))
                {
                    _cancelled = true;
                    return;
                }
                int waitMs = (int)Math.Min(2.0 * costMs, budgetMs - costMs);
                if (waitMs > 0)
                    Monitor.Wait(owner._queueLock, waitMs);
            }

            long resumedTicks = Stopwatch.GetTimestamp();
            _startedTicks = resumedTicks;
            WaitTime += Stopwatch.GetElapsedTime(nowTicks, resumedTicks);
        }
    }
}
