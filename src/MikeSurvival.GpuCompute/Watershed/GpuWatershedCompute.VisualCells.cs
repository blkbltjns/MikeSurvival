using System;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public WaterControlReader? CaptureWaterControls() => ReaderFor(_snapshots);

    // Hold precisely one published generation for all blocks in a focus update.
    // The terrain is shared with the worker. A concurrent solid edit invalidates
    // the entire square, including slopes using a neighbor of the changed cell.
    private static WaterControlReader ReaderFor(BasinSnapshot[] snapshots)
        => (westMeters, northMeters, side, output) =>
        {
            if (side <= 0 || output.Length != checked(side * side))
                throw new ArgumentException("Expected a square of water controls.", nameof(output));
            output.Clear();
            double west = westMeters.Meters().ToDisplayDouble();
            double north = northMeters.Meters().ToDisplayDouble();
            double stepMeters = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble() * 0.25;
            foreach (var snap in snapshots)
            {
                var b = snap.Basin;
                if (!b.OverlapsWorldBox(minX: west, maxX: west + side * stepMeters, minZ: north, maxZ: north + side * stepMeters))
                    continue;
                if (Volatile.Read(ref b.DisplayTerrainRevision) != snap.DisplayTerrainRevision)
                {
                    output.Clear();
                    return;
                }
                int x0 = (int)Math.Floor((west - b.OriginX) / stepMeters + 0.5);
                int z0 = (int)Math.Floor((north - b.OriginZ) / stepMeters + 0.5);
                int endX = Math.Min(side, 4 * b.Width - x0);
                int endZ = Math.Min(side, 4 * b.Height - z0);
                for (int j = Math.Max(0, -z0); j < endZ; ++j)
                {
                    for (int i = Math.Max(0, -x0); i < endX; ++i)
                    {
                        int x = x0 + i, z = z0 + j;
                        int parentIndex = b.ToPublishedStorageIndex((z >> 2) * b.Width + (x >> 2));
                        if (parentIndex < 0 || (b.CpuStatics[parentIndex].PackedBioFlags & InBasinFlagBit) == 0u)
                            continue;
                        int subcellIndex = (z & 3) * 4 + (x & 3);
                        Sample cell = default;
                        if (!ReadSurface(snap, parentIndex, subcellIndex, ref cell))
                            continue;
                        double bedAslMeters = cell.Depth > 0f
                            ? cell.BedAslMeters
                            : (double)b.CpuStatics[parentIndex].ElevAslMeters
                              + FineChange(snap, parentIndex, subcellIndex)
                              + BedOffset(b, parentIndex, subcellIndex);
                        output[j * side + i] = new WaterControlSample(
                            Meter.Create(bedAslMeters),
                            Meter.Create(cell.Depth),
                            SpeedMps.Mps(Fraction.Of(cell.Depth > 0f ? cell.Qx / cell.Depth : 0f)),
                            SpeedMps.Mps(Fraction.Of(cell.Depth > 0f ? cell.Qz / cell.Depth : 0f)),
                            hasRefinedBed: b.Profiles.Length > 1 && b.Profiles[parentIndex] != 0u,
                            solidChangeMeters: Meter.Create(b.DisplayTerrain.SolidChangeMeters(parentIndex, b.CpuStatics[parentIndex].ElevAslMeters)));
                    }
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
