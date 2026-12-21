using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// Everything the game needs is generated from code by this script, then built:
///   Unity -batchmode -executeMethod TrialBuild.BuildIOS      (GitHub Actions does this)
/// It makes the materials, the warehouse scene, the soldier with its moves, tunes the graphics
/// for iPhone and writes the Xcode project. Generated files go in Assets/Generated (not kept in git).
public static class TrialBuild
{
    const string Out = WarehouseBuilder.Out;
    const string ScenePath = Out + "Warehouse.unity";

    // ------------------------------------------------------------------ menu for working on your PC

    public static readonly string[] Scenes = { BunkerScene.ScenePath, ScenePath };

    /// The Trial menu can't make the game while it's playing (Unity refuses): stop the game first, then carry
    /// on by itself once it has stopped. True if it had to stop the game (the caller returns and runs again).
    static bool StopPlayingFirst(Action then)
    {
        if (!EditorApplication.isPlayingOrWillChangePlaymode) return false;
        void Stopped(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            EditorApplication.playModeStateChanged -= Stopped;
            EditorApplication.delayCall += () => then();
        }
        EditorApplication.playModeStateChanged += Stopped;
        Debug.Log("[Trial] stopping the game first, then making it again");
        EditorApplication.ExitPlaymode();
        return true;
    }

    static bool playAfter;     // start the game again once it's made (after the Move tuning moves switch)

    /// Ticking or unticking "Try Mocap Demo" in Move tuning: stop the game if it's playing, make it again with
    /// the other moves, and play again if it was playing.
    [InitializeOnLoadMethod]
    static void HookMocapSwitch()
    {
        MoveTuning.MocapSwitched = () => EditorApplication.delayCall += () =>
        {
            playAfter = EditorApplication.isPlayingOrWillChangePlaymode;
            Debug.Log("[Trial] Move tuning: MoCap Online demo " + (MoveTuning.I.tryMocapDemo ? "on" : "off") + ", making the soldier again");
            MakeAndOpen();
        };
    }

    [MenuItem("Trial/1. Make the game and open the bunker", priority = 1)]
    static void MakeAndOpen()
    {
        if (StopPlayingFirst(MakeAndOpen)) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        PlayerSetup();
        Generate();
        EditorSceneManager.OpenScene(BunkerScene.ScenePath);
        Debug.Log("[Trial] ready: press Play (the triangle at the top) to try it");
        if (playAfter)
        {
            playAfter = false;
            EditorApplication.EnterPlaymode();
        }
    }

    [MenuItem("Trial/2. Build and run on my Android phone", priority = 2)]
    static void BuildAndroid()
    {
        if (StopPlayingFirst(BuildAndroid)) return;
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android &&
            !EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android))
        {
            EditorUtility.DisplayDialog("Android isn't installed", "Unity Hub > Installs > this Unity version > Manage > Add modules: tick Android Build Support (with OpenJDK and Android SDK & NDK Tools), then try again.", "OK");
            return;
        }
        PlayerSetup();
        Generate();
        EditorSceneManager.OpenScene(BunkerScene.ScenePath);
        Directory.CreateDirectory("Builds/Android");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = Scenes,
            locationPathName = "Builds/Android/WarehouseU.apk",
            target = BuildTarget.Android,
            options = BuildOptions.AutoRunPlayer,
        });
        var r = report.summary;
        Debug.Log($"[Trial] Android build {r.result}: {r.totalSize / 1e6:0.0} MB in {r.totalTime.TotalMinutes:0.0} min");
        if (r.result != BuildResult.Succeeded)
            EditorUtility.DisplayDialog("Android build failed", "The Console window (Window > General > Console) shows why. Is the phone plugged in with USB debugging on, and did you allow this PC on the phone?", "OK");
    }

    [MenuItem("Trial/3. Move tuning sliders", priority = 3)]
    static void ShowTuning()
    {
        var t = AssetDatabase.LoadAssetAtPath<MoveTuning>("Assets/Resources/MoveTuning.asset");
        if (t == null)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Resources")) AssetDatabase.CreateFolder("Assets", "Resources");
            t = ScriptableObject.CreateInstance<MoveTuning>();
            AssetDatabase.CreateAsset(t, "Assets/Resources/MoveTuning.asset");
        }
        Selection.activeObject = t;
        EditorGUIUtility.PingObject(t);
    }

    [MenuItem("Trial/Generate scene (no opening)", priority = 20)]
    public static void Generate()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        MixamoRig.Ensure();
        if (AssetDatabase.IsValidFolder("Assets/Generated")) AssetDatabase.DeleteAsset("Assets/Generated");
        AssetDatabase.CreateFolder("Assets", "Generated");
        AssetDatabase.CreateFolder("Assets/Generated", "Materials");
        AssetDatabase.CreateFolder("Assets/Generated", "Meshes");
        WarehouseBuilder.ResetCache();
        WarehouseBuilder.ClearMeshes();
        SoldierBuilder.ResetCache();

        var ssao = TuneGraphics();
        var soldier = SoldierBuilder.Build();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var probe = WarehouseBuilder.Build(out var sun);
        RenderSettings.sun = sun;
        Atmosphere();
        var cam = Camera();
        Volume();
        var fx = Effects();
        var game = new GameObject("Game").AddComponent<Game>();
        game.soldierPrefab = soldier;
        game.roomProbe = probe;
        game.sun = sun;
        game.ssao = ssao;
        game.halfX = WarehouseBuilder.HalfX;
        game.halfZ = WarehouseBuilder.HalfZ;

        StaticOcclusionCulling.Clear();
        EditorSceneManager.SaveScene(scene, ScenePath);
        // the bunker battle royale is the first scene (the start screen); the warehouse trial is the second
        BunkerScene.Generate(soldier, ssao);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(BunkerScene.ScenePath, true), new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        Debug.Log("[Trial] scene generated");
    }

    // ------------------------------------------------------------------ graphics

    /// URP for iPhone: Forward+ (so all 12 hall lamps light everything), soft sun shadows, HDR with bloom,
    /// 2x MSAA, screen-space ambient occlusion for contact shadows. Returns the SSAO feature (the HUD toggles it).
    static ScriptableRendererFeature TuneGraphics()
    {
        var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/Mobile_RPAsset.asset");
        var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/Mobile_Renderer.asset");
        data.renderingMode = RenderingMode.ForwardPlus;
        data.depthPrimingMode = DepthPrimingMode.Disabled;
        var ssao = data.rendererFeatures.FirstOrDefault(f => f is ScreenSpaceAmbientOcclusion);
        if (ssao == null)
        {
            ssao = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
            ssao.name = "ScreenSpaceAmbientOcclusion";
            AssetDatabase.AddObjectToAsset(ssao, data);
            data.rendererFeatures.Add(ssao);
            var so = new SerializedObject(data);
            var map = so.FindProperty("m_RendererFeatureMap");
            map.arraySize = data.rendererFeatures.Count;
            for (int i = 0; i < data.rendererFeatures.Count; i++)
            {
                AssetDatabase.TryGetGUIDAndLocalFileIdentifier(data.rendererFeatures[i], out _, out long id);
                map.GetArrayElementAtIndex(i).longValue = id;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        var ss = new SerializedObject(ssao);
        void SetF(string p, float v) { var x = ss.FindProperty("m_Settings." + p); if (x != null) x.floatValue = v; else Debug.LogWarning("[Trial] no SSAO setting " + p); }
        SetF("Intensity", 1.0f);
        SetF("Radius", 0.35f);
        SetF("DirectLightingStrength", 0.3f);
        var down = ss.FindProperty("m_Settings.Downsample"); if (down != null) down.boolValue = true;
        ss.ApplyModifiedPropertiesWithoutUndo();
        ssao.SetActive(true);
        EditorUtility.SetDirty(data);

        asset.supportsHDR = true;
        asset.msaaSampleCount = 2;
        asset.renderScale = 0.85f;
        asset.shadowDistance = 30f;
        asset.shadowCascadeCount = 2;
        asset.mainLightShadowmapResolution = 2048;
        asset.supportsCameraDepthTexture = false;
        asset.supportsCameraOpaqueTexture = false;
        var aso = new SerializedObject(asset);
        var soft = aso.FindProperty("m_SoftShadowsSupported"); if (soft != null) soft.boolValue = true;
        var lights = aso.FindProperty("m_AdditionalLightsRenderingMode"); if (lights != null) lights.intValue = 1;   // per pixel
        var perObj = aso.FindProperty("m_AdditionalLightsPerObjectLimit"); if (perObj != null) perObj.intValue = 8;
        var reflProbeBlend = aso.FindProperty("m_ReflectionProbeBlending"); if (reflProbeBlend != null) reflProbeBlend.boolValue = true;
        var boxProj = aso.FindProperty("m_ReflectionProbeBoxProjection"); if (boxProj != null) boxProj.boolValue = true;
        aso.ApplyModifiedPropertiesWithoutUndo();
        EditorUtility.SetDirty(asset);

        // every quality level uses the tuned asset, so the iPhone gets it whatever level it picks
        GraphicsSettings.defaultRenderPipeline = asset;
        var names = QualitySettings.names;
        int current = QualitySettings.GetQualityLevel();
        for (int i = 0; i < names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = asset;
        }
        QualitySettings.SetQualityLevel(current, false);
        AssetDatabase.SaveAssets();
        return ssao;
    }

    static void Atmosphere()
    {
        var sky = new Material(Shader.Find("Skybox/Procedural")) { name = "sky" };
        sky.SetFloat("_SunSize", 0.03f);
        sky.SetFloat("_AtmosphereThickness", 0.9f);
        sky.SetColor("_SkyTint", new Color(0.45f, 0.55f, 0.7f));
        sky.SetColor("_GroundColor", new Color(0.35f, 0.34f, 0.32f));
        sky.SetFloat("_Exposure", 1.3f);
        AssetDatabase.CreateAsset(sky, Out + "Materials/sky.mat");
        RenderSettings.skybox = sky;
        // indoors the light comes from the lamps, the skylights and the room's reflection probe
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.50f, 0.50f, 0.50f);
        RenderSettings.ambientEquatorColor = new Color(0.42f, 0.41f, 0.39f);
        RenderSettings.ambientGroundColor = new Color(0.30f, 0.29f, 0.27f);
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        RenderSettings.reflectionIntensity = 0.6f;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogColor = new Color(0.55f, 0.52f, 0.47f);
        RenderSettings.fogDensity = 0.012f;
        Lightmapping.bakedGI = false;
        Lightmapping.realtimeGI = false;
    }

    static Camera Camera()
    {
        var go = new GameObject("Main Camera") { tag = "MainCamera" };
        var cam = go.AddComponent<Camera>();
        cam.nearClipPlane = 0.08f;
        cam.farClipPlane = 140f;
        cam.fieldOfView = 62f;
        cam.allowMSAA = true;
        cam.allowHDR = true;
        go.AddComponent<AudioListener>();
        var data = go.AddComponent<UniversalAdditionalCameraData>();
        data.renderPostProcessing = true;
        data.antialiasing = AntialiasingMode.None;
        data.renderShadows = true;
        go.transform.SetPositionAndRotation(new Vector3(0, 3, -14), Quaternion.Euler(10, 0, 0));
        return cam;
    }

    static void Volume()
    {
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, Out + "Look.asset");
        var tone = profile.Add<Tonemapping>(true);
        tone.mode.Override(TonemappingMode.ACES);
        var bloom = profile.Add<Bloom>(true);
        bloom.threshold.Override(1.0f);
        bloom.intensity.Override(0.45f);
        bloom.scatter.Override(0.6f);
        bloom.highQualityFiltering.Override(false);
        var color = profile.Add<ColorAdjustments>(true);
        color.postExposure.Override(0.25f);
        color.contrast.Override(8f);
        color.saturation.Override(-6f);
        var vig = profile.Add<Vignette>(true);
        vig.intensity.Override(0.22f);
        vig.smoothness.Override(0.45f);
        foreach (var c in profile.components) AssetDatabase.AddObjectToAsset(c, profile);
        EditorUtility.SetDirty(profile);
        var go = new GameObject("Look (post effects)");
        var v = go.AddComponent<Volume>();
        v.isGlobal = true;
        v.sharedProfile = profile;
    }

    static Material Particle(string name, Color color, bool additive, Texture2D tex)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit")) { name = name };
        m.SetColor("_BaseColor", color);
        if (tex != null) m.SetTexture("_BaseMap", tex);
        m.SetFloat("_Surface", 1f);
        m.SetFloat("_Blend", additive ? 2f : 0f);
        m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        m.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
        m.SetFloat("_ZWrite", 0f);
        m.SetOverrideTag("RenderType", "Transparent");
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)RenderQueue.Transparent;
        AssetDatabase.CreateAsset(m, Out + "Materials/" + name + ".mat");
        return m;
    }

    /// A bullet hole: a dark centre with a ragged, lighter chipped edge that fades out.
    static Texture2D HoleTexture()
    {
        const int n = 64;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "bullet_hole" };
        var rnd = new System.Random(7);
        float[] jag = new float[24];
        for (int i = 0; i < jag.Length; i++) jag[i] = 0.75f + (float)rnd.NextDouble() * 0.25f;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                Vector2 v = new Vector2(x + 0.5f - n / 2f, y + 0.5f - n / 2f) / (n / 2f);
                float d = v.magnitude;
                float ang = (Mathf.Atan2(v.y, v.x) / (2f * Mathf.PI) + 0.5f) * jag.Length;
                int k = Mathf.FloorToInt(ang) % jag.Length;
                float edge = Mathf.Lerp(jag[k], jag[(k + 1) % jag.Length], ang - Mathf.Floor(ang));
                Color c;
                if (d < 0.28f) c = new Color(0.03f, 0.03f, 0.03f, 1f);                                   // the hole
                else if (d < 0.42f) c = new Color(0.16f, 0.15f, 0.14f, 0.95f);                            // scorched rim
                else if (d < edge) c = new Color(0.62f, 0.6f, 0.56f, Mathf.Lerp(0.7f, 0f, (d - 0.42f) / (edge - 0.42f)));   // chipped surface
                else c = new Color(0, 0, 0, 0);
                tex.SetPixel(x, y, c);
            }
        tex.Apply();
        AssetDatabase.CreateAsset(tex, Out + "bullet_hole.asset");
        return tex;
    }

    static Texture2D SoftDot()
    {
        const int n = 64;
        var tex = new Texture2D(n, n, TextureFormat.RGBA32, true) { name = "soft" };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f)) / (n / 2f);
                float a = Mathf.Clamp01(1f - d);
                tex.SetPixel(x, y, new Color(1, 1, 1, a * a));
            }
        tex.Apply();
        AssetDatabase.CreateAsset(tex, Out + "soft.asset");
        return tex;
    }

    static Fx Effects()
    {
        var soft = SoftDot();
        var fx = new GameObject("Effects").AddComponent<Fx>();
        fx.flashMat = Particle("muzzle_flash", new Color(4f, 2.6f, 1.2f, 1f), true, soft);
        fx.tracerMat = Particle("tracer", new Color(3f, 2.2f, 1.2f, 0.8f), true, soft);
        fx.sparkMat = Particle("spark", new Color(3f, 2f, 1f, 1f), true, soft);
        fx.bloodMat = Particle("blood", new Color(0.5f, 0.05f, 0.03f, 0.9f), false, soft);
        fx.smokeMat = Particle("dust", new Color(0.6f, 0.57f, 0.52f, 0.5f), false, soft);
        var hole = Particle("bullet_hole", new Color(1f, 1f, 1f, 1f), false, HoleTexture());
        hole.SetFloat("_Cull", 0f);          // seen from either side
        hole.renderQueue = (int)RenderQueue.Transparent - 50;
        EditorUtility.SetDirty(hole);
        fx.holeMat = hole;
        var g = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "grenade" };
        g.SetColor("_BaseColor", new Color(0.2f, 0.24f, 0.16f));
        g.SetFloat("_Smoothness", 0.35f);
        AssetDatabase.CreateAsset(g, Out + "Materials/grenade.mat");
        fx.grenadeMat = g;
        AudioClip A(string n) => AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/Art/Sounds/" + n + ".wav");
        fx.rifle = new[] { A("rifle_0"), A("rifle_1"), A("rifle_2") };
        fx.steps = new[] { A("step_0"), A("step_1"), A("step_2"), A("step_3") };
        fx.hit = A("hit"); fx.hurt = A("hurt"); fx.kill = A("kill"); fx.headshot = A("headshot");
        fx.magOut = A("mag_out"); fx.magIn = A("mag_in"); fx.empty = A("empty"); fx.land = A("land");
        fx.pin = A("pin"); fx.bounce = A("bounce"); fx.explosion = A("explosion");
        return fx;
    }

    // ------------------------------------------------------------------ build

    internal static void PlayerSetup()
    {
        PlayerSettings.companyName = "sudips5226";
        PlayerSettings.productName = "Bunker";
        PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.iOS, "com.sudips5226.warehouseunity");
        PlayerSettings.bundleVersion = "0.1." + (Environment.GetEnvironmentVariable("GITHUB_RUN_NUMBER") ?? "0");
        PlayerSettings.iOS.buildNumber = Environment.GetEnvironmentVariable("GITHUB_RUN_NUMBER") ?? "1";
        PlayerSettings.iOS.targetOSVersionString = "15.0";
        PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneAndiPad;
        PlayerSettings.iOS.hideHomeButton = true;
        PlayerSettings.iOS.deferSystemGesturesMode = UnityEngine.iOS.SystemGestureDeferMode.All;
        PlayerSettings.iOS.appleEnableAutomaticSigning = false;
        PlayerSettings.statusBarHidden = true;
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetManagedStrippingLevel(UnityEditor.Build.NamedBuildTarget.iOS, ManagedStrippingLevel.Low);
        PlayerSettings.SetIl2CppCompilerConfiguration(UnityEditor.Build.NamedBuildTarget.iOS, Il2CppCompilerConfiguration.Release);
        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SplashScreen.show = false;
        PlayerSettings.gpuSkinning = true;
        // Android (for trying moves on an Android phone from your PC)
        PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.sudips5226.warehouseunity");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
        PlayerSettings.Android.bundleVersionCode = int.TryParse(Environment.GetEnvironmentVariable("GITHUB_RUN_NUMBER"), out var n) ? n : 1;
        PlayerSettings.MTRendering = true;
    }

    static string Arg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static void BuildIOS()
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.iOS)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.iOS, BuildTarget.iOS);
            PlayerSetup();
            Generate();
            try { TrialShots.Take(); }
            catch (Exception e) { Debug.LogWarning("[Trial] pictures failed: " + e); }
            try { BunkerScene.TakePictures(); }
            catch (Exception e) { Debug.LogWarning("[Bunker] pictures failed: " + e); }
            EditorSceneManager.OpenScene(ScenePath);
            string path = Arg("-customBuildPath") ?? "build/iOS/iOS";
            Directory.CreateDirectory(path);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = Scenes,
                locationPathName = path,
                target = BuildTarget.iOS,
                options = BuildOptions.None,
            });
            var s = report.summary;
            Debug.Log($"[Trial] build {s.result}: {s.totalSize / 1e6:0.0} MB in {s.totalTime.TotalMinutes:0.0} min, {s.totalErrors} errors, {s.totalWarnings} warnings → {path}");
            EditorApplication.Exit(s.result == BuildResult.Succeeded ? 0 : 1);
        }
        catch (Exception e)
        {
            Debug.LogError("[Trial] build failed: " + e);
            EditorApplication.Exit(1);
        }
    }
}
