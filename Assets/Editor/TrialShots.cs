using System.Linq;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

/// Pictures of the generated scene, made on the build machine (software graphics) so the look and the
/// soldiers' poses can be checked without a phone. They are saved in the Shots folder.
public static class TrialShots
{
    const string Dir = "Shots";

    public static void Take()
    {
        if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
        {
            Debug.Log("[Trial] no graphics device, skipping pictures");
            return;
        }
        Directory.CreateDirectory(Dir);
        Debug.Log($"[Trial] pictures with {SystemInfo.graphicsDeviceType} ({SystemInfo.graphicsDeviceName}), ASTC supported: {SystemInfo.SupportsTextureFormat(TextureFormat.ASTC_6x6)}");
        EditorSceneManager.OpenScene("Assets/Generated/Warehouse.unity");
        var cam = Camera.main;
        var probe = Object.FindAnyObjectByType<ReflectionProbe>();
        if (probe != null) probe.RenderProbe();
        var prefab = AssetDatabase.LoadAssetAtPath<Soldier>("Assets/Generated/Soldier.prefab");

        // the hall
        View(cam, new Vector3(-2f, 1.7f, -14f), new Vector3(0, 1.2f, 0), "hall_spawn");
        View(cam, new Vector3(18.5f, 5f, -14.5f), new Vector3(-2f, 0.5f, 2f), "hall_overview");
        View(cam, new Vector3(-5.5f, 1.6f, -1.5f), new Vector3(-8f, 1.5f, -7f), "hall_rack");

        // soldiers in a row, each in one pose
        float rd = Soldier.RunSpeed * 0.7071f;
        var poses = new (string name, Vector3 move, bool crouch, bool prone, float low, float pitch, string trigger, float secs, float lean)[]
        {
            ("aim", Vector3.zero, false, false, 0f, 0f, null, 1f, 0f),
            ("aim up", Vector3.zero, false, false, 0f, 25f, null, 1f, 0f),
            ("walk", new Vector3(0, 0, Soldier.WalkSpeed), false, false, 0f, 0f, null, 1.3f, 0f),
            ("run free", new Vector3(0, 0, Soldier.RunSpeed), false, false, 1f, 0f, null, 1.1f, 0f),
            ("sprint", new Vector3(0, 0, Soldier.SprintSpeed), false, false, 1f, 0f, null, 1.1f, 0f),
            ("strafe", new Vector3(Soldier.RunSpeed, 0, 0), false, false, 0f, 0f, null, 1.1f, 0f),
            ("diagonal", new Vector3(-rd, 0, rd), false, false, 0f, 0f, null, 1.25f, 0f),
            ("crouch walk", new Vector3(0, 0, Soldier.CrouchSpeed), true, false, 0f, 0f, null, 1.5f, 0f),
            ("prone", Vector3.zero, false, true, 0f, 0f, null, 3.5f, 0f),
            ("reload", Vector3.zero, false, false, 0f, 0f, "Reload", 2.0f, 0f),
            ("peek right", Vector3.zero, false, false, 0f, 0f, null, 1f, 1f),
        };
        const float gap = 1.8f, x0 = -9f;
        var group = new GameObject("lineup");
        for (int i = 0; i < poses.Length; i++)
        {
            var p = poses[i];
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.SetParent(group.transform);
            s.transform.SetPositionAndRotation(new Vector3(x0 + i * gap, 0, 13.8f), Quaternion.Euler(0, 200f, 0));
            s.EditorPose(p.move, p.crouch, p.prone, p.low, p.pitch, p.trigger, p.secs, p.lean);
            var head = s.anim.GetBoneTransform(HumanBodyBones.Head);
            var rh = s.anim.GetBoneTransform(HumanBodyBones.RightHand);
            var hips = s.anim.GetBoneTransform(HumanBodyBones.Hips);
            Vector3 hipsLocal = hips != null ? s.transform.InverseTransformPoint(hips.position) : Vector3.zero;
            Debug.Log($"[Trial] pose {p.name}: hips over the soldier at ({hipsLocal.x:0.00}, {hipsLocal.y:0.00}, {hipsLocal.z:0.00}), head {(head != null ? head.position.ToString("F2") : "?")} right hand {(rh != null ? rh.position.ToString("F2") : "?")} rifle {s.gun.position:F2}");
            s.SetTeamLook(i % 2 == 0 ? new Color(0.82f, 0.9f, 1f) : new Color(1f, 0.88f, 0.74f));
        }
        View(cam, new Vector3(0f, 2.8f, 5.0f), new Vector3(0f, 0.8f, 13.8f), "soldiers_all", 70f);
        for (int k = 0; k * 2 < poses.Length; k++)
        {
            int a = k * 2, b = Mathf.Min(a + 1, poses.Length - 1);
            float cx = x0 + (a + b) * 0.5f * gap;
            bool low = poses[a].prone || poses[b].prone;
            View(cam, new Vector3(cx, low ? 1.1f : 1.4f, 11.9f), new Vector3(cx, low ? 0.4f : 0.9f, 13.8f), "soldiers_close_" + (k + 1), 52f);
        }
        Object.DestroyImmediate(group);

        KneeCheck(prefab);
        FootSlide(prefab);
        SprintStrip(cam, prefab, new Vector3(0, 0, Soldier.SprintSpeed), false, 1f, "sprint_side_strip");
        SprintStrip(cam, prefab, new Vector3(0, 0, Soldier.CrouchSpeed), true, 0f, "crouch_side_strip");

        // what you see in a match: your soldier from over the right shoulder, aiming down the hall
        var me = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
        me.transform.SetPositionAndRotation(new Vector3(-2f, 0, -14.3f), Quaternion.identity);
        me.EditorPose(Vector3.zero, false, false, 0f, 0f, null, 1f);
        var enemy = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
        enemy.transform.SetPositionAndRotation(new Vector3(1f, 0, -2f), Quaternion.Euler(0, 190f, 0));
        enemy.EditorPose(new Vector3(Soldier.RunSpeed * 0.7f, 0, Soldier.RunSpeed * 0.7f), false, false, 0f, 0f, null, 0.9f);
        enemy.SetTeamLook(new Color(1f, 0.88f, 0.74f));
        Quaternion look = Quaternion.Euler(4f, 0, 0);
        var T = MoveTuning.I;
        cam.transform.SetPositionAndRotation(me.transform.position + Vector3.up * (1.6f + T.cameraAboveHead) + look * new Vector3(T.cameraRight, 0, -T.cameraDistance), look);
        Render(cam, "match_view", T.fieldOfView);
        cam.transform.SetPositionAndRotation(me.transform.position + Vector3.up * (1.6f + 0.12f) + look * new Vector3(T.aimRight, 0, -T.aimDistance), look);
        Render(cam, "match_aim", T.aimFieldOfView);
        cam.transform.SetPositionAndRotation(me.transform.position + new Vector3(1.6f, 1.4f, 1.2f), Quaternion.LookRotation(me.transform.position + Vector3.up * 1.2f - (me.transform.position + new Vector3(1.6f, 1.4f, 1.2f))));
        Render(cam, "gun_hold", 40f);
        Debug.Log("[Trial] pictures saved in " + Path.GetFullPath(Dir));
    }

    /// Knee bend (degrees between thigh and shin, 0 = straight) through a cycle of each move: in the
    /// Mixamo file itself, and on our soldier, both posed straight from the clip and as the game plays it.
    static void KneeCheck(Soldier prefab)
    {
        float Knee(Animator a, bool left)
        {
            var hip = a.GetBoneTransform(left ? HumanBodyBones.LeftUpperLeg : HumanBodyBones.RightUpperLeg);
            var knee = a.GetBoneTransform(left ? HumanBodyBones.LeftLowerLeg : HumanBodyBones.RightLowerLeg);
            var foot = a.GetBoneTransform(left ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
            return Vector3.Angle(knee.position - hip.position, foot.position - knee.position);
        }
        foreach (var file in new[] { "sprint forward", "run forward", "walk forward" })
        {
            var clip = SoldierBuilder.Clip(file);
            if (clip == null) continue;
            // 1. the Mixamo skeleton in the file
            // the Mixamo skeleton in its shared T-pose set-up (MixamoRig), which every move file uses
            var srcModel = AssetDatabase.LoadAssetAtPath<GameObject>(MixamoRig.Dir + "rig.fbx");
            var rigAvatar = AssetDatabase.LoadAllAssetsAtPath(MixamoRig.Dir + "rig.fbx").OfType<Avatar>().FirstOrDefault();
            if (srcModel == null) continue;
            var src = (GameObject)Object.Instantiate(srcModel);
            var srcAnim = src.GetComponent<Animator>();
            if (srcAnim == null) srcAnim = src.AddComponent<Animator>();
            srcAnim.avatar = rigAvatar;
            // 2. our soldier, posed from the clip
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.position = new Vector3(30, 0, 30);
            float sMin = 999, sMax = 0, dMin = 999, dMax = 0;
            for (int i = 0; i < 40; i++)
            {
                float t = clip.length * i / 40f;
                if (srcAnim != null && srcAnim.isHuman)
                {
                    SoldierBuilder.Pose(srcAnim, clip, t);
                    float k = Knee(srcAnim, true); sMin = Mathf.Min(sMin, k); sMax = Mathf.Max(sMax, k);
                }
                SoldierBuilder.Pose(s.anim, clip, t);
                float d = Knee(s.anim, true); dMin = Mathf.Min(dMin, d); dMax = Mathf.Max(dMax, d);
            }
            // 3. our soldier as the game plays it (Animator, blend trees, IK)
            float speed = file.StartsWith("sprint") ? Soldier.SprintSpeed : file.StartsWith("run") ? Soldier.RunSpeed : Soldier.WalkSpeed;
            bool free = !file.StartsWith("run");
            s.EditorPose(new Vector3(0, 0, speed), false, false, free ? 1f : 0f, 0f, null, 1f);
            float gMin = 999, gMax = 0;
            for (int i = 0; i < 40; i++)
            {
                s.anim.Update(1f / 60f);
                float g = Knee(s.anim, true); gMin = Mathf.Min(gMin, g); gMax = Mathf.Max(gMax, g);
            }
            // 4. the same, without the hand IK (to see whether holding the rifle changes the legs)
            var ikRelay = s.anim.GetComponent<SoldierIK>();
            if (ikRelay != null) ikRelay.enabled = false;
            s.EditorPose(new Vector3(0, 0, speed), false, false, free ? 1f : 0f, 0f, null, 1f);
            float nMin = 999, nMax = 0;
            for (int i = 0; i < 40; i++)
            {
                s.anim.Update(1f / 60f);
                float g = Knee(s.anim, true); nMin = Mathf.Min(nMin, g); nMax = Mathf.Max(nMax, g);
            }
            // 5. a bare Rocketbox body with nothing but this clip playing (no blend trees, layers or IK)
            var bareModel = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Soldier/soldier.fbx");
            var bare = (GameObject)Object.Instantiate(bareModel, new Vector3(-30, 0, 30), Quaternion.identity);
            var bareAnim = bare.GetComponent<Animator>();
            if (bareAnim == null) bareAnim = bare.AddComponent<Animator>();
            var tmp = UnityEditor.Animations.AnimatorController.CreateAnimatorControllerAtPath("Assets/Generated/knee_" + file.Replace(" ", "_") + ".controller");
            tmp.layers[0].stateMachine.AddState("clip").motion = clip;
            bareAnim.runtimeAnimatorController = tmp;
            bareAnim.applyRootMotion = false;
            bareAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            bareAnim.Rebind();
            float bMin = 999, bMax = 0;
            for (int i = 0; i < 80; i++)
            {
                bareAnim.Update(1f / 60f);
                if (i < 20) continue;
                float g = Knee(bareAnim, true); bMin = Mathf.Min(bMin, g); bMax = Mathf.Max(bMax, g);
            }
            // 6. the Mixamo skeleton the same way
            var src2 = (GameObject)Object.Instantiate(srcModel, new Vector3(-30, 0, -30), Quaternion.identity);
            var src2Anim = src2.GetComponent<Animator>();
            if (src2Anim == null) src2Anim = src2.AddComponent<Animator>();
            src2Anim.avatar = rigAvatar;
            float mMin = 999, mMax = 0;
            if (src2Anim != null)
            {
                src2Anim.runtimeAnimatorController = tmp;
                src2Anim.applyRootMotion = false;
                src2Anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                src2Anim.Rebind();
                for (int i = 0; i < 80; i++)
                {
                    src2Anim.Update(1f / 60f);
                    if (i < 20) continue;
                    float g = Knee(src2Anim, true); mMin = Mathf.Min(mMin, g); mMax = Mathf.Max(mMax, g);
                }
            }
            var hd = bareAnim.avatar != null ? bareAnim.avatar.humanDescription : default;
            string limits = "";
            if (bareAnim.avatar != null)
                foreach (var hb in hd.human)
                    if (hb.humanName == "LeftLowerLeg" || hb.humanName == "LeftUpperLeg")
                        limits += $" {hb.humanName}={hb.boneName} default={hb.limit.useDefaultValues} min={hb.limit.min} max={hb.limit.max} center={hb.limit.center}";
            Debug.Log($"[Trial] knee {file}: no hand IK {nMin:0}-{nMax:0}, bare Rocketbox {bMin:0}-{bMax:0}, bare Mixamo {mMin:0}-{mMax:0}, legStretch {hd.legStretch} upperLegTwist {hd.upperLegTwist} lowerLegTwist {hd.lowerLegTwist}{limits}");
            Object.DestroyImmediate(bare);
            Object.DestroyImmediate(src2);
            Debug.Log($"[Trial] knee {file}: Mixamo file {sMin:0}-{sMax:0} deg (avatar {(srcAnim != null ? srcAnim.isHuman.ToString() : "none")}), soldier from clip {dMin:0}-{dMax:0}, soldier in game {gMin:0}-{gMax:0}");
            Object.DestroyImmediate(src);
            Object.DestroyImmediate(s.gameObject);
        }
    }

    /// Foot sliding: while a foot is on the ground it should move backwards (relative to the soldier) at exactly
    /// the soldier's speed. Logs that ground speed as a share of the soldier's speed for each move: 100% = planted,
    /// below = the feet skate (the body goes faster than the steps), above = the steps run faster than the body.
    static void FootSlide(Soldier prefab)
    {
        Vector3 V(float[] table, float fallback, float x, float z)
        {
            var d = new Vector2(x, z).normalized;
            float v = Soldier.NaturalSpeed(table, fallback, d);
            return new Vector3(d.x * v, 0, d.y * v);
        }
        var tests = new (string name, Vector3 move, bool crouch, float low)[]
        {
            ("walk (fight)", V(prefab.walkTable, Soldier.WalkSpeed, 0, 1), false, 0f),
            ("walk (free)", V(prefab.walkTable, Soldier.WalkSpeed, 0, 1), false, 1f),
            ("run (fight)", V(prefab.runTable, Soldier.RunSpeed, 0, 1), false, 0f),
            ("run diagonal (fight)", V(prefab.runTable, Soldier.RunSpeed, -1, 1), false, 0f),
            ("run (free) = sprint stride at a slower pace", V(prefab.sprintTable, Soldier.SprintSpeed, 0, 1), false, 1f),
            ("sprint", V(prefab.sprintTable, Soldier.SprintSpeed, 0, 1), false, 1f),
            ("walk back", V(prefab.walkTable, Soldier.WalkSpeed, 0, -1), false, 0f),
            ("strafe right", V(prefab.runTable, Soldier.RunSpeed, 1, 0), false, 0f),
            ("walk diagonal", V(prefab.walkTable, Soldier.WalkSpeed, -1, 1), false, 0f),
            ("crouch walk", V(prefab.crouchTable, Soldier.CrouchSpeed, 0, 1), true, 0f),
            ("crouch left", V(prefab.crouchTable, Soldier.CrouchSpeed, -1, 0), true, 0f),
            ("crouch diagonal", V(prefab.crouchTable, Soldier.CrouchSpeed, 1, 1), true, 0f),
        };
        var sb = new System.Text.StringBuilder("[Trial] feet on the ground move at (share of the soldier's speed):");
        foreach (var t in tests)
        {
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.position = new Vector3(40, 0, 40);
            s.EditorPose(t.move, t.crouch, false, t.low, 0f, null, 1f);
            var feet = new[] { s.anim.GetBoneTransform(HumanBodyBones.LeftFoot), s.anim.GetBoneTransform(HumanBodyBones.RightFoot) };
            Vector3 dir = t.move.normalized;
            const int n = 120; const float dt = 1f / 60f;
            var pos = new Vector3[2, n];
            for (int i = 0; i < n; i++)
            {
                s.anim.Update(dt);
                for (int f = 0; f < 2; f++) pos[f, i] = s.transform.InverseTransformPoint(feet[f].position);
            }
            // feet down = lowest quarter of each foot's height range; take the middle value of their backward speed
            var v = new System.Collections.Generic.List<float>();
            for (int f = 0; f < 2; f++)
            {
                float minY = float.MaxValue, maxY = float.MinValue;
                for (int i = 0; i < n; i++) { minY = Mathf.Min(minY, pos[f, i].y); maxY = Mathf.Max(maxY, pos[f, i].y); }
                float cut = minY + 0.25f * (maxY - minY);
                for (int i = 1; i < n; i++)
                    if (pos[f, i].y < cut && pos[f, i - 1].y < cut)
                        v.Add(-Vector3.Dot(pos[f, i] - pos[f, i - 1], dir) / dt);
            }
            v.Sort();
            float ground = v.Count > 0 ? v[v.Count / 2] : 0f;
            sb.Append($" {t.name} {ground / t.move.magnitude * 100f:0}% ({ground:0.00} of {t.move.magnitude:0.00} m/s);");
            Object.DestroyImmediate(s.gameObject);
        }
        Debug.Log(sb.ToString());
    }

    /// Six moments of one sprint stride, seen from the side.
    static void SprintStrip(Camera cam, Soldier prefab, Vector3 move, bool crouch, float low, string name)
    {
        var group = new GameObject("strip");
        for (int i = 0; i < 6; i++)
        {
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.SetParent(group.transform);
            s.transform.SetPositionAndRotation(new Vector3(-6f + i * 1.6f, 0, 6f), Quaternion.Euler(0, 90f, 0));
            s.EditorPose(move, crouch, false, low, 0f, null, 1f + i * (crouch ? 1f : 0.5f) / 6f);
            s.SetTeamLook(new Color(0.9f, 0.95f, 1f));
        }
        View(cam, new Vector3(-2f, 1.1f, 1.2f), new Vector3(-2f, 0.9f, 6f), name, 60f);
        Object.DestroyImmediate(group);
    }

    static void View(Camera cam, Vector3 from, Vector3 at, string name, float fov = 62f)
    {
        cam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
        Render(cam, name, fov);
    }

    static void Render(Camera cam, string name, float fov)
    {
        cam.fieldOfView = fov;
        const int w = 1280, h = 720;
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 1 };
        rt.Create();
        var req = new RenderPipeline.StandardRequest { destination = rt };
        if (RenderPipeline.SupportsRenderRequest(cam, req)) RenderPipeline.SubmitRenderRequest(cam, req);
        else
        {
            cam.targetTexture = rt;
            cam.Render();
            cam.targetTexture = null;
        }
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = prev;
        File.WriteAllBytes(Path.Combine(Dir, name + ".jpg"), tex.EncodeToJPG(88));
        Object.DestroyImmediate(tex);
        rt.Release();
        Object.DestroyImmediate(rt);
    }
}
