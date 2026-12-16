using System;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute : IWaterControlSource
{
    public WaterControlReader CaptureWaterControls() => ReaderFor(_snapshots);

    // Hold precisely one published generation for all blocks in a focus update.
    // The terrain is shared with the worker. A concurrent solid edit invalidates
    // the entire square, including slopes using a neighbor of the changed cell.
    private static WaterControlReader ReaderFor(BasinSnapshot[] snapshots)
        => (westMeters,northMeters,side,output) =>
        {
            if (side <= 0 || output.Length != checked(side*side))
                throw new ArgumentException("Expected a square of water controls.", nameof(output));
            output.Clear();
            double west = westMeters.Meters().ToDisplayDouble();
            double north = northMeters.Meters().ToDisplayDouble();
            double step = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble()/4;
            foreach (var snap in snapshots)
            {
                var b = snap.Basin;
                if (!b.OverlapsWorldBox(minX: west, maxX: west + side*step, minZ: north, maxZ: north + side*step)) continue;
                if (Volatile.Read(ref b.DisplayTerrainRevision) != snap.DisplayTerrainRevision)
                {
                    output.Clear();
                    return;
                }
                int x0 = (int)Math.Floor((west-b.OriginX)/step+0.5);
                int z0 = (int)Math.Floor((north-b.OriginZ)/step+0.5);
                int endX = Math.Min(side,4*b.Width-x0), endZ = Math.Min(side,4*b.Height-z0);
                for (int j = Math.Max(0,-z0); j < endZ; ++j)
                for (int i = Math.Max(0,-x0); i < endX; ++i)
                {
                    int x = x0+i, z = z0+j;
                    int index = b.PublishPack((z>>2)*b.Width + (x>>2));
                    if (index < 0 || (b.CpuStatics[index].PackedBioFlags & 0x01000000u) == 0) continue;
                    int k = (z&3)*4 + (x&3);
                    Sample cell = default;
                    if (!ReadSurface(snap,index,k,ref cell)) continue;
                    double bed = cell.Depth > 0 ? cell.Stage-cell.Depth :
                        (double)b.CpuStatics[index].Elev + FineChange(snap,index,k) + BedOffset(b,index,k);
                    output[j*side+i] = new WaterControlSample(Meter.Create(bed), Meter.Create(cell.Depth),
                        SpeedMps.Mps(Fraction.Of(cell.Depth > 0 ? cell.Qx/cell.Depth : 0)),
                        SpeedMps.Mps(Fraction.Of(cell.Depth > 0 ? cell.Qz/cell.Depth : 0)),
                        hasRefinedBed: b.Profiles.Length > 1 && b.Profiles[index] != 0,
                        solidChangeMeters: Meter.Create(b.DisplayTerrain.SolidChangeMeters(index,b.CpuStatics[index].Elev)));
                }
                // All elevation reads must precede the final revision check.
                Thread.MemoryBarrier();
                if (Volatile.Read(ref b.DisplayTerrainRevision) != snap.DisplayTerrainRevision)
                {
                    output.Clear();
                    return;
                }
            }
        };
}
