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

    // Bump this whenever the rules below change, so Unity imports the files again (also from a cached Library).
    public override uint GetVersion() => 8;

    void OnPreprocessModel()
    {
        var mi = (ModelImporter)assetImporter;
        if (assetPath.StartsWith(MixamoRig.Dir))
        {
            // one Mixamo skeleton without its move: stays in its T-pose (see MixamoRig)
            mi.animationType = ModelImporterAnimationType.Human;
            mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            mi.importAnimation = false;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.optimizeGameObjects = false;
            return;
        }
        if (assetPath.StartsWith(McoRig.Dir))
        {
            // MoCap Online trial moves: MotusMan is their master skeleton (no move); the moves copy it (McoRig)
            mi.animationType = ModelImporterAnimationType.Human;
            mi.materialImportMode = ModelImporterMaterialImportMode.None;
            mi.optimizeGameObjects = false;
            mi.importBlendShapes = false;
            mi.importCameras = false;
            mi.importLights = false;
            if (McoRig.IsRig(assetPath))
            {
                mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                mi.importAnimation = false;
            }
            else
            {
                if (!(mi.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && mi.sourceAvatar != null))
                    mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                mi.importAnimation = true;
                mi.resampleCurves = true;
                mi.animationCompression = ModelImporterAnimationCompression.Optimal;
            }
            return;
        }
        if (!assetPath.StartsWith(Soldier) && !assetPath.StartsWith(Anims))
            return;
        mi.animationType = ModelImporterAnimationType.Human;
        // move files use the shared Mixamo T-pose once MixamoRig has set it; until then their own
        if (!(assetPath.StartsWith(Anims) && mi.avatarSetup == ModelImporterAvatarSetup.CopyFromOther && mi.sourceAvatar != null))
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
        if (assetPath.StartsWith(McoRig.Dir) && !McoRig.IsRig(assetPath))
        {
            // MoCap Online's recommended settings: turn and height baked into the pose at their original
            // values; the travel left out of the pose (root motion, which the game ignores; the script moves
            // the soldier). Their looping moves have "Loop" or "Idle" in the name.
            var mm = (ModelImporter)assetImporter;
            var mname = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            bool mloop = mname.Contains("Loop") || mname.Contains("Idle");
            var mclips = mm.defaultClipAnimations;
            foreach (var c in mclips)
            {
                c.name = mname;
                c.loopTime = mloop;
                c.loopPose = mloop;
                c.lockRootRotation = true;
                c.keepOriginalOrientation = true;
                c.lockRootHeightY = true;
                c.keepOriginalPositionY = true;
                c.lockRootPositionXZ = false;
            }
            mm.clipAnimations = mclips;
            return;
        }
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
            // The body's turn and height stay in the pose (height from the feet, so lying down puts the
            // body on the floor instead of half under it).
            // Turning on the spot is the exception: its turn is taken out of the pose (it becomes root motion,
            // which the game ignores), so the hips keep facing ahead while the feet step round, and the
            // script turns the soldier over the same time (Soldier.TurnOnSpot). Baked in, the body would
            // swing 90 degrees and snap back when the move ends.
            bool turnOnSpot = name.Contains("turn");      // (lying down too: the prone turns)
            c.lockRootRotation = !turnOnSpot;
            c.keepOriginalOrientation = true;
            c.lockRootHeightY = true;
            c.keepOriginalPositionY = false;
            c.heightFromFeet = true;
            // Travel: the Mixamo moves carry the hips forward as the soldier walks. That travel must NOT be
            // kept in the pose, or the body runs ahead of the soldier and snaps back at every loop. Left out
            // of the pose it becomes root motion, which the game ignores (the script moves the soldier), so
            // the body stays centred over the soldier and keeps its sway. Only the deaths keep their travel,
            // so a falling body lands where it falls.
            bool death = name.StartsWith("death");
            c.lockRootPositionXZ = death;
            c.keepOriginalPositionXZ = death;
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
