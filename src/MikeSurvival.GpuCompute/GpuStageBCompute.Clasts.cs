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
        private readonly VulkanComputeDevice _vk;
        private readonly int _n;
        private readonly double _baseM;
        private readonly Func<int,int> _pack;
        private readonly RockHistory _history;
        private float[]? _surfaceA;
        private float[]? _surfaceB;
        private bool _useSurfaceB;
        private bool _surfaceNeededNext;
        private Task? _historyTask;
        private byte[]? _journalBytes;
        private readonly byte[] _countBytes = new byte[4];
        private readonly int[] _header = new int[6];
        public VulkanComputeDevice.GpuBuffer Buffer { get; }

        public ClastCapture(VulkanComputeDevice vk, StageBSubBasinInput input, int packedCount, double baseM,
            Func<int,bool> isOwned, Func<int,int> pack)
        {
            _vk = vk;
            _n = packedCount;
            _baseM = baseM;
            _pack = pack;
            _history = new RockHistory(input, isOwned);
            // 20 bytes per entry. Capacity affects only how many passes transfer the journal.
            _header[1] = Math.Min(packedCount, 1 << 20);
            _header[3] = packedCount;
            _header[4] = 1;
            _header[5] = BitConverter.SingleToInt32Bits((float)RockHistory.MinimumShearHeadMeters.Meters().ToDisplayDouble());
            Buffer = vk.CreateStorageBuffer(24UL + 20UL*(ulong)_header[1], MemoryMarshal.AsBytes(_header.AsSpan()));
        }

        private void SetRange(int start, int end, int step)
        {
            _header[0] = 0;
            _header[2] = start;
            _header[3] = end;
            _header[4] = step % StageBPhysicsConstants.ErosionStepsPerWeatheringStep == 0 ? 1 : 0;
            _vk.BufferUpdate(Buffer, 0, MemoryMarshal.AsBytes(_header.AsSpan()));
        }

        public void PrepareNext(int nextStep) => SetRange(0, _n, nextStep);

        private void AwaitHistory()
        {
            var task = _historyTask;
            if (task is null) return;
            _historyTask = null;
            task.GetAwaiter().GetResult();
        }

        public void Record(int step, VulkanComputeDevice.GpuBuffer fields, Action retry)
        {
            var sources = new List<RockHistory.Panel>();
            var edges = new Dictionary<int, RockHistory.Edge>();
            void Read(int start, int end)
            {
                _vk.EndListAndRead(Buffer, 0, _countBytes);
                int count = BitConverter.ToInt32(_countBytes);
                if ((uint)count > (uint)(end-start))
                    throw new InvalidOperationException("A cell was journaled more than once in one interval.");
                if (count > _header[1])
                {
                    // Replay only the read-only journal pass. Never advance time twice.
                    int middle = start + (end-start)/2;
                    SetRange(start,middle,step);
                    retry();
                    Read(start,middle);
                    SetRange(middle,end,step);
                    retry();
                    Read(middle,end);
                    return;
                }
                if (count == 0) return;
                int bytes = checked(20 * count);
                if (_journalBytes == null || _journalBytes.Length < bytes)
                    _journalBytes = new byte[bytes];
                _vk.BufferGetData(Buffer, 24, _journalBytes.AsSpan(0, bytes));
                var raw = MemoryMarshal.Cast<byte,int>(_journalBytes.AsSpan(0, bytes));
                if (_header[4] == 0) edges.EnsureCapacity(edges.Count + count);
                for (int i=0; i<raw.Length; i+=5)
                {
                    float broken = BitConverter.Int32BitsToSingle(raw[i+1]);
                    float shear = BitConverter.Int32BitsToSingle(raw[i+3]);
                    if (!float.IsFinite(broken) || broken < 0 || !float.IsFinite(shear))
                        throw new InvalidOperationException($"Invalid rock journal at step {step}, cell {raw[i]}.");
                    if (broken > 0)
                        sources.Add(new RockHistory.Panel(raw[i], Meter.Create(broken),
                            Fraction.Of(BitConverter.Int32BitsToSingle(raw[i+2]))));
                    if (shear > 0)
                        edges.Add(raw[i], new RockHistory.Edge(raw[i+4], Meter.Create(shear)));
                }
            }
            Read(0,_n);

            // Transfer F_ZSURF on the Vulkan-owning thread into the non-active buffer,
            // then overlap RockHistory.Advance on a worker task with GPU solveBed/RelaxGravity.
            float[]? surface = null;
            if (step == 0 || sources.Count > 0 || Volatile.Read(ref _surfaceNeededNext))
            {
                surface = _useSurfaceB ? (_surfaceB ??= new float[_n]) : (_surfaceA ??= new float[_n]);
                _useSurfaceB = !_useSurfaceB;
                _vk.BufferGetData(fields, 2UL*(ulong)_n*sizeof(float), MemoryMarshal.AsBytes(surface.AsSpan()));
            }

            AwaitHistory();

            if (surface is null && _surfaceNeededNext)
            {
                surface = _useSurfaceB ? (_surfaceB ??= new float[_n]) : (_surfaceA ??= new float[_n]);
                _useSurfaceB = !_useSurfaceB;
                _vk.BufferGetData(fields, 2UL*(ulong)_n*sizeof(float), MemoryMarshal.AsBytes(surface.AsSpan()));
            }

            var sourceArray = sources.ToArray();
            _historyTask = Task.Run(() =>
            {
                bool usedSurface = false;
                Meter Elevation(int i)
                {
                    if (!usedSurface) usedSurface = true;
                    return Meter.Create(_baseM + surface![_pack(i)]);
                }
                _history.Advance(step, sourceArray, edges, Elevation);
                Volatile.Write(ref _surfaceNeededNext, usedSurface);
            });
        }

        public RockHistory Complete()
        {
            AwaitHistory();
            _surfaceA = _surfaceB = null;
            _journalBytes = null;
            return _history;
        }
        public void Dispose()
        {
            try { AwaitHistory(); } catch { }
            _surfaceA = _surfaceB = null;
            _journalBytes = null;
            _vk.FreeBuffer(Buffer);
        }
    }
}
