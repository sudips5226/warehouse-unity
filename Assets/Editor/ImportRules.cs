using System.Linq;
using UnityEditor;
using UnityEngine;

/// How the art is imported:
/// - the Rocketbox soldier and every Mixamo file use Unity's Humanoid rig, so any Mixamo move plays on the soldier;
/// - Mixamo moves play in place (the script moves the soldier), and the walking/running ones loop;
/// - normal maps are marked as normal maps.
public class ImportRules : AssetPostprocessor
{
    const string Soldier = "Assets/Art/Soldier/";
    const string Anims = "Assets/Art/Anims/";

    // Mixamo files whose move repeats (everything else plays once).
    static readonly string[] Looping =
    {
        "idle", "walk", "run", "sprint", "strafe", "jump loop", "prone idle", "prone forward", "crawl backwards",
        "rifle aiming idle", "idle aiming", "idle crouching",
    };

    // Moves that play once even though their name matches a looping word.
    static readonly string[] OneShot = { "start", "stop", "to prone", "prone to", "turn", "firing", "reload" };

    void OnPreprocessModel()
    {
        var mi = (ModelImporter)assetImporter;
        if (!assetPath.StartsWith(Soldier) && !assetPath.StartsWith(Anims))
            return;
        mi.animationType = ModelImporterAnimationType.Human;
        mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        mi.optimizeGameObjects = false;
        // the soldier keeps its material slots (named after its body parts) so the builder can dress each part
        mi.materialImportMode = assetPath.StartsWith(Soldier) ? ModelImporterMaterialImportMode.ImportViaMaterialDescription : ModelImporterMaterialImportMode.None;
        mi.importBlendShapes = false;
        mi.importCameras = false;
        mi.importLights = false;
        if (assetPath.StartsWith(Soldier))
        {
            mi.importAnimation = false;
            // the Rocketbox mesh comes in 100 times too big (a 158 m soldier) whatever the file-units setting
            mi.globalScale = 0.01f;
        }
        else
        {
            mi.importAnimation = true;
            mi.resampleCurves = true;
            mi.animationCompression = ModelImporterAnimationCompression.Optimal;
        }
    }

    void OnPreprocessAnimation()
    {
        if (!assetPath.StartsWith(Anims))
            return;
        var mi = (ModelImporter)assetImporter;
        var name = System.IO.Path.GetFileNameWithoutExtension(assetPath).ToLowerInvariant();
        bool loop = Looping.Any(w => name.Contains(w)) && !OneShot.Any(w => name.Contains(w));
        var clips = mi.defaultClipAnimations;
        foreach (var c in clips)
        {
            c.name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            c.loopTime = loop;
            c.loopPose = loop;
            // in place: the body's turn, height and travel stay in the pose; the script moves the soldier
            c.lockRootRotation = true;
            c.lockRootHeightY = true;
            c.lockRootPositionXZ = true;
            c.keepOriginalOrientation = true;
            // height from the feet, so lying down puts the body on the floor instead of half under it
            c.keepOriginalPositionY = false;
            c.heightFromFeet = true;
            c.keepOriginalPositionXZ = true;
        }
        mi.clipAnimations = clips;
    }

    void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/Art/"))
            return;
        var ti = (TextureImporter)assetImporter;
        var file = System.IO.Path.GetFileNameWithoutExtension(assetPath);
        // without this, the textures were imported as cube maps and every material came out untextured
        ti.textureShape = TextureImporterShape.Texture2D;
        ti.textureType = file.EndsWith("_normal") ? TextureImporterType.NormalMap : TextureImporterType.Default;
        ti.wrapMode = TextureWrapMode.Repeat;
        if (file.EndsWith("_mask") || file.EndsWith("_normal"))
            ti.sRGBTexture = false;
        ti.anisoLevel = 4;
        ti.mipmapEnabled = true;
        var ios = ti.GetPlatformTextureSettings("iPhone");
        ios.overridden = true;
        ios.maxTextureSize = file.StartsWith("head") || file.StartsWith("body") ? 2048 : 1024;
        ios.format = TextureImporterFormat.ASTC_6x6;
        ti.SetPlatformTextureSettings(ios);
    }

    void OnPreprocessAudio()
    {
        var ai = (AudioImporter)assetImporter;
        ai.forceToMono = true;
        var s = ai.defaultSampleSettings;
        s.loadType = AudioClipLoadType.DecompressOnLoad;
        s.compressionFormat = AudioCompressionFormat.ADPCM;
        ai.defaultSampleSettings = s;
    }
}
