using System;
using System.Collections.Generic;
using System.Threading;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public partial class TerrainStreamer3D
{
    private const double ReplayCoverageRadiusMeters = 32.0;
    private const double HalfCellSpanMeters = CellSpanM * 0.5;

    internal bool DrainVisualWork { get; set; }

    /// <summary>
    /// Verifies that every 54 m terrain cell intersecting the +/- 32 m replay window around
    /// <paramref name="worldXMeters"/>, <paramref name="worldZMeters"/> has high-resolution
    /// detailed terrain synchronized to the live 2 m hydrology source.
    /// </summary>
    internal string ReplayCoverage(double worldXMeters, double worldZMeters)
    {
        if (_terrainRef == null)
        {
            DrainVisualWork = false;
            return "Terrain reference is pending.";
        }

        int minX = (int)Math.Floor((worldXMeters - ReplayCoverageRadiusMeters + HalfCellSpanMeters) / CellSpanM);
        int maxX = (int)Math.Floor((worldXMeters + ReplayCoverageRadiusMeters + HalfCellSpanMeters) / CellSpanM);
        int minZ = (int)Math.Floor((worldZMeters - ReplayCoverageRadiusMeters + HalfCellSpanMeters) / CellSpanM);
        int maxZ = (int)Math.Floor((worldZMeters + ReplayCoverageRadiusMeters + HalfCellSpanMeters) / CellSpanM);
        for (int cellZ = minZ; cellZ <= maxZ; cellZ++)
        {
            for (int cellX = minX; cellX <= maxX; cellX++)
            {
                if (!_loaded.TryGetValue(new CellCoord(cellX, cellZ), out LoadedCell? cell)
                    || cell.LodStepM != 1
                    || !cell.HasDetailedTerrainData
                    || cell.TerrainMesh?.Mesh is not ArrayMesh
                    || !ReferenceEquals(cell.FeatureWaterSource, _terrainRef.Unified2mHydrology)
                    || cell.WaterStageRevision != _terrainRef.Unified2mHydrologyRevision)
                {
                    DrainVisualWork = false;
                    return $"Terrain support for cell ({cellX},{cellZ}) is pending.";
                }
            }
        }
        return "";
    }

    internal string ReplayBlocker()
    {
        if (_farRingInFlight || _farRingDirty)
            return "Distant horizon is pending.";

        int inFlight = Volatile.Read(ref _inFlightCount);
        if (_readyPending.Count > 0
            || !_readyQueue.IsEmpty
            || inFlight > 0
            || !_readyFarRing.IsEmpty
            || !_stagedReadyQueue.IsEmpty
            || _pendingDynObstacleOps.Count != 0)
        {
            return $"Pending uploads: ready {_readyPending.Count}, queued {_readyQueue.Count}, flight {inFlight}, far {_readyFarRing.Count}, staged {_stagedReadyQueue.Count}, obstacles {_pendingDynObstacleOps.Count}.";
        }
        return "";
    }

    internal void CaptureReplayTerrain(IDictionary<string, VisualTerrainPreview> terrain, double worldXMeters, double worldZMeters)
    {
        foreach (LoadedCell cell in _loaded.Values)
        {
            int west = (int)Math.Round(cell.MinXMeters);
            int north = (int)Math.Round(cell.MinZMeters);
            if (worldXMeters + ReplayCoverageRadiusMeters < west
                || worldXMeters - ReplayCoverageRadiusMeters >= west + CellSpanM
                || worldZMeters + ReplayCoverageRadiusMeters < north
                || worldZMeters - ReplayCoverageRadiusMeters >= north + CellSpanM)
            {
                continue;
            }
            if (cell.LodStepM != 1 || !cell.HasDetailedTerrainData || cell.TerrainMesh?.Mesh is not ArrayMesh)
                throw new InvalidOperationException("Replay requires resident high-resolution terrain.");

            var preview = new VisualTerrainPreview(west, north, cell.TerrainMesh);
            terrain.Add(preview.Id, preview);
        }

        if (terrain.Count == 0)
            throw new InvalidOperationException("No resident terrain.");
    }
}
