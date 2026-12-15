using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    /// <summary>Inspect owned cells in one publication to choose render mesh spacing.</summary>
    public bool HasPublishedSurfaceWater(Meter westMeters, Meter northMeters, Meter spanMeters)
    {
        double west = westMeters.Meters().ToDisplayDouble();
        double north = northMeters.Meters().ToDisplayDouble();
        double span = spanMeters.Meters().ToDisplayDouble();
        double step = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        float wet = (float)UnifiedWatershedConstants.SurfaceWetThresholdMeters.Meters().ToDisplayDouble();
        foreach (var snapshot in _snapshots)
        {
            var b = snapshot.Basin;
            if (west >= b.MaxX || north >= b.MaxZ || west+span <= b.OriginX || north+span <= b.OriginZ)
                continue;
            int x0 = Math.Max(0,(int)Math.Floor((west-b.OriginX)/step));
            int z0 = Math.Max(0,(int)Math.Floor((north-b.OriginZ)/step));
            int x1 = Math.Min(b.Width,(int)Math.Ceiling((west+span-b.OriginX)/step));
            int z1 = Math.Min(b.Height,(int)Math.Ceiling((north+span-b.OriginZ)/step));
            for (int z=z0; z<z1; z++)
            for (int x=x0; x<x1; x++)
            {
                int i = b.PublishPack(z*b.Width+x);
                if (i >= 0 && snapshot.Dynamic(i).SurfaceDepth > wet && (b.CpuStatics[i].PackedBioFlags & 0x01000000u) != 0)
                    return true;
            }
        }
        return false;
    }
}
