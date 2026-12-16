using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Godot;

namespace MikeSurvival.Godot;

// Single-surface terrain only. The transfer is raw typed arrays. No resource loader,
// arbitrary object deserialization, path or caller-selected GPU flags are involved.
internal sealed class VisualTerrainPreview
{
    internal const int MaximumBytes = 16 * 1024 * 1024;
    internal const int MaximumChunk = 2 * 1024 * 1024;
    private readonly MeshInstance3D _instance;
    private readonly ArrayMesh _original;
    private ArrayMesh _trial;
    public readonly int X;
    public readonly int Z;
    public readonly string Id;
    public readonly byte[] Bytes;
    public readonly string OriginalHash;
    private string _currentHash;
    private readonly int _vertices;
    private readonly int _indices;
    public object Describe() => new { id = Id, x = X, z = Z, vertices = _vertices, indices = _indices,
        sha256 = _currentHash, bytes = Bytes.Length };

    public VisualTerrainPreview(int x, int z, MeshInstance3D instance)
    {
        X = x;
        Z = z;
        Id = $"{x}_{z}";
        _instance = instance;
        _original = (ArrayMesh)instance.Mesh;
        if (_original.GetSurfaceCount() != 1 || _original.SurfaceGetPrimitiveType(0) != Mesh.PrimitiveType.Triangles)
            throw new InvalidOperationException("Expected a single triangle terrain surface.");
        _vertices = _original.SurfaceGetArrayLen(0);
        _indices = _original.SurfaceGetArrayIndexLen(0);
        if (136L * _vertices + 4L * _indices + 44 > MaximumBytes)
            throw new InvalidOperationException("Resident terrain exceeds preview limit.");
        using var arrays = _original.SurfaceGetArrays(0);
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        void Section<T>(T[] values) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(values.AsSpan());
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        Section(arrays[0].AsVector3Array());
        Section(arrays[1].AsVector3Array());
        Section(arrays[2].AsFloat32Array());
        Section(arrays[3].AsColorArray());
        Section(arrays[4].AsVector2Array());
        Section(arrays[5].AsVector2Array());
        for (int i = 6; i <= 9; i++) Section(arrays[i].AsFloat32Array());
        Section(arrays[12].AsInt32Array());
        Bytes = data.ToArray();
        OriginalHash = _currentHash = Digest(Bytes);
    }

    internal static string Digest(ReadOnlySpan<byte> bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public bool IsRestored => _trial == null && GodotObject.IsInstanceValid(_instance)
        && _instance.Mesh == _original;

    public void Restore()
    {
        if (_trial == null) return;
        if (GodotObject.IsInstanceValid(_instance))
            _instance.Mesh = _original;
        _trial.Dispose();
        _trial = null;
        _currentHash = OriginalHash;
    }

    public void Apply(byte[] data, string sha256)
    {
        if (data.Length > MaximumBytes || Digest(data) != sha256)
            throw new ArgumentException("Preview digest or size mismatch.");
        int offset = 0;
        T[] Read<T>(int count = -1) where T : unmanaged
        {
            if (data.Length - offset < 4)
                throw new ArgumentException("Incomplete terrain section.");
            int n = BitConverter.ToInt32(data, offset);
            offset += 4;
            if (n < 1 || n > data.Length - offset || n % Marshal.SizeOf<T>() != 0)
                throw new ArgumentException("Invalid terrain section length.");
            var values = MemoryMarshal.Cast<byte, T>(data.AsSpan(offset, n));
            if (count >= 0 && values.Length != count)
                throw new ArgumentException("Mismatched terrain attribute counts.");
            if (typeof(T) != typeof(int))
            {
                foreach (float f in MemoryMarshal.Cast<byte, float>(data.AsSpan(offset, n)))
                    if (!float.IsFinite(f) || Math.Abs(f) > 1e7f)
                        throw new ArgumentException("Non-finite or oversized terrain attributes.");
            }
            offset += n;
            return values.ToArray();
        }
        var points = Read<Vector3>();
        if (points.Length < 3 || points.Length > 120000)
            throw new ArgumentException("Invalid terrain vertex count.");
        Aabb bounds = _original.GetAabb().Grow(1f);
        foreach (Vector3 point in points)
            if (!bounds.HasPoint(point))
                throw new ArgumentException("Terrain vertex falls outside preview bounds.");
        int v = points.Length;
        var normals = Read<Vector3>(v);
        var tangents = Read<float>(v * 4);
        var colors = Read<Color>(v);
        var uv = Read<Vector2>(v);
        var uv2 = Read<Vector2>(v);
        var c0 = Read<float>(v * 4);
        var c1 = Read<float>(v * 4);
        var c2 = Read<float>(v * 4);
        var c3 = Read<float>(v * 4);
        var indices = Read<int>();
        if (offset != data.Length || indices.Length % 3 != 0 || indices.Length > 720000)
            throw new ArgumentException("Invalid terrain index count or trailer.");
        foreach (int i in indices)
            if ((uint)i >= v)
                throw new ArgumentException("Invalid terrain index.");
        ArrayMesh candidate = TerrainStreamer3D.BuildTerrainArrayMesh(
            points, normals, tangents, colors, uv, uv2, c0, c1, c2, c3, indices);
        if (candidate.GetSurfaceCount() != 1)
        {
            candidate.Dispose();
            throw new InvalidOperationException("Terrain preview upload failed.");
        }
        candidate.SurfaceSetMaterial(0, _original.SurfaceGetMaterial(0));
        _instance.Mesh = candidate;
        _trial?.Dispose();
        _trial = candidate;
        _currentHash = sha256;
    }
}
