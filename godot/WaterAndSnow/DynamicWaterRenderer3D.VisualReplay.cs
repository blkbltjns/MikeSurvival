using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MikeSurvival.Godot;

public sealed partial class DynamicWaterRenderer3D
{
    internal bool HasPendingReplayWork
    {
        get
        {
            if (RebuiltBlocksLastFrame != 0 || _maskDirty || _surfaceBlocksDirty || _nextSurfaceRow != 0 || _surfaceRefreshPending)
                return true;
            foreach (BlockVisual blk in _blocks.Values)
            {
                if (blk.HasWater && (blk.BuiltVersion != blk.LatestVersion || blk.BuiltBlockBedRevision != blk.LatestBlockBedRevision))
                    return true;
            }
            return false;
        }
    }

    internal string CaptureReplayWater()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(string.Create(
            CultureInfo.InvariantCulture,
            $"mask:{_maskBaseBx},{_maskBaseBz};surface:{_surfaceBaseBx},{_surfaceBaseBz};")));
        hash.AppendData(_maskBytes);
        hash.AppendData(_surfaceBytes);
        foreach (var item in _blocks.Values.OrderBy(v => v.Bx).ThenBy(v => v.Bz))
        {
            if (item.HasWater && (item.BuiltVersion != item.LatestVersion || item.BuiltBlockBedRevision != item.LatestBlockBedRevision))
                throw new InvalidOperationException("Water controls still uploading.");
            hash.AppendData(Encoding.UTF8.GetBytes(string.Create(
                CultureInfo.InvariantCulture,
                $"{item.Bx},{item.Bz},{item.HasWater},{item.BuiltBlockBedRevision};")));
            if (!item.HasWater) continue;
            hash.AppendData(item.StageVelXBytes);
            hash.AppendData(item.BedAndIceBytes);
            hash.AppendData(item.DepthVelZBytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }
}
