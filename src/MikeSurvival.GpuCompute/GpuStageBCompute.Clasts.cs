using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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
        private float[]? _surface;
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

        public void Record(int step, VulkanComputeDevice.GpuBuffer fields, Action retry)
        {
            var sources = new List<RockHistory.Panel>();
            var edges = new Dictionary<int, RockHistory.Edge>();
            void Read(int start, int end)
            {
                int count = BitConverter.ToInt32(_vk.BufferGetData(Buffer, 0, 4));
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
                var raw = MemoryMarshal.Cast<byte,int>(_vk.BufferGetData(Buffer,24,20UL*(ulong)count));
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
            SetRange(0,_n,step+1);

            // Lazy transfer of one packed plane. No rectangular watershed staging arrays.
            float[]? heights = null;
            Meter Elevation(int i)
            {
                if (heights == null)
                {
                    heights = _surface ??= new float[_n];
                    _vk.BufferGetData(fields, 2UL*(ulong)_n*sizeof(float), MemoryMarshal.AsBytes(heights.AsSpan()));
                }
                return Meter.Create(_baseM + heights[_pack(i)]);
            }
            _history.Advance(step, sources.ToArray(), edges, Elevation);
        }

        public RockHistory Complete()
        {
            _surface = null;
            return _history;
        }
        public void Dispose() => _vk.FreeBuffer(Buffer);
    }
}
