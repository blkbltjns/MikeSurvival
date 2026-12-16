using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace MikeSurvival.Model;

/// <summary>Historical forest pages owned by the active L7 and its eight neighbors.
/// The worker never inserts a cell into live gameplay or mutates an existing one.</summary>
internal sealed class EcoBaselineWindow : IDisposable
{
    private readonly object _gate = new();
    private readonly SortedDictionary<(long X, long Z), Sector> _sectors = new();
    private (long X, long Z)? _focus;
    private long _frontier;
    private Thread? _thread;
    private bool _stop;
    private bool _working;
    private Exception? _error;

    public Exception? Failure
    {
        get
        {
            lock (_gate)
            {
                if (_error != null) return _error;
                foreach (var sector in _sectors.Values)
                    if (sector.Failure != null) return sector.Failure;
                return null;
            }
        }
    }

    private static (long X, long Z) SectorOf(long x, long z) =>
        (WorldGrid.ParentCoord(x, WorldGrid.LevelsL7ToL3), WorldGrid.ParentCoord(z, WorldGrid.LevelsL7ToL3));

    private sealed class Sector : IDisposable
    {
        internal readonly Queue<(int X, int Z)> Pending = new();
        internal readonly HashSet<(int X, int Z)> Requested = new();
        internal readonly Dictionary<(int X, int Z), Record> Ready = new();
        internal long Service;
        internal int Done;
        internal Exception? Failure;
        internal long StoredBytes;

        // Only untouched baselines enter the session file. All population indices
        // are held in memory. There is one writer and no cross-process format.
        private FileStream? _file;
        private bool _retired;

        internal Record? Append(EcohydrologyField.Prepared prepared)
        {
            lock (this)
            {
                if (_retired) return null;
                _file ??= new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
                var record = Record.Store(prepared, _file);
                Interlocked.Exchange(ref StoredBytes, _file.Position);
                return record;
            }
        }

        internal EcohydrologySubCellState? Read(Record record)
        {
            lock (this) return _retired ? null : record.Load(_file!);
        }

        public void Dispose()
        {
            lock (this)
            {
                _retired = true;
                _file?.Dispose();
                _file = null;
            }
        }
    }

    public void Focus(long x, long z)
    {
        List<Sector>? retired = null;
        lock (_gate)
        {
            if (_stop || _focus == (x, z)) return;
            _focus = (x, z);
            foreach (var key in new List<(long X, long Z)>(_sectors.Keys))
            {
                if (Math.Abs(key.X - x) <= 1 && Math.Abs(key.Z - z) <= 1) continue;
                (retired ??= new()).Add(_sectors[key]);
                _sectors.Remove(key);
            }
            Monitor.PulseAll(_gate);
        }
        if (retired != null) foreach (var sector in retired) sector.Dispose();
    }

    public void Request(EcohydrologyField eco, UnifiedSubBasinDescriptor basin)
    {
        var key = SectorOf(basin.PourPointL3Ix, basin.PourPointL3Iz);
        lock (_gate)
        {
            _focus ??= key;
            var center = _focus.Value;
            if (_stop || Math.Abs(key.X - center.X) > 1 || Math.Abs(key.Z - center.Z) > 1) return;
            if (!_sectors.TryGetValue(key, out var sector))
                _sectors.Add(key, sector = new Sector());
            bool empty = sector.Pending.Count == 0;
            foreach (var (ix, iz) in basin.InteriorL3Cells)
            {
                if (!StageBCoverageManager.OwnsPublicPage(basin, ix, iz)) continue;
                var page = (checked((int)ix), checked((int)iz));
                if (sector.Requested.Add(page)) sector.Pending.Enqueue(page);
            }
            if (!empty || sector.Pending.Count == 0) return;
            sector.Service = Math.Max(sector.Service, _frontier);
            if (_thread == null)
            {
                _thread = new Thread(() => Run(eco))
                {
                    IsBackground = true, Name = "Ecohydrology-L7", Priority = ThreadPriority.BelowNormal
                };
                _thread.Start();
            }
            Monitor.PulseAll(_gate);
        }
    }

    // Supersede unfinished writes when historical weather inputs change. A
    // returning foreground cell with player edits always wins over preparation.
    public void Invalidate()
    {
        List<Sector> retired = new();
        lock (_gate)
        {
            foreach (var key in new List<(long X, long Z)>(_sectors.Keys))
            {
                var old = _sectors[key];
                retired.Add(old);
                var sector = _sectors[key] = new Sector { Service = Math.Max(old.Service, _frontier) };
                foreach (var page in old.Requested)
                {
                    sector.Requested.Add(page);
                    sector.Pending.Enqueue(page);
                }
            }
            Monitor.PulseAll(_gate);
        }
        foreach (var sector in retired) sector.Dispose();
    }

    public bool TrySummary(int x, int z, out EcoCompactedCellSummary summary)
    {
        lock (_gate)
        {
            if (_sectors.TryGetValue(SectorOf(x, z), out var s) && s.Ready.TryGetValue((x, z), out var record))
            {
                summary = record.Summary;
                return true;
            }
            summary = default;
            return false;
        }
    }

    public EcohydrologySubCellState? Restore(int x, int z)
    {
        var key = SectorOf(x, z);
        Sector? sector;
        Record record;
        lock (_gate)
            if (!_sectors.TryGetValue(key, out sector) || !sector.Ready.TryGetValue((x, z), out record)) return null;
        EcohydrologySubCellState? cell;
        try { cell = sector.Read(record); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                if (sector.Ready.Remove((x, z))) sector.Done--;
                sector.Failure = ex;
                Monitor.PulseAll(_gate);
            }
            return null;
        }
        lock (_gate) return _sectors.TryGetValue(key, out var current) && current == sector ? cell : null;
    }

    public long StoredBytes
    {
        get
        {
            long bytes = 0;
            lock (_gate)
                foreach (var sector in _sectors.Values)
                    bytes += Interlocked.Read(ref sector.StoredBytes);
            return bytes;
        }
    }

    public (int Requested, int Completed) Progress(long x, long z)
    {
        lock (_gate) return _sectors.TryGetValue((x, z), out var s) ? (s.Requested.Count, s.Done) : default;
    }

    private Sector? Next(out int weight)
    {
        Sector? choice = null;
        weight = 1;
        foreach (var pair in _sectors)
            if (pair.Value.Failure == null && pair.Value.Pending.Count > 0 && (choice == null || pair.Value.Service < choice.Service))
            {
                choice = pair.Value;
                weight = _focus == pair.Key ? 8 : 1;
            }
        return choice;
    }

    private void Run(EcohydrologyField eco)
    {
        try
        {
            long resume = 0;
            while (true)
            {
                Sector? sector;
                (int X, int Z) page;
                int weight;
                lock (_gate)
                {
                    while (true)
                    {
                        if (_stop) return;
                        sector = Next(out weight);
                        long delay = resume - Stopwatch.GetTimestamp();
                        if (sector == null) Monitor.Wait(_gate);
                        else if (delay > 0) Monitor.Wait(_gate, checked((int)(1 + 1000L * delay / Stopwatch.Frequency)));
                        else break;
                    }
                    _working = true;
                    _frontier = sector.Service;
                    page = sector.Pending.Dequeue();
                }

                long start = Stopwatch.GetTimestamp();
                Prepare(eco, sector, page);
                long now = Stopwatch.GetTimestamp();
                long cost = Math.Max(1, now - start);
                resume = now + cost; // [D] At most half of one background core.
                lock (_gate)
                {
                    sector.Service += (cost + weight - 1) / weight;
                    _working = false;
                    Monitor.PulseAll(_gate);
                }
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                _error = ex;
                _working = false;
                Monitor.PulseAll(_gate);
            }
        }
    }

    private void Prepare(EcohydrologyField eco, Sector sector, (int X, int Z) page)
    {
        var job = eco.Acquire(page, out _);
        if (job == null)
        {
            lock (_gate) sector.Done++;
            return;
        }
        try
        {
            lock (_gate)
                if (!_sectors.TryGetValue(SectorOf(page.X, page.Z), out var current) || current != sector) return;
            var prepared = job.Result.Value;
            try
            {
                if (sector.Append(prepared) is { } record)
                    lock (_gate)
                    {
                        sector.Ready.Add(page, record);
                        sector.Done++;
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A partial write never publishes. Independent sectors can
                // still progress, and foreground cells compute normally.
                lock (_gate) sector.Failure = ex;
            }
        }
        finally { eco.Release(page, job); }
    }

    public void WaitForIdle()
    {
        lock (_gate)
        {
            while (!_stop && _error == null && (_working || Next(out _) != null)) Monitor.Wait(_gate);
            if (Failure is { } error) throw new InvalidOperationException("Historical forest preparation failed.", error);
        }
    }

    public void Dispose()
    {
        List<Sector> retired;
        lock (_gate)
        {
            _stop = true;
            retired = new(_sectors.Values);
            _sectors.Clear();
            Monitor.PulseAll(_gate);
        }
        if (_thread != Thread.CurrentThread) _thread?.Join();
        foreach (var sector in retired) sector.Dispose();
    }

    internal readonly record struct Record(
        int X, int Z, long Offset, int Trees, int Shrubs, int Logs, int Sticks, int Stumps,
        EcoCompactedCellSummary Summary, Fraction Saturation, Meter RegolithDepthMeters, EcoSiteCondition Site)
    {
        internal static Record Store(EcohydrologyField.Prepared prepared, FileStream file)
        {
            var b = prepared.Baseline;
            long offset = file.Seek(0, SeekOrigin.End);
            void Write<T>(T[] items) where T : unmanaged => file.Write(MemoryMarshal.AsBytes(items.AsSpan()));
            Write(b.Trees);
            Write(b.Shrubs);
            Write(b.FallenLogs);
            Write(b.Sticks);
            Write(b.Stumps);
            file.Flush();
            return new(prepared.Cell.SubX, prepared.Cell.SubZ, offset, b.Trees.Length, b.Shrubs.Length, b.FallenLogs.Length,
                b.Sticks.Length, b.Stumps.Length, prepared.Summary,
                b.InitialSoilSaturationFrac, b.RegolithDepthMeters, b.CoreSiteCondition);
        }

        internal EcohydrologySubCellState Load(FileStream file)
        {
            file.Position = Offset;
            T[] Read<T>(int count) where T : unmanaged
            {
                if (count == 0) return Array.Empty<T>();
                var items = new T[count];
                var bytes = MemoryMarshal.AsBytes(items.AsSpan());
                while (!bytes.IsEmpty)
                {
                    int n = file.Read(bytes);
                    if (n == 0) throw new EndOfStreamException();
                    bytes = bytes[n..];
                }
                return items;
            }

            var baseline = new EcoSpinupBaseline(
                Read<EcoTree>(Trees), Read<EcoShrubPatch>(Shrubs), Read<EcoFallenLog>(Logs),
                Summary.GrassLiveBiomass, Summary.GrassCuredBiomass, Summary.GrassCuringFrac,
                Saturation, RegolithDepthMeters, Summary.LastUpdatedWorldTime, Site,
                Read<EcoStick>(Sticks), Read<EcoStump>(Stumps));
            var cell = new EcohydrologySubCellState { SubX = X, SubZ = Z, Baseline = baseline };
            EcohydrologyField.RestoreToBaseline(cell);
            return cell;
        }
    }
}
