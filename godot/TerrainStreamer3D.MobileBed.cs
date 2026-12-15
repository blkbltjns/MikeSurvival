using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private GpuWatershedCompute _bedSource;
    private int _bedPublication;
    private Dictionary<CellCoord, ulong> _bedHashes = new();
    private Dictionary<CellCoord, ulong> _nextBedHashes = new();

    // Only published displacements inside loaded mesh stencils affect this queue.
    // Rain, flow and soil moisture alone must not rebuild the terrain every minute.
    public void AppendWatershedBedChanges(GpuWatershedCompute source, List<CellCoord> dirty)
    {
        int revision = source?.PublicationRevision ?? 0;
        if (ReferenceEquals(source, _bedSource) && revision == _bedPublication) return;
        _bedPublication = revision;
        _bedSource = source;
        double tile = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        double dx = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        _nextBedHashes.Clear();
        source?.VisitBedDeltaSnapshots((id, originX, originZ, width, height, count, pack, buffer) =>
        {
            var bed = MemoryMarshal.Cast<byte, uint>(buffer.Span);
            double bx = originX.Meters().ToDisplayDouble();
            double bz = originZ.Meters().ToDisplayDouble();
            foreach (var (coord, entry) in _loaded)
            {
                var (ox, oz) = coord.OriginMeters();
                double x = ox.Meters().ToDisplayDouble() - bx;
                double z = oz.Meters().ToDisplayDouble() - bz;
                // Include the normal stencil and bilinear support across tile seams.
                double pad = entry.LodStepM + dx;
                int x0 = Math.Max(0, (int)Math.Floor((x - pad) / dx));
                int z0 = Math.Max(0, (int)Math.Floor((z - pad) / dx));
                int x1 = Math.Min(width, (int)Math.Ceiling((x + tile + pad) / dx));
                int z1 = Math.Min(height, (int)Math.Ceiling((z + tile + pad) / dx));
                if (x0 >= x1 || z0 >= z1) continue;
                ulong hash = 0;
                for (int iz = z0; iz < z1; ++iz)
                for (int i = iz * width + x0, end = iz * width + x1; i < end; ++i)
                {
                    int index = pack(i);
                    if (index < 0) continue;
                    int slot=(int)bed[2*count+index];
                    if(slot==0) continue;
                    int start=3*count+1+16*(slot-1);
                    hash=unchecked((hash^(uint)i)*1099511628211UL);
                    for(int k=0;k<16;k++) hash=unchecked((hash^bed[start+k])*1099511628211UL);
                }
                if (hash == 0) continue;
                _nextBedHashes.TryGetValue(coord, out ulong combined);
                _nextBedHashes[coord] = combined ^ hash ^ unchecked((uint)id.GetHashCode());
            }
        });
        foreach (var coord in _loaded.Keys)
        {
            _bedHashes.TryGetValue(coord, out ulong oldHash);
            _nextBedHashes.TryGetValue(coord, out ulong nextHash);
            if (oldHash != nextHash) dirty.Add(coord);
        }
        (_bedHashes, _nextBedHashes) = (_nextBedHashes, _bedHashes);
    }
}
