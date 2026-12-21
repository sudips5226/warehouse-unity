using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

/// Builds the soldier prefab: the Rocketbox body (Humanoid), an M4-style rifle made from parts, and an
/// Animator Controller that blends the Mixamo moves (8-way walk/run/sprint, crouch, prone, jump, deaths)
/// with reloads, grenade throws and hit flinches on the upper body.
public static class SoldierBuilder
{
    const string Anims = "Assets/Art/Anims/";
    const string Out = WarehouseBuilder.Out;

    public static Soldier Build()
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Soldier/soldier.fbx");
        var root = new GameObject("Soldier");
        var cc = root.AddComponent<CharacterController>();
        cc.height = 1.8f;
        cc.radius = 0.3f;
        cc.center = new Vector3(0, 0.9f, 0);
        cc.stepOffset = 0.35f;
        cc.slopeLimit = 50f;
        cc.skinWidth = 0.03f;

        var body = (GameObject)PrefabUtility.InstantiatePrefab(model);
        PrefabUtility.UnpackPrefabInstance(body, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        body.name = "Body";
        body.transform.SetParent(root.transform, false);
        var anim = body.GetComponent<Animator>();
        if (anim == null) anim = body.AddComponent<Animator>();
        anim.applyRootMotion = false;
        var importedAvatar = AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Soldier/soldier.fbx").OfType<Avatar>().FirstOrDefault();
        if (importedAvatar != null) anim.avatar = importedAvatar;
        // sampling the moves poses the bones; put them back afterwards so the prefab keeps its rest pose
        var saved = body.GetComponentsInChildren<Transform>().Select(x => (x, x.localPosition, x.localRotation, x.localScale)).ToList();
        CheckClips(anim);
        steps = StepPhases(anim);
        MocapTrial(anim);
        foreach (var (x, lp, lr, ls) in saved) { x.localPosition = lp; x.localRotation = lr; x.localScale = ls; }
        // the soles under the heels and balls of the feet, on the mesh in its rest pose (SoldierLegs stands them on the ground)
        var soleLog = new System.Text.StringBuilder();
        var soles = SoldierLegs.MeasureSoles(anim, body.GetComponentsInChildren<SkinnedMeshRenderer>(), root.transform.forward, soleLog);
        Debug.Log("[Trial] soles: " + (soles == null ? "not found (guessed from the rest pose)" : soleLog.ToString().Replace("\n", "; ")));
        var controller = BuildController();
        // how low each move puts each foot on this body (the moves differ by a few cm, crouched ones by much more);
        MoveGrounds(anim, controller, soles, root.transform, out var groundClips, out var groundLows);
        foreach (var (x, lp, lr, ls) in saved) { x.localPosition = lp; x.localRotation = lr; x.localScale = ls; }
        anim.runtimeAnimatorController = controller;
        Debug.Log($"[Trial] soldier avatar: {(anim.avatar != null ? anim.avatar.name : "none")} human={anim.avatar != null && anim.avatar.isHuman} valid={anim.avatar != null && anim.avatar.isValid}");

        // dress each body part
        var renderers = body.GetComponentsInChildren<SkinnedMeshRenderer>();
        foreach (var r in renderers)
        {
            var slots = r.sharedMaterials;
            for (int i = 0; i < slots.Length; i++)
            {
                string n = slots[i] != null ? slots[i].name.ToLowerInvariant() : "";
                string part = new[] { "helmet", "equipment", "head", "body", "pistol" }.FirstOrDefault(p => n.Contains(p)) ?? "body";
                Debug.Log($"[Trial] soldier slot {r.name}[{i}] '{n}' -> {part}");
                slots[i] = BodyMat(part);
            }
            r.sharedMaterials = slots;
            r.updateWhenOffscreen = false;
            r.quality = SkinQuality.Bone4;
        }

        foreach (var r in renderers)
            Debug.Log($"[Trial] soldier mesh {r.name}: bounds {r.bounds.size} root bone {(r.rootBone != null ? r.rootBone.name + " scale " + r.rootBone.lossyScale : "none")}");
        var head = anim.GetBoneTransform(HumanBodyBones.Head);
        Debug.Log($"[Trial] soldier head height {(head != null ? head.position.y.ToString("0.00") : "?")} m, human scale {anim.humanScale}");

        // rifle
        var rifle = BuildRifle(out var muzzle, out var foregrip);
        rifle.transform.SetParent(root.transform, false);

        var s = root.AddComponent<Soldier>();
        s.anim = anim;
        s.gun = rifle.transform;
        s.muzzle = muzzle;
        s.foregrip = foregrip;
        s.bodyRenderers = renderers.Cast<Renderer>().ToArray();
        s.freeWalkClipSpeed = mcoWalk != null && mcoRun != null ? ground["mco walk"] : 0f;
        s.freeRunClipSpeed = mcoWalk != null && mcoRun != null ? ground["mco run"] : 0f;
        s.soles = soles;
        s.groundClips = groundClips;
        s.groundLows = groundLows;
        s.turnClipLength = TurnLength("turn 90 left", "turn 90 right");
        s.crouchTurnClipLength = TurnLength("crouching turn 90 left", "crouching turn 90 right");
        s.proneTurnClipLength = TurnLength("Prone Left Turn", "Prone Right Turn");
        s.proneTurnAngle = TurnAngle("Prone Left Turn", "Prone Right Turn");
        // (their files hold no body turn, only the arms and legs paddling: the Soldier turns the body, 90 degrees a move)
        if (s.proneTurnClipLength > 0f && s.proneTurnAngle < 1f) s.proneTurnAngle = 90f;
        Debug.Log($"[Trial] turn on the spot: standing {s.turnClipLength:0.00}s, crouched {s.crouchTurnClipLength:0.00}s (0 = moves missing, the body just swings round)");
        foreach (var n in new[] { "turn 90 left", "turn 90 right", "turn left", "turning right 45 degrees", "crouching turn 90 left", "crouching turn 90 right", "Prone Left Turn", "Prone Right Turn" })
        {
            var c = Clip(n);
            // (the two 45 degree moves turn 0: their files hold no body turn, the hips stay still while the feet
            // shuffle and come back to where they started, so they can't drive a turn; the 90s serve every turn)
            if (c != null) Debug.Log($"[Trial] turn move '{n}': {c.length:0.00}s, turns the body {c.averageAngularSpeed * c.length * Mathf.Rad2Deg:0} degrees");
        }

        var prefab = PrefabUtility.SaveAsPrefabAsset(root, Out + "Soldier.prefab");
        Object.DestroyImmediate(root);
        return prefab.GetComponent<Soldier>();
    }

    static readonly Dictionary<string, Material> bodyMats = new Dictionary<string, Material>();

    static Material BodyMat(string part)
    {
        if (bodyMats.TryGetValue(part, out var m)) return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "soldier_" + part };
        if (part == "pistol")
        {
            m.SetColor("_BaseColor", new Color(0.06f, 0.06f, 0.065f));
            m.SetFloat("_Smoothness", 0.35f);
            m.SetFloat("_Metallic", 0.6f);
        }
        else
        {
            string b = "Assets/Art/Soldier/" + part;
            m.SetTexture("_BaseMap", AssetDatabase.LoadAssetAtPath<Texture2D>(b + "_albedo.jpg"));
            m.SetColor("_BaseColor", Color.white);
            m.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>(b + "_normal.png"));
            m.EnableKeyword("_NORMALMAP");
            m.SetTexture("_MetallicGlossMap", AssetDatabase.LoadAssetAtPath<Texture2D>(b + "_mask.png"));
            m.EnableKeyword("_METALLICSPECGLOSSMAP");
            m.SetFloat("_Smoothness", 1f);
            m.SetFloat("_Metallic", 0f);
        }
        AssetDatabase.CreateAsset(m, Out + "Materials/soldier_" + part + ".mat");
        bodyMats[part] = m;
        return m;
    }

    public static void ResetCache() => bodyMats.Clear();

    // ------------------------------------------------------------------ rifle

    static Material GunMat(string kind)
    {
        string path = Out + "Materials/gun_" + kind + ".mat";
        var m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "gun_" + kind };
        switch (kind)
        {
            case "metal": m.SetColor("_BaseColor", new Color(0.09f, 0.09f, 0.10f)); m.SetFloat("_Metallic", 0.8f); m.SetFloat("_Smoothness", 0.45f); break;
            case "poly": m.SetColor("_BaseColor", new Color(0.055f, 0.055f, 0.06f)); m.SetFloat("_Smoothness", 0.3f); break;
            case "tan": m.SetColor("_BaseColor", new Color(0.50f, 0.43f, 0.32f)); m.SetFloat("_Smoothness", 0.25f); break;
            case "glass": m.SetColor("_BaseColor", new Color(0.05f, 0.12f, 0.10f)); m.SetFloat("_Metallic", 0.5f); m.SetFloat("_Smoothness", 0.95f); break;
        }
        AssetDatabase.CreateAsset(m, path);
        return m;
    }

    struct Part
    {
        public string shape, kind;
        public Vector3 size, pos, rot;
        public Part(string shape, Vector3 size, Vector3 pos, string kind, Vector3 rot = default) { this.shape = shape; this.size = size; this.pos = pos; this.kind = kind; this.rot = rot; }
    }

    /// M4-style carbine from the Godot game: flat-top upper with a red-dot, rail handguard, sand furniture.
    /// Origin = right-hand grip; it points along +z. (Godot rotations are in radians.)
    static GameObject BuildRifle(out Transform muzzle, out Transform foregrip)
    {
        var p = new List<Part>
        {
            new Part("box", new Vector3(0.05f, 0.055f, 0.26f), new Vector3(0, 0.068f, 0.08f), "metal"),
            new Part("box", new Vector3(0.048f, 0.05f, 0.2f), new Vector3(0, 0.018f, 0.06f), "metal"),
            new Part("box", new Vector3(0.05f, 0.03f, 0.06f), new Vector3(0, 0.0f, 0.14f), "metal"),
            new Part("box", new Vector3(0.03f, 0.012f, 0.04f), new Vector3(0, 0.09f, -0.03f), "metal"),
            new Part("box", new Vector3(0.012f, 0.02f, 0.05f), new Vector3(0.028f, 0.065f, 0.1f), "metal"),
            new Part("oct", new Vector3(0.033f, 0.27f, 0), new Vector3(0, 0.068f, 0.345f), "tan"),
            new Part("cyl", new Vector3(0.011f, 0.24f, 0), new Vector3(0, 0.068f, 0.58f), "metal"),
            new Part("cyl", new Vector3(0.016f, 0.06f, 0.016f), new Vector3(0, 0.068f, 0.7f), "metal"),
            new Part("box", new Vector3(0.036f, 0.11f, 0.045f), new Vector3(0, -0.035f, 0.0f), "tan", new Vector3(-0.35f, 0, 0)),
            new Part("box", new Vector3(0.008f, 0.01f, 0.06f), new Vector3(0, -0.02f, 0.07f), "metal"),
            new Part("box", new Vector3(0.042f, 0.13f, 0.068f), new Vector3(0, -0.06f, 0.15f), "poly", new Vector3(0.18f, 0, 0)),
            new Part("cyl", new Vector3(0.016f, 0.2f, 0), new Vector3(0, 0.055f, -0.1f), "metal"),
            new Part("box", new Vector3(0.045f, 0.085f, 0.16f), new Vector3(0, 0.03f, -0.2f), "tan"),
            new Part("box", new Vector3(0.046f, 0.1f, 0.02f), new Vector3(0, 0.025f, -0.285f), "poly"),
            new Part("box", new Vector3(0.03f, 0.025f, 0.05f), new Vector3(0, 0.11f, 0.08f), "metal"),
            new Part("cyl", new Vector3(0.02f, 0.07f, 0), new Vector3(0, 0.138f, 0.08f), "metal"),
            new Part("cyl", new Vector3(0.017f, 0.005f, 0), new Vector3(0, 0.138f, 0.118f), "glass"),
            new Part("box", new Vector3(0.026f, 0.06f, 0.035f), new Vector3(0, 0.02f, 0.4f), "poly", new Vector3(0.1f, 0, 0)),
        };
        Rail(p, -0.02f, 0.2f, 0.1f);
        Rail(p, 0.22f, 0.47f, 0.104f);

        // one mesh, one submesh per material
        var kinds = p.Select(x => x.kind).Distinct().ToList();
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var subTris = kinds.Select(_ => new List<int>()).ToList();
        foreach (var part in p)
        {
            // Godot's euler (radians, YXZ) on the left-handed side: flip the x rotation's sign for z-forward
            Quaternion r = Quaternion.Euler(-part.rot.x * Mathf.Rad2Deg, part.rot.y * Mathf.Rad2Deg, part.rot.z * Mathf.Rad2Deg);
            var tris = subTris[kinds.IndexOf(part.kind)];
            if (part.shape == "box") AddBox(verts, norms, tris, part.pos, part.size, r);
            else AddCylinder(verts, norms, tris, part.pos, part.size.x, part.size.z > 0 ? part.size.z : part.size.x, part.size.y, part.shape == "oct" ? 8 : 12, r);
        }
        var mesh = new Mesh { name = "rifle" };
        mesh.SetVertices(verts);
        mesh.SetNormals(norms);
        mesh.subMeshCount = kinds.Count;
        for (int i = 0; i < kinds.Count; i++) mesh.SetTriangles(subTris[i], i);
        mesh.RecalculateBounds();
        AssetDatabase.CreateAsset(mesh, Out + "Meshes/rifle.asset");

        var go = new GameObject("Rifle");
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterials = kinds.Select(GunMat).ToArray();
        muzzle = new GameObject("Muzzle").transform;
        muzzle.SetParent(go.transform, false);
        muzzle.localPosition = new Vector3(0, 0.068f, 0.73f);
        foregrip = new GameObject("Foregrip").transform;
        foregrip.SetParent(go.transform, false);
        foregrip.localPosition = new Vector3(0, 0.05f, 0.36f);
        return go;
    }

    static void Rail(List<Part> p, float fromZ, float toZ, float y)
    {
        p.Add(new Part("box", new Vector3(0.024f, 0.008f, toZ - fromZ), new Vector3(0, y, (fromZ + toZ) / 2), "metal"));
        for (float z = fromZ + 0.006f; z < toZ - 0.004f; z += 0.0125f)
            p.Add(new Part("box", new Vector3(0.026f, 0.006f, 0.006f), new Vector3(0, y + 0.007f, z), "metal"));
    }

    static void AddBox(List<Vector3> v, List<Vector3> n, List<int> t, Vector3 c, Vector3 s, Quaternion r)
    {
        Vector3 h = s / 2;
        Vector3[] dirs = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var d in dirs)
        {
            Vector3 a = Mathf.Abs(d.y) > 0.5f ? Vector3.right : Vector3.up;
            Vector3 b = Vector3.Cross(d, a);
            int st = v.Count;
            for (int i = 0; i < 4; i++)
            {
                float sa = (i & 1) == 0 ? -1 : 1, sb = (i & 2) == 0 ? -1 : 1;
                Vector3 local = Vector3.Scale(d, h) + Vector3.Scale(a, h) * sa + Vector3.Scale(b, h) * sb;
                v.Add(c + r * local);
                n.Add(r * d);
            }
            Vector3 cr = Vector3.Cross(v[st + 2] - v[st], v[st + 1] - v[st]);
            if (Vector3.Dot(cr, r * d) > 0) t.AddRange(new[] { st, st + 2, st + 1, st + 2, st + 3, st + 1 });
            else t.AddRange(new[] { st, st + 1, st + 2, st + 2, st + 1, st + 3 });
        }
    }

    /// A tube lying along z: radius r0 at the back, r1 at the front.
    static void AddCylinder(List<Vector3> v, List<Vector3> n, List<int> t, Vector3 c, float r0, float r1, float len, int sides, Quaternion r)
    {
        int st = v.Count;
        for (int i = 0; i <= sides; i++)
        {
            float ang = i * Mathf.PI * 2 / sides;
            var dir = new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0);
            v.Add(c + r * (dir * r0 + Vector3.back * len / 2)); n.Add(r * dir);
            v.Add(c + r * (dir * r1 + Vector3.forward * len / 2)); n.Add(r * dir);
        }
        for (int i = 0; i < sides; i++)
        {
            int a = st + i * 2;
            t.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
        }
        // caps
        foreach (float end in new[] { -1f, 1f })
        {
            int center = v.Count;
            Vector3 cn = r * (Vector3.forward * end);
            v.Add(c + r * (Vector3.forward * end * len / 2)); n.Add(cn);
            float rad = end < 0 ? r0 : r1;
            for (int i = 0; i <= sides; i++)
            {
                float ang = i * Mathf.PI * 2 / sides;
                v.Add(c + r * (new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0) * rad + Vector3.forward * end * len / 2)); n.Add(cn);
            }
            for (int i = 0; i < sides; i++)
            {
                if (end > 0) t.AddRange(new[] { center, center + 1 + i, center + 2 + i });
                else t.AddRange(new[] { center, center + 2 + i, center + 1 + i });
            }
        }
    }

    // ------------------------------------------------------------------ lining up the steps

    // the eight directions: file name part, and the way it travels (x = right, y = forward)
    static readonly (string part, Vector2 dir)[] Directions =
    {
        ("forward", new Vector2(0, 1)), ("forward left", new Vector2(-0.7071f, 0.7071f)), ("left", new Vector2(-1, 0)),
        ("backward left", new Vector2(-0.7071f, -0.7071f)), ("backward", new Vector2(0, -1)),
        ("backward right", new Vector2(0.7071f, -0.7071f)), ("right", new Vector2(1, 0)), ("forward right", new Vector2(0.7071f, 0.7071f)),
    };
    static readonly string[] Gaits = { "walk", "run", "sprint", "walk crouching" };

    static Dictionary<string, float> steps = new Dictionary<string, float>();
    /// How fast each moving clip's feet travel over the ground (m/s), measured on our soldier.
    static Dictionary<string, float> ground = new Dictionary<string, float>();

    /// Ground speed of a foot from samples over one loop: while the foot is down (lowest quarter of its
    /// height range) it moves backwards relative to the body at the speed the body travels.
    static float GroundSpeed(Vector3[] p, Vector3 dir, float dt)
    {
        int n = p.Length;
        float minY = p.Min(x => x.y), maxY = p.Max(x => x.y);
        var v = new List<float>();
        for (int i = 0; i < n; i++)
        {
            Vector3 a = p[i], b = p[(i + 1) % n];
            if (a.y < minY + 0.25f * (maxY - minY) && b.y < minY + 0.25f * (maxY - minY))
                v.Add(-Vector3.Dot(b - a, dir) / dt);
        }
        if (v.Count == 0) return 0f;
        v.Sort();
        return v[v.Count / 2];
    }

    /// Plays a clip on the soldier at a given time (Editor, no play mode needed).
    /// For every move in the controller: how low each foot's sole stands in the move (m over the feet line), so
    /// SoldierLegs knows where each move's own ground is while it plays (a foot there is standing on it).
    static void MoveGrounds(Animator anim, AnimatorController ac, Vector3[] soles, Transform root, out AnimationClip[] clips, out Vector2[] lows)
    {
        clips = null; lows = null;
        if (soles == null || soles.Length != 8) return;
        var foot = new[] { anim.GetBoneTransform(HumanBodyBones.LeftFoot), anim.GetBoneTransform(HumanBodyBones.RightFoot) };
        var toes = new[] { anim.GetBoneTransform(HumanBodyBones.LeftToes), anim.GetBoneTransform(HumanBodyBones.RightToes) };
        if (foot[0] == null || foot[1] == null) return;
        float Lowest(int k)
        {
            var front = toes[k] != null ? toes[k] : foot[k];
            float y = Mathf.Min(foot[k].TransformPoint(soles[4 * k]).y, foot[k].TransformPoint(soles[4 * k + 1]).y);
            y = Mathf.Min(y, Mathf.Min(front.TransformPoint(soles[4 * k + 2]).y, front.TransformPoint(soles[4 * k + 3]).y));
            return y - root.position.y;
        }
        var cl = new List<AnimationClip>();
        var lw = new List<Vector2>();
        var log = new System.Text.StringBuilder();
        var mode = anim.cullingMode;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;   // (culled, the sampling doesn't pose the bones)
        foreach (var clip in ac.animationClips.Distinct())
        {
            if (clip == null || clip.name.StartsWith("__preview__")) continue;
            // where the foot stands: low in the move, but not its lowest moment (a heel strike or a push-off can
            // dip a couple of cm under where the foot stands the rest of the step), so the 15th percentile
            int n = Mathf.Clamp(Mathf.CeilToInt(clip.length * 60f), 12, 240);
            var ls = new float[n];
            var rs = new float[n];
            for (int i = 0; i < n; i++)
            {
                Pose(anim, clip, clip.length * i / n);
                ls[i] = Lowest(0);
                rs[i] = Lowest(1);
            }
            System.Array.Sort(ls);
            System.Array.Sort(rs);
            float l = ls[Mathf.FloorToInt(n * 0.15f)], r = rs[Mathf.FloorToInt(n * 0.15f)];
            cl.Add(clip);
            lw.Add(new Vector2(l, r));
            log.Append($"{clip.name} {l * 100f:0.0}/{r * 100f:0.0}, ");
        }
        anim.cullingMode = mode;
        anim.Rebind();
        clips = cl.ToArray();
        lows = lw.ToArray();
        Debug.Log($"[Trial] the moves' own ground (cm, left/right foot): {log}");
    }

    public static void Pose(Animator anim, AnimationClip clip, float t)
    {
        var graph = PlayableGraph.Create("pose");
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        var output = AnimationPlayableOutput.Create(graph, "out", anim);
        var p = AnimationClipPlayable.Create(graph, clip);
        p.SetApplyFootIK(false);
        p.SetTime(t);
        output.SetSourcePlayable(p);
        graph.Evaluate(0f);
        graph.Destroy();
    }

    /// For each moving clip: how far into its cycle the left foot is furthest ahead (in the way it travels),
    /// as a fraction of the cycle. Each clip in a blend tree is started there, so blending two directions
    /// (moving diagonally, or turning while running) mixes left step with left step; otherwise the legs
    /// scissor or stiffen. The Godot build does the same.
    static Dictionary<string, float> StepPhases(Animator anim)
    {
        var result = new Dictionary<string, float>();
        var lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
        var rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
        if (lf == null || rf == null) { Debug.LogWarning("[Trial] no feet on the soldier, steps not lined up"); return result; }
        var mode = anim.cullingMode;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        var sb = new System.Text.StringBuilder("[Trial] step phases:");
        foreach (var gait in Gaits)
            foreach (var (part, dir) in Directions)
            {
                string file = gait + " " + part;
                var clip = Clip(file);
                if (clip == null) continue;
                const int n = 48;
                var values = new float[n];
                var travel = new Vector3(dir.x, 0, dir.y);
                var lp = new Vector3[n]; var rp = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    Pose(anim, clip, clip.length * i / n);
                    Vector3 l = anim.transform.InverseTransformPoint(lf.position), r = anim.transform.InverseTransformPoint(rf.position);
                    lp[i] = l; rp[i] = r;
                    values[i] = Vector3.Dot(l - r, travel);
                }
                float g = 0.5f * (GroundSpeed(lp, travel, clip.length / n) + GroundSpeed(rp, travel, clip.length / n));
                if (g > 0.1f) ground[file] = g;
                float mean = values.Average(), re = 0, im = 0;
                for (int i = 0; i < n; i++)
                {
                    float ang = Mathf.PI * 2 * i / n;
                    re += (values[i] - mean) * Mathf.Cos(ang);
                    im += (values[i] - mean) * Mathf.Sin(ang);
                }
                float swing = 2f * Mathf.Sqrt(re * re + im * im) / n;   // how far the feet swing (m)
                float phase = Mathf.Repeat(Mathf.Atan2(im, re) / (Mathf.PI * 2), 1f);
                if (swing > 0.05f) result[file] = phase;
                sb.Append($" {file}={phase:0.00}({swing:0.00}m, ground {g:0.00} m/s)");
            }
        Debug.Log(sb.ToString());
        anim.cullingMode = mode;
        anim.Rebind();
        return result;
    }

    // ------------------------------------------------------------------ MoCap Online trial

    static AnimationClip mcoIdle, mcoWalk, mcoRun;

    /// MoCap Online's demo moves (forward walk, forward jog, aiming idle), if the trial is on in Move tuning and
    /// their files are in Assets/Art/AnimsMCO: measured like the Mixamo moves (where the left foot leads, and how
    /// fast the steps go over the ground) so they blend in step and the feet stay planted. Running out of a
    /// fight then uses them (FreeRun).
    static void MocapTrial(Animator anim)
    {
        mcoIdle = mcoWalk = mcoRun = null;
        if (!MoveTuning.I.tryMocapDemo) { Debug.Log("[Trial] MoCap Online trial: off (Move tuning)"); return; }
        McoRig.Ensure();
        var walk = McoRig.Clip("W2_Walk_Aim_F_Loop_IPC");
        var run = McoRig.Clip("W2_Jog_Aim_F_Loop_IPC");
        if (walk == null || run == null) { Debug.Log("[Trial] MoCap Online trial: moves not found in " + McoRig.Dir + ", using Mixamo's"); return; }
        var lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
        var rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
        if (lf == null || rf == null) return;
        var mode = anim.cullingMode;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        bool ok = true;
        foreach (var (key, clip) in new[] { ("mco walk", walk), ("mco run", run) })
        {
            const int n = 48;
            var values = new float[n];
            var lp = new Vector3[n]; var rp = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Pose(anim, clip, clip.length * i / n);
                Vector3 l = anim.transform.InverseTransformPoint(lf.position), r = anim.transform.InverseTransformPoint(rf.position);
                lp[i] = l; rp[i] = r;
                values[i] = Vector3.Dot(l - r, Vector3.forward);
            }
            float g = 0.5f * (GroundSpeed(lp, Vector3.forward, clip.length / n) + GroundSpeed(rp, Vector3.forward, clip.length / n));
            float mean = values.Average(), re = 0, im = 0;
            for (int i = 0; i < n; i++)
            {
                float ang = Mathf.PI * 2 * i / n;
                re += (values[i] - mean) * Mathf.Cos(ang);
                im += (values[i] - mean) * Mathf.Sin(ang);
            }
            float phase = Mathf.Repeat(Mathf.Atan2(im, re) / (Mathf.PI * 2), 1f);
            steps[key] = phase;
            if (g > 0.3f) ground[key] = g; else ok = false;
            Debug.Log($"[Trial] MoCap Online {key}: {clip.name} {clip.length:0.00}s, left foot leads at {phase:0.00}, steps go {g:0.00} m/s");
        }
        anim.cullingMode = mode;
        anim.Rebind();
        if (!ok) { Debug.LogWarning("[Trial] MoCap Online trial: couldn't measure the steps (skeleton not set up?), using Mixamo's"); return; }
        mcoWalk = walk; mcoRun = run;
        mcoIdle = McoRig.Clip("W2_Stand_Aim_Idle_v2");
        Debug.Log("[Trial] MoCap Online trial ON: running out of a fight uses their walk, jog" + (mcoIdle != null ? " and idle" : ""));
    }

    /// Checks that the moves play in place: the hips should stay over the soldier through a run cycle.
    static void CheckClips(Animator anim)
    {
        var hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        if (hips == null) return;
        foreach (var file in new[] { "run forward", "walk forward", "sprint forward", "walk crouching forward", "Prone Forward", "death from the front" })
        {
            var clip = Clip(file);
            if (clip == null) continue;
            var st = AnimationUtility.GetAnimationClipSettings(clip);
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i <= 4; i++)
            {
                Pose(anim, clip, clip.length * i / 4f * 0.98f);
                Vector3 h = anim.transform.InverseTransformPoint(hips.position);
                sb.Append($" ({h.x:0.00},{h.y:0.00},{h.z:0.00})");
            }
            Debug.Log($"[Trial] clip {file}: {clip.length:0.00}s loop {st.loopTime} travel-in-pose {st.loopBlendPositionXZ} hips over time{sb}");
        }
        anim.Rebind();
    }

    // ------------------------------------------------------------------ animator

    public static AnimationClip Clip(string file)
    {
        var all = AssetDatabase.LoadAllAssetsAtPath(Anims + file + ".fbx");
        var clip = all.OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
        if (clip == null) Debug.LogWarning("[Trial] missing animation: " + file);
        return clip;
    }

    /// Natural pace (Sudip, Dec 21): every move plays at its own normal speed, and the soldier moves only as
    /// fast as that move's steps carry it, so the steps look calm and the feet stay planted. Off, the moves
    /// are sped up or slowed down to fit fixed game speeds (the older, faster look).
    public const bool NaturalPace = true;

    static void Add2D(BlendTree t, string file, float x, float z)
    {
        var c = Clip(file);
        if (c == null) return;
        var at = new Vector2(x, z);
        // natural pace: the move sits in the blend at the speed its own feet travel
        if (NaturalPace && at.magnitude > 0.1f && ground.TryGetValue(file, out var g) && g > 0.1f) at = at.normalized * g;
        t.AddChild(c, at);
        Phase(t, file);
    }

    /// Starts the newest child of the tree where its left foot leads (see StepPhases).
    static void Phase(BlendTree t, string file, float nominal = -1f)
    {
        var kids = t.children;
        int k = kids.Length - 1;
        if (steps.TryGetValue(file, out var phase)) kids[k].cycleOffset = phase;
        // play the clip at the rate that makes its feet travel at the speed the game moves the soldier
        if (nominal < 0f) nominal = kids[k].position.magnitude;
        if (NaturalPace) kids[k].timeScale = 1f;
        else if (nominal > 0.1f && ground.TryGetValue(file, out var g) && g > 0.1f)
            kids[k].timeScale = Mathf.Clamp(nominal / g, 0.5f, 2.5f);
        t.children = kids;
    }

    /// Natural pace: each move sits in the blend at the speed its own feet travel (walk about 1.6 m/s, run 4.3,
    /// so the Soldier's velocity picks the clip whose feet match the ground.
    static BlendTree Standing(AnimatorController ac)
    {
        var t = new BlendTree { name = "Standing", blendType = BlendTreeType.FreeformDirectional2D, blendParameter = "MoveX", blendParameterY = "MoveZ" };
        AssetDatabase.AddObjectToAsset(t, ac);
        Add2D(t, "idle aiming", 0, 0);
        float w = Soldier.WalkSpeed, wd = w * 0.7071f, r = Soldier.RunSpeed, rd = r * 0.7071f, s = Soldier.SprintSpeed, sd = s * 0.7071f;
        Add2D(t, "walk forward", 0, w); Add2D(t, "walk backward", 0, -w); Add2D(t, "walk left", -w, 0); Add2D(t, "walk right", w, 0);
        Add2D(t, "walk forward left", -wd, wd); Add2D(t, "walk forward right", wd, wd); Add2D(t, "walk backward left", -wd, -wd); Add2D(t, "walk backward right", wd, -wd);
        Add2D(t, "run forward", 0, r); Add2D(t, "run backward", 0, -r); Add2D(t, "run left", -r, 0); Add2D(t, "run right", r, 0);
        Add2D(t, "run forward left", -rd, rd); Add2D(t, "run forward right", rd, rd); Add2D(t, "run backward left", -rd, -rd); Add2D(t, "run backward right", rd, -rd);
        Add2D(t, "sprint forward", 0, s); Add2D(t, "sprint forward left", -sd, sd); Add2D(t, "sprint forward right", sd, sd);
        return t;
    }

    /// Running free (out of a fight): the body faces the way it goes, so only the forward moves. Past a walk
    /// it's the long-stride sprint, slowed down for running (the soldier sets "Pace"); the tactical jog with the
    /// rifle up is kept for fights.
    static BlendTree FreeRun(AnimatorController ac)
    {
        var t = new BlendTree { name = "Free run", blendType = BlendTreeType.Simple1D, blendParameter = "Speed", useAutomaticThresholds = false };
        AssetDatabase.AddObjectToAsset(t, ac);
        // the MoCap Online trial (MocapTrial) replaces Mixamo's moves here when it's on and its files are there
        bool mco = mcoWalk != null && mcoRun != null;
        var idle = mco && mcoIdle != null ? mcoIdle : Clip("idle aiming");
        var walk = mco ? mcoWalk : Clip("walk forward");
        var sprint = mco ? mcoRun : Clip("sprint forward");
        if (idle != null) t.AddChild(idle, 0f);
        if (walk != null) { t.AddChild(walk, Soldier.WalkSpeed); Phase(t, mco ? "mco walk" : "walk forward", Soldier.WalkSpeed); }
        if (sprint != null) { t.AddChild(sprint, Soldier.RunSpeed); Phase(t, mco ? "mco run" : "sprint forward", Soldier.SprintSpeed); }
        return t;
    }

    static BlendTree Crouching(AnimatorController ac)
    {
        var t = new BlendTree { name = "Crouching", blendType = BlendTreeType.FreeformDirectional2D, blendParameter = "MoveX", blendParameterY = "MoveZ" };
        AssetDatabase.AddObjectToAsset(t, ac);
        Add2D(t, "idle crouching aiming", 0, 0);
        float c = Soldier.CrouchSpeed, cd = c * 0.7071f;
        Add2D(t, "walk crouching forward", 0, c); Add2D(t, "walk crouching backward", 0, -c); Add2D(t, "walk crouching left", -c, 0); Add2D(t, "walk crouching right", c, 0);
        Add2D(t, "walk crouching forward left", -cd, cd); Add2D(t, "walk crouching forward right", cd, cd);
        Add2D(t, "walk crouching backward left", -cd, -cd); Add2D(t, "walk crouching backward right", cd, -cd);
        return t;
    }

    static BlendTree Lying(AnimatorController ac)
    {
        var t = new BlendTree { name = "Prone", blendType = BlendTreeType.Simple1D, blendParameter = "MoveZ", useAutomaticThresholds = false };
        AssetDatabase.AddObjectToAsset(t, ac);
        var back = Clip("Crawl Backwards In Prone"); var idle = Clip("Prone Idle"); var fwd = Clip("Prone Forward");
        if (back != null) t.AddChild(back, -Soldier.ProneBack);
        if (idle != null) t.AddChild(idle, 0f);
        if (fwd != null) t.AddChild(fwd, Soldier.ProneForward);
        return t;
    }

    static AnimatorController BuildController()
    {
        string path = Out + "Soldier.controller";
        var ac = AnimatorController.CreateAnimatorControllerAtPath(path);
        ac.AddParameter("MoveX", AnimatorControllerParameterType.Float);
        ac.AddParameter("MoveZ", AnimatorControllerParameterType.Float);
        ac.AddParameter("Crouch", AnimatorControllerParameterType.Bool);
        ac.AddParameter("Prone", AnimatorControllerParameterType.Bool);
        ac.AddParameter("Grounded", AnimatorControllerParameterType.Bool);
        ac.AddParameter("Combat", AnimatorControllerParameterType.Bool);
        ac.AddParameter("Speed", AnimatorControllerParameterType.Float);
        ac.AddParameter("Pace", AnimatorControllerParameterType.Float);
        ac.AddParameter("ArmPace", AnimatorControllerParameterType.Float);
        ac.AddParameter("Dead", AnimatorControllerParameterType.Bool);
        ac.AddParameter("DeathIndex", AnimatorControllerParameterType.Int);
        ac.AddParameter("Reload", AnimatorControllerParameterType.Trigger);
        ac.AddParameter("Throw", AnimatorControllerParameterType.Trigger);
        ac.AddParameter("Hit", AnimatorControllerParameterType.Trigger);
        ac.AddParameter("Turn", AnimatorControllerParameterType.Int);          // turning on the spot: -1 left, 0 no, 1 right
        ac.AddParameter("TurnPace", AnimatorControllerParameterType.Float);    // how fast the turn move plays
        ac.AddParameter("Gait", AnimatorControllerParameterType.Float);        // walking/running/crawling moves sped up to the tuned speeds
        var ps = ac.parameters;
        foreach (var p in ps)
        {
            if (p.name == "Grounded" || p.name == "Combat") p.defaultBool = true;
            if (p.name == "Pace" || p.name == "ArmPace" || p.name == "TurnPace" || p.name == "Gait") p.defaultFloat = 1f;
        }
        ac.parameters = ps;

        // ---- base layer: the whole body ----
        var layers = ac.layers;
        layers[0].iKPass = true;
        ac.layers = layers;
        var sm = ac.layers[0].stateMachine;
        var stand = sm.AddState("Standing", new Vector3(300, 0));
        stand.motion = Standing(ac);
        var free = sm.AddState("Free run", new Vector3(50, 120));
        free.motion = FreeRun(ac);
        free.speedParameterActive = true;
        free.speedParameter = "Pace";
        var crouch = sm.AddState("Crouching", new Vector3(300, 120));
        crouch.motion = Crouching(ac);
        var toProne = sm.AddState("Getting down", new Vector3(550, 120));
        toProne.motion = Clip("Crouch To Prone");
        var prone = sm.AddState("Prone", new Vector3(550, 240));
        prone.motion = Lying(ac);
        var fromProne = sm.AddState("Getting up", new Vector3(300, 240));
        fromProne.motion = Clip("Rifle Prone To Kneel");
        var air = sm.AddState("In the air", new Vector3(50, 0));
        air.motion = Clip("jump loop");
        sm.defaultState = stand;
        // the tuned speeds (MoveTuning): the moving moves play faster or slower by "Gait" (the free run's "Pace" includes it)
        foreach (var st in new[] { stand, crouch, prone })
        {
            st.speedParameterActive = true;
            st.speedParameter = "Gait";
        }

        T(free, crouch, 0.2f, ("Crouch", true));
        T(free, toProne, 0.15f, ("Prone", true));
        T(free, air, 0.12f, ("Grounded", false));
        T(free, stand, 0.2f, ("Combat", true));
        T(stand, free, 0.25f, ("Combat", false), ("Crouch", false), ("Prone", false));
        T(stand, crouch, 0.2f, ("Crouch", true));
        T(crouch, stand, 0.2f, ("Crouch", false), ("Prone", false));
        T(stand, toProne, 0.15f, ("Prone", true));
        T(crouch, toProne, 0.15f, ("Prone", true));
        var downDone = toProne.AddTransition(prone);
        downDone.hasExitTime = true; downDone.exitTime = 0.9f; downDone.duration = 0.15f;
        T(prone, fromProne, 0.15f, ("Prone", false));
        var upDone = fromProne.AddTransition(crouch);
        upDone.hasExitTime = true; upDone.exitTime = 0.85f; upDone.duration = 0.2f;
        T(stand, air, 0.12f, ("Grounded", false));
        T(crouch, air, 0.12f, ("Grounded", false));
        // landing: out of a fight straight back into the run (not through the standing moves first)
        T(air, free, 0.1f, ("Grounded", true), ("Combat", false), ("Crouch", false), ("Prone", false));
        T(air, stand, 0.1f, ("Grounded", true));

        // turning on the spot (standing still, the aim swung past the body): the feet step round while the
        // Soldier turns the body over the same time. Only built when both moves of a pair are there.
        if (TurnLength("turn 90 left", "turn 90 right") > 0f)
        {
            for (int dir = -1; dir <= 1; dir += 2)
            {
                var turn = TurnState(sm, dir < 0 ? "Turn left" : "Turn right", Clip(dir < 0 ? "turn 90 left" : "turn 90 right"), new Vector3(300, dir < 0 ? -120 : -200));
                TurnInto(stand, turn, dir, false);
                TurnInto(free, turn, dir, false);
                TurnBack(turn, stand, dir);
                T(turn, crouch, 0.2f, ("Crouch", true));
                T(turn, toProne, 0.15f, ("Prone", true));
                T(turn, air, 0.12f, ("Grounded", false));
            }
        }
        if (TurnLength("crouching turn 90 left", "crouching turn 90 right") > 0f)
        {
            for (int dir = -1; dir <= 1; dir += 2)
            {
                var turn = TurnState(sm, dir < 0 ? "Crouched turn left" : "Crouched turn right", Clip(dir < 0 ? "crouching turn 90 left" : "crouching turn 90 right"), new Vector3(50, dir < 0 ? 240 : 320));
                TurnInto(crouch, turn, dir, true);
                TurnBack(turn, crouch, dir);
                T(turn, stand, 0.2f, ("Crouch", false), ("Prone", false));
                T(turn, toProne, 0.15f, ("Prone", true));
                T(turn, air, 0.12f, ("Grounded", false));
            }
        }

        // lying down, turning: the arms and legs paddle round while the Soldier turns the body over the same time
        if (TurnLength("Prone Left Turn", "Prone Right Turn") > 0f)
        {
            for (int dir = -1; dir <= 1; dir += 2)
            {
                var turn = TurnState(sm, dir < 0 ? "Prone turn left" : "Prone turn right", Clip(dir < 0 ? "Prone Left Turn" : "Prone Right Turn"), new Vector3(800, dir < 0 ? 200 : 280));
                var into = prone.AddTransition(turn);
                into.hasExitTime = false;
                into.duration = 0.15f;
                into.AddCondition(AnimatorConditionMode.Equals, dir, "Turn");
                into.AddCondition(AnimatorConditionMode.If, 0, "Prone");
                TurnBack(turn, prone, dir);
                T(turn, fromProne, 0.15f, ("Prone", false));
            }
        }

        // deaths, from any state
        string[] deaths = { "death from the front", "death from the back", "death from right", "death crouching headshot front" };
        for (int i = 0; i < deaths.Length; i++)
        {
            var d = sm.AddState("Death " + i, new Vector3(800, i * 70));
            d.motion = Clip(deaths[i]);
            var t = sm.AddAnyStateTransition(d);
            t.AddCondition(AnimatorConditionMode.If, 0, "Dead");
            t.AddCondition(AnimatorConditionMode.Equals, i, "DeathIndex");
            t.canTransitionToSelf = false;
            t.duration = 0.1f;
            t.hasExitTime = false;
        }

        // ---- arms layer: running free, the arms swing slower than the legs (Sudip: the hands swing a little fast) ----
        // the same free-run moves, arms and fingers only, played at "ArmPace" (the legs' pace x Soldier.ArmSwing).
        // The soldier turns this layer up only while the running arms carry the rifle; otherwise the hands hold it up (IK).
        var armMask = new AvatarMask { name = "Arms" };
        for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) armMask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
        foreach (var part in new[] { AvatarMaskBodyPart.LeftArm, AvatarMaskBodyPart.RightArm, AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers })
            armMask.SetHumanoidBodyPartActive(part, true);
        AssetDatabase.CreateAsset(armMask, Out + "Arms.mask");
        var arms = new AnimatorControllerLayer
        {
            name = "Arms",
            defaultWeight = 0f,
            avatarMask = armMask,
            blendingMode = AnimatorLayerBlendingMode.Override,
            stateMachine = new AnimatorStateMachine { name = "Arms" },
        };
        AssetDatabase.AddObjectToAsset(arms.stateMachine, ac);
        ac.AddLayer(arms);
        var armRun = arms.stateMachine.AddState("Free run arms", new Vector3(300, 0));
        var armTree = FreeRun(ac);
        armTree.name = "Free run arms";
        armRun.motion = armTree;
        armRun.speedParameterActive = true;
        armRun.speedParameter = "ArmPace";
        arms.stateMachine.defaultState = armRun;

        // ---- upper body layer: reloading, throwing, flinching ----
        var mask = new AvatarMask { name = "UpperBody" };
        for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);
        foreach (var part in new[] { AvatarMaskBodyPart.Body, AvatarMaskBodyPart.Head, AvatarMaskBodyPart.LeftArm, AvatarMaskBodyPart.RightArm,
                                     AvatarMaskBodyPart.LeftFingers, AvatarMaskBodyPart.RightFingers, AvatarMaskBodyPart.LeftHandIK, AvatarMaskBodyPart.RightHandIK })
            mask.SetHumanoidBodyPartActive(part, true);
        AssetDatabase.CreateAsset(mask, Out + "UpperBody.mask");
        var upper = new AnimatorControllerLayer
        {
            name = "Upper body",
            defaultWeight = 1f,
            avatarMask = mask,
            blendingMode = AnimatorLayerBlendingMode.Override,
            stateMachine = new AnimatorStateMachine { name = "Upper body" },
        };
        AssetDatabase.AddObjectToAsset(upper.stateMachine, ac);
        ac.AddLayer(upper);
        var usm = upper.stateMachine;
        var empty = usm.AddState("Nothing", new Vector3(300, 0));
        usm.defaultState = empty;
        var reload = usm.AddState("Reload", new Vector3(550, 0));
        reload.motion = Clip("reloading");
        var proneReload = usm.AddState("Prone reload", new Vector3(550, 80));
        proneReload.motion = Clip("Prone Reloading");
        var toss = usm.AddState("Throw", new Vector3(550, 160));
        toss.motion = Clip("toss grenade");
        var proneThrow = usm.AddState("Prone throw", new Vector3(550, 240));
        proneThrow.motion = Clip("Throw Grenade");
        var flinch = usm.AddState("Flinch", new Vector3(550, 320));
        flinch.motion = Clip("hit reaction");
        flinch.speed = 1.4f;

        void Act(AnimatorState s, string trigger, bool proneState)
        {
            var t = empty.AddTransition(s);
            t.AddCondition(AnimatorConditionMode.If, 0, trigger);
            t.AddCondition(proneState ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, "Prone");
            t.duration = 0.15f;
            t.hasExitTime = false;
            var back = s.AddTransition(empty);
            back.hasExitTime = true;
            back.exitTime = 0.9f;
            back.duration = 0.2f;
            var dead = s.AddTransition(empty);
            dead.AddCondition(AnimatorConditionMode.If, 0, "Dead");
            dead.duration = 0.1f;
        }
        Act(reload, "Reload", false);
        Act(proneReload, "Reload", true);
        Act(toss, "Throw", false);
        Act(proneThrow, "Throw", true);
        var fl = empty.AddTransition(flinch);
        fl.AddCondition(AnimatorConditionMode.If, 0, "Hit");
        fl.AddCondition(AnimatorConditionMode.IfNot, 0, "Dead");
        fl.duration = 0.05f;
        var flBack = flinch.AddTransition(empty);
        flBack.hasExitTime = true; flBack.exitTime = 0.6f; flBack.duration = 0.25f;

        EditorUtility.SetDirty(ac);
        AssetDatabase.SaveAssets();
        return ac;
    }

    /// Length of a pair of turn moves (seconds), or 0 if either is missing.
    static float TurnLength(string left, string right)
    {
        var l = Clip(left); var r = Clip(right);
        return l != null && r != null ? 0.5f * (l.length + r.length) : 0f;
    }

    /// How far a pair of turn moves turn the body, on average (degrees), or 0 if either is missing.
    static float TurnAngle(string left, string right)
    {
        var l = Clip(left); var r = Clip(right);
        return l != null && r != null ? 0.5f * (Mathf.Abs(l.averageAngularSpeed * l.length) + Mathf.Abs(r.averageAngularSpeed * r.length)) * Mathf.Rad2Deg : 0f;
    }

    static AnimatorState TurnState(AnimatorStateMachine sm, string name, AnimationClip clip, Vector3 at)
    {
        var s = sm.AddState(name, at);
        s.motion = clip;
        s.speedParameterActive = true;
        s.speedParameter = "TurnPace";
        return s;
    }

    /// Into a turn when the Soldier says "Turn" = dir (and the soldier is crouched or not, to match).
    static void TurnInto(AnimatorState from, AnimatorState turn, int dir, bool crouched)
    {
        var t = from.AddTransition(turn);
        t.hasExitTime = false;
        t.duration = 0.12f;
        t.AddCondition(AnimatorConditionMode.Equals, dir, "Turn");
        t.AddCondition(crouched ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, "Crouch");
        t.AddCondition(AnimatorConditionMode.IfNot, 0, "Prone");
    }

    /// Out of a turn as soon as the Soldier stops it (it finished, or the soldier started to move).
    static void TurnBack(AnimatorState turn, AnimatorState to, int dir)
    {
        var t = turn.AddTransition(to);
        t.hasExitTime = false;
        t.duration = 0.15f;
        t.AddCondition(AnimatorConditionMode.NotEqual, dir, "Turn");
    }

    static void T(AnimatorState from, AnimatorState to, float duration, params (string name, bool on)[] conds)
    {
        var t = from.AddTransition(to);
        t.hasExitTime = false;
        t.duration = duration;
        foreach (var c in conds) t.AddCondition(c.on ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, c.name);
    }
}
