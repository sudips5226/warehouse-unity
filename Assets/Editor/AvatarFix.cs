using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// The knees: on the Rocketbox soldier the Mixamo moves bend the knees about a third less than in the files.
/// This builds a few versions of the soldier's skeleton set-up (Unity "avatar"), plays the sprint on each
/// with nothing else going on, and keeps the one whose knees bend most like the Mixamo file.
public static class AvatarFix
{
    const string Out = WarehouseBuilder.Out;

    public static Avatar Best(GameObject model, Avatar imported)
    {
        var clip = SoldierBuilder.Clip("sprint forward");
        var srcModel = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Anims/sprint forward.fbx");
        if (clip == null || srcModel == null || imported == null) return imported;
        var srcAvatar = AssetDatabase.LoadAllAssetsAtPath("Assets/Art/Anims/sprint forward.fbx").OfType<Avatar>().FirstOrDefault();
        if (srcAvatar == null)
        {
            // the move files share the Mixamo T-pose skeleton (MixamoRig)
            srcModel = AssetDatabase.LoadAssetAtPath<GameObject>(MixamoRig.Dir + "rig.fbx");
            srcAvatar = AssetDatabase.LoadAllAssetsAtPath(MixamoRig.Dir + "rig.fbx").OfType<Avatar>().FirstOrDefault();
            if (srcModel == null || srcAvatar == null) return imported;
        }
        var controller = AnimatorController.CreateAnimatorControllerAtPath(Out + "knee_test.controller");
        controller.layers[0].stateMachine.AddState("clip").motion = clip;

        var goal = Measure(srcModel, srcAvatar, controller);
        Debug.Log($"[Trial] knees: Mixamo file bends {goal.min:0} to {goal.max:0} deg (hip {goal.hipMin:0} to {goal.hipMax:0})");
        Sweep(srcModel, srcAvatar, "Mixamo");
        Sweep(model, imported, "Rocketbox imported");

        var candidates = new List<(string name, Avatar avatar)> { ("imported", imported) };
        var clean = BuildClean(model, imported, null);
        if (clean != null) candidates.Add(("clean T-pose", clean));

        // limits matched to the Mixamo set-up: same knee range, from the sweep
        var fs = KneeCurve(srcModel, srcAvatar);
        var ft = KneeCurve(model, imported);
        if (fs != null && ft != null)
        {
            float k = (fs[2] - fs[0]) / Mathf.Max(1f, ft[2] - ft[0]);
            float shift = fs[1] - ft[1];
            Debug.Log($"[Trial] knees: lower-leg stretch angle at muscle -1/0/1: Mixamo {fs[0]:0}/{fs[1]:0}/{fs[2]:0}, Rocketbox {ft[0]:0}/{ft[1]:0}/{ft[2]:0}; scale {k:0.00}, shift {shift:0}");
            foreach (float sign in new[] { 1f, -1f })
            {
                var a = BuildClean(model, imported, hd => ScaleKneeLimits(ref hd, k, shift * sign), keepPose: true);
                if (a != null) candidates.Add(($"limits x{k:0.00} shift {shift * sign:0}", a));
            }
        }

        Avatar best = imported;
        float bestErr = float.MaxValue;
        foreach (var (name, avatar) in candidates)
        {
            var r = Measure(model, avatar, controller);
            float err = Mathf.Abs(r.min - goal.min) + Mathf.Abs(r.max - goal.max);
            Debug.Log($"[Trial] knees with {name} avatar: {r.min:0} to {r.max:0} deg (hip {r.hipMin:0} to {r.hipMax:0}), off by {err:0}");
            if (err < bestErr) { bestErr = err; best = avatar; }
        }
        Debug.Log($"[Trial] knees: using avatar '{best.name}'");
        return best;
    }

    // ---------------------------------------------------------------- measuring

    /// Knee bend, signed: positive = bent the normal way, negative = bent backwards.
    static float Knee(Animator a, Transform root)
    {
        var hip = a.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var knee = a.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        var foot = a.GetBoneTransform(HumanBodyBones.LeftFoot);
        Vector3 thigh = (knee.position - hip.position).normalized, shin = (foot.position - knee.position).normalized;
        float ang = Vector3.Angle(thigh, shin);
        return Vector3.Dot(shin - thigh, root.forward) > 0 ? -ang : ang;
    }

    /// Thigh swing, signed: positive = forward.
    static float Hip(Animator a, Transform root)
    {
        var hip = a.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var knee = a.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        Vector3 thigh = knee.position - hip.position;
        return Mathf.Atan2(Vector3.Dot(thigh, root.forward), -Vector3.Dot(thigh, root.up)) * Mathf.Rad2Deg;
    }

    struct Range { public float min, max, hipMin, hipMax; }

    static Range Measure(GameObject model, Avatar avatar, RuntimeAnimatorController controller)
    {
        var inst = (GameObject)Object.Instantiate(model, new Vector3(50, 0, 50), Quaternion.identity);
        var a = inst.GetComponent<Animator>();
        if (a == null) a = inst.AddComponent<Animator>();
        a.avatar = avatar;
        a.runtimeAnimatorController = controller;
        a.applyRootMotion = false;
        a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        a.Rebind();
        var r = new Range { min = 999, max = -999, hipMin = 999, hipMax = -999 };
        for (int i = 0; i < 90; i++)
        {
            a.Update(1f / 60f);
            if (i < 20) continue;
            float k = Knee(a, inst.transform), h = Hip(a, inst.transform);
            r.min = Mathf.Min(r.min, k); r.max = Mathf.Max(r.max, k);
            r.hipMin = Mathf.Min(r.hipMin, h); r.hipMax = Mathf.Max(r.hipMax, h);
        }
        Object.DestroyImmediate(inst);
        return r;
    }

    static int Muscle(string name) => System.Array.IndexOf(HumanTrait.MuscleName, name);

    /// Knee angle with the left lower-leg stretch muscle at -1, 0 and 1 (everything else at rest).
    static float[] KneeCurve(GameObject model, Avatar avatar)
    {
        int m = Muscle("Left Lower Leg Stretch");
        if (m < 0 || avatar == null || !avatar.isHuman) return null;
        var inst = (GameObject)Object.Instantiate(model, new Vector3(50, 0, -50), Quaternion.identity);
        var a = inst.GetComponent<Animator>();
        if (a == null) a = inst.AddComponent<Animator>();
        a.avatar = avatar;
        var h = new HumanPoseHandler(avatar, inst.transform);
        var pose = new HumanPose();
        h.GetHumanPose(ref pose);
        var res = new float[3];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < pose.muscles.Length; j++) pose.muscles[j] = 0f;
            pose.muscles[m] = i - 1;
            pose.bodyPosition = Vector3.up;
            pose.bodyRotation = Quaternion.identity;
            h.SetHumanPose(ref pose);
            res[i] = Knee(a, inst.transform);
        }
        h.Dispose();
        Object.DestroyImmediate(inst);
        return res;
    }

    static void Sweep(GameObject model, Avatar avatar, string label)
    {
        var c = KneeCurve(model, avatar);
        if (c != null) Debug.Log($"[Trial] knees: {label} stretch -1/0/1 -> {c[0]:0}/{c[1]:0}/{c[2]:0} deg");
        if (avatar != null)
            foreach (var hb in avatar.humanDescription.human)
                if (hb.humanName == "LeftLowerLeg" || hb.humanName == "LeftUpperLeg")
                    Debug.Log($"[Trial] knees: {label} {hb.humanName}={hb.boneName} default {hb.limit.useDefaultValues} min {hb.limit.min} max {hb.limit.max} center {hb.limit.center} axis {hb.limit.axisLength}");
    }

    // ---------------------------------------------------------------- building

    static Transform FindDeep(Transform t, string name)
    {
        if (t.name == name) return t;
        foreach (Transform c in t)
        {
            var r = FindDeep(c, name);
            if (r != null) return r;
        }
        return null;
    }

    static void Aim(Transform from, Transform to, Vector3 dir)
    {
        if (from == null || to == null) return;
        Vector3 cur = to.position - from.position;
        from.rotation = Quaternion.FromToRotation(cur, dir) * from.rotation;
    }

    /// A new avatar from the soldier in Unity's T-pose, with the legs and arms set exactly straight
    /// (knees a touch forward, so the knee knows which way it bends), or the T-pose kept and the limits changed.
    static Avatar BuildClean(GameObject model, Avatar imported, System.Func<HumanDescription, HumanDescription> tweak, bool keepPose = false)
    {
        var inst = (GameObject)Object.Instantiate(model);
        inst.name = model.name;
        inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        var hd = imported.humanDescription;
        // start from the pose Unity chose as the T-pose
        foreach (var sb in hd.skeleton)
        {
            var t = FindDeep(inst.transform, sb.name);
            if (t == null || t == inst.transform) continue;
            t.localPosition = sb.position;
            t.localRotation = sb.rotation;
            t.localScale = sb.scale;
        }
        var map = hd.human.ToDictionary(h => h.humanName, h => h.boneName);
        Transform B(string human) => map.TryGetValue(human, out var n) ? FindDeep(inst.transform, n) : null;
        if (!keepPose)
        {
            Vector3 down = Vector3.down, fwd = Vector3.forward;
            foreach (var side in new[] { "Left", "Right" })
            {
                var foot = B(side + "Foot");
                Quaternion footRot = foot != null ? foot.rotation : Quaternion.identity;
                Aim(B(side + "UpperLeg"), B(side + "LowerLeg"), (down + fwd * 0.04f).normalized);
                Aim(B(side + "LowerLeg"), B(side + "Foot"), (down - fwd * 0.04f).normalized);
                if (foot != null) foot.rotation = footRot;
                var upper = B(side + "UpperArm");
                var hips = B("Hips");
                if (upper != null && hips != null)
                {
                    Vector3 out_ = new Vector3(Mathf.Sign(upper.position.x - hips.position.x), 0, 0);
                    Aim(upper, B(side + "LowerArm"), out_);
                    Aim(B(side + "LowerArm"), B(side + "Hand"), out_);
                }
            }
        }
        var skel = new List<SkeletonBone>();
        foreach (var t in inst.GetComponentsInChildren<Transform>())
            skel.Add(new SkeletonBone { name = t.name, position = t.localPosition, rotation = t.localRotation, scale = t.localScale });
        hd.skeleton = skel.ToArray();
        if (tweak != null) hd = tweak(hd);
        var avatar = AvatarBuilder.BuildHumanAvatar(inst, hd);
        Object.DestroyImmediate(inst);
        if (avatar == null || !avatar.isValid || !avatar.isHuman)
        {
            Debug.LogWarning("[Trial] knees: a rebuilt avatar was not valid");
            return null;
        }
        avatar.name = "soldierAvatar_" + (keepPose ? "limits" : "clean") + (tweak != null ? System.Guid.NewGuid().ToString("N").Substring(0, 4) : "");
        AssetDatabase.CreateAsset(avatar, Out + avatar.name + ".asset");
        return avatar;
    }

    /// Widens (or narrows) the knee's stretch range and moves its centre, on both legs.
    static HumanDescription ScaleKneeLimits(ref HumanDescription hd, float k, float shift)
    {
        var human = hd.human;
        for (int i = 0; i < human.Length; i++)
        {
            if (human[i].humanName != "LeftLowerLeg" && human[i].humanName != "RightLowerLeg") continue;
            int bone = System.Array.IndexOf(HumanTrait.BoneName, human[i].humanName);
            var min = Vector3.zero; var max = Vector3.zero;
            int stretchDof = -1;
            for (int d = 0; d < 3; d++)
            {
                int m = HumanTrait.MuscleFromBone(bone, d);
                if (m < 0) continue;
                min[d] = HumanTrait.GetMuscleDefaultMin(m);
                max[d] = HumanTrait.GetMuscleDefaultMax(m);
                if (HumanTrait.MuscleName[m].Contains("Stretch")) stretchDof = d;
            }
            var lim = human[i].limit;
            lim.useDefaultValues = false;
            var center = Vector3.zero;
            if (stretchDof >= 0)
            {
                min[stretchDof] *= k;
                max[stretchDof] *= k;
                center[stretchDof] = shift;
            }
            lim.min = min;
            lim.max = max;
            lim.center = center;
            human[i].limit = lim;
        }
        hd.human = human;
        return hd;
    }
}
