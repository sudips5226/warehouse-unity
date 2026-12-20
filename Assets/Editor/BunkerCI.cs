using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

/// Builds for the build machine (GitHub Actions, .github/workflows/bunker.yml):
///   BuildAndroid  - an APK to try on the phone, plus pictures of a sample bunker
///   BuildLinuxSim - a Linux build the build machine runs with no screen: 12 bots play a whole match
///                   (`-bunkerSim`), and the log shows what each bot did and thought.
public static class BunkerCI
{
    public static void BuildAndroid()
    {
        Run(BuildTarget.Android, BuildTargetGroup.Android, "build/Android/Bunker.apk", true);
    }

    public static void BuildLinuxSim()
    {
        Run(BuildTarget.StandaloneLinux64, BuildTargetGroup.Standalone, "build/Linux/Bunker.x86_64", false);
    }

    static void Run(BuildTarget target, BuildTargetGroup group, string path, bool pictures)
    {
        try
        {
            if (EditorUserBuildSettings.activeBuildTarget != target)
                EditorUserBuildSettings.SwitchActiveBuildTarget(group, target);
            TrialBuild.PlayerSetup();
            if (target == BuildTarget.StandaloneLinux64)
                PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            if (target == BuildTarget.Android)
                PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.sudips5226.bunker");
            TrialBuild.Generate();
            if (pictures)
            {
                try { BunkerScene.TakePictures(); }
                catch (Exception e) { Debug.LogWarning("[Bunker] pictures failed: " + e); }
            }
            EditorSceneManager.OpenScene(BunkerScene.ScenePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = TrialBuild.Scenes,
                locationPathName = path,
                target = target,
                options = BuildOptions.None,
            });
            var s = report.summary;
            Debug.Log($"[Bunker] build {target} {s.result}: {s.totalSize / 1e6:0.0} MB in {s.totalTime.TotalMinutes:0.0} min, {s.totalErrors} errors -> {path}");
            EditorApplication.Exit(s.result == BuildResult.Succeeded ? 0 : 1);
        }
        catch (Exception e)
        {
            Debug.LogError("[Bunker] build failed: " + e);
            EditorApplication.Exit(1);
        }
    }
}
