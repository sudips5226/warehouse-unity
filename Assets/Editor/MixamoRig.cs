using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// The Mixamo moves need one shared standing pose (a T-pose) to be copied onto the soldier correctly.
/// Unity otherwise builds a separate skeleton set-up for each move file from that move's own pose, so
/// every move is read against a slightly crouched or twisted "standing" pose and comes out off (the knees
/// lose a third of their bend in the sprint, for example). Here one Mixamo file is imported a second time
/// without its move, which leaves its skeleton in the T-pose it was made in, and every move file is set to
/// use that skeleton set-up ("Copy From Other Avatar", the usual way to bring in Mixamo moves).
public static class MixamoRig
{
    public const string Dir = "Assets/Art/MixamoRig/";
    const string Rig = Dir + "rig.fbx";
    const string Anims = "Assets/Art/Anims/";

    public static void Ensure()
    {
        string src = Anims + "idle aiming.fbx";
        if (!File.Exists(src)) { Debug.LogWarning("[Trial] rig: no Mixamo files, skipping"); return; }
        if (!File.Exists(Rig))
        {
            Directory.CreateDirectory(Dir);
            File.Copy(src, Rig);
            AssetDatabase.ImportAsset(Rig, ImportAssetOptions.ForceSynchronousImport);
        }
        var avatar = AssetDatabase.LoadAllAssetsAtPath(Rig).OfType<Avatar>().FirstOrDefault();
        if (avatar == null || !avatar.isHuman || !avatar.isValid)
        {
            Debug.LogWarning("[Trial] rig: the Mixamo T-pose skeleton could not be set up; moves keep their own");
            return;
        }
        Check(avatar);
        int changed = 0;
        foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { Anims.TrimEnd('/') }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var mi = AssetImporter.GetAtPath(path) as ModelImporter;
            if (mi == null) continue;
            if (mi.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && mi.sourceAvatar == avatar) continue;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
            mi.sourceAvatar = avatar;
            mi.SaveAndReimport();
            changed++;
        }
        Debug.Log($"[Trial] rig: {changed} move files now use the shared Mixamo T-pose");
    }

    /// Logs the rig's pose: the legs should be straight and the arms out to the sides.
    static void Check(Avatar avatar)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(Rig);
        var inst = (GameObject)Object.Instantiate(model);
        var a = inst.GetComponent<Animator>();
        if (a == null) a = inst.AddComponent<Animator>();
        a.avatar = avatar;
        Transform B(HumanBodyBones b) => a.GetBoneTransform(b);
        float knee = Vector3.Angle(B(HumanBodyBones.LeftLowerLeg).position - B(HumanBodyBones.LeftUpperLeg).position,
                                   B(HumanBodyBones.LeftFoot).position - B(HumanBodyBones.LeftLowerLeg).position);
        Vector3 arm = (B(HumanBodyBones.LeftLowerArm).position - B(HumanBodyBones.LeftUpperArm).position).normalized;
        Vector3 fore = (B(HumanBodyBones.LeftHand).position - B(HumanBodyBones.LeftLowerArm).position).normalized;
        Debug.Log($"[Trial] rig: shared Mixamo pose has knee bend {knee:0} deg, left upper arm {arm:F2}, forearm {fore:F2}");
        Object.DestroyImmediate(inst);
    }
}
