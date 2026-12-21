using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// The movement lab: one soldier at a time is walked, run, turned, jumped and crawled through scripted moves
/// on a flat floor and on a bunker stair, and MovementLabRunner measures what the feet do and takes pictures.
/// Headless (Unity must not have the project open):
///   Unity.exe -batchmode -projectPath . -executeMethod MovementLab.RunBatch -logFile Logs/lab.log
///       [-labOut MovementLab/name] [-labCases walk,run] [-labRegenerate] [-labNoPictures] [-labTune walkStride=1,runSpeed=4.2]
/// In the Editor: Trial > 4. It plays the cases, stops by itself, and leaves the results in MovementLab/latest
/// (report.txt, summary.csv, a picture strip per case, a CSV per case).
public static class MovementLab
{
    const string ScenePath = "Assets/Generated/MovementLab.unity";

    [MenuItem("Trial/4. Movement lab (numbers and pictures of the moves)", priority = 4)]
    static void FromMenu()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.Log("[Lab] stop the game first"); return; }
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        Prepare("MovementLab/latest", "", true, false, false);
        EditorApplication.EnterPlaymode();
    }

    public static void RunBatch()
    {
        try
        {
            Prepare(Arg("-labOut") ?? "MovementLab/latest", Arg("-labCases") ?? "", !Has("-labNoPictures"), Has("-labRegenerate"), true, Arg("-labTune") ?? "");
            Debug.Log("[Lab] entering play mode");
            EditorApplication.EnterPlaymode();
        }
        catch (Exception e)
        {
            Debug.LogError("[Lab] failed: " + e);
            EditorApplication.Exit(1);
        }
    }

    static void Prepare(string outDir, string only, bool pictures, bool regenerate, bool quit, string tune = "")
    {
        if (regenerate || AssetDatabase.LoadAssetAtPath<Soldier>("Assets/Generated/Soldier.prefab") == null)
            TrialBuild.Generate();
        var prefab = AssetDatabase.LoadAssetAtPath<Soldier>("Assets/Generated/Soldier.prefab");
        if (prefab == null) throw new Exception("no soldier prefab (Trial > 1 first)");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var go = new GameObject("Movement lab");
        var runner = go.AddComponent<MovementLabRunner>();
        runner.prefab = prefab;
        runner.outDir = outDir;
        runner.only = only;
        runner.pictures = pictures;
        runner.quitWhenDone = quit;
        runner.tune = tune;
        go.AddComponent<MovementLabRecorder>().runner = runner;
        EditorSceneManager.SaveScene(scene, ScenePath);
    }

    static string Arg(string name)
    {
        var a = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(a, name);
        return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
    }

    static bool Has(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;
}
