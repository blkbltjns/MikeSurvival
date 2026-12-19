using System;
using System.Runtime.InteropServices;
using Godot;
using MikeSurvival.Model;

namespace MikeSurvival.Godot;

public sealed partial class DynamicWaterRenderer3D
{
    private BlockVisual CreateBlockVisual(
        in DynamicWaterBlockSnapshot snap,
        double originXMeters,
        double originZMeters,
        double focusXMeters,
        double focusZMeters,
        bool hasSurface)
    {
        var stageVelXImage = Image.CreateEmpty(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf);
        var depthVelZImage = Image.CreateEmpty(CellTextureSide, CellTextureSide, false, Image.Format.Rgbaf);
        var depthVelZTexture = ImageTexture.CreateFromImage(depthVelZImage);
        var stageVelXTexture = ImageTexture.CreateFromImage(stageVelXImage);
        var bedAndIceImage = Image.CreateEmpty(TextureSide, TextureSide, false, Image.Format.Rgbah);
        var bedAndIceTexture = ImageTexture.CreateFromImage(bedAndIceImage);

        var blockMat = (ShaderMaterial)_waterMat!.Duplicate();
        blockMat.RenderPriority = _waterMat.RenderPriority;
        blockMat.SetShaderParameter("u_block_stage_velx_tex", stageVelXTexture);
        blockMat.SetShaderParameter("u_block_bed_ice_tex", bedAndIceTexture);
        blockMat.SetShaderParameter("u_block_depth_velz_tex", depthVelZTexture);

        double snapOriginX = snap.OriginXMeters.Meters().ToDisplayDouble();
        double snapOriginZ = snap.OriginZMeters.Meters().ToDisplayDouble();
        var meshInst = new MeshInstance3D
        {
            Name = $"DynWater_{snap.Bx}_{snap.Bz}",
            Mesh = _waterGridMesh,
            MaterialOverride = blockMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f)),
            Position = new Vector3(
                (float)(snapOriginX - originXMeters),
                0f,
                (float)(snapOriginZ - originZMeters)),
            Visible = hasSurface,
        };
        _blocksRoot.AddChild(meshInst);

        var entry = new BlockVisual
        {
            Bx = snap.Bx,
            Bz = snap.Bz,
            OriginXMeters = snapOriginX,
            OriginZMeters = snapOriginZ,
            MeshInst = meshInst,
            Material = blockMat,
            StageVelXImage = stageVelXImage,
            StageVelXTexture = stageVelXTexture,
            BedAndIceImage = bedAndIceImage,
            BedAndIceTexture = bedAndIceTexture,
            DepthVelZImage = depthVelZImage,
            DepthVelZTexture = depthVelZTexture,
        };
        float initFx = ComputeBlockFxStrength(entry, focusXMeters, focusZMeters);
        entry.FxStrength = initFx;
        ApplyBlockFxQuality(entry.Material, initFx);
        return entry;
    }

    private static bool PackBlockVisual(BlockVisual entry, DynamicWaterField dynamicWater)
    {
        if (!dynamicWater.TryGetBlockVisualData(entry.Bx, entry.Bz, out var memory, out var grid, out var ice))
            return false;

        ReadOnlySpan<WaterVisualCell> cells = memory.Span;
        ReadOnlySpan<DynamicWaterSample> points = grid.Span;
        ReadOnlySpan<Meter> iceMeters = ice.Span;
        Span<float> offsets = stackalloc float[CellTextureSide * CellTextureSide];
        Span<float> stageVelX = MemoryMarshal.Cast<byte, float>(entry.StageVelXBytes.AsSpan());
        Span<float> depthVelZ = MemoryMarshal.Cast<byte, float>(entry.DepthVelZBytes.AsSpan());
        float sumWetYMeters = 0f;
        int wetCount = 0;
        bool hasBedEdits = dynamicWater.HasBedEdits;

        for (int i = 0; i < cells.Length; i++)
        {
            ref readonly WaterVisualCell cell = ref cells[i];
            int p = i * 4;
            stageVelX[p] = (float)cell.CenterStageMeters.Meters().ToDisplayDouble();
            stageVelX[p + 1] = (float)cell.StageRiseXMeters.Meters().ToDisplayDouble();
            stageVelX[p + 2] = (float)cell.StageRiseZMeters.Meters().ToDisplayDouble();
            stageVelX[p + 3] = (float)cell.VelXMps.Mps().ToDisplayDouble();
            depthVelZ[p] = (float)cell.CenterSignedDepthMeters.Meters().ToDisplayDouble();
            depthVelZ[p + 1] = (float)cell.DepthRiseXMeters.Meters().ToDisplayDouble();
            depthVelZ[p + 2] = (float)cell.DepthRiseZMeters.Meters().ToDisplayDouble();
            depthVelZ[p + 3] = (float)cell.VelZMps.Mps().ToDisplayDouble();

            // Half-meter centers are the even texels of the quarter-meter lattice including its halo.
            int center = 2 * ((i / CellTextureSide) * TextureSide + i % CellTextureSide);
            ref readonly DynamicWaterSample point = ref points[center];
            Meter unedited = point.BedElevMeters - point.ObstacleLiftMeters;
            if (hasBedEdits && cell.RegisterPointBed)
            {
                unedited -= dynamicWater.SampleBedDeltaMeters(
                    Meter.Create(entry.Bx * (double)BlockSpanMeters + (i % CellTextureSide - 0.5) * 0.5),
                    Meter.Create(entry.Bz * (double)BlockSpanMeters + (i / CellTextureSide - 0.5) * 0.5));
            }
            offsets[i] = (float)cell.BedRegistrationOffsetMeters(unedited).Meters().ToDisplayDouble();
            if (cell.MeanDepthMeters.Meters() > Fraction.Zero)
            {
                sumWetYMeters += stageVelX[p];
                wetCount++;
            }
        }
        if (wetCount != 0)
            entry.DebugApproxYMeters = sumWetYMeters / wetCount;

        Span<ushort> bedAndIce = MemoryMarshal.Cast<byte, ushort>(entry.BedAndIceBytes.AsSpan());
        for (int i = 0; i < TexelCount; i++)
        {
            int p = i * 4;
            int x = i % TextureSide, z = i / TextureSide;
            int k = (z / 2) * CellTextureSide + x / 2;
            int dx = x & 1, dz = (z & 1) * CellTextureSide;
            float shift = 0.25f * (offsets[k] + offsets[k + dx] + offsets[k + dz] + offsets[k + dx + dz]);
            float y = (float)((points[i].BedElevMeters - points[i].ObstacleLiftMeters)
                .Meters().ToDisplayDouble() + shift);
            Half whole = (Half)y;
            bedAndIce[p] = BitConverter.HalfToUInt16Bits(whole);
            bedAndIce[p + 1] = BitConverter.HalfToUInt16Bits((Half)(y - (float)whole));
            bedAndIce[p + 2] = BitConverter.HalfToUInt16Bits((Half)(float)points[i].TurbulenceFrac.ToDisplayDouble());
            bedAndIce[p + 3] = BitConverter.HalfToUInt16Bits((Half)iceMeters[i].Meters().ToDisplayDouble());
        }
        return true;
    }

    private void MarkSeamReadersDirty(int bx, int bz)
    {
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            if (dx != 0 || dz != 0)
                _dirtyNeighborBlocks.Add((bx + dx, bz + dz));
        }
    }

    private void BuildWaterGridMesh()
    {
        // UV2 holds 1-based control indices (including halo); a negative coordinate marks that axis's
        // positive boundary vertical strip. UV is corner position on top patches and (along, highSide) on strips.
        int side = CellTextureSide - 2;
        int controls = side * side;
        float spacing = BlockSpanMeters / side;
        var verts = new Vector3[controls * (9 + 2 * 10)];
        var normals = new Vector3[verts.Length];
        var uvs = new Vector2[verts.Length];
        var addresses = new Vector2[verts.Length];
        var indices = new int[controls * (4 + 2 * 4) * 6];
        int v = 0;
        int e = 0;

        void AddVertex(Vector2 point, Vector2 uv, Vector2 address)
        {
            verts[v] = new Vector3(point.X, 0f, point.Y);
            normals[v] = Vector3.Up;
            uvs[v] = uv;
            addresses[v++] = address;
        }

        void AddQuad(int a, int b, int c, int d)
        {
            indices[e++] = a;
            indices[e++] = b;
            indices[e++] = c;
            indices[e++] = b;
            indices[e++] = d;
            indices[e++] = c;
        }

        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            var address = new Vector2(x + 1, z + 1);
            var origin = new Vector2(x, z) * spacing;
            int first = v;
            for (int j = 0; j <= 2; j++)
            for (int i = 0; i <= 2; i++)
            {
                var uv = new Vector2(i, j) * 0.5f;
                AddVertex(origin + uv * spacing, uv, address);
                if (i < 2 && j < 2)
                {
                    int a = first + j * 3 + i;
                    AddQuad(a, a + 1, a + 3, a + 4);
                }
            }

            for (int axis = 0; axis < 2; axis++)
            {
                var marker = axis == 0 ? new Vector2(-address.X, address.Y) : new Vector2(address.X, -address.Y);
                first = v;
                for (int k = 0; k < 5; k++)
                {
                    float along = k * 0.25f;
                    var edge = axis == 0 ? new Vector2(1f, along) : new Vector2(along, 1f);
                    AddVertex(origin + edge * spacing, new Vector2(along, 0f), marker);
                    AddVertex(origin + edge * spacing, new Vector2(along, 1f), marker);
                }
                for (int a = first; a < first + 8; a += 2)
                    AddQuad(a, a + 2, a + 1, a + 3);
            }
        }

        var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.TexUV2] = addresses;
        arrays[(int)Mesh.ArrayType.Index] = indices;

        _waterGridMesh = new ArrayMesh();
        _waterGridMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _waterGridMesh.CustomAabb = new Aabb(new Vector3(-1f, -500f, -1f), new Vector3(18f, 3500f, 18f));
    }

    private static void DisposeBlockVisual(BlockVisual blk, bool queueFreeNode)
    {
        if (IsInstanceValid(blk.MeshInst))
        {
            blk.MeshInst.MaterialOverride = null;
            blk.MeshInst.Mesh = null;
            if (queueFreeNode)
                blk.MeshInst.QueueFree();
        }
        if (IsInstanceValid(blk.Material)) blk.Material.Dispose();
        if (IsInstanceValid(blk.StageVelXTexture)) blk.StageVelXTexture.Dispose();
        if (IsInstanceValid(blk.BedAndIceTexture)) blk.BedAndIceTexture.Dispose();
        if (IsInstanceValid(blk.DepthVelZTexture)) blk.DepthVelZTexture.Dispose();
        if (IsInstanceValid(blk.StageVelXImage)) blk.StageVelXImage.Dispose();
        if (IsInstanceValid(blk.BedAndIceImage)) blk.BedAndIceImage.Dispose();
        if (IsInstanceValid(blk.DepthVelZImage)) blk.DepthVelZImage.Dispose();
    }
}
