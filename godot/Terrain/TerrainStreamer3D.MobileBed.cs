using System;
using System.Collections.Generic;
using MikeSurvival.GpuCompute;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const ulong Fnv1a64OffsetBasis = 14695981039346656037UL;
    private const ulong Fnv1a64Prime = 1099511628211UL;

    private GpuWatershedCompute? _bedSource;
    private int _bedPublication;
    private Dictionary<CellCoord, ulong> _bedHashes = new();
    private Dictionary<CellCoord, ulong> _nextBedHashes = new();

    private static double ComputeBedDirtyPaddingMeters(int lodStepM, double watershedCellMeters)
        => MathF.Max(ShorePadM, 5) + lodStepM + watershedCellMeters;

    private static bool TryHashCellBedRegion(
        in GpuWatershedCompute.BedReadView view,
        int width,
        int height,
        int x0,
        int z0,
        int x1,
        int z1,
        Func<int, int> toStorageIndex,
        out ulong regionHash)
    {
        int clampedX0 = Math.Clamp(x0, 0, width);
        int clampedX1 = Math.Clamp(x1, clampedX0, width);
        int clampedZ0 = Math.Clamp(z0, 0, height);
        int clampedZ1 = Math.Clamp(z1, clampedZ0, height);
        ulong hash = Fnv1a64OffsetBasis;
        bool anyPatch = false;

        for (int iz = clampedZ0; iz < clampedZ1; ++iz)
        {
            int rowStart = iz * width + clampedX0;
            int rowEnd = iz * width + clampedX1;
            for (int gridIndex = rowStart; gridIndex < rowEnd; ++gridIndex)
            {
                int storageIndex = toStorageIndex(gridIndex);
                if (storageIndex < 0 || !view.TryReadCellBedElevationBits(storageIndex, out ReadOnlySpan<uint> subcellBits))
                    continue;

                anyPatch = true;
                hash = unchecked((hash ^ (uint)gridIndex) * Fnv1a64Prime);
                for (int k = 0; k < 16; k++)
                    hash = unchecked((hash ^ subcellBits[k]) * Fnv1a64Prime);
            }
        }

        if (!anyPatch)
        {
            regionHash = 0UL;
            return false;
        }
        regionHash = hash == 0UL ? 1UL : hash;
        return true;
    }

    // Only published displacements inside loaded mesh stencils (including shore halo) affect this queue.
    // Rain, flow, and soil moisture alone must not rebuild terrain meshes every minute.
    public void AppendWatershedBedChanges(GpuWatershedCompute? source, List<CellCoord> dirty)
    {
        int revision = source?.PublicationRevision ?? 0;
        if (ReferenceEquals(source, _bedSource) && revision == _bedPublication) return;
        _bedPublication = revision;
        _bedSource = source;
        double tileMeters = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        double cellStepMeters = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        _nextBedHashes.Clear();

        source?.VisitBedDeltaSnapshots((id, originXMeters, originZMeters, width, height, _, toStorageIndex, view) =>
        {
            double basinOriginX = originXMeters.Meters().ToDisplayDouble();
            double basinOriginZ = originZMeters.Meters().ToDisplayDouble();
            ulong basinTag = unchecked((ulong)(uint)id.GetHashCode() * Fnv1a64Prime);

            foreach ((CellCoord coord, LoadedCell entry) in _loaded)
            {
                (Meter ox, Meter oz) = coord.OriginMeters();
                double localX = ox.Meters().ToDisplayDouble() - basinOriginX;
                double localZ = oz.Meters().ToDisplayDouble() - basinOriginZ;
                double padMeters = ComputeBedDirtyPaddingMeters(entry.LodStepM, cellStepMeters);

                int x0 = Math.Max(0, (int)Math.Floor((localX - padMeters) / cellStepMeters));
                int z0 = Math.Max(0, (int)Math.Floor((localZ - padMeters) / cellStepMeters));
                int x1 = Math.Min(width, (int)Math.Ceiling((localX + tileMeters + padMeters) / cellStepMeters));
                int z1 = Math.Min(height, (int)Math.Ceiling((localZ + tileMeters + padMeters) / cellStepMeters));
                if (x0 >= x1 || z0 >= z1) continue;

                if (!TryHashCellBedRegion(view, width, height, x0, z0, x1, z1, toStorageIndex, out ulong regionHash))
                    continue;

                _nextBedHashes.TryGetValue(coord, out ulong combined);
                ulong nextCombined = combined ^ regionHash ^ basinTag;
                _nextBedHashes[coord] = nextCombined == 0UL ? 1UL : nextCombined;
            }
        });

        foreach (CellCoord coord in _loaded.Keys)
        {
            _bedHashes.TryGetValue(coord, out ulong oldHash);
            _nextBedHashes.TryGetValue(coord, out ulong nextHash);
            if (oldHash != nextHash) dirty.Add(coord);
        }

        (_bedHashes, _nextBedHashes) = (_nextBedHashes, _bedHashes);
    }

    private void SeedLoadedCellBedHash(CellCoord coord, int lodStepM)
    {
        if (_bedSource == null)
        {
            _bedHashes.Remove(coord);
            return;
        }

        double tileMeters = WorldCellStore.CellSizeMeters.Meters().ToDisplayDouble();
        double cellStepMeters = UnifiedWatershedConstants.CellSizeMeters.Meters().ToDisplayDouble();
        (Meter ox, Meter oz) = coord.OriginMeters();
        double cellOriginX = ox.Meters().ToDisplayDouble();
        double cellOriginZ = oz.Meters().ToDisplayDouble();
        double padMeters = ComputeBedDirtyPaddingMeters(lodStepM, cellStepMeters);

        ulong combined = 0UL;
        bool any = false;
        _bedSource.VisitBedDeltaSnapshots((id, originXMeters, originZMeters, width, height, _, toStorageIndex, view) =>
        {
            double localX = cellOriginX - originXMeters.Meters().ToDisplayDouble();
            double localZ = cellOriginZ - originZMeters.Meters().ToDisplayDouble();
            int x0 = Math.Max(0, (int)Math.Floor((localX - padMeters) / cellStepMeters));
            int z0 = Math.Max(0, (int)Math.Floor((localZ - padMeters) / cellStepMeters));
            int x1 = Math.Min(width, (int)Math.Ceiling((localX + tileMeters + padMeters) / cellStepMeters));
            int z1 = Math.Min(height, (int)Math.Ceiling((localZ + tileMeters + padMeters) / cellStepMeters));
            if (x0 >= x1 || z0 >= z1) return;

            if (!TryHashCellBedRegion(view, width, height, x0, z0, x1, z1, toStorageIndex, out ulong regionHash))
                return;

            ulong basinTag = unchecked((ulong)(uint)id.GetHashCode() * Fnv1a64Prime);
            combined ^= regionHash ^ basinTag;
            any = true;
        });

        if (any)
            _bedHashes[coord] = combined == 0UL ? 1UL : combined;
        else
            _bedHashes.Remove(coord);
    }

    private void RemoveCellBedHash(CellCoord coord)
    {
        _bedHashes.Remove(coord);
        _nextBedHashes.Remove(coord);
    }

    private void ClearBedTracking()
    {
        _bedHashes.Clear();
        _nextBedHashes.Clear();
    }
}
