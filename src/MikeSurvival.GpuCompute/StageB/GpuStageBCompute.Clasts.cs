using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    private sealed class ClastCapture : IDisposable
    {
        private const int HeaderWords = 6;
        private const ulong HeaderBytes = 24UL;
        private const int RecordWords = 5;
        private const int RecordBytes = 20;
        private const int MaxJournalEntries = 1 << 20;
        private const int FluvialPluckingMode = 2;

        private readonly VulkanComputeDevice _vk;
        private readonly int _packedCellCount;
        private readonly int _logicalCellCount;
        private readonly double _baseElevLocalMeters;
        private readonly Func<int, int> _packCell;
        private readonly RockHistory _history;
        private readonly Dictionary<int, (double BrokenMeters, double WeaknessFrac)> _pendingSources = new();
        private Dictionary<int, RockHistory.Edge>? _pendingEdges;
        private float[]? _surfaceBufferA;
        private float[]? _surfaceBufferB;
        private bool _useSurfaceBufferB;
        private bool _surfaceNeededNext;
        private Task? _historyTask;
        private byte[]? _journalBytes;
        private readonly byte[] _countBytes = new byte[4];
        private readonly byte[] _pairBytes = new byte[4];
        private readonly int[] _header = new int[HeaderWords];
        private bool _disposed;

        public VulkanComputeDevice.GpuBuffer Buffer { get; }

        public ClastCapture(
            VulkanComputeDevice vk,
            StageBSubBasinInput input,
            int packedCellCount,
            double baseElevLocalMeters,
            Func<int, bool> isOwned,
            Func<int, int> packCell)
        {
            _vk = vk;
            _packedCellCount = packedCellCount;
            _logicalCellCount = checked(input.Basin.GridWidth * input.Basin.GridHeight);
            _baseElevLocalMeters = baseElevLocalMeters;
            _packCell = packCell;
            _history = new RockHistory(input, isOwned);

            // 20 bytes per entry; capacity controls only how many replay passes transfer a full journal.
            _header[1] = Math.Min(packedCellCount, MaxJournalEntries);
            _header[3] = packedCellCount;
            _header[4] = 1;
            _header[5] = BitConverter.SingleToInt32Bits((float)RockHistory.MinimumShearHeadMeters.Meters().ToDisplayDouble());
            Buffer = vk.CreateStorageBuffer(HeaderBytes + (ulong)RecordBytes * (ulong)_header[1], MemoryMarshal.AsBytes(_header.AsSpan()));
        }

        private void SetRange(int startPackedCell, int endPackedCell, int productionMode)
        {
            _header[0] = 0;
            _header[2] = startPackedCell;
            _header[3] = endPackedCell;
            _header[4] = productionMode;
            _vk.BufferUpdate(Buffer, 0UL, MemoryMarshal.AsBytes(_header.AsSpan()));
        }

        public void PrepareNext(int nextStep)
            => SetRange(0, _packedCellCount, nextStep % StageBPhysicsConstants.ErosionStepsPerWeatheringStep == 0 ? 1 : 0);

        public void PrepareFluvialPlucking()
            => SetRange(0, _packedCellCount, FluvialPluckingMode);

        private void AwaitHistory()
        {
            Task? task = _historyTask;
            if (task is null)
                return;
            _historyTask = null;
            task.GetAwaiter().GetResult();
        }

        private uint ReadJournalPass(
            int step,
            int productionMode,
            Action replayJournalPass,
            Func<bool> isCancelled,
            Action<int, float, float, float, int> onEntry,
            VulkanComputeDevice.GpuBuffer? pairBuffer = null,
            ulong pairOffsetBytes = 0UL,
            Func<bool>? onBatchSync = null,
            Action<int>? onEntryCountKnown = null)
        {
            uint pairValue = 0u;
            bool aborted = false;
            bool isInitial = true;

            void ReadRange(int startPackedCell, int endPackedCell)
            {
                if (aborted)
                    return;

                if (isInitial && pairBuffer is not null)
                {
                    isInitial = false;
                    _vk.SubmitAndReadBufferPair(Buffer, 0UL, _countBytes, pairBuffer, pairOffsetBytes, _pairBytes);
                    pairValue = BitConverter.ToUInt32(_pairBytes);
                }
                else
                {
                    isInitial = false;
                    _vk.SubmitAndReadBuffer(Buffer, 0UL, _countBytes);
                }

                if ((onBatchSync is not null && !onBatchSync()) || isCancelled())
                {
                    aborted = true;
                    return;
                }

                int count = BitConverter.ToInt32(_countBytes);
                if ((uint)count > (uint)(endPackedCell - startPackedCell))
                    throw new InvalidOperationException("A terrain cell was recorded more than once in the rockfall journal.");

                if (count > _header[1])
                {
                    // Replay only the read-only journal pass on each half-range; never advance time twice.
                    int middle = startPackedCell + (endPackedCell - startPackedCell) / 2;
                    if (isCancelled())
                    {
                        aborted = true;
                        return;
                    }
                    SetRange(startPackedCell, middle, productionMode);
                    replayJournalPass();
                    ReadRange(startPackedCell, middle);
                    if (aborted || isCancelled())
                    {
                        aborted = true;
                        return;
                    }
                    SetRange(middle, endPackedCell, productionMode);
                    replayJournalPass();
                    ReadRange(middle, endPackedCell);
                    return;
                }

                if (count == 0)
                    return;

                int byteLength = checked(RecordBytes * count);
                if (_journalBytes is null || _journalBytes.Length < byteLength)
                    _journalBytes = new byte[byteLength];
                _vk.BufferGetData(Buffer, HeaderBytes, _journalBytes.AsSpan(0, byteLength));
                ReadOnlySpan<int> raw = MemoryMarshal.Cast<byte, int>(_journalBytes.AsSpan(0, byteLength));
                onEntryCountKnown?.Invoke(count);

                for (int i = 0; i < raw.Length; i += RecordWords)
                {
                    int logicalCell = raw[i];
                    float brokenMeters = BitConverter.Int32BitsToSingle(raw[i + 1]);
                    float rockWeaknessFrac = BitConverter.Int32BitsToSingle(raw[i + 2]);
                    float shearHeadMeters = BitConverter.Int32BitsToSingle(raw[i + 3]);
                    if ((uint)logicalCell >= (uint)_logicalCellCount
                        || !float.IsFinite(brokenMeters) || brokenMeters < 0f
                        || !float.IsFinite(rockWeaknessFrac) || rockWeaknessFrac < 0f || rockWeaknessFrac > 1f
                        || !float.IsFinite(shearHeadMeters) || shearHeadMeters < 0f)
                    {
                        throw new InvalidOperationException(
                            $"Invalid rockfall journal entry at step {step}, cell {logicalCell} " +
                            $"(broken={brokenMeters} m, weakness={rockWeaknessFrac}, shearHead={shearHeadMeters} m).");
                    }

                    onEntry(logicalCell, brokenMeters, rockWeaknessFrac, shearHeadMeters, raw[i + 4]);
                }
            }

            ReadRange(0, _packedCellCount);
            return pairValue;
        }

        public uint RecordPassA(
            int step,
            Action replayJournalPass,
            Func<bool> isCancelled,
            VulkanComputeDevice.GpuBuffer? pairBuffer = null,
            ulong pairOffsetBytes = 0UL,
            Func<bool>? onBatchSync = null)
        {
            _pendingSources.Clear();
            var edges = new Dictionary<int, RockHistory.Edge>();
            _pendingEdges = edges;
            int productionMode = step % StageBPhysicsConstants.ErosionStepsPerWeatheringStep == 0 ? 1 : 0;

            return ReadJournalPass(
                step,
                productionMode,
                replayJournalPass,
                isCancelled,
                onEntry: (logicalCell, brokenMeters, rockWeaknessFrac, shearHeadMeters, receiver) =>
                {
                    if (brokenMeters > 0f)
                        _pendingSources[logicalCell] = (brokenMeters, rockWeaknessFrac);
                    if (shearHeadMeters > 0f)
                        edges.Add(logicalCell, new RockHistory.Edge(receiver, Meter.Create(shearHeadMeters)));
                },
                pairBuffer: pairBuffer,
                pairOffsetBytes: pairOffsetBytes,
                onBatchSync: onBatchSync,
                onEntryCountKnown: productionMode == 0 ? count => edges.EnsureCapacity(edges.Count + count) : null);
        }

        public void RecordPassB(
            int step,
            Action replayJournalPass,
            Func<bool> isCancelled,
            Func<bool>? onBatchSync = null)
        {
            _ = ReadJournalPass(
                step,
                FluvialPluckingMode,
                replayJournalPass,
                isCancelled,
                onEntry: (logicalCell, pluckedMeters, rockWeaknessFrac, _, _) =>
                {
                    if (pluckedMeters <= 0f)
                        return;
                    if (_pendingSources.TryGetValue(logicalCell, out var existing))
                        _pendingSources[logicalCell] = (existing.BrokenMeters + pluckedMeters, existing.WeaknessFrac);
                    else
                        _pendingSources[logicalCell] = (pluckedMeters, rockWeaknessFrac);
                },
                pairBuffer: null,
                pairOffsetBytes: 0UL,
                onBatchSync: onBatchSync);
        }

        public void LaunchAdvance(int step, VulkanComputeDevice.GpuBuffer permanentFields)
        {
            // Snapshot post-RelaxGravity surface elevation on the Vulkan worker thread into the
            // inactive double buffer, then advance RockHistory asynchronously against the next epoch.
            RockHistory.Panel[] sourceArray = _pendingSources.Count == 0
                ? Array.Empty<RockHistory.Panel>()
                : new RockHistory.Panel[_pendingSources.Count];
            int idx = 0;
            foreach (KeyValuePair<int, (double BrokenMeters, double WeaknessFrac)> kv in _pendingSources)
                sourceArray[idx++] = new RockHistory.Panel(kv.Key, Meter.Create(kv.Value.BrokenMeters), Fraction.Of(kv.Value.WeaknessFrac));
            _pendingSources.Clear();

            Dictionary<int, RockHistory.Edge> edges = _pendingEdges ?? new Dictionary<int, RockHistory.Edge>();
            _pendingEdges = null;

            float[]? surface = null;
            if (step == 0 || sourceArray.Length > 0 || Volatile.Read(ref _surfaceNeededNext))
                surface = ReadSurfaceSnapshot(permanentFields);

            AwaitHistory();

            if (surface is null && _surfaceNeededNext)
                surface = ReadSurfaceSnapshot(permanentFields);

            float[]? capturedSurface = surface;
            _historyTask = Task.Run(() =>
            {
                bool usedSurface = false;
                Meter SampleElevation(int logicalIndex)
                {
                    if (capturedSurface is null)
                    {
                        throw new InvalidOperationException(
                            "Rock history requested terrain surface elevation before a surface snapshot was read back.");
                    }
                    if (!usedSurface)
                        usedSurface = true;
                    return Meter.Create(_baseElevLocalMeters + capturedSurface[_packCell(logicalIndex)]);
                }

                _history.Advance(step, sourceArray, edges, SampleElevation);
                Volatile.Write(ref _surfaceNeededNext, usedSurface);
            });
        }

        private float[] ReadSurfaceSnapshot(VulkanComputeDevice.GpuBuffer permanentFields)
        {
            float[] buffer = _useSurfaceBufferB
                ? (_surfaceBufferB ??= new float[_packedCellCount])
                : (_surfaceBufferA ??= new float[_packedCellCount]);
            _useSurfaceBufferB = !_useSurfaceBufferB;
            ulong surfaceOffsetBytes = (ulong)StageBLayout.FieldSurfaceMeters * (ulong)_packedCellCount * sizeof(float);
            _vk.BufferGetData(permanentFields, surfaceOffsetBytes, MemoryMarshal.AsBytes(buffer.AsSpan()));
            return buffer;
        }

        public RockHistory Complete()
        {
            AwaitHistory();
            _surfaceBufferA = _surfaceBufferB = null;
            _journalBytes = null;
            return _history;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            try { AwaitHistory(); } catch { }
            _surfaceBufferA = _surfaceBufferB = null;
            _journalBytes = null;
            _vk.FreeBuffer(Buffer);
        }
    }
}
