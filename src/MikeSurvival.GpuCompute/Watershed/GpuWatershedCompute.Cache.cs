using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    private const uint CellMetaOutletBit = 0x0040u;
    private const uint CellMetaZValidMask = 0x7ec7u; // bits 0..2=level, 6=outlet, 7=dryCollar, 9..14=rockCode

    public static int QuantizeCacheHourMinutes(double hourOfDay)
        => Math.Clamp((int)Math.Round(hourOfDay * 60.0), 0, 1439);

    private readonly record struct WatershedKey(int Seed, int DayOfYear, int MinuteOfDay, RockiesWeatherOverride Weather);

    private static WatershedKey CacheKey(int seed, int dayOfYear, double hourOfDay, RockiesWeatherOverride weather)
        => new(seed, dayOfYear, QuantizeCacheHourMinutes(hourOfDay), weather);

    private static bool ReadKey(BinaryReader reader, WatershedKey key, out UnifiedSubBasinId id, out double seconds)
    {
        id = default;
        seconds = 0.0;
        if (reader.ReadUInt32() != DiskCacheMagic || reader.ReadInt32() != DiskCacheVersion
            || reader.ReadInt32() != key.Seed || reader.ReadInt32() != key.DayOfYear
            || reader.ReadInt32() != key.MinuteOfDay || reader.ReadInt32() != (int)key.Weather)
            return false;
        id = UnifiedSubBasinId.FromRaw(reader.ReadInt64());
        seconds = reader.ReadDouble();
        return id.IsValid && double.IsFinite(seconds) && seconds >= 0.0 && seconds % 60.0 == 0.0
            && seconds / 60.0 < long.MaxValue && reader.ReadInt64() == reader.BaseStream.Length;
    }

    private static bool IsInvalidCacheException(Exception e) => e is IOException or UnauthorizedAccessException
        or InvalidDataException or ArgumentException or OverflowException;

    public static bool TryReadWatershedKey(
        string path,
        int seed,
        int dayOfYear,
        double hourOfDay,
        RockiesWeatherOverride weatherOverride,
        out UnifiedSubBasinId id,
        out double cachedWorldTimeSec)
    {
        id = default;
        cachedWorldTimeSec = 0.0;
        if (!File.Exists(path))
            return false;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            return ReadKey(reader, CacheKey(seed, dayOfYear, hourOfDay, weatherOverride), out id, out cachedWorldTimeSec);
        }
        catch (Exception e) when (IsInvalidCacheException(e))
        {
            return false;
        }
    }

    // Span<byte> lengths are signed 32-bit, while a complete watershed
    // can exceed that limit even for a single dynamic plane.
    private static void WriteArray<T>(BinaryWriter writer, T[] values) where T : unmanaged
    {
        writer.Write(values.Length);
        for (int i = 0; i < values.Length; i += ChunkElements)
            writer.Write(MemoryMarshal.AsBytes(values.AsSpan(i, Math.Min(ChunkElements, values.Length - i))));
    }

    private static T[] ReadArray<T>(BinaryReader reader, long min, long max) where T : unmanaged
    {
        int n = reader.ReadInt32();
        if (n < min || n > max || n > Array.MaxLength
            || (long)n * Marshal.SizeOf<T>() > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Water cache field has an invalid extent.");
        var data = new T[n];
        for (int i = 0; i < n; i += ChunkElements)
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(data.AsSpan(i, Math.Min(ChunkElements, n - i))));
        return data;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void SweepRetiredCacheFiles(string path)
    {
        try
        {
            string? folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(name))
                return;
            string dir = string.IsNullOrEmpty(folder) ? "." : folder;
            if (!Directory.Exists(dir))
                return;
            foreach (string stale in Directory.EnumerateFiles(dir, name + ".old.*"))
                TryDeleteFile(stale);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public bool SaveToDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay = 8.0,
        RockiesWeatherOverride weatherOverride = RockiesWeatherOverride.Auto,
        double cachedWorldTimeSec = 0.0,
        UnifiedSubBasinId? basinId = null)
    {
        if (string.IsNullOrWhiteSpace(cachePath) || !double.IsFinite(cachedWorldTimeSec)
            || cachedWorldTimeSec < 0.0 || cachedWorldTimeSec % 60.0 != 0.0)
            return false;
        var key = CacheKey(seed, targetDayOfYear, targetHourOfDay, weatherOverride);
        return RunOnGpuThread(() =>
        {
            var b = basinId.HasValue
                ? (_residentBasins.TryGetValue(basinId.Value, out var resident) ? resident : null)
                : _primaryBasin;
            if (b == null)
                return false;
            string temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool moved = false;
            try
            {
                string? folder = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);
                SweepRetiredCacheFiles(cachePath);
                using (var writer = new BinaryWriter(new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 262144)))
                    WriteWatershed(writer, b, key, cachedWorldTimeSec);
                try
                {
                    File.Move(temporary, cachePath, overwrite: true);
                    moved = true;
                }
                catch (IOException) when (OperatingSystem.IsWindows() && File.Exists(cachePath))
                {
                    string retired = $"{cachePath}.old.{Guid.NewGuid():N}";
                    File.Move(cachePath, retired);
                    File.Move(temporary, cachePath, overwrite: true);
                    moved = true;
                    TryDeleteFile(retired);
                }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save watershed {b.Descriptor.Id}. {e.Message}");
                return false;
            }
            finally
            {
                if (!moved)
                    TryDeleteFile(temporary);
            }
        });
    }

    private void WriteWatershed(BinaryWriter writer, ResidentSubBasin b, WatershedKey key, double seconds)
    {
        var d = b.Descriptor;
        writer.Write(DiskCacheMagic);
        writer.Write(DiskCacheVersion);
        writer.Write(key.Seed);
        writer.Write(key.DayOfYear);
        writer.Write(key.MinuteOfDay);
        writer.Write((int)key.Weather);
        writer.Write(d.Id.Value);
        writer.Write(seconds);
        long lengthOffset = writer.BaseStream.Position;
        writer.Write(0L);
        writer.Write(b.Width);
        writer.Write(b.Height);
        writer.Write(b.CellCount);
        writer.Write(d.InBasinCellCount);
        writer.Write(b.DatumMeters);
        writer.Write(b.OriginX);
        writer.Write(b.OriginZ);
        writer.Write(d.CellSizeMeters.Meters().ToDisplayDouble());
        writer.Write(d.DrainageAreaM2.SquareMeters().ToDisplayDouble());
        writer.Write(d.TotalBankfullRunoffM3PerSec.CubicMetersPerSec().ToDisplayDouble());
        writer.Write(d.MinElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.MaxElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.PourPointElevAslMeters.Meters().ToDisplayDouble());
        writer.Write(d.OriginL3Ix);
        writer.Write(d.OriginL3Iz);
        writer.Write(d.MinL3Ix);
        writer.Write(d.MaxL3Ix);
        writer.Write(d.MinL3Iz);
        writer.Write(d.MaxL3Iz);
        writer.Write(d.PourPointL3Ix);
        writer.Write(d.PourPointL3Iz);
        writer.Write(d.PourPointCellX);
        writer.Write(d.PourPointCellZ);
        writer.Write(d.PublicationSector.HasValue);
        if (d.PublicationSector is { } sector)
        {
            writer.Write(sector.X);
            writer.Write(sector.Z);
        }
        writer.Write(d.OutletFaces.Count);
        foreach (var face in d.OutletFaces)
        {
            writer.Write(face.LogicalCell);
            writer.Write(face.StepX);
            writer.Write(face.StepZ);
            writer.Write(face.ControlAslMeters.HasValue);
            if (face.ControlAslMeters is Meter control)
            {
                writer.Write(control.Meters().ToDisplayDouble());
                writer.Write(face.ControlDistanceMeters.Meters().ToDisplayDouble());
            }
        }
        writer.Write(d.InteriorL3Cells.Length);
        foreach (var (x, z) in d.InteriorL3Cells)
        {
            writer.Write(x);
            writer.Write(z);
        }
        WriteArray(writer, b.Directory);
        WriteArray(writer, b.Profiles);
        WriteArray(writer, b.CpuStatics);
        writer.Write(b.CellCount);
        int stride = Marshal.SizeOf<GpuDynCell>();
        byte[] chunk = new byte[Math.Max((int)AdaptiveCellBytes, stride * Math.Min(ChunkElements, b.CellCount))];
        for (int i = 0; i < b.CellCount; i += ChunkElements)
        {
            var buffer = chunk.AsSpan(0, stride * Math.Min(ChunkElements, b.CellCount - i));
            _vk!.BufferGetData(b.BufDyn[b.CurrBuf]!, (ulong)i * (ulong)stride, buffer);
            writer.Write(buffer);
        }
        int lossBytes = LossBytes(b.CellCount);
        writer.Write(lossBytes);
        for (int pos = 0; pos < lossBytes;)
        {
            var data = chunk.AsSpan(0, Math.Min(chunk.Length, lossBytes - pos));
            _vk!.BufferGetData(b.BufLoss!, (ulong)pos, data);
            writer.Write(data);
            pos += data.Length;
        }
        WriteArray(writer, _vk!.BufferGetData(b.BufTileFlags!, 0UL, 4UL * (ulong)b.TileCount));
        ulong bedCountOffset = (ulong)BedDeltaLayout.SlotCountByteOffset(b.CellCount);
        uint patches = BitConverter.ToUInt32(_vk.BufferGetData(b.BufBedDelta!, bedCountOffset, 4UL));
        if (patches > (uint)b.BedCapacity)
            throw new InvalidOperationException("Invalid mobile bed patch count.");
        int bedBytes = checked((int)BedDeltaLayout.TotalBytes(b.CellCount, (int)patches));
        writer.Write(bedBytes);
        for (int pos = 0; pos < bedBytes;)
        {
            var data = chunk.AsSpan(0, Math.Min(chunk.Length, bedBytes - pos));
            _vk.BufferGetData(b.BufBedDelta!, (ulong)pos, data);
            writer.Write(data);
            pos += data.Length;
        }
        int activeCells = Volatile.Read(ref b.ActiveCellsCount);
        if ((uint)activeCells > (uint)b.CellCapacity || (b.Sparse && activeCells > Volatile.Read(ref b.CommittedCells)))
            throw new InvalidOperationException("Invalid adaptive surface cell count.");
        if (activeCells == 0)
        {
            writer.Write(0);
            long dirBytes = 4L * b.CellCount;
            for (long pos = 0L; pos < dirBytes;)
            {
                var data = chunk.AsSpan(0, (int)Math.Min(chunk.Length, dirBytes - pos));
                _vk.BufferGetData(b.BufCellDirectory[b.ActiveBank]!, (ulong)pos, data);
                writer.Write(data);
                pos += data.Length;
            }
        }
        else
        {
            var dir = new uint[b.CellCount];
            for (int i = 0; i < b.CellCount; i += ChunkElements)
            {
                int count = Math.Min(ChunkElements, b.CellCount - i);
                _vk.BufferGetData(b.BufCellDirectory[b.ActiveBank]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(dir.AsSpan(i, count)));
            }

            // Compact out retired dry-collar holes left by window-end SyncToDyn so persisted
            // adaptive cell pools are dense and every slot 1..liveCount is owned by dir[].
            var claimed = new ulong[(activeCells + 64) / 64];
            for (int pi = 0; pi < dir.Length; pi++)
            {
                uint entry = dir[pi];
                if (entry == 0u)
                    continue;
                uint lvl = entry >> DirLevelShift;
                uint baseId = entry & DirBaseIdMask;
                uint subCount = lvl == 0u ? 16u : (lvl == 1u ? 4u : 1u);
                if (lvl > 5u || baseId == 0u || (long)baseId + subCount - 1L > activeCells)
                    throw new InvalidOperationException("Invalid adaptive directory entry during cache save.");
                for (uint k = 0u; k < subCount; k++)
                {
                    uint id = baseId + k;
                    claimed[(int)(id >> 6)] |= 1UL << (int)(id & 63u);
                }
            }

            var prefix = new uint[claimed.Length];
            uint liveCount = 0u;
            for (int w = 0; w < claimed.Length; w++)
            {
                prefix[w] = liveCount;
                liveCount += (uint)BitOperations.PopCount(claimed[w]);
            }

            if (liveCount < (uint)activeCells)
            {
                for (int pi = 0; pi < dir.Length; pi++)
                {
                    uint entry = dir[pi];
                    if (entry == 0u)
                        continue;
                    uint oldBase = entry & DirBaseIdMask;
                    int word = (int)(oldBase >> 6);
                    ulong lowerMask = (1UL << (int)(oldBase & 63u)) - 1UL;
                    uint newBase = prefix[word] + (uint)BitOperations.PopCount(claimed[word] & lowerMask) + 1u;
                    dir[pi] = (entry & ~DirBaseIdMask) | newBase;
                }
            }

            writer.Write(checked((int)liveCount));
            for (int i = 0; i < dir.Length; i += ChunkElements)
                writer.Write(MemoryMarshal.AsBytes(dir.AsSpan(i, Math.Min(ChunkElements, dir.Length - i))));

            if (liveCount > 0u)
            {
                int batchCapCells = chunk.Length / (int)AdaptiveCellBytes;
                if (liveCount == (uint)activeCells)
                {
                    long cellBytes = (long)AdaptiveCellBytes * activeCells;
                    long batchBytes = (long)batchCapCells * (long)AdaptiveCellBytes;
                    for (long pos = 0L; pos < cellBytes;)
                    {
                        var data = chunk.AsSpan(0, (int)Math.Min(batchBytes, cellBytes - pos));
                        _vk.BufferGetData(b.BufCells[b.ActiveBank]!, AdaptiveCellBytes + (ulong)pos, data);
                        writer.Write(data);
                        pos += data.Length;
                    }
                }
                else
                {
                    for (int first = 0; first < activeCells; first += batchCapCells)
                    {
                        int count = Math.Min(batchCapCells, activeCells - first);
                        var rawSpan = chunk.AsSpan(0, count * (int)AdaptiveCellBytes);
                        _vk.BufferGetData(b.BufCells[b.ActiveBank]!, AdaptiveCellBytes * (ulong)(1 + first), rawSpan);
                        int outIdx = 0;
                        for (int k = 0; k < count; k++)
                        {
                            int cellId = 1 + first + k;
                            if ((claimed[cellId >> 6] & (1UL << (cellId & 63))) == 0UL)
                                continue;
                            if (outIdx != k)
                            {
                                rawSpan.Slice(k * (int)AdaptiveCellBytes, (int)AdaptiveCellBytes)
                                    .CopyTo(rawSpan.Slice(outIdx * (int)AdaptiveCellBytes, (int)AdaptiveCellBytes));
                            }
                            outIdx++;
                        }
                        if (outIdx > 0)
                            writer.Write(rawSpan.Slice(0, outIdx * (int)AdaptiveCellBytes));
                    }
                }
            }
        }
        long end = writer.BaseStream.Position;
        writer.BaseStream.Position = lengthOffset;
        writer.Write(end);
    }

    public bool TryLoadFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        Meter focusXMeters,
        Meter focusZMeters,
        out UnifiedSubBasinDescriptor? descriptor,
        bool clearOthers = true,
        double targetHourOfDay = 8.0,
        RockiesWeatherOverride weatherOverride = RockiesWeatherOverride.Auto)
        => TryLoadFromDiskCache(
            cachePath,
            seed,
            targetDayOfYear,
            targetHourOfDay,
            weatherOverride,
            focusXMeters,
            focusZMeters,
            out descriptor,
            out _,
            clearOthers);

    public bool TryLoadFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        Meter focusXMeters,
        Meter focusZMeters,
        out UnifiedSubBasinDescriptor? descriptor,
        out double cachedWorldTimeSec,
        bool clearOthers = true)
        => RestoreCache(
            cachePath,
            CacheKey(seed, targetDayOfYear, targetHourOfDay, weatherOverride),
            (focusXMeters, focusZMeters),
            clearOthers,
            out descriptor,
            out cachedWorldTimeSec);

    public bool TryLoadAdditionalFromDiskCache(
        string cachePath,
        int seed,
        int targetDayOfYear,
        double targetHourOfDay,
        RockiesWeatherOverride weatherOverride,
        out UnifiedSubBasinDescriptor? descriptor,
        out double cachedWorldTimeSec)
        => RestoreCache(
            cachePath,
            CacheKey(seed, targetDayOfYear, targetHourOfDay, weatherOverride),
            null,
            false,
            out descriptor,
            out cachedWorldTimeSec);

    /// <summary>Restore only the exact zero-minute domain requested by the live scheduler.</summary>
    public bool TryLoadInitialWatershed(
        string path,
        int seed,
        int dayOfYear,
        double hourOfDay,
        RockiesWeatherOverride weather,
        UnifiedSubBasinDescriptor requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        return RestoreCache(path, CacheKey(seed, dayOfYear, hourOfDay, weather), null, false, out _, out _, requested);
    }

    private bool RestoreCache(
        string path,
        WatershedKey key,
        (Meter X, Meter Z)? focus,
        bool clearOthers,
        out UnifiedSubBasinDescriptor? descriptor,
        out double cachedWorldTimeSec,
        UnifiedSubBasinDescriptor? requested = null)
    {
        UnifiedSubBasinDescriptor? loaded = null;
        double seconds = 0.0;
        bool success = File.Exists(path) && RunOnGpuThread(() =>
        {
            try
            {
                SweepRetiredCacheFiles(path);
                using var reader = new BinaryReader(
                    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 262144));
                if (!ReadKey(reader, key, out var id, out seconds))
                    return false;
                if (requested != null && (id != requested.Id || seconds != 0.0))
                    return false;
                ValidatedCachedBasin? validated = ValidateAndReadCachedBasin(reader, id, seconds, focus, requested);
                if (validated == null)
                    return false;
                loaded = CommitLoadedBasinOnWorker(reader, validated, clearOthers, setPrimary: focus != null);
                return loaded != null;
            }
            catch (Exception e) when (IsInvalidCacheException(e))
            {
                return false;
            }
        });
        descriptor = loaded;
        cachedWorldTimeSec = success ? seconds : 0.0;
        return success;
    }

    private sealed record ValidatedCachedBasin(
        UnifiedSubBasinDescriptor Descriptor,
        double WorldTimeSeconds,
        int[] Directory,
        uint[] Profiles,
        GpuStaticCell[] Statics,
        byte[] Tiles,
        byte[]? BedBytes,
        WetSnapshot Wet,
        MappedSnapshotFile? Image,
        long DynamicOffset,
        long DynamicBytes,
        long LossOffset,
        int LossBytesCount,
        byte[] TransferChunk);

    private static (WetSnapshot Wet, long DirOffset, long CellsOffset) ReadCachedWet(
        BinaryReader reader,
        in PageDirectory pages,
        GpuStaticCell[] statics,
        long owned,
        long maxRangeCells,
        byte[] chunk)
    {
        int activeCells = reader.ReadInt32();
        long maxCells = Math.Min(16L * owned, Math.Min(MaxDirectoryCellId, maxRangeCells));
        Stream stream = reader.BaseStream;
        long dirOffset = stream.Position;
        int cells = statics.Length;
        long dirBytes = 4L * cells;
        long cellBytes = (long)AdaptiveCellBytes * activeCells;
        if (activeCells < 0 || activeCells > maxCells || stream.Length - dirOffset != dirBytes + cellBytes)
            throw new InvalidDataException("Invalid adaptive surface pool extent.");

        var dir = new uint[cells];
        for (int i = 0; i < cells; i += ChunkElements)
            stream.ReadExactly(MemoryMarshal.AsBytes(dir.AsSpan(i, Math.Min(ChunkElements, cells - i))));

        ulong[] seen = activeCells == 0 ? [] : new ulong[(activeCells + 64) / 64];
        int claimedCells = 0;
        bool Claim(uint cellId)
        {
            int word = (int)(cellId >> 6);
            ulong bit = 1UL << (int)(cellId & 63u);
            if ((seen[word] & bit) != 0UL)
                return false;
            seen[word] |= bit;
            claimedCells++;
            return true;
        }

        int width = pages.Width;
        int height = pages.Height;

        for (int pi = 0; pi < cells; pi++)
        {
            uint entry = dir[pi];
            if (entry == 0u)
                continue;
            uint bioFlags = statics[pi].PackedBioFlags;
            if ((bioFlags & InBasinFlagBit) == 0u)
                throw new InvalidDataException("Out-of-basin parent owns active surface cells.");
            uint lvl = entry >> DirLevelShift;
            uint reserved = (entry >> 26) & 7u;
            uint baseId = entry & DirBaseIdMask;
            if (lvl > 5u || reserved != 0u || baseId == 0u)
                throw new InvalidDataException("Invalid adaptive directory entry.");
            if ((bioFlags & OutletFlagBit) != 0u && lvl != 0u)
                throw new InvalidDataException("Outlet parent must use W0 adaptive level.");
            uint subCount = lvl == 0u ? 16u : (lvl == 1u ? 4u : 1u);
            if ((long)baseId + subCount - 1L > activeCells)
                throw new InvalidDataException("Adaptive directory cell range exceeds active cell count.");

            if (lvl <= 2u)
            {
                for (uint k = 0u; k < subCount; k++)
                {
                    if (!Claim(baseId + k))
                        throw new InvalidDataException("Overlapping adaptive cell allocation.");
                }
            }
            else
            {
                int logical = pages.ToGridIndex(pi);
                int px = logical % width, pz = logical / width;
                int block = 1 << (int)(lvl - 2u);
                int ox = px & ~(block - 1), oz = pz & ~(block - 1);
                if (ox + block > width || oz + block > height)
                    throw new InvalidDataException("Adaptive supercell exceeds watershed bounds.");
                if (px == ox && pz == oz)
                {
                    if (!Claim(baseId))
                        throw new InvalidDataException("Overlapping adaptive supercell allocation.");
                    for (int dz = 0; dz < block; dz++)
                    {
                        for (int dx = 0; dx < block; dx++)
                        {
                            int pq = pages.ToStorageIndex(ox + dx, oz + dz);
                            if (pq < 0 || (statics[pq].PackedBioFlags & InBasinFlagBit) == 0u || dir[pq] != entry)
                                throw new InvalidDataException("Inconsistent adaptive supercell membership.");
                        }
                    }
                }
                else
                {
                    int po = pages.ToStorageIndex(ox, oz);
                    if (po < 0 || dir[po] != entry)
                        throw new InvalidDataException("Orphaned adaptive supercell parent.");
                }
            }
        }

        if (claimedCells != activeCells)
            throw new InvalidDataException("Adaptive surface cell pool contains unclaimed slots.");

        // Validate exact 2:1 spatial balance on adjacent active parents.
        for (int pi = 0; pi < cells; pi++)
        {
            uint entry = dir[pi];
            if (entry == 0u)
                continue;
            int lvl = (int)(entry >> DirLevelShift);
            int logical = pages.ToGridIndex(pi);
            int px = logical % width, pz = logical / width;
            if (px + 1 < width)
            {
                int pe = pages.ToStorageIndex(px + 1, pz);
                if (pe >= 0 && dir[pe] != 0u && Math.Abs(lvl - (int)(dir[pe] >> DirLevelShift)) > 1)
                    throw new InvalidDataException("Adaptive directory violates 2:1 spatial balance.");
            }
            if (pz + 1 < height)
            {
                int ps = pages.ToStorageIndex(px, pz + 1);
                if (ps >= 0 && dir[ps] != 0u && Math.Abs(lvl - (int)(dir[ps] >> DirLevelShift)) > 1)
                    throw new InvalidDataException("Adaptive directory violates 2:1 spatial balance.");
            }
        }

        long cellsOffset = dirOffset + dirBytes;
        if (activeCells > 0)
        {
            long maxFx = 4L * width;
            long maxFz = 4L * height;
            int chunkCells = chunk.Length / (int)AdaptiveCellBytes;
            if (chunkCells <= 0)
                throw new InvalidOperationException("Transfer chunk smaller than one adaptive surface cell.");

            stream.Position = cellsOffset;
            for (int validated = 0; validated < activeCells;)
            {
                int batchCells = Math.Min(chunkCells, activeCells - validated);
                var data = chunk.AsSpan(0, batchCells * (int)AdaptiveCellBytes);
                stream.ReadExactly(data);
                ReadOnlySpan<GpuAdaptiveSurfaceCell> span = MemoryMarshal.Cast<byte, GpuAdaptiveSurfaceCell>(data);
                for (int k = 0; k < span.Length; k++)
                {
                    uint cellId = (uint)(validated + k + 1);
                    ref readonly GpuAdaptiveSurfaceCell c = ref span[k];

                    if ((c.MetaX >> 30) != 0u)
                        throw new InvalidDataException("Adaptive surface cell has non-zero reserved MetaX bits.");
                    int fx = (int)(c.MetaX & 0x7fffu);
                    int fz = (int)((c.MetaX >> 15) & 0x7fffu);
                    if (fx >= maxFx || fz >= maxFz)
                        throw new InvalidDataException("Adaptive surface cell coordinates exceed watershed bounds.");

                    int px = fx >> 2;
                    int pz = fz >> 2;
                    if (c.MetaY != (uint)(pz * width + px))
                        throw new InvalidDataException("Adaptive surface cell parent index does not match coordinates.");

                    int pi = pages.ToStorageIndex(px, pz);
                    if (pi < 0)
                        throw new InvalidDataException("Adaptive surface cell references unmapped parent.");
                    uint entry = dir[pi];
                    if (entry == 0u)
                        throw new InvalidDataException("Adaptive surface cell references inactive directory parent.");

                    uint dirLvl = entry >> DirLevelShift;
                    uint dirBaseId = entry & DirBaseIdMask;
                    uint expectedCellId;
                    if (dirLvl == 0u)
                    {
                        expectedCellId = dirBaseId + (uint)(((fz & 3) << 2) | (fx & 3));
                    }
                    else if (dirLvl == 1u)
                    {
                        if (((fx | fz) & 1) != 0)
                            throw new InvalidDataException("Misaligned W1 adaptive surface cell coordinates.");
                        expectedCellId = dirBaseId + (uint)((fz & 2) | ((fx & 2) >> 1));
                    }
                    else
                    {
                        int alignMask = (1 << (int)dirLvl) - 1;
                        if (((fx | fz) & alignMask) != 0)
                            throw new InvalidDataException("Misaligned coarse adaptive surface cell coordinates.");
                        expectedCellId = dirBaseId;
                    }
                    if (cellId != expectedCellId)
                        throw new InvalidDataException("Adaptive surface cell slot does not match directory entry.");

                    if ((c.MetaZ & ~CellMetaZValidMask) != 0u)
                        throw new InvalidDataException("Adaptive surface cell has non-zero reserved MetaZ bits.");
                    uint cellLvl = c.MetaZ & 7u;
                    if (cellLvl > 5u || cellLvl != dirLvl)
                        throw new InvalidDataException("Adaptive surface cell level does not match directory.");

                    uint parentBioFlags = statics[pi].PackedBioFlags;
                    uint expectedOutlet = (dirLvl == 0u && (parentBioFlags & OutletFlagBit) != 0u) ? CellMetaOutletBit : 0u;
                    if ((c.MetaZ & CellMetaOutletBit) != expectedOutlet)
                        throw new InvalidDataException("Adaptive surface cell outlet flag does not match terrain.");

                    uint expectedRock = dirLvl <= 2u ? (parentBioFlags >> 26) : 0u;
                    if (((c.MetaZ >> 9) & 0x3fu) != expectedRock)
                        throw new InvalidDataException("Adaptive surface cell rock drag code does not match terrain.");

                    if (!float.IsFinite(c.GeomX)
                        || !float.IsFinite(c.GeomY) || c.GeomY < 0f
                        || !float.IsFinite(c.GeomZ)
                        || !float.IsFinite(c.GeomW) || c.GeomW < 0f
                        || !float.IsFinite(BitConverter.UInt32BitsToSingle(c.FluxX))
                        || !float.IsFinite(BitConverter.UInt32BitsToSingle(c.FluxY))
                        || !float.IsFinite(BitConverter.UInt32BitsToSingle(c.FluxZ))
                        || !float.IsFinite(BitConverter.UInt32BitsToSingle(c.FluxW))
                        || !float.IsFinite(c.PredX)
                        || !float.IsFinite(c.PredY)
                        || !float.IsFinite(c.PredZ)
                        || !float.IsFinite(c.PredW))
                        throw new InvalidDataException("Adaptive surface cell contains non-finite or invalid payload.");
                }
                validated += batchCells;
            }
        }

        var wet = new WetSnapshot(activeCells)
        {
            StreamUpload = (gpu, b) =>
            {
                var vk = gpu._vk!;
                for (int i = 0; i < dir.Length; i += ChunkElements)
                {
                    int count = Math.Min(ChunkElements, dir.Length - i);
                    vk.BufferUpdate(b.BufCellDirectory[0]!, 4UL * (ulong)i, MemoryMarshal.AsBytes(dir.AsSpan(i, count)));
                }
                if (cellBytes > 0L)
                {
                    long alignedChunkBytes = chunk.Length & ~63;
                    stream.Position = cellsOffset;
                    for (long pos = 0L; pos < cellBytes;)
                    {
                        var data = chunk.AsSpan(0, (int)Math.Min(alignedChunkBytes, cellBytes - pos));
                        stream.ReadExactly(data);
                        vk.BufferUpdate(b.BufCells[0]!, AdaptiveCellBytes + (ulong)pos, data);
                        pos += data.Length;
                    }
                }
            }
        };
        return (wet, dirOffset, cellsOffset);
    }

    // Pure validation and read stage — touches zero resident state so corrupt or truncated
    // cache files leave live watersheds completely untouched.
    private ValidatedCachedBasin? ValidateAndReadCachedBasin(
        BinaryReader r,
        UnifiedSubBasinId id,
        double seconds,
        (Meter X, Meter Z)? focus,
        UnifiedSubBasinDescriptor? requested)
    {
        double ReadFiniteDouble()
        {
            double value = r.ReadDouble();
            if (!double.IsFinite(value))
                throw new InvalidDataException("Nonfinite water cache field.");
            return value;
        }

        int w = r.ReadInt32(), h = r.ReadInt32(), cells = r.ReadInt32();
        long owned = r.ReadInt64();
        float cachedDatumMeters = r.ReadSingle();
        if (w <= 0 || h <= 0 || (long)w * h > int.MaxValue || cells < 1 || cells > w * h
            || owned < 1 || owned > cells
            || !float.IsFinite(cachedDatumMeters) || cachedDatumMeters != MathF.Floor(cachedDatumMeters)
            || cells > _vk!.MaxStorageBufferRangeBytes / Marshal.SizeOf<GpuDynCell>())
            return null;

        Meter ox = Meter.Create(ReadFiniteDouble());
        Meter oz = Meter.Create(ReadFiniteDouble());
        Meter dx = Meter.Create(ReadFiniteDouble());
        var area = AreaM2.SquareMeters(ReadFiniteDouble());
        var runoff = DischargeM3PerSec.M3PerSec(ReadFiniteDouble());
        Meter minElev = Meter.Create(ReadFiniteDouble());
        Meter maxElev = Meter.Create(ReadFiniteDouble());
        Meter pourElev = Meter.Create(ReadFiniteDouble());
        long originX = r.ReadInt64(), originZ = r.ReadInt64();
        long minX = r.ReadInt64(), maxX = r.ReadInt64(), minZ = r.ReadInt64(), maxZ = r.ReadInt64();
        long pourX = r.ReadInt64(), pourZ = r.ReadInt64();
        int pourCellX = r.ReadInt32(), pourCellZ = r.ReadInt32();
        (long X, long Z)? sector = r.ReadBoolean() ? (r.ReadInt64(), r.ReadInt64()) : null;
        if (dx != WorldGrid.L0Meters || (uint)pourCellX >= (uint)w || (uint)pourCellZ >= (uint)h || maxElev < minElev)
            return null;

        int faceCount = r.ReadInt32();
        if ((uint)faceCount > (uint)cells || 13L * faceCount > r.BaseStream.Length - r.BaseStream.Position)
            return null;
        var faces = new UnifiedOutletFace[faceCount];
        for (int i = 0; i < faceCount; i++)
        {
            int logical = r.ReadInt32(), sx = r.ReadInt32(), sz = r.ReadInt32();
            if ((uint)logical >= (uint)(w * h) || (i > 0 && logical <= faces[i - 1].LogicalCell))
                return null;
            bool controlled = r.ReadBoolean();
            faces[i] = new UnifiedOutletFace(
                logical,
                sx,
                sz,
                controlled ? Meter.Create(ReadFiniteDouble()) : null,
                controlled ? Meter.Create(ReadFiniteDouble()) : Meter.Zero);
        }

        int pageCount = r.ReadInt32();
        int pageCols = checked((int)(((long)w + (PageSideParents - 1)) / PageSideParents));
        int pageRows = checked((int)(((long)h + (PageSideParents - 1)) / PageSideParents));
        if (pageCount < 0 || pageCount > (long)pageCols * pageRows || pageCount * 16L > r.BaseStream.Length - r.BaseStream.Position)
            return null;
        var land = new (long Ix, long Iz)[pageCount];
        for (int i = 0; i < pageCount; ++i)
            land[i] = (r.ReadInt64(), r.ReadInt64());

        int[] directory = ReadArray<int>(r, 0L, (long)pageCols * pageRows);
        var pages = new PageDirectory(w, h, cells, directory);
        if (directory.Length != 0)
        {
            var expected = UnifiedSubBasinId.FromPourPoint(pourX, pourZ);
            if (sector is { } owner
                && (WorldGrid.ParentCoord(pourX, WorldGrid.LevelsL7ToL3) != owner.X
                    || WorldGrid.ParentCoord(pourZ, WorldGrid.LevelsL7ToL3) != owner.Z))
                return null;
            if ((long)pageCount * PageCellCount != cells || owned != cells || id != expected)
                return null;
            for (int i = 0; i < pageCount; ++i)
            {
                long column = land[i].Ix - originX, row = land[i].Iz - originZ;
                if ((ulong)column >= (ulong)(w / PageSideParents)
                    || (ulong)row >= (ulong)(h / PageSideParents)
                    || directory[row * pageCols + column] != i * PageCellCount + 1)
                    return null;
            }
        }

        var descriptor = new UnifiedSubBasinDescriptor(
            id,
            new UnifiedSubBasinGridBounds(ox, oz, w, h, dx),
            area,
            owned,
            pourCellX,
            pourCellZ,
            minElev,
            maxElev,
            pourElev,
            faces,
            new UnifiedSubBasinL3Extent(minX, maxX, minZ, maxZ, originX, originZ, pourX, pourZ, land),
            runoff,
            sector);

        if (requested is { } target
            && (target.PublicationSector != sector || target.GridWidth != w || target.GridHeight != h
                || target.OriginXMeters != ox || target.OriginZMeters != oz || target.CellSizeMeters != dx
                || target.OriginL3Ix != originX || target.OriginL3Iz != originZ || target.InBasinCellCount != owned
                || target.PourPointL3Ix != pourX || target.PourPointL3Iz != pourZ
                || target.PourPointCellX != pourCellX || target.PourPointCellZ != pourCellZ
                || !target.OutletFaces.SequenceEqual(faces)
                || !target.InteriorL3Cells.AsSpan().SequenceEqual(land)))
            return null;

        if (focus is { } point)
        {
            if (sector is { } publisher
                && (WorldGrid.WorldToCoordLong(WorldGridLevel.L7, point.X) != publisher.X
                    || WorldGrid.WorldToCoordLong(WorldGridLevel.L7, point.Z) != publisher.Z))
                return null;
            if (!descriptor.TryWorldToCell(point.X, point.Z, out int fx, out int fz))
                return null;
            if (pages.ToStorageIndex(fx, fz) < 0)
                return null;
        }

        // Full CPU profile has one offset plus up to 161 words per cell (v46 without 4*n edge words).
        uint[] profiles = ReadArray<uint>(r, 1L, 162L * cells);
        GpuStaticCell[] statics = ReadArray<GpuStaticCell>(r, cells, cells);

        // Validate finite static fields, exact in-basin cell count, and persisted integer datum.
        int actualOwned = 0;
        double sumElev = 0.0;
        for (int i = 0; i < cells; i++)
        {
            ref readonly var s = ref statics[i];
            if (!float.IsFinite(s.ElevAslMeters) || !float.IsFinite(s.RegolithDepthMeters)
                || !float.IsFinite(s.D50Meters) || s.D50Meters < 0f)
                return null;
            if ((s.PackedBioFlags & InBasinFlagBit) != 0u)
            {
                if (s.D50Meters <= 0f)
                    return null;
                actualOwned++;
                sumElev += s.ElevAslMeters;
            }
        }
        if (actualOwned != owned)
            return null;
        float expectedDatum = actualOwned > 0 ? MathF.Floor((float)(sumElev / actualOwned)) : 0f;
        if (cachedDatumMeters != expectedDatum)
            return null;

        foreach (var face in faces)
        {
            int pi = pages.ToStorageIndex(face.LogicalCell);
            if (pi < 0 || (statics[pi].PackedBioFlags & InBasinAndOutletFlags) != InBasinAndOutletFlags)
                return null;
            int neighbor = face.ReceiverCell(w, h);
            if (neighbor < 0)
                continue;
            int next = pages.ToStorageIndex(neighbor);
            if (next >= 0 && (statics[next].PackedBioFlags & InBasinFlagBit) != 0u)
                return null;
        }

        ChannelHypsometry.Validate(profiles, statics);

        int stride = Marshal.SizeOf<GpuDynCell>();
        long dynamicBytes = (long)stride * cells;
        if (r.ReadInt32() != cells || dynamicBytes > r.BaseStream.Length - r.BaseStream.Position)
            return null;
        long dynamicOffset = r.BaseStream.Position;
        byte[] chunk = new byte[Math.Max((int)AdaptiveCellBytes, stride * Math.Min(ChunkElements, cells))];
        int dynBatchCells = chunk.Length / stride;
        for (int i = 0; i < cells;)
        {
            int count = Math.Min(dynBatchCells, cells - i);
            var data = chunk.AsSpan(0, count * stride);
            r.BaseStream.ReadExactly(data);
            foreach (ref readonly var d in MemoryMarshal.Cast<byte, GpuDynCell>(data))
            {
                if (!float.IsFinite(d.SnowWaterEquivMeters) || d.SnowWaterEquivMeters < 0f
                    || !float.IsFinite(d.SoilWater) || d.SoilWater < 0f
                    || !float.IsFinite(d.SurfaceDepth) || d.SurfaceDepth < 0f
                    || !float.IsFinite(d.CumInfil) || d.CumInfil < 0f
                    || !float.IsFinite(d.QxE) || !float.IsFinite(d.QzS)
                    || !float.IsFinite(d.CanopyStore) || d.CanopyStore < 0f
                    || !float.IsFinite(d.LossAccum) || d.LossAccum < 0f)
                    return null;
            }
            i += count;
        }

        int lossBytes = LossBytes(cells);
        if (r.ReadInt32() != lossBytes || lossBytes > r.BaseStream.Length - r.BaseStream.Position)
            return null;
        long lossOffset = r.BaseStream.Position;
        r.BaseStream.Position += lossBytes;

        long tileBytes = 4L * ((w + 15) / 16) * ((h + 15) / 16);
        byte[] tiles = ReadArray<byte>(r, tileBytes, tileBytes);

        long bedHeader = BedDeltaLayout.HeaderBytes(cells);
        int bedLength = r.ReadInt32();
        long bedOffset = r.BaseStream.Position;
        if (bedLength < bedHeader || bedLength > bedHeader + 64L * owned || bedLength > Array.MaxLength
            || bedLength > r.BaseStream.Length - bedOffset)
            return null;
        r.BaseStream.Position = bedOffset + BedDeltaLayout.SlotCountByteOffset(cells);
        int slots = r.ReadInt32();
        if (slots < 0 || BedDeltaLayout.TotalBytes(cells, slots) != bedLength)
            return null;

        var seen = new bool[slots + 1];
        int markedOutlets = 0;
        r.BaseStream.Position = bedOffset + 8L * cells;
        for (int i = 0; i < cells;)
        {
            int count = Math.Min(chunk.Length / 4, cells - i);
            var data = chunk.AsSpan(0, 4 * count);
            r.BaseStream.ReadExactly(data);
            foreach (var slot in MemoryMarshal.Cast<byte, int>(data))
            {
                uint flags = statics[i++].PackedBioFlags;
                if ((flags & OutletFlagBit) != 0u)
                    markedOutlets++;
                bool valid = (flags & InBasinFlagBit) != 0u;
                if (slot == 0)
                    continue;
                if (!valid || (uint)slot > (uint)slots || seen[slot])
                    return null;
                seen[slot] = true;
            }
        }
        if (markedOutlets != faceCount || Array.IndexOf(seen, false, 1) >= 0)
            return null;

        // Validate effective regolith thickness against persisted BedDelta Section 0 mean deltas:
        // excavated bedload deposits can carry negative base RegolithDepthMeters offset by positive bedMean.
        r.BaseStream.Position = bedOffset;
        for (int i = 0; i < cells;)
        {
            int count = Math.Min(chunk.Length / 4, cells - i);
            var data = chunk.AsSpan(0, 4 * count);
            r.BaseStream.ReadExactly(data);
            foreach (float bedMean in MemoryMarshal.Cast<byte, float>(data))
            {
                if (!float.IsFinite(bedMean))
                    return null;
                float effective = statics[i++].RegolithDepthMeters + bedMean;
                if (effective < -0.0001f || (bedMean <= 0f && effective < 0f))
                    return null;
            }
        }

        // Validate BedDelta Section 1 surface ice thickness (finite and non-negative).
        for (int i = 0; i < cells;)
        {
            int count = Math.Min(chunk.Length / 4, cells - i);
            var data = chunk.AsSpan(0, 4 * count);
            r.BaseStream.ReadExactly(data);
            foreach (float iceMeters in MemoryMarshal.Cast<byte, float>(data))
            {
                if (!float.IsFinite(iceMeters) || iceMeters < 0f)
                    return null;
            }
            i += count;
        }

        // Validate BedDelta Section 4 persistent 4x4 subcell bed deltas (finite).
        if (slots > 0)
        {
            r.BaseStream.Position = bedOffset + bedHeader;
            long subcellFloats = 16L * slots;
            for (long i = 0L; i < subcellFloats;)
            {
                int count = (int)Math.Min(chunk.Length / 4, subcellFloats - i);
                var data = chunk.AsSpan(0, 4 * count);
                r.BaseStream.ReadExactly(data);
                foreach (float dz in MemoryMarshal.Cast<byte, float>(data))
                {
                    if (!float.IsFinite(dz))
                        return null;
                }
                i += count;
            }
        }

        r.BaseStream.Position = bedOffset + bedLength;
        long maxRangeCells = (long)(_vk.MaxStorageBufferRangeBytes & ~3u) / (long)AdaptiveCellBytes - 1L;
        var (wet, dirOffset, cellsOffset) = ReadCachedWet(r, pages, statics, owned, maxRangeCells, chunk);

        MappedSnapshotFile? image = null;
        byte[]? bed = null;
        long wetBytes = 4L * cells + (long)AdaptiveCellBytes * wet.ActiveCells;
        if (MapPublication(cells, bedLength, wetBytes))
        {
            image = new MappedSnapshotFile(
                (FileStream)r.BaseStream,
                dynamicOffset,
                bedOffset,
                bedLength,
                slots,
                dirOffset,
                cellsOffset);
        }
        else
        {
            bed = new byte[bedLength];
            r.BaseStream.Position = bedOffset;
            r.BaseStream.ReadExactly(bed);
        }

        return new ValidatedCachedBasin(
            descriptor,
            seconds,
            directory,
            profiles,
            statics,
            tiles,
            bed,
            wet,
            image,
            dynamicOffset,
            dynamicBytes,
            lossOffset,
            lossBytes,
            chunk);
    }

    private UnifiedSubBasinDescriptor CommitLoadedBasinOnWorker(
        BinaryReader r,
        ValidatedCachedBasin loaded,
        bool clearOthers,
        bool setPrimary)
    {
        UnifiedSubBasinId id = loaded.Descriptor.Id;
        MappedSnapshotFile? image = loaded.Image;
        ResidentSubBasin state;
        try
        {
            if (clearOthers)
                FreeAllBasinsOnWorker();
            else
                EvictSingleBasinOnWorker(id);

            state = CreateResidentBasinBuffersOnWorker(
                loaded.Descriptor,
                loaded.Statics,
                null,
                loaded.Tiles,
                loaded.Profiles,
                loaded.BedBytes,
                loaded.Wet,
                loaded.Directory,
                image: image,
                clearDynamics: false);
        }
        catch
        {
            image?.DisposeUnpublished();
            throw;
        }

        try
        {
            r.BaseStream.Position = loaded.LossOffset;
            for (int pos = 0; pos < loaded.LossBytesCount;)
            {
                var data = loaded.TransferChunk.AsSpan(0, Math.Min(loaded.TransferChunk.Length, loaded.LossBytesCount - pos));
                r.BaseStream.ReadExactly(data);
                _vk!.BufferUpdate(state.BufLoss!, (ulong)pos, data);
                pos += data.Length;
            }
            r.BaseStream.Position = loaded.DynamicOffset;
            if (image != null)
            {
                state.Published = MappedSnapshot(state, image, loaded.Wet.ActiveCells);
            }
            else
            {
                for (long pos = 0L; pos < loaded.DynamicBytes;)
                {
                    var data = loaded.TransferChunk.AsSpan(0, (int)Math.Min(loaded.TransferChunk.Length, loaded.DynamicBytes - pos));
                    r.BaseStream.ReadExactly(data);
                    foreach (var bank in state.BufDyn)
                        _vk!.BufferUpdate(bank!, (ulong)pos, data);
                    pos += data.Length;
                }
            }
        }
        catch
        {
            if (state.Published == null)
                image?.DisposeUnpublished();
            FreeSingleBasinOnWorker(state);
            throw;
        }

        state.LastCanonicalMinute = (long)(loaded.WorldTimeSeconds / 60.0);
        _residentBasins[id] = state;
        _residentIdSet[id] = 1;
        ResidentSubBasin? prevPrimary = _primaryBasin;
        if (setPrimary || _primaryBasin == null)
        {
            PublishPrimary(state);
            Volatile.Write(ref _primaryTotalTileCount, state.TileCount);
        }
        bool switchedPrimary = !ReferenceEquals(prevPrimary, _primaryBasin);
        RecalcVramStatsOnWorker();
        if (clearOthers || (_activeOnly && switchedPrimary))
            WithdrawAllPublicationsOnWorker();
        return loaded.Descriptor;
    }
}
