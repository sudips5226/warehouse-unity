using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

/// Builds the Warehouse map from code, the same layout as the Godot game (scripts/arena.gd):
/// a 40 x 32 m hall, block walls with steel cladding above, a corrugated roof with skylights,
/// pallet racks, containers, crates, a tank and a column, every obstacle mirrored for the other team.
/// Collision is plain boxes; what you see is built on top. Everything here is static, so Unity
/// batches it into a few big meshes when the game is built.
public static class WarehouseBuilder
{
    public const float HalfX = 20f, HalfZ = 16f, WallHeight = 7f, Tile = 4f, BlockHeight = 3f, WallThickness = 1f;
    public static readonly Vector3 SunEuler = new Vector3(55f, 215f, 0f);

    // obstacles on the blue half: centre x, centre z, size x, size y, size z, kind
    static readonly object[][] Half =
    {
        new object[] { -8f, -6f, 1.4f, 4.5f, 8f, "rack" },
        new object[] { 8f, -8f, 1.4f, 4.5f, 6f, "rack" },
        new object[] { -15f, -3f, 2.5f, 2.6f, 6f, "container" },
        new object[] { 14f, -11f, 6f, 2.6f, 2.5f, "container" },
        new object[] { 3f, -4f, 1.2f, 1.2f, 1.2f, "crate" },
        new object[] { 4.2f, -4f, 1.2f, 2.4f, 1.2f, "crate" },
        new object[] { -3f, -9f, 1.2f, 1.2f, 1.2f, "crate" },
        new object[] { -12f, -10f, 2.4f, 1.2f, 1.2f, "crate" },
        new object[] { -4f, -3f, 1.2f, 1.2f, 2.4f, "crate" },
        new object[] { 0f, -11.5f, 6f, 1.2f, 0.6f, "barrier" },
        new object[] { 12f, 0f, 0.6f, 7f, 0.6f, "pillar" },
        new object[] { -17.4f, -13.4f, 3f, 1.92f, 3.3f, "tank" },
    };

    static readonly Vector2Int[] Skylights = { new Vector2Int(2, 2), new Vector2Int(7, 5), new Vector2Int(2, 5), new Vector2Int(7, 2), new Vector2Int(4, 1), new Vector2Int(5, 6) };
    static readonly float[] LampsX = { -12f, -4f, 4f, 12f };
    static readonly float[] LampsZ = { -8f, 0f, 8f };
    public static readonly Color LampColor = new Color(1f, 0.90f, 0.76f);

    // texture set, metres one texture tile covers, tint (from the Godot game's Looks.SURFACES)
    static readonly Dictionary<string, (string set, float tile, Color tint, float metal)> Surfaces = new Dictionary<string, (string, float, Color, float)>
    {
        { "floor", ("concrete_floor", 4f, new Color(1f, 1f, 1f), 0f) },
        { "wall", ("block_wall", 4f, new Color(0.86f, 0.87f, 0.88f), 0f) },
        { "upper_wall", ("corrugated", 1f, new Color(0.78f, 0.80f, 0.82f), 0.3f) },
        { "roof", ("corrugated", 1f, new Color(0.62f, 0.64f, 0.66f), 0.3f) },
        { "rack", ("painted_steel", 1f, new Color(0.12f, 0.25f, 0.55f), 0.2f) },
        { "stripe", ("painted_steel", 1f, new Color(0.95f, 0.42f, 0.06f), 0.1f) },
        { "beam", ("painted_steel", 1f, new Color(0.30f, 0.31f, 0.33f), 0.4f) },
        { "pillar", ("painted_steel", 1f, new Color(0.95f, 0.72f, 0.10f), 0.1f) },
        { "barrier", ("concrete_floor", 2f, new Color(1f, 1f, 0.95f), 0f) },
        { "tank", ("painted_steel", 2f, new Color(0.78f, 0.80f, 0.80f), 0.5f) },
        { "container", ("corrugated", 1f, new Color(0.85f, 0.26f, 0.15f), 0.3f) },
        { "container_b", ("corrugated", 1f, new Color(0.22f, 0.45f, 0.72f), 0.3f) },
        { "container_c", ("corrugated", 1f, new Color(0.48f, 0.70f, 0.45f), 0.3f) },
        { "cardboard", ("cardboard", 1f, new Color(1f, 1f, 1f), 0f) },
        { "wrap", ("wrap_film", 1f, new Color(1f, 1f, 1f), 0f) },
        { "pallet", ("plywood", 1.2f, new Color(0.85f, 0.80f, 0.72f), 0f) },
        { "backing", ("painted_steel", 1f, new Color(0.10f, 0.10f, 0.11f), 0.2f) },
        { "lamp", ("painted_steel", 1f, new Color(0.35f, 0.36f, 0.38f), 0.6f) },
        { "crate", ("crate", 1f, new Color(1f, 1f, 1f), 0f) },
    };

    public const string Out = "Assets/Generated/";
    static readonly Dictionary<string, Material> mats = new Dictionary<string, Material>();
    static Transform root, visuals, solids;
    static int containerCount;

    public static Material Mat(string kind)
    {
        if (mats.TryGetValue(kind, out var m)) return m;
        var s = Surfaces[kind];
        m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.name = kind;
        string tex = "Assets/Art/Textures/" + s.set;
        if (kind == "floor")
        {
            string t = tex + "_albedo.jpg";
            var main = AssetDatabase.LoadMainAssetAtPath(t);
            var all = AssetDatabase.LoadAllAssetsAtPath(t);
            Debug.Log($"[Trial] texture check {t}: file {System.IO.File.Exists(t)}, type {AssetDatabase.GetMainAssetTypeAtPath(t)}, main {(main != null ? main.GetType().Name : "null")}, objects {all.Length}, importer {AssetImporter.GetAtPath(t)?.GetType().Name}");
        }
        m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_albedo.jpg"));
        m.SetColor("_BaseColor", s.tint);
        m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_normal.png"));
        m.SetFloat("_BumpScale", 1f);
        m.EnableKeyword("_NORMALMAP");
        m.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_mask.png"));
        m.EnableKeyword("_METALLICSPECGLOSSMAP");
        m.SetFloat("_Metallic", s.metal);
        m.SetFloat("_Smoothness", 1f);
        m.SetFloat("_EnvironmentReflections", 1f);
        m.enableInstancing = false;
        AssetDatabase.CreateAsset(m, Out + "Materials/" + kind + ".mat");
        var albedo = m.GetTexture("_BaseMap") as Texture2D;
        Debug.Log($"[Trial] material {kind}: albedo {(albedo != null ? albedo.name + " " + albedo.format + " " + albedo.width : "MISSING")}, normal {(m.GetTexture("_BumpMap") != null ? "ok" : "MISSING")}");
        mats[kind] = m;
        return m;
    }

    public static Material Glow(string name, Color c, float intensity)
    {
        if (mats.TryGetValue(name, out var m)) return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.name = name;
        m.SetColor("_BaseColor", c * 0.6f);
        m.SetColor("_EmissionColor", c * intensity);
        m.EnableKeyword("_EMISSION");
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        AssetDatabase.CreateAsset(m, Out + "Materials/" + name + ".mat");
        mats[name] = m;
        return m;
    }

    public static void ResetCache() => mats.Clear();

    // ------------------------------------------------------------------ build

    /// Builds the map under a new "Warehouse" object in the open scene. Returns the room's reflection probe.
    public static ReflectionProbe Build(out Light sun)
    {
        containerCount = 0;
        root = new GameObject("Warehouse").transform;
        visuals = new GameObject("Looks").transform;
        visuals.SetParent(root);
        solids = new GameObject("Collision").transform;
        solids.SetParent(root);

        // floor: one collision slab, tiles for looks
        Solid(new Vector3(0, -0.5f, 0), new Vector3(HalfX * 2 + 2, 1f, HalfZ * 2 + 2));
        for (float x = -HalfX - 1f; x < HalfX + 1f - 0.01f;)
        {
            float w = Mathf.Min(x > -HalfX - 0.5f ? Tile : 1f, HalfX + 1f - x);
            for (float z = -HalfZ - 1f; z < HalfZ + 1f - 0.01f;)
            {
                float d = Mathf.Min(z > -HalfZ - 0.5f ? Tile : 1f, HalfZ + 1f - z);
                Look(new Vector3(x + w / 2, -0.05f, z + d / 2), new Vector3(w, 0.1f, d), "floor", false);
                z += d;
            }
            x += w;
        }
        Walls();
        foreach (var o in Half)
        {
            var size = new Vector3((float)o[2], (float)o[3], (float)o[4]);
            Obstacle(new Vector3((float)o[0], 0, (float)o[1]), size, (string)o[5]);
            Obstacle(new Vector3(-(float)o[0], 0, -(float)o[1]), size, (string)o[5]);
        }
        Obstacle(Vector3.zero, new Vector3(2.4f, 1.2f, 2.4f), "crate");
        // floor lines marking each spawn zone
        foreach (float side in new[] { -1f, 1f })
            Look(new Vector3(0, 0.005f, (HalfZ - 3.2f) * side), new Vector3(HalfX * 2 - 2, 0.02f, 0.15f), "stripe", false);
        Roof();
        sun = Sun();
        return Probe();
    }

    static GameObject Solid(Vector3 center, Vector3 size)
    {
        var go = new GameObject("Box");
        go.transform.SetParent(solids);
        go.transform.position = center;
        var bc = go.AddComponent<BoxCollider>();
        bc.size = size;
        return go;
    }

    /// A visible box with textures mapped in world space, so a texture is the same real size on every box.
    static GameObject Look(Vector3 center, Vector3 size, string kind, bool shadows = true, float yaw = 0f)
    {
        var go = new GameObject(kind);
        go.transform.SetParent(visuals);
        go.transform.SetPositionAndRotation(center, Quaternion.Euler(0, yaw, 0));
        var mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = BoxMesh(center, size, kind == "crate" ? 0f : Surfaces.ContainsKey(kind) ? Surfaces[kind].tile : 1f);
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = Mat(kind);
        mr.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        mr.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic);
        return go;
    }

    static readonly Dictionary<string, Mesh> meshCache = new Dictionary<string, Mesh>();
    public static void ClearMeshes() => meshCache.Clear();

    /// A box mesh. tile > 0: UVs are world metres / tile (so neighbouring boxes line up);
    /// tile == 0: every face gets one crate panel from the 3 x 2 crate texture.
    static Mesh BoxMesh(Vector3 center, Vector3 size, float tile)
    {
        string key = tile == 0f ? $"crate{size}" : $"{center}{size}{tile}";
        if (meshCache.TryGetValue(key, out var cached)) return cached;
        var v = new List<Vector3>();
        var n = new List<Vector3>();
        var uv = new List<Vector2>();
        var tri = new List<int>();
        Vector3 h = size / 2f;
        Vector3[] normals = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var nn in normals)
        {
            // two axes across the face
            Vector3 a = Mathf.Abs(nn.y) > 0.5f ? Vector3.right : Vector3.up;
            Vector3 b = Vector3.Cross(nn, a);
            Vector3 c = Vector3.Scale(nn, h);
            float ha = Mathf.Abs(Vector3.Dot(a, h)), hb = Mathf.Abs(Vector3.Dot(b, h));
            int start = v.Count;
            for (int i = 0; i < 4; i++)
            {
                float sa = (i & 1) == 0 ? -1 : 1, sb = (i & 2) == 0 ? -1 : 1;
                Vector3 p = c + a * (sa * ha) + b * (sb * hb);
                v.Add(p);
                n.Add(nn);
                if (tile == 0f)
                    uv.Add(new Vector2((sb * 0.5f + 0.5f) / 3f, (sa * 0.5f + 0.5f) * 0.5f));
                else
                {
                    Vector3 w = p + center;
                    Vector3 ua = Mathf.Abs(nn.x) > 0.5f ? Vector3.forward : Vector3.right;
                    Vector3 ub = Mathf.Abs(nn.y) > 0.5f ? Vector3.forward : Vector3.up;
                    uv.Add(new Vector2(Vector3.Dot(w, ua), Vector3.Dot(w, ub)) / tile);
                }
            }
            // wind the face so it points along its normal
            Vector3 cross = Vector3.Cross(v[start + 2] - v[start], v[start + 1] - v[start]);
            if (Vector3.Dot(cross, nn) > 0) tri.AddRange(new[] { start, start + 2, start + 1, start + 2, start + 3, start + 1 });
            else tri.AddRange(new[] { start, start + 1, start + 2, start + 2, start + 1, start + 3 });
        }
        var mesh = new Mesh { name = "box" };
        mesh.SetVertices(v);
        mesh.SetNormals(n);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(tri, 0);
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, Out + "Meshes/box_" + meshCache.Count + ".asset");
        meshCache[key] = mesh;
        return mesh;
    }

    static void Walls()
    {
        float h = WallHeight, t = WallThickness;
        Solid(new Vector3(0, h / 2, -HalfZ - t / 2), new Vector3(HalfX * 2 + 2 * t, h, t));
        Solid(new Vector3(0, h / 2, HalfZ + t / 2), new Vector3(HalfX * 2 + 2 * t, h, t));
        Solid(new Vector3(-HalfX - t / 2, h / 2, 0), new Vector3(t, h, HalfZ * 2));
        Solid(new Vector3(HalfX + t / 2, h / 2, 0), new Vector3(t, h, HalfZ * 2));
        foreach (float side in new[] { -1f, 1f })
        {
            WallRun(new Vector3(0, 0, (HalfZ + t / 2) * side), HalfX + t, Vector3.right, t);
            WallRun(new Vector3((HalfX + t / 2) * side, 0, 0), HalfZ, Vector3.forward, t);
        }
    }

    static void WallRun(Vector3 center, float halfLen, Vector3 along, float t)
    {
        float low = BlockHeight;
        Vector3 across = new Vector3(Mathf.Abs(along.z), 0, Mathf.Abs(along.x));
        for (float p = -halfLen; p < halfLen - 0.01f;)
        {
            float seg = Mathf.Min(Tile, halfLen - p);
            Vector3 mid = center + along * (p + seg / 2);
            Vector3 size = along * seg + across * t;
            Look(mid + Vector3.up * (low / 2), size + Vector3.up * low, "wall");
            Look(mid + Vector3.up * (low + (WallHeight - low) / 2), size + across * 0.04f + Vector3.up * (WallHeight - low), "upper_wall");
            p += seg;
        }
    }

    static void Obstacle(Vector3 ground, Vector3 size, string kind)
    {
        Vector3 center = ground + Vector3.up * (size.y / 2);
        Solid(center, size);
        switch (kind)
        {
            case "rack": Rack(ground, size); break;
            case "crate": Crates(ground, size); break;
            case "container": Container(ground, size); break;
            case "tank": Tank(ground, size); break;
            default: Look(center, size, kind); break;
        }
    }

    /// Pallet racking: blue uprights, orange beams, wrapped loads on pallets, a dark backing panel.
    static void Rack(Vector3 ground, Vector3 size)
    {
        bool alongX = size.x > size.z;
        float length = Mathf.Max(size.x, size.z), depth = Mathf.Min(size.x, size.z);
        Vector3 ax = alongX ? Vector3.right : Vector3.forward, dx = alongX ? Vector3.forward : Vector3.right;
        int bays = Mathf.Max(1, Mathf.RoundToInt(length / 2.7f));
        float bay = length / bays;
        Look(ground + Vector3.up * (size.y / 2), ax * (length - 0.1f) + dx * 0.04f + Vector3.up * (size.y - 0.1f), "backing");
        for (int i = 0; i <= bays; i++)
        {
            float a = -length / 2 + i * bay;
            foreach (float side in new[] { -1f, 1f })
                Look(ground + ax * a + dx * (side * (depth / 2 - 0.05f)) + Vector3.up * (size.y / 2), new Vector3(0.09f, size.y, 0.09f), "rack");
        }
        foreach (float y in new[] { 0f, 1.5f, 3f })
        {
            if (y > 0f)
                foreach (float side in new[] { -1f, 1f })
                    Look(ground + dx * (side * (depth / 2 - 0.05f)) + Vector3.up * y, ax * length + dx * 0.06f + Vector3.up * 0.12f, "stripe");
            for (int i = 0; i < bays; i++)
            {
                float a = -length / 2 + (i + 0.5f) * bay;
                float top = y < 3f ? 1.5f - 0.15f : size.y - y - 0.05f;
                float loadH = Mathf.Clamp(top - 0.15f - 0.1f * ((i * 7 + (int)(y * 3)) % 3), 0.6f, 1.3f);
                Vector3 b = ground + ax * a + Vector3.up * (y + 0.07f);
                Look(b + Vector3.up * 0.07f, ax * (bay - 0.3f) + dx * (depth - 0.15f) + Vector3.up * 0.14f, "pallet");
                string k = (i + (int)y) % 2 == 0 ? "wrap" : "cardboard";
                Look(b + Vector3.up * (0.14f + loadH / 2), ax * (bay - 0.4f) + dx * (depth - 0.25f) + Vector3.up * loadH, k);
            }
        }
    }

    /// Stacks of 1.2 m wooden crates, some turned a quarter so the braces don't all line up.
    static void Crates(Vector3 ground, Vector3 size)
    {
        var n = new Vector3Int(Mathf.Max(1, Mathf.RoundToInt(size.x / 1.2f)), Mathf.Max(1, Mathf.RoundToInt(size.y / 1.2f)), Mathf.Max(1, Mathf.RoundToInt(size.z / 1.2f)));
        var cell = new Vector3(size.x / n.x, size.y / n.y, size.z / n.z);
        for (int ix = 0; ix < n.x; ix++)
            for (int iy = 0; iy < n.y; iy++)
                for (int iz = 0; iz < n.z; iz++)
                {
                    var c = ground + new Vector3(-size.x / 2 + (ix + 0.5f) * cell.x, (iy + 0.5f) * cell.y, -size.z / 2 + (iz + 0.5f) * cell.z);
                    float yaw = (ix + iy * 2 + iz * 3) % 2 == 1 ? 90f : 0f;
                    Look(c, cell - new Vector3(0.03f, 0.015f, 0.03f), "crate", true, yaw);
                }
    }

    /// A shipping container: corrugated sides, darker steel corner posts and rails, door bars on one end.
    static void Container(Vector3 ground, Vector3 size)
    {
        string look = new[] { "container", "container_b", "container_c" }[containerCount++ % 3];
        Vector3 c = ground + Vector3.up * (size.y / 2);
        Look(c, size - new Vector3(0.06f, 0.06f, 0.06f), look);
        bool alongX = size.x > size.z;
        Vector3 ax = alongX ? Vector3.right : Vector3.forward, dx = alongX ? Vector3.forward : Vector3.right;
        float length = Mathf.Max(size.x, size.z), depth = Mathf.Min(size.x, size.z);
        foreach (float a in new[] { -1f, 1f })
            foreach (float b in new[] { -1f, 1f })
                Look(ground + ax * (a * (length / 2 - 0.08f)) + dx * (b * (depth / 2 - 0.08f)) + Vector3.up * (size.y / 2), new Vector3(0.16f, size.y, 0.16f), "beam");
        foreach (float y in new[] { 0.08f, size.y - 0.08f })
            foreach (float b in new[] { -1f, 1f })
                Look(ground + dx * (b * (depth / 2 - 0.06f)) + Vector3.up * y, ax * length + dx * 0.12f + Vector3.up * 0.16f, "beam");
        // door lock bars on the +end
        for (int i = 0; i < 4; i++)
        {
            float off = -depth / 2 + depth * (i + 0.5f) / 4f;
            Look(ground + ax * (length / 2 + 0.01f) + dx * off + Vector3.up * (size.y / 2), (ax * 0.04f + dx * 0.04f) + Vector3.up * (size.y - 0.3f), "beam");
        }
    }

    /// An industrial tank: a steel cylinder on a frame.
    static void Tank(Vector3 ground, Vector3 size)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.name = "tank";
        go.transform.SetParent(visuals);
        float r = Mathf.Min(size.x, size.z) / 2f;
        go.transform.position = ground + Vector3.up * (size.y / 2 + 0.1f);
        go.transform.localScale = new Vector3(r * 2, (size.y - 0.2f) / 2f, r * 2);
        go.GetComponent<MeshRenderer>().sharedMaterial = Mat("tank");
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic);
        Look(ground + Vector3.up * 0.1f, new Vector3(size.x, 0.2f, size.z), "beam");
    }

    static void Roof()
    {
        float h = WallHeight;
        int cellsX = Mathf.RoundToInt(HalfX * 2 / Tile), cellsZ = Mathf.RoundToInt(HalfZ * 2 / Tile);
        var sky = new HashSet<Vector2Int>(Skylights);
        var shaftMat = AssetDatabase.LoadAssetAtPath<Material>(Out + "Materials/shaft.mat");
        if (shaftMat == null)
        {
            shaftMat = new Material(Shader.Find("Warehouse/LightShaft"));
            AssetDatabase.CreateAsset(shaftMat, Out + "Materials/shaft.mat");
        }
        for (int i = 0; i < cellsX; i++)
            for (int j = 0; j < cellsZ; j++)
            {
                var c = new Vector3(-HalfX + (i + 0.5f) * Tile, h + 0.1f, -HalfZ + (j + 0.5f) * Tile);
                if (sky.Contains(new Vector2Int(i, j)))
                {
                    foreach (float side in new[] { -1f, 1f })
                    {
                        Look(c + new Vector3(side * (Tile / 2 - 0.08f), -0.05f, 0), new Vector3(0.16f, 0.3f, Tile), "beam");
                        Look(c + new Vector3(0, -0.05f, side * (Tile / 2 - 0.08f)), new Vector3(Tile, 0.3f, 0.16f), "beam");
                    }
                    Shaft(c + Vector3.down * 0.2f, shaftMat);
                }
                else Look(c, new Vector3(Tile, 0.2f, Tile), "roof");
            }
        for (float x = -HalfX + 4f; x < HalfX; x += 8f)
            Look(new Vector3(x, h - 0.35f, 0), new Vector3(0.3f, 0.7f, HalfZ * 2), "beam");
        foreach (float z in new[] { -HalfZ / 2, 0f, HalfZ / 2 })
            Look(new Vector3(0, h - 0.08f, z), new Vector3(HalfX * 2, 0.16f, 0.12f), "beam");
        foreach (float lx in LampsX)
            foreach (float lz in LampsZ)
                Lamp(new Vector3(lx, h, lz));
        BounceLights();
    }

    public static Vector3 SunDir => Quaternion.Euler(SunEuler) * Vector3.forward;

    static void Shaft(Vector3 top, Material mat)
    {
        Vector3 dir = SunDir;
        float length = top.y / -dir.y;
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.name = "sunbeam";
        go.transform.SetParent(visuals);
        var mr = go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = ShadowCastingMode.Off;
        mr.receiveShadows = false;
        Vector3 up = -dir;
        Vector3 side = Vector3.Cross(up, Vector3.up).normalized;
        Vector3 fwd = Vector3.Cross(side, up).normalized;
        go.transform.rotation = Quaternion.LookRotation(fwd, up);
        go.transform.position = top + dir * (length / 2);
        go.transform.localScale = new Vector3(Tile * 0.92f, length, Tile * 0.92f * -dir.y);
    }

    static void Lamp(Vector3 at)
    {
        float drop = 1.4f;
        Look(at + Vector3.down * (drop / 2), new Vector3(0.02f, drop, 0.02f), "beam", false);
        var housing = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Object.DestroyImmediate(housing.GetComponent<Collider>());
        housing.name = "lamp";
        housing.transform.SetParent(visuals);
        housing.transform.position = at + Vector3.down * (drop + 0.16f);
        housing.transform.localScale = new Vector3(0.62f, 0.16f, 0.62f);
        housing.GetComponent<MeshRenderer>().sharedMaterial = Mat("lamp");
        var lens = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        Object.DestroyImmediate(lens.GetComponent<Collider>());
        lens.name = "lens";
        lens.transform.SetParent(visuals);
        lens.transform.position = at + Vector3.down * (drop + 0.33f);
        lens.transform.localScale = new Vector3(0.58f, 0.01f, 0.58f);
        var lr = lens.GetComponent<MeshRenderer>();
        lr.sharedMaterial = Glow("lamp_lens", LampColor, 6f);
        lr.shadowCastingMode = ShadowCastingMode.Off;
        foreach (var g in new[] { housing, lens }) GameObjectUtility.SetStaticEditorFlags(g, StaticEditorFlags.BatchingStatic);

        var spot = new GameObject("lamp light").AddComponent<Light>();
        spot.transform.SetParent(root);
        spot.transform.SetPositionAndRotation(at + Vector3.down * (drop + 0.35f), Quaternion.Euler(90, 0, 0));
        spot.type = LightType.Spot;
        spot.color = LampColor;
        spot.intensity = 9f;
        spot.range = 11f;
        spot.spotAngle = 120f;
        spot.innerSpotAngle = 50f;
        spot.shadows = LightShadows.None;
        spot.renderMode = LightRenderMode.ForcePixel;
    }

    /// Sunlight landing on the floor bounces warm light around the room: a soft, shadowless light above each sunny patch.
    static void BounceLights()
    {
        Vector3 dir = SunDir;
        foreach (var cell in Skylights)
        {
            var top = new Vector3(-HalfX + (cell.x + 0.5f) * Tile, WallHeight, -HalfZ + (cell.y + 0.5f) * Tile);
            var patch = top + dir * (WallHeight / -dir.y);
            patch.x = Mathf.Clamp(patch.x, -HalfX + 1f, HalfX - 1f);
            patch.z = Mathf.Clamp(patch.z, -HalfZ + 1f, HalfZ - 1f);
            var l = new GameObject("bounce light").AddComponent<Light>();
            l.transform.SetParent(root);
            l.transform.position = patch + Vector3.up * 1.2f;
            l.type = LightType.Point;
            l.color = new Color(1f, 0.85f, 0.65f);
            l.intensity = 1.6f;
            l.range = 8f;
            l.shadows = LightShadows.None;
        }
    }

    static Light Sun()
    {
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.transform.rotation = Quaternion.Euler(SunEuler);
        sun.color = new Color(1f, 0.94f, 0.84f);
        sun.intensity = 2.6f;
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = 1f;
        sun.shadowBias = 0.05f;
        sun.shadowNormalBias = 0.4f;
        return sun;
    }

    /// Reflections and soft room light, rendered once when the match starts (Game.Start).
    static ReflectionProbe Probe()
    {
        var p = new GameObject("Room reflections").AddComponent<ReflectionProbe>();
        p.transform.SetParent(root);
        p.transform.position = new Vector3(0, 2f, 0);
        p.size = new Vector3(HalfX * 2 + 0.5f, WallHeight * 2 + 0.5f, HalfZ * 2 + 0.5f);
        p.boxProjection = true;
        p.mode = ReflectionProbeMode.Realtime;
        p.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
        p.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
        p.resolution = 128;
        p.hdr = true;
        p.intensity = 1f;
        p.importance = 1;
        return p;
    }
}
