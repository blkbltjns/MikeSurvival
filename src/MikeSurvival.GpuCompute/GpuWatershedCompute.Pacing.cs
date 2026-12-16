using System;
using System.Diagnostics;
using System.Threading;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public TimeSpan LastRoutingWait { get; private set; }
    public int LastPacedSubmissions { get; private set; }

    // One controller for a live minute or a single unpaced watershed. Wall time
    // influences only queue submission. No shader reads these values.
    private sealed class LiveRoutingPacer(GpuWatershedCompute owner, long deadline, long remainingSteps, LivePublisher? display)
    {
        public LivePublisher? Display => display;
        public bool IsUnpaced => deadline == 0 || _cancelled;
        // [D] Leave scheduling room on the display device, including during catch-up.
        private double TargetMilliseconds => IsUnpaced ? 100.0 : 4.0;
        private long _started;
        private int _packetSteps, _targetSteps;
        private bool _cancelled;
        public TimeSpan WaitTime { get; private set; }
        public int Submissions { get; private set; }

        public void BeginBasin()
        {
            _packetSteps = 0;
            _targetSteps = deadline == 0 ? 16 : 1;
            WaitTime = TimeSpan.Zero;
            Submissions = 0;
            _started = Stopwatch.GetTimestamp();
        }

        public void BeginBlock()
        {
            if (IsUnpaced)
            {
                _packetSteps = 0;
                _started = Stopwatch.GetTimestamp();
            }
        }

        public void EndBlockSynced()
        {
            if (!IsUnpaced || _packetSteps <= 0) return;
            long now = Stopwatch.GetTimestamp();
            double costMs = Math.Max(0.05, Stopwatch.GetElapsedTime(_started, now).TotalMilliseconds);
            remainingSteps -= _packetSteps;
            _targetSteps = (int)Math.Clamp(TargetMilliseconds * _packetSteps / costMs, 1, 256);
            _packetSteps = 0;
            _started = now;
        }

        public void Extend(int steps)
        {
            remainingSteps += steps;
            _packetSteps = 0;
            _started = Stopwatch.GetTimestamp();
        }

        public void Skip(int steps)
        {
            remainingSteps -= steps;
            WaitTime = TimeSpan.Zero;
            Submissions = 0;
        }

        public bool StepDue(bool finalStep)
        {
            ++_packetSteps;
            if (finalStep)
            {
                // The caller submits the tail with the retirement and outlet ledger.
                if (!IsUnpaced) remainingSteps -= _packetSteps;
                return false;
            }
            return _packetSteps >= _targetSteps;
        }

        public void YieldToGraphics()
        {
            Submissions++;
            long now = Stopwatch.GetTimestamp();
            double costMs = Math.Max(0.05, Stopwatch.GetElapsedTime(_started, now).TotalMilliseconds);
            double budgetMs = Stopwatch.GetElapsedTime(_started, deadline).TotalMilliseconds
                * _packetSteps / Math.Max(1L, remainingSteps);
            remainingSteps -= _packetSteps;
            int maxPacket = IsUnpaced ? 256 : 48;
            _targetSteps = (int)Math.Clamp(TargetMilliseconds * _packetSteps / costMs, 1, maxPacket);
            _packetSteps = 0;
            _started = now;
            if (IsUnpaced) return;
            lock (owner._queueLock)
            {
                if (now >= deadline || owner._disposed != 0 || owner._syncQueue.Count != 0 ||
                    (owner._hasPendingLiveRequest && owner._pendingLiveRequest.DeltaMinutes > 0))
                {
                    _cancelled = true;
                    return;
                }
                int waitMs = (int)Math.Min(2 * costMs, budgetMs - costMs);
                if (waitMs > 0)
                    Monitor.Wait(owner._queueLock, waitMs);
            }
            _started = Stopwatch.GetTimestamp();
            WaitTime += Stopwatch.GetElapsedTime(now, _started);
        }
    }
}
