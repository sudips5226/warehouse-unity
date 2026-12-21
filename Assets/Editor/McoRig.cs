using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// MoCap Online moves (a trial of their demo pack, in Assets/Art/AnimsMCO, kept out of git like the Mixamo
/// files). Like the Mixamo set-up (MixamoRig), every move must be read against one shared T-pose skeleton:
/// MoCap Online's own character, MotusMan_v55, is their "master" for all their moves (their Unity notes say so).
/// So MotusMan is imported without a move, and every MoCap Online move file copies its skeleton set-up.
public static class McoRig
{
    public const string Dir = "Assets/Art/AnimsMCO/";
    public const string Rig = Dir + "Rig/MotusMan_v55.fbx";

    public static bool IsRig(string path) => path == Rig;

    /// The shared MotusMan skeleton set-up, or null if it isn't there or isn't usable.
    public static Avatar Avatar()
    {
        if (!File.Exists(Rig)) return null;
        var a = AssetDatabase.LoadAllAssetsAtPath(Rig).OfType<Avatar>().FirstOrDefault();
        return a != null && a.isHuman && a.isValid ? a : null;
    }

    public static void Ensure()
    {
        if (!Directory.Exists(Dir)) return;
        var avatar = Avatar();
        if (avatar == null)
        {
            if (File.Exists(Rig)) AssetDatabase.ImportAsset(Rig, ImportAssetOptions.ForceSynchronousImport);
            avatar = Avatar();
        }
        if (avatar == null) { Debug.LogWarning("[Trial] MoCap Online: no usable MotusMan skeleton at " + Rig + "; their moves keep their own"); return; }
        int changed = 0;
        foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { Dir.TrimEnd('/') }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (IsRig(path)) continue;
            var mi = AssetImporter.GetAtPath(path) as ModelImporter;
            if (mi == null) continue;
            if (mi.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && mi.sourceAvatar == avatar) continue;
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CopyFromOther;
            mi.sourceAvatar = avatar;
            mi.SaveAndReimport();
            changed++;
        }
        Debug.Log($"[Trial] MoCap Online: {changed} move files now use the MotusMan skeleton");
    }

    /// A MoCap Online move by file name (without .fbx), or null if it isn't there.
    public static AnimationClip Clip(string file)
    {
        string path = Dir + file + ".fbx";
        if (!File.Exists(path)) return null;
        return AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview__"));
    }
}
