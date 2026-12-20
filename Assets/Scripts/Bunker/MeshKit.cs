using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bunker
{
    /// Collects boxes, ramps and cylinders per material and turns them into a few big meshes, so a whole
    /// level of the bunker draws in a handful of calls (it's made while the game runs, a new maze each match).
    /// Textures are mapped in metres, so a concrete block is the same size on every wall.
    public sealed class MeshKit
    {
        sealed class Part
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int> tri = new List<int>();
        }

        readonly Dictionary<Material, Part> parts = new Dictionary<Material, Part>();

        Part For(Material m)
        {
            if (!parts.TryGetValue(m, out var p)) { p = new Part(); parts[m] = p; }
            return p;
        }

        /// A box. tile: metres one texture repeat covers (UVs follow the box's own axes, offset by its position).
        public void Box(Material m, Vector3 center, Vector3 size, Quaternion rot, float tile = 2f)
        {
            var p = For(m);
            Vector3 h = size * 0.5f;
            Vector3[] normals = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
            foreach (var nn in normals)
            {
                Vector3 a = Mathf.Abs(nn.y) > 0.5f ? Vector3.right : Vector3.up;
                Vector3 b = Vector3.Cross(nn, a);
                Vector3 c = Vector3.Scale(nn, h);
                float ha = Mathf.Abs(Vector3.Dot(a, h)), hb = Mathf.Abs(Vector3.Dot(b, h));
                int start = p.v.Count;
                for (int i = 0; i < 4; i++)
                {
                    float sa = (i & 1) == 0 ? -1 : 1, sb = (i & 2) == 0 ? -1 : 1;
                    Vector3 local = c + a * (sa * ha) + b * (sb * hb);
                    p.v.Add(center + rot * local);
                    p.n.Add(rot * nn);
                    // texture coordinates from the box's own axes plus its position, so neighbours line up
                    Vector3 w = local + Quaternion.Inverse(rot) * center;
                    Vector3 ua = Mathf.Abs(nn.x) > 0.5f ? Vector3.forward : Vector3.right;
                    Vector3 ub = Mathf.Abs(nn.y) > 0.5f ? Vector3.forward : Vector3.up;
                    p.uv.Add(new Vector2(Vector3.Dot(w, ua), Vector3.Dot(w, ub)) / tile);
                }
                Vector3 cross = Vector3.Cross(p.v[start + 2] - p.v[start], p.v[start + 1] - p.v[start]);
                if (Vector3.Dot(cross, rot * nn) > 0) p.tri.AddRange(new[] { start, start + 2, start + 1, start + 2, start + 3, start + 1 });
                else p.tri.AddRange(new[] { start, start + 1, start + 2, start + 2, start + 1, start + 3 });
            }
        }

        public void Box(Material m, Vector3 center, Vector3 size, float tile = 2f) => Box(m, center, size, Quaternion.identity, tile);

        /// A box given by its two corners (axis aligned).
        public void Span(Material m, Vector3 min, Vector3 max, float tile = 2f) => Box(m, (min + max) * 0.5f, max - min, Quaternion.identity, tile);

        /// An upright cylinder (or lying along `axis`), with caps.
        public void Cylinder(Material m, Vector3 center, float radius, float length, Vector3 axis, int sides = 12, float tile = 1f)
        {
            var p = For(m);
            Quaternion rot = Quaternion.FromToRotation(Vector3.up, axis.normalized);
            float hl = length * 0.5f;
            int start = p.v.Count;
            for (int i = 0; i <= sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                for (int k = 0; k < 2; k++)
                {
                    var local = dir * radius + Vector3.up * (k == 0 ? -hl : hl);
                    p.v.Add(center + rot * local);
                    p.n.Add(rot * dir);
                    p.uv.Add(new Vector2(a * radius / tile, (k == 0 ? -hl : hl) / tile));
                }
            }
            for (int i = 0; i < sides; i++)
            {
                int a = start + i * 2, b = a + 2;
                p.tri.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
            }
            for (int k = 0; k < 2; k++)
            {
                Vector3 nn = k == 0 ? Vector3.down : Vector3.up;
                int c = p.v.Count;
                p.v.Add(center + rot * (nn * hl));
                p.n.Add(rot * nn);
                p.uv.Add(Vector2.zero);
                for (int i = 0; i <= sides; i++)
                {
                    float a = i * Mathf.PI * 2f / sides;
                    var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                    p.v.Add(center + rot * (dir * radius + nn * hl));
                    p.n.Add(rot * nn);
                    p.uv.Add(new Vector2(dir.x, dir.z) * radius / tile);
                }
                for (int i = 0; i < sides; i++)
                {
                    if (k == 1) p.tri.AddRange(new[] { c, c + 2 + i, c + 1 + i });
                    else p.tri.AddRange(new[] { c, c + 1 + i, c + 2 + i });
                }
            }
        }

        /// A quad facing `normal` (for signs and decals), w x h metres.
        public void Quad(Material m, Vector3 center, Vector3 normal, Vector3 up, float w, float h)
        {
            var p = For(m);
            Vector3 right = Vector3.Cross(up, normal).normalized * (w * 0.5f);
            Vector3 u = up.normalized * (h * 0.5f);
            int s = p.v.Count;
            p.v.Add(center - right - u); p.v.Add(center + right - u); p.v.Add(center - right + u); p.v.Add(center + right + u);
            for (int i = 0; i < 4; i++) p.n.Add(normal.normalized);
            p.uv.Add(new Vector2(0, 0)); p.uv.Add(new Vector2(1, 0)); p.uv.Add(new Vector2(0, 1)); p.uv.Add(new Vector2(1, 1));
            Vector3 cross = Vector3.Cross(p.v[s + 2] - p.v[s], p.v[s + 1] - p.v[s]);
            if (Vector3.Dot(cross, normal) > 0) p.tri.AddRange(new[] { s, s + 2, s + 1, s + 2, s + 3, s + 1 });
            else p.tri.AddRange(new[] { s, s + 1, s + 2, s + 2, s + 1, s + 3 });
        }

        public bool Empty => parts.Count == 0;

        /// Turns everything collected into one mesh per material under `parent`, then starts empty again.
        public void Flush(Transform parent, string name, bool shadows = true)
        {
            foreach (var kv in parts)
            {
                var p = kv.Value;
                if (p.v.Count == 0) continue;
                var mesh = new Mesh { name = name + " " + kv.Key.name };
                mesh.indexFormat = p.v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(p.v);
                mesh.SetNormals(p.n);
                mesh.SetUVs(0, p.uv);
                mesh.SetTriangles(p.tri, 0);
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                var go = new GameObject(name + " " + kv.Key.name);
                go.transform.SetParent(parent, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = kv.Key;
                mr.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
            }
            parts.Clear();
        }
    }
}
