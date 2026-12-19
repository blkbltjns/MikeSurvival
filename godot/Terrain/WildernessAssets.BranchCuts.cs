using System;
using System.Collections.Generic;
using Godot;

namespace MikeSurvival.Godot;

public sealed partial class WildernessAssets
{
    internal const string FallenSnagBranchCutsMetaKey = "FallenSnagBranchCuts";

    private sealed class SnagBranchCuts
    {
        private readonly float _nativeHeightMeters;
        private readonly List<Vector3> _positions = new();
        private readonly List<Vector3> _normals = new();
        private readonly List<Vector2> _uv = new();
        private readonly List<float> _tangents = new();
        private readonly List<int> _indices = new();

        public SnagBranchCuts(float nativeHeightMeters)
        {
            _nativeHeightMeters = MathF.Max(0.25f, nativeHeightMeters);
        }

        // Weld UV seams by exact position in the unmodified mesh. Only a
        // two-sided source edge which lost one neighbor is part of a cut.
        public void Collect(Vector3[] source, Vector3[] positions, int[] original, List<int> kept)
        {
            if (kept.Count < 3)
                return;

            var vertexIds = new Dictionary<Vector3, int>(source.Length);
            var welded = new int[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                vertexIds.TryAdd(source[i], i);
                welded[i] = vertexIds[source[i]];
            }

            HashSet<(int, int)> CollectDirectedEdges(IReadOnlyList<int> triangles)
            {
                var edges = new HashSet<(int, int)>();
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    for (int j = 0; j < 3; j++)
                        edges.Add((welded[triangles[i + j]], welded[triangles[i + (j + 1) % 3]]));
                }
                return edges;
            }

            HashSet<(int, int)> before = CollectDirectedEdges(original);
            // When the last triangle of a twig has all three corners on
            // the cut, a cap could cover it twice or meet it at a single
            // vertex. Leave that triangle to the cut-end cap surface.
            HashSet<(int, int)> after = CollectDirectedEdges(kept);
            var rim = new HashSet<int>();
            foreach ((int a, int b) in after)
            {
                if (!after.Contains((b, a)) && before.Contains((b, a)))
                {
                    rim.Add(a);
                    rim.Add(b);
                }
            }

            int keptCount = 0;
            for (int i = 0; i < kept.Count; i += 3)
            {
                if (rim.Contains(welded[kept[i]])
                    && rim.Contains(welded[kept[i + 1]])
                    && rim.Contains(welded[kept[i + 2]]))
                {
                    continue;
                }
                for (int j = 0; j < 3; j++)
                    kept[keptCount++] = kept[i + j];
            }
            kept.RemoveRange(keptCount, kept.Count - keptCount);

            // Enforce single edge-connected component rooted at the basal ring
            // (design/deadfall-rendering-design.md) so severed floating branch
            // fragments are discarded before cut-rim extraction and capping.
            PruneDisconnectedComponents(positions, welded, kept);
            if (kept.Count < 3)
                return;

            after = CollectDirectedEdges(kept);
            var next = new Dictionary<int, int>();
            foreach ((int a, int b) in after)
            {
                if (!after.Contains((b, a)) && before.Contains((b, a)) && !next.TryAdd(b, a))
                    throw new InvalidOperationException("Branch cut has a forked boundary.");
            }

            foreach (int start in new List<int>(next.Keys))
            {
                if (!next.ContainsKey(start))
                    continue;
                var loop = new List<Vector3>();
                int curr = start;
                do
                {
                    loop.Add(positions[curr]);
                    if (!next.Remove(curr, out int end))
                        throw new InvalidOperationException("Branch cut has an open boundary.");
                    curr = end;
                } while (curr != start);
                AddLoop(loop);
            }
        }

        private static void PruneDisconnectedComponents(Vector3[] positions, int[] welded, List<int> kept)
        {
            int triCount = kept.Count / 3;
            if (triCount == 0)
                return;

            float minY = float.PositiveInfinity;
            for (int i = 0; i < kept.Count; i++)
            {
                float y = positions[kept[i]].Y;
                if (y < minY)
                    minY = y;
            }
            float basalThresholdY = minY + 0.12f;

            var edgeToTris = new Dictionary<(int, int), List<int>>(triCount * 3);
            static (int, int) UndirectedEdge(int a, int b) => a < b ? (a, b) : (b, a);

            var visited = new bool[triCount];
            var queue = new Queue<int>();

            for (int t = 0; t < triCount; t++)
            {
                int i0 = kept[t * 3 + 0];
                int i1 = kept[t * 3 + 1];
                int i2 = kept[t * 3 + 2];

                if (positions[i0].Y <= basalThresholdY
                    || positions[i1].Y <= basalThresholdY
                    || positions[i2].Y <= basalThresholdY)
                {
                    visited[t] = true;
                    queue.Enqueue(t);
                }

                int w0 = welded[i0];
                int w1 = welded[i1];
                int w2 = welded[i2];
                RegisterEdge(edgeToTris, UndirectedEdge(w0, w1), t);
                RegisterEdge(edgeToTris, UndirectedEdge(w1, w2), t);
                RegisterEdge(edgeToTris, UndirectedEdge(w2, w0), t);
            }

            static void RegisterEdge(Dictionary<(int, int), List<int>> map, (int, int) edge, int triIdx)
            {
                if (!map.TryGetValue(edge, out List<int>? list))
                {
                    list = new List<int>(2);
                    map[edge] = list;
                }
                list.Add(triIdx);
            }

            while (queue.Count > 0)
            {
                int t = queue.Dequeue();
                int w0 = welded[kept[t * 3 + 0]];
                int w1 = welded[kept[t * 3 + 1]];
                int w2 = welded[kept[t * 3 + 2]];

                EnqueueNeighbors(edgeToTris, UndirectedEdge(w0, w1), visited, queue);
                EnqueueNeighbors(edgeToTris, UndirectedEdge(w1, w2), visited, queue);
                EnqueueNeighbors(edgeToTris, UndirectedEdge(w2, w0), visited, queue);
            }

            static void EnqueueNeighbors(
                Dictionary<(int, int), List<int>> map,
                (int, int) edge,
                bool[] visitedFlags,
                Queue<int> pending)
            {
                if (!map.TryGetValue(edge, out List<int>? neighbors))
                    return;
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int nb = neighbors[n];
                    if (!visitedFlags[nb])
                    {
                        visitedFlags[nb] = true;
                        pending.Enqueue(nb);
                    }
                }
            }

            int writeIdx = 0;
            for (int t = 0; t < triCount; t++)
            {
                if (!visited[t])
                    continue;
                kept[writeIdx++] = kept[t * 3 + 0];
                kept[writeIdx++] = kept[t * 3 + 1];
                kept[writeIdx++] = kept[t * 3 + 2];
            }
            kept.RemoveRange(writeIdx, kept.Count - writeIdx);
        }

        private void AddLoop(List<Vector3> loop)
        {
            int count = loop.Count;
            Vector3 center = Vector3.Zero;
            foreach (Vector3 p in loop)
                center += p;
            center /= count;

            Vector3 axis = Vector3.Zero;
            for (int i = 0; i < count; i++)
                axis += (loop[i] - center).Cross(loop[(i + 1) % count] - center);
            axis = axis.Normalized();

            Vector3 u = axis.Cross(MathF.Abs(axis.Y) < 0.9f ? Vector3.Up : Vector3.Right).Normalized();
            Vector3 v = axis.Cross(u);
            var uv = new Vector2[count];

            // A single transverse patch has a usable 36 mm radius. Fit the
            // whole face inside it, retaining native scale for smaller cuts.
            float radiusMeters = 0.036f;
            for (int i = 0; i < count; i++)
            {
                Vector3 localPos = loop[i] - center;
                uv[i] = new Vector2(localPos.Dot(u), localPos.Dot(v));
                radiusMeters = MathF.Max(radiusMeters, uv[i].Length());
            }

            // Work in normalized patch coordinates so the triangulator's
            // area tolerance also resolves the narrowest twig faces.
            for (int i = 0; i < count; i++)
                uv[i] /= radiusMeters;

            int[] triangles = Geometry2D.TriangulatePolygon(uv);
            if (triangles.Length != 3 * (count - 2))
                throw new InvalidOperationException("Incomplete fallen branch cut.");

            Vector3 outward = -axis;
            int rimOffset = _positions.Count;
            var rimNormals = new Vector3[count];
            var shardVerts = new List<Vector3>(triangles.Length);
            var shardUvs = new List<Vector2>(triangles.Length);
            var shardNormals = new List<Vector3>(triangles.Length);

            for (int i = 0; i < count; i++)
            {
                _positions.Add(loop[i]);
                _uv.Add(uv[i]);
            }

            static float HashUnit(Vector3 p, int salt)
            {
                uint x = (uint)Mathf.RoundToInt(p.X * 1000f);
                uint y = (uint)Mathf.RoundToInt(p.Y * 1000f);
                uint z = (uint)Mathf.RoundToInt(p.Z * 1000f);
                uint h = (x * 73856093u) ^ (y * 19349663u) ^ (z * 83492791u) ^ ((uint)salt * 2654435761u);
                h = (h ^ (h >> 16)) * 0x7FEB352Du;
                h = (h ^ (h >> 15)) * 0x846CA68Bu;
                return ((h ^ (h >> 16)) & 0xFFFFu) / 65535.0f;
            }

            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i];
                int b = triangles[i + 1];
                int c = triangles[i + 2];
                Vector3 pa = loop[a];
                Vector3 pb = loop[b];
                Vector3 pc = loop[c];
                Vector3 baseCross = (pb - pa).Cross(pc - pa);
                if (baseCross.Dot(axis) <= 0f)
                    throw new InvalidOperationException($"Inverted fallen branch cut at {center}, {count} vertices.");

                Vector3 triCenter = (pa + pb + pc) * (1.0f / 3.0f);
                float h0 = HashUnit(triCenter, i);
                float h1 = HashUnit(triCenter, i + 17);
                float spikeScale = Math.Clamp(radiusMeters * 1.45f, 0.015f, 0.14f);
                float spikeHeight = spikeScale * (0.45f + 0.75f * h0);
                Vector3 cornerBias = (i % 3 == 0 ? pa : (i % 3 == 1 ? pb : pc)) - triCenter;
                Vector3 apex = triCenter + cornerBias * (0.25f + 0.25f * h1) + outward * spikeHeight;
                apex.Y = Math.Clamp(apex.Y, 0.002f, _nativeHeightMeters - 0.002f);
                apex = ClampAboveFallenSupportPlane(apex);

                Vector3 c0 = (pb - pa).Cross(apex - pa);
                Vector3 c1 = (pc - pb).Cross(apex - pb);
                Vector3 c2 = (pa - pc).Cross(apex - pc);
                bool shardValid = (apex - triCenter).Dot(outward) > 0.004f
                    && c0.LengthSquared() > 1e-10f && c1.LengthSquared() > 1e-10f && c2.LengthSquared() > 1e-10f
                    && (-c0).Dot(apex - pc) > 0f && (-c1).Dot(apex - pa) > 0f && (-c2).Dot(apex - pb) > 0f;

                if (shardValid)
                {
                    int apexIdx = rimOffset + count + shardVerts.Count;
                    Vector3 apexLocal = apex - center;
                    Vector2 apexUv = new Vector2(apexLocal.Dot(u), apexLocal.Dot(v)) / radiusMeters;
                    Vector3 n0 = -c0.Normalized();
                    Vector3 n1 = -c1.Normalized();
                    Vector3 n2 = -c2.Normalized();
                    Vector3 apexNorm = (n0 + n1 + n2);
                    apexNorm = apexNorm.LengthSquared() > 1e-8f ? apexNorm.Normalized() : outward;

                    shardVerts.Add(apex);
                    shardUvs.Add(apexUv);
                    shardNormals.Add(apexNorm);

                    rimNormals[a] += n0 + n2;
                    rimNormals[b] += n0 + n1;
                    rimNormals[c] += n1 + n2;

                    _indices.Add(rimOffset + a);
                    _indices.Add(rimOffset + b);
                    _indices.Add(apexIdx);
                    _indices.Add(rimOffset + b);
                    _indices.Add(rimOffset + c);
                    _indices.Add(apexIdx);
                    _indices.Add(rimOffset + c);
                    _indices.Add(rimOffset + a);
                    _indices.Add(apexIdx);
                }
                else
                {
                    // Godot triangle winding is clockwise; keep flat cut when flush against support plane.
                    Vector3 face = baseCross.Normalized();
                    rimNormals[a] -= face;
                    rimNormals[b] -= face;
                    rimNormals[c] -= face;
                    _indices.Add(rimOffset + a);
                    _indices.Add(rimOffset + b);
                    _indices.Add(rimOffset + c);
                }
            }

            void EmitNormalAndTangent(Vector3 rawNormal)
            {
                Vector3 normal = rawNormal.LengthSquared() > 1e-8f ? rawNormal.Normalized() : outward;
                _normals.Add(normal);
                Vector3 tangent = u - normal * normal.Dot(u);
                if (tangent.LengthSquared() < 1e-6f)
                {
                    Vector3 alt = MathF.Abs(normal.Y) < 0.9f ? Vector3.Up : Vector3.Right;
                    tangent = normal.Cross(alt);
                }
                tangent = tangent.Normalized();
                _tangents.Add(tangent.X);
                _tangents.Add(tangent.Y);
                _tangents.Add(tangent.Z);
                _tangents.Add(-1f);
            }

            foreach (Vector3 accumNormal in rimNormals)
                EmitNormalAndTangent(accumNormal);
            for (int i = 0; i < shardVerts.Count; i++)
            {
                _positions.Add(shardVerts[i]);
                _uv.Add(shardUvs[i]);
                EmitNormalAndTangent(shardNormals[i]);
            }
        }

        public void AppendTo(ArrayMesh mesh)
        {
            if (_indices.Count == 0)
                return;

            var arrays = new global::Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _positions.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = _uv.ToArray();
            arrays[(int)Mesh.ArrayType.Tangent] = _tangents.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = _indices.ToArray();

            int surface = mesh.GetSurfaceCount();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            mesh.SurfaceSetMaterial(surface, new StandardMaterial3D
            {
                ResourceName = FallenSnagBranchCutsMetaKey,
                Roughness = 0.95f,
                MetallicSpecular = 0.04f,
            });
        }
    }
}
