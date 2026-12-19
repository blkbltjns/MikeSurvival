using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal const int PlanesPerBank = StageBLayout.PlanesPerBank;

    // Logical routes are row-major survey addresses; only the final storage lookup uses the
    // tile directory. Page 0 is a shared inactive tile covering all empty regions.
    internal sealed class PackedGrid
    {
        private const int SideL0 = WorldGrid.L0PerL3Axis;
        private const int TileCells = StageBLayout.TileCellCount;
        private readonly int[] _tiles;

        public readonly int Count;
        public readonly int Width;
        public readonly int Height;
        public readonly int TilesX;
        public readonly int TilesZ;
        public readonly uint[] Directory;
        public readonly uint[] Flags;
        public readonly uint[] InBasinTiles;
        public readonly StageBSubBasinInput ResolvedInput;

        public PackedGrid(StageBSubBasinInput input, bool background = false)
        {
            UnifiedSubBasinDescriptor survey = input.Basin;
            Width = survey.GridWidth;
            Height = survey.GridHeight;
            TilesX = (Width + StageBLayout.TileSize - 1) / StageBLayout.TileSize;
            TilesZ = (Height + StageBLayout.TileSize - 1) / StageBLayout.TileSize;
            Directory = new uint[checked(TilesX * TilesZ)];

            int coarseWidth = (Width + SideL0 - 1) / SideL0;
            int coarseHeight = (Height + SideL0 - 1) / SideL0;
            var coverage = new byte[checked(coarseWidth * coarseHeight)];
            bool rectangular = survey.InteriorL3Cells.Length == 0;
            // A rectangular survey reserves a one-cell exterior halo perimeter.
            if (rectangular)
                Array.Fill(coverage, (byte)2);

            foreach (var (ix, iz) in survey.InteriorL3Cells)
            {
                int x = checked((int)(ix - survey.OriginL3Ix));
                int z = checked((int)(iz - survey.OriginL3Iz));
                if ((uint)x >= (uint)coarseWidth || (uint)z >= (uint)coarseHeight)
                    throw new ArgumentException("Sub-basin interior L3 cell lies outside its survey grid bounds.");
                for (int j = Math.Max(0, z - 1); j <= Math.Min(z + 1, coarseHeight - 1); ++j)
                for (int i = Math.Max(0, x - 1); i <= Math.Min(x + 1, coarseWidth - 1); ++i)
                {
                    int k = j * coarseWidth + i;
                    if (coverage[k] == 0)
                        coverage[k] = 1;
                }
                coverage[z * coarseWidth + x] = 2;
            }

            // Allocate each 16x16 tile once even where multiple L3 survey cells intersect it.
            var pages = new List<int> { -1 };
            for (int z = 0; z < TilesZ; ++z)
            for (int x = 0; x < TilesX; ++x)
            {
                bool needed = false;
                int lastX = (Math.Min((x + 1) * StageBLayout.TileSize, Width) - 1) / SideL0;
                int lastZ = (Math.Min((z + 1) * StageBLayout.TileSize, Height) - 1) / SideL0;
                for (int j = z * StageBLayout.TileSize / SideL0; j <= lastZ; ++j)
                for (int i = x * StageBLayout.TileSize / SideL0; i <= lastX; ++i)
                    needed |= coverage[j * coarseWidth + i] != 0;
                if (!needed)
                    continue;

                int tile = z * TilesX + x;
                Directory[tile] = StageBLayout.EncodeTileDirectoryEntry(checked(pages.Count * TileCells), StageBLayout.TileHasHalo);
                pages.Add(tile);
            }

            _tiles = pages.ToArray();
            Count = checked(_tiles.Length * TileCells);
            Flags = new uint[Count];
            Parallel.For(1, _tiles.Length, new ParallelOptions { MaxDegreeOfParallelism = background ? 2 : -1 }, page =>
            {
                int tile = _tiles[page];
                int x0 = (tile % TilesX) * StageBLayout.TileSize;
                int z0 = (tile / TilesX) * StageBLayout.TileSize;
                uint tag = Directory[tile];
                for (int j = 0; j < StageBLayout.TileSize && z0 + j < Height; ++j)
                for (int i = 0; i < StageBLayout.TileSize && x0 + i < Width; ++i)
                {
                    int x = x0 + i;
                    int z = z0 + j;
                    byte kind = coverage[(z / SideL0) * coarseWidth + x / SideL0];
                    if (kind == 0)
                        continue;
                    bool owned = kind == 2 && (!rectangular || (x > 0 && z > 0 && x + 1 < Width && z + 1 < Height));
                    Flags[page * TileCells + j * StageBLayout.TileSize + i] =
                        StageBLayout.FlagActiveHalo | (owned ? StageBLayout.FlagInBasin : 0u);
                    if (owned)
                        tag |= StageBLayout.TileHasInBasin;
                }
                Directory[tile] = tag;
            });

            var inBasin = new List<uint>(_tiles.Length);
            for (int tile = 0; tile < Directory.Length; ++tile)
            {
                if ((Directory[tile] & StageBLayout.TileHasInBasin) != 0u)
                    inBasin.Add((uint)tile);
            }
            InBasinTiles = inBasin.ToArray();

            ResolvedInput = input.ResolveBoundary(IsOwned);
            foreach (var face in ResolvedInput.Basin.OutletFaces)
                Flags[Pack(face.LogicalCell)] |= StageBLayout.FlagOutletCell;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pack(int logicalIndex)
            => Pack(logicalIndex, Width, TilesX, Directory);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Pack(int logicalIndex, int width, int tilesX, uint[] directory)
        {
            int z = logicalIndex / width;
            int x = logicalIndex - z * width;
            int tile = (z / StageBLayout.TileSize) * tilesX + x / StageBLayout.TileSize;
            return StageBLayout.DecodeTileBase(directory[tile])
                + (z % StageBLayout.TileSize) * StageBLayout.TileSize
                + (x % StageBLayout.TileSize);
        }

        public bool IsOwned(int index)
            => (uint)index < (uint)(Width * Height) && (Flags[Pack(index)] & StageBLayout.FlagInBasin) != 0u;

        public bool IsActive(int index)
            => (uint)index < (uint)(Width * Height) && (Flags[Pack(index)] & StageBLayout.FlagActiveHalo) != 0u;

        public int Logical(int packedIndex)
        {
            int tile = _tiles[packedIndex / TileCells];
            if (tile < 0)
                return -1;
            int x = (tile % TilesX) * StageBLayout.TileSize + packedIndex % StageBLayout.TileSize;
            int z = (tile / TilesX) * StageBLayout.TileSize + (packedIndex / StageBLayout.TileSize) % StageBLayout.TileSize;
            return x < Width && z < Height ? z * Width + x : -1;
        }
    }
}
