using System.IO;
using Bunker;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// Makes the Bunker scene (the battle royale) next to the warehouse: its materials, a dark look, the camera,
/// the effects and the game objects. The maze itself is built while the game runs (a new one every match),
/// so the scene holds only what the builder needs. Also takes pictures of a sample bunker on the build machine.
public static class BunkerScene
{
    public const string ScenePath = WarehouseBuilder.Out + "Bunker.unity";
    const string MatDir = WarehouseBuilder.Out + "Materials/";

    public static void Generate(Soldier soldier, ScriptableRendererFeature ssao)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var kit = new GameObject("Bunker kit").AddComponent<BunkerKit>();
        MakeKit(kit);
        Dark();
        MakeCamera();
        MakeVolume();
        var fx = Effects();
        var game = new GameObject("Game").AddComponent<Game>();
        game.soldierPrefab = soldier;
        game.ssao = ssao;
        var match = game.gameObject.AddComponent<BunkerMatch>();
        match.kit = kit;
        game.bunker = match;
        EditorSceneManager.SaveScene(scene, ScenePath);
        Debug.Log("[Bunker] scene generated");
    }

    // ------------------------------------------------------------------ materials

    static Material Lit(string name, string set, Color tint, float metal, float smooth = 1f)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "bunker_" + name };
        if (set != null)
        {
            string tex = "Assets/Art/Textures/" + set;
            m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_albedo.jpg"));
            m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_normal.png"));
            m.SetFloat("_BumpScale", 1f);
            m.EnableKeyword("_NORMALMAP");
            m.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(tex + "_mask.png"));
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
        }
        m.SetColor("_BaseColor", tint);
        m.SetFloat("_Metallic", metal);
        m.SetFloat("_Smoothness", smooth);
        m.SetFloat("_EnvironmentReflections", 0f);
        m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        AssetDatabase.CreateAsset(m, MatDir + m.name + ".mat");
        return m;
    }

    static Material Glow(string name, Color c, float intensity)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "bunker_" + name };
        m.SetColor("_BaseColor", c * 0.5f);
        m.SetColor("_EmissionColor", c * intensity);
        m.EnableKeyword("_EMISSION");
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
        AssetDatabase.CreateAsset(m, MatDir + m.name + ".mat");
        return m;
    }

    static void Transparent(Material m)
    {
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", 0f);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)RenderQueue.Transparent;
        EditorUtility.SetDirty(m);
    }

    static void MakeKit(BunkerKit k)
    {
        k.floor = Lit("floor", "concrete_floor", new Color(0.62f, 0.62f, 0.6f), 0f);
        k.ceiling = Lit("ceiling", "concrete_floor", new Color(0.42f, 0.43f, 0.43f), 0f, 0.6f);
        k.wall = Lit("wall", "block_wall", new Color(0.66f, 0.69f, 0.64f), 0f);
        k.wallBand = Lit("wall_band", "painted_steel", new Color(0.22f, 0.27f, 0.2f), 0.05f, 0.8f);
        k.steel = Lit("steel", "painted_steel", new Color(0.33f, 0.35f, 0.36f), 0.55f);
        k.hazard = Lit("hazard", "painted_steel", new Color(0.92f, 0.68f, 0.08f), 0.1f);
        k.rust = Lit("rust", "painted_steel", new Color(0.42f, 0.26f, 0.17f), 0.35f, 0.7f);
        k.crate = Lit("crate", "crate", new Color(0.85f, 0.85f, 0.8f), 0f);
        k.barrel = Lit("barrel", "painted_steel", new Color(0.18f, 0.28f, 0.2f), 0.3f);
        k.locker = Lit("locker", "painted_steel", new Color(0.28f, 0.34f, 0.31f), 0.4f);
        k.barrier = Lit("barrier", "concrete_floor", new Color(0.75f, 0.75f, 0.72f), 0f);
        k.stairs = Lit("stairs", "concrete_floor", new Color(0.55f, 0.55f, 0.53f), 0f);
        k.pipe = Lit("pipe", "painted_steel", new Color(0.36f, 0.38f, 0.35f), 0.6f);
        k.wire = Lit("wire", null, new Color(0.55f, 0.45f, 0.3f), 0.9f, 0.8f);
        k.lampHousing = Lit("lamp_housing", "painted_steel", new Color(0.2f, 0.21f, 0.22f), 0.5f);
        k.medkit = Glow("medkit", new Color(0.9f, 0.92f, 0.88f), 0.25f);
        k.keyGlow = Glow("key", new Color(1f, 0.72f, 0.2f), 4f);
        k.exitGlow = Glow("exit", new Color(0.2f, 1f, 0.35f), 4f);
        k.redLamp = Glow("red_lamp", new Color(1f, 0.15f, 0.05f), 5f);
        k.whiteLamp = Glow("white_lamp", new Color(0.85f, 0.95f, 1f), 6f);
        k.sign = Glow("sign", Color.white, 2f);

        k.water = Lit("water", null, new Color(0.05f, 0.13f, 0.12f, 0.78f), 0f, 0.96f);
        k.water.SetFloat("_EnvironmentReflections", 1f);
        k.water.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
        k.water.SetFloat("_SpecularHighlights", 1f);
        Transparent(k.water);

        k.crack = Lit("crack", null, Color.white, 0f, 0.2f);
        k.crack.SetTexture("_BaseMap", CrackTexture());
        Transparent(k.crack);

        var soft = AssetDatabase.LoadAssetAtPath<Texture2D>(WarehouseBuilder.Out + "soft.asset");
        k.gas = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit")) { name = "bunker_gas" };
        k.gas.SetColor("_BaseColor", new Color(0.55f, 0.85f, 0.3f, 0.35f));
        if (soft != null) k.gas.SetTexture("_BaseMap", soft);
        Transparent(k.gas);
        AssetDatabase.CreateAsset(k.gas, MatDir + "bunker_gas.mat");
        k.dust = k.gas;
        k.bloodPool = k.rust;
        EditorUtility.SetDirty(k);
    }

    /// Dark cracks radiating from a point, on a clear background (the cracked-ceiling trap).
    static Texture2D CrackTexture()
    {
        const int n = 256;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "crack", wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[n * n];
        for (int i = 0; i < px.Length; i++) px[i] = new Color32(20, 18, 16, 0);
        var r = new System.Random(3);
        for (int c = 0; c < 9; c++)
        {
            float x = n / 2, y = n / 2, a = (float)(r.NextDouble() * Mathf.PI * 2);
            int len = 60 + r.Next(60);
            for (int s = 0; s < len; s++)
            {
                a += (float)(r.NextDouble() - 0.5) * 0.6f;
                x += Mathf.Cos(a) * 1.2f;
                y += Mathf.Sin(a) * 1.2f;
                int w = s < len / 3 ? 2 : 1;
                for (int dy = -w; dy <= w; dy++)
                    for (int dx = -w; dx <= w; dx++)
                    {
                        int px0 = (int)x + dx, py0 = (int)y + dy;
                        if (px0 < 0 || py0 < 0 || px0 >= n || py0 >= n) continue;
                        px[py0 * n + px0] = new Color32(15, 13, 11, 235);
                    }
            }
        }
        tex.SetPixels32(px);
        tex.Apply();
        AssetDatabase.CreateAsset(tex, WarehouseBuilder.Out + "crack.asset");
        return tex;
    }

    // ------------------------------------------------------------------ look

    static void Dark()
    {
        RenderSettings.skybox = null;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.07f, 0.075f, 0.08f);
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        RenderSettings.reflectionIntensity = 0.2f;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogColor = new Color(0.012f, 0.013f, 0.014f);
        RenderSettings.fogDensity = 0.03f;
        RenderSettings.sun = null;
        Lightmapping.bakedGI = false;
        Lightmapping.realtimeGI = false;
    }

    static void MakeCamera()
    {
        var go = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = go.AddComponent<Camera>();
        cam.nearClipPlane = 0.08f;
        cam.farClipPlane = 70f;
        cam.fieldOfView = 62f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.allowMSAA = true;
        cam.allowHDR = true;
        go.AddComponent<AudioListener>();
        var data = go.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = true;
        data.antialiasing = AntialiasingMode.None;
        data.renderShadows = true;
        go.transform.SetPositionAndRotation(new Vector3(0, 1.7f, -5f), Quaternion.identity);
    }

    static void MakeVolume()
    {
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, WarehouseBuilder.Out + "BunkerLook.asset");
        var tone = profile.Add<Tonemapping>(true);
        tone.mode.Override(TonemappingMode.ACES);
        var bloom = profile.Add<Bloom>(true);
        bloom.threshold.Override(0.9f);
        bloom.intensity.Override(0.8f);
        bloom.scatter.Override(0.7f);
        bloom.highQualityFiltering.Override(false);
        var color = profile.Add<ColorAdjustments>(true);
        color.postExposure.Override(0.7f);
        color.contrast.Override(14f);
        color.saturation.Override(-18f);
        var vig = profile.Add<Vignette>(true);
        vig.intensity.Override(0.34f);
        vig.smoothness.Override(0.5f);
        var grain = profile.Add<FilmGrain>(true);
        grain.type.Override(FilmGrainLookup.Thin1);
        grain.intensity.Override(0.22f);
        foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
        EditorUtility.SetDirty(profile);
        var v = new GameObject("Look (post effects)").AddComponent<Volume>();
        v.isGlobal = true;
        v.sharedProfile = profile;
    }

    /// The same effects as the warehouse (materials and sounds made there already).
    static Fx Effects()
    {
        var fx = new GameObject("Effects").AddComponent<Fx>();
        Material M(string n) => AssetDatabase.LoadAssetAtPath<Material>(MatDir + n + ".mat");
        fx.flashMat = M("muzzle_flash");
        fx.tracerMat = M("tracer");
        fx.sparkMat = M("spark");
        fx.bloodMat = M("blood");
        fx.smokeMat = M("dust");
        fx.grenadeMat = M("grenade");
        AudioClip A(string n) => AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Art/Sounds/" + n + ".wav");
        fx.rifle = new[] { A("rifle_0"), A("rifle_1"), A("rifle_2") };
        fx.steps = new[] { A("step_0"), A("step_1"), A("step_2"), A("step_3") };
        fx.hit = A("hit"); fx.hurt = A("hurt"); fx.kill = A("kill"); fx.headshot = A("headshot");
        fx.magOut = A("mag_out"); fx.magIn = A("mag_in"); fx.empty = A("empty"); fx.land = A("land");
        fx.pin = A("pin"); fx.bounce = A("bounce"); fx.explosion = A("explosion");
        return fx;
    }

    // ------------------------------------------------------------------ pictures from the build machine

    public static void TakePictures()
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) { Debug.Log("[Bunker] no graphics device, no pictures"); return; }
        Directory.CreateDirectory("Shots");
        EditorSceneManager.OpenScene(ScenePath);
        var match = Object.FindAnyObjectByType<BunkerMatch>();
        var cam = Camera.main;
        var layout = new MazeLayout(20261221);
        var w = BunkerBuilder.Build(layout, match.kit, match.transform);
        Debug.Log($"[Bunker] sample bunker for pictures: key {layout.keyCell}, exit {layout.exitCell}");
        var prefab = AssetDatabase.LoadAssetAtPath<Soldier>(WarehouseBuilder.Out + "Soldier.prefab");

        for (int l = 0; l < MazeLayout.Levels; l++)
            File.WriteAllBytes($"Shots/bunker_map_level{l + 1}.png", MapPreview.Make(layout, l, 0).EncodeToPNG());

        Soldier Put(Vector3 at, float yaw, int squad, bool torch)
        {
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.SetPositionAndRotation(at, Quaternion.Euler(0, yaw, 0));
            s.EditorPose(Vector3.zero, false, false, 0f, 0f, null, 1f);
            s.SetTeamLook(BunkerMatch.SquadColors[squad]);
            if (torch)
            {
                var li = new GameObject("torch").AddComponent<Light>();
                li.transform.SetParent(s.transform, false);
                li.type = LightType.Spot;
                li.range = 32f; li.spotAngle = 58f; li.innerSpotAngle = 30f; li.intensity = 85f;
                li.color = new Color(1f, 0.95f, 0.85f);
                s.torch = li;
                s.PlaceTorch();          // on the helmet, like in the game
            }
            return s;
        }

        // a start room on level 1, your squad with torches, looking out of the room
        var start = layout.starts[0];
        var a = Put(BunkerWorld.At(start, -1.6f, -1.2f), 45f, 0, true);
        var b = Put(BunkerWorld.At(start, 1.6f, -1.0f), 20f, 0, true);
        var me = Put(BunkerWorld.At(start, 0.2f, 1.8f), 30f, 0, true);
        Quaternion look = Quaternion.Euler(6f, 30f, 0);
        var T = MoveTuning.I;
        cam.transform.SetPositionAndRotation(me.transform.position + Vector3.up * (1.6f + T.cameraAboveHead) + look * new Vector3(T.cameraRight, 0, -T.cameraDistance), look);
        TrialShots.Render(cam, "bunker_start_view", T.fieldOfView);
        Object.DestroyImmediate(a.gameObject); Object.DestroyImmediate(b.gameObject); Object.DestroyImmediate(me.gameObject);

        // rooms: a lit room, a stair, the key, the blast door, a trap
        CellId lit = layout.starts[0];
        foreach (var lamp in layout.lamps) if (lamp.kind == 1) { lit = lamp.cell; break; }
        RoomShot(cam, w, lit, "bunker_lit_room");
        var st = layout.stairs[0];
        var foot = BunkerWorld.StairFoot(st);
        Room(cam, w, st.bottom.l);
        Shot(cam, foot + new Vector3(-st.dir * 0.5f, 1.7f, 3.5f), BunkerWorld.StairHead(st) + Vector3.up * 0.5f, "bunker_stairs");
        Room(cam, w, st.Top.l);
        Shot(cam, BunkerWorld.StairHead(st) + new Vector3(st.dir * 1.0f, 1.7f, 3.8f), BunkerWorld.At(st.Top, 0, 0, 0.2f), "bunker_stair_top");
        RoomShot(cam, w, layout.keyCell, "bunker_key_room", BunkerWorld.At(layout.keyCell, layout.keyLx, layout.keyLz, 1f));
        Room(cam, w, layout.exitCell.l);
        var door = w.door;
        Shot(cam, door.inside - door.outward * 5f + Vector3.up * 1.8f + Vector3.Cross(Vector3.up, door.outward) * 1.5f, door.inside + door.outward * 1.6f + Vector3.up * 1.6f, "bunker_blast_door");
        // a torch on the camera for the trap pictures (as if you were looking with your own torch)
        var camTorch = new GameObject("camera torch").AddComponent<Light>();
        camTorch.transform.SetParent(cam.transform, false);
        camTorch.type = LightType.Spot;
        camTorch.range = 32f; camTorch.spotAngle = 58f; camTorch.innerSpotAngle = 30f; camTorch.intensity = 85f;
        camTorch.color = new Color(1f, 0.95f, 0.85f);
        foreach (var t in w.traps)
        {
            Room(cam, w, t.cell.l);
            Vector3 c = t.centre;
            Shot(cam, c + new Vector3(2.8f, 1.7f, -2.8f), c + (t.kind == TrapKind.Ceiling ? Vector3.up * 3.6f : Vector3.zero), "bunker_trap_" + t.kind.ToString().ToLower() + "_" + t.cell.l);
        }

        Object.DestroyImmediate(camTorch.gameObject);

        // the dark: one soldier's torch is the only light
        var dark = layout.starts[1];
        var lone = Put(BunkerWorld.At(dark, 0, -2.5f), 0f, 1, true);
        Room(cam, w, dark.l);
        foreach (var li in w.levelLights[dark.l]) li.enabled = false;
        Shot(cam, BunkerWorld.At(dark, -1.5f, 3.5f, 1.7f), lone.transform.position + Vector3.up * 1.2f, "bunker_dark_torch");
        Object.DestroyImmediate(lone.gameObject);

        // a cut-away of the bottom level from above, lit flat, to check the layout
        for (int l = 1; l < MazeLayout.Levels; l++) foreach (var r in w.levelRoots[l].GetComponentsInChildren<Renderer>()) r.enabled = false;
        var sun = new GameObject("check light").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = 1.5f;
        sun.transform.rotation = Quaternion.Euler(60, 30, 0);
        RenderSettings.fog = false;
        RenderSettings.ambientLight = new Color(0.35f, 0.35f, 0.35f);
        cam.farClipPlane = 200f;
        Shot(cam, new Vector3(0, 62f, -40f), new Vector3(0, 0, 4f), "bunker_level1_from_above", 62f);
        Debug.Log("[Bunker] pictures saved");
    }

    static void Room(Camera cam, BunkerWorld w, int level)
    {
        for (int l = 0; l < MazeLayout.Levels; l++)
            foreach (var li in w.levelLights[l]) li.enabled = l == level;
    }

    static void RoomShot(Camera cam, BunkerWorld w, CellId c, string name, Vector3? at = null)
    {
        Room(cam, w, c.l);
        Vector3 target = at ?? BunkerWorld.At(c, 0, 0, 1.2f);
        Shot(cam, BunkerWorld.At(c, -3.8f, -3.8f, 1.75f), target, name);
    }

    static void Shot(Camera cam, Vector3 from, Vector3 to, string name, float fov = 62f)
    {
        cam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(to - from));
        TrialShots.Render(cam, name, fov);
    }
}
