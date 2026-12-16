using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal const int PlanesPerBank = 11;

    // Logical routes are row-major survey addresses. Only the last storage
    // lookup uses the page table. One inactive page covers all empty tiles.
    internal sealed class PackedGrid
    {
        private const int Side = UnifiedWatershedConstants.Cells2mPerL3;
        private const int Page = TileSize*TileSize;
        private readonly int[] _tiles;
        public readonly int Count, Width, Height, TilesX, TilesY;
        public readonly uint[] Directory, Flags, InBasinTiles;

        public readonly StageBSubBasinInput ResolvedInput;

        public PackedGrid(StageBSubBasinInput input,bool background=false)
        {
            var survey=input.Basin;
            Width = survey.GridWidth;
            Height = survey.GridHeight;
            TilesX = (Width+TileSize-1)/TileSize;
            TilesY = (Height+TileSize-1)/TileSize;
            Directory = new uint[checked(TilesX*TilesY)];
            int coarseWidth = (Width+Side-1)/Side, coarseHeight = (Height+Side-1)/Side;
            var coverage = new byte[checked(coarseWidth*coarseHeight)];
            bool rectangular = survey.InteriorL3Cells.Length==0;
            // A rectangular survey has a one-sample ghost perimeter.
            if (rectangular) Array.Fill(coverage,(byte)2);
            foreach (var (ix,iz) in survey.InteriorL3Cells)
            {
                int x = checked((int)(ix-survey.OriginL3Ix));
                int z = checked((int)(iz-survey.OriginL3Iz));
                if ((uint)x>=coarseWidth || (uint)z>=coarseHeight)
                    throw new ArgumentException("Drainage contains an address outside its survey.");
                for (int j=Math.Max(0,z-1); j<=Math.Min(z+1,coarseHeight-1); ++j)
                for (int i=Math.Max(0,x-1); i<=Math.Min(x+1,coarseWidth-1); ++i)
                {
                    int k = j*coarseWidth+i;
                    if (coverage[k]==0) coverage[k]=1;
                }
                coverage[z*coarseWidth+x]=2;
            }
            // Allocate a tile once even where multiple survey cells intersect it.
            var pages = new List<int> { -1 };
            for (int z=0; z<TilesY; ++z)
            for (int x=0; x<TilesX; ++x)
            {
                bool needed=false;
                int lastX = (Math.Min((x+1)*TileSize,Width)-1)/Side;
                int lastZ = (Math.Min((z+1)*TileSize,Height)-1)/Side;
                for (int j=z*TileSize/Side; j<=lastZ; ++j)
                for (int i=x*TileSize/Side; i<=lastX; ++i)
                    needed |= coverage[j*coarseWidth+i]!=0;
                if (!needed) continue;
                int tile = z*TilesX+x;
                Directory[tile]=checked((uint)(pages.Count*Page)) | TileHasHalo;
                pages.Add(tile);
            }
            _tiles=pages.ToArray();
            Count=checked(_tiles.Length*Page);
            Flags=new uint[Count];
            Parallel.For(1,_tiles.Length,new ParallelOptions { MaxDegreeOfParallelism=background ? 2 : -1 },page =>
            {
                int tile=_tiles[page], x0=(tile%TilesX)*TileSize, z0=(tile/TilesX)*TileSize;
                uint tag=Directory[tile];
                for (int j=0; j<TileSize && z0+j<Height; ++j)
                for (int i=0; i<TileSize && x0+i<Width; ++i)
                {
                    int x=x0+i, z=z0+j;
                    byte kind=coverage[(z/Side)*coarseWidth+x/Side];
                    if (kind==0) continue;
                    bool owned = kind==2 && (!rectangular || (x>0 && z>0 && x+1<Width && z+1<Height));
                    Flags[page*Page+j*TileSize+i]=FlagActiveHalo | (owned ? FlagInBasin : 0u);
                    if (owned) tag |= TileHasInBasin | TileHasPfCell;
                }
                Directory[tile]=tag;
            });
            var inBasin = new List<uint>(_tiles.Length);
            for (int tile = 0; tile < Directory.Length; ++tile)
                if ((Directory[tile] & TileHasInBasin) != 0u)
                    inBasin.Add((uint)tile);
            InBasinTiles = inBasin.ToArray();
            ResolvedInput=input.ResolveBoundary(IsOwned);
            foreach (var face in ResolvedInput.Basin.OutletFaces)
                Flags[Pack(face.LogicalCell)] |= FlagOutlet | FlagPourThroat | FlagBorderRing;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Pack(int logicalIndex)
            => Pack(logicalIndex, Width, TilesX, Directory);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Pack(int logicalIndex, int width, int tilesX, uint[] directory)
        {
            int z=logicalIndex/width, x=logicalIndex-z*width;
            int tile=(z/TileSize)*tilesX+x/TileSize;
            return ((int)directory[tile] & -Page) + (z%TileSize)*TileSize + x%TileSize;
        }

        public bool IsOwned(int index) => (uint)index<(uint)(Width*Height) && (Flags[Pack(index)]&FlagInBasin)!=0;
        public bool IsActive(int index) => (uint)index<(uint)(Width*Height) && (Flags[Pack(index)]&FlagActiveHalo)!=0;

        public int Logical(int packedIndex)
        {
            int tile = _tiles[packedIndex/Page];
            if (tile<0) return -1;
            int x=(tile%TilesX)*TileSize+packedIndex%TileSize;
            int z=(tile/TilesX)*TileSize+(packedIndex/TileSize)%TileSize;
            return x<Width && z<Height ? z*Width+x : -1;
        }
    }
}
