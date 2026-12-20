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
        var poses = new (string name, Vector3 move, bool crouch, bool prone, float low, float pitch, string trigger, float secs)[]
        {
            ("aim", Vector3.zero, false, false, 0f, 0f, null, 1f),
            ("aim up", Vector3.zero, false, false, 0f, 25f, null, 1f),
            ("walk", new Vector3(0, 0, Soldier.WalkSpeed), false, false, 0f, 0f, null, 1.3f),
            ("run", new Vector3(0, 0, Soldier.RunSpeed), false, false, 1f, 0f, null, 1.1f),
            ("sprint", new Vector3(0, 0, Soldier.SprintSpeed), false, false, 1f, 0f, null, 1.1f),
            ("strafe", new Vector3(Soldier.RunSpeed, 0, 0), false, false, 0f, 0f, null, 1.1f),
            ("crouch", Vector3.zero, true, false, 0f, 0f, null, 1.5f),
            ("prone", Vector3.zero, false, true, 0f, 0f, null, 3.5f),
            ("reload", Vector3.zero, false, false, 0f, 0f, "Reload", 2.0f),
        };
        var group = new GameObject("lineup");
        for (int i = 0; i < poses.Length; i++)
        {
            var p = poses[i];
            var s = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
            s.transform.SetParent(group.transform);
            s.transform.SetPositionAndRotation(new Vector3(-9f + i * 2.2f, 0, 13.8f), Quaternion.Euler(0, 200f, 0));
            s.EditorPose(p.move, p.crouch, p.prone, p.low, p.pitch, p.trigger, p.secs);
            var head = s.anim.GetBoneTransform(HumanBodyBones.Head);
            var rh = s.anim.GetBoneTransform(HumanBodyBones.RightHand);
            if (i == 0)
                foreach (var br in s.bodyRenderers)
                {
                    var smr = br as SkinnedMeshRenderer;
                    Debug.Log($"[Trial] body renderer {br.name}: enabled {br.enabled}, active {br.gameObject.activeInHierarchy}, bounds {br.bounds.center:F2} {br.bounds.size:F2}, verts {(smr != null && smr.sharedMesh != null ? smr.sharedMesh.vertexCount : -1)}, shader {br.sharedMaterial?.shader?.name}, layer {br.gameObject.layer}");
                }
            Debug.Log($"[Trial] pose {p.name}: head {(head != null ? head.position.ToString("F2") : "?")} right hand {(rh != null ? rh.position.ToString("F2") : "?")} rifle {s.gun.position:F2}");
            s.SetTeamLook(i % 2 == 0 ? new Color(0.82f, 0.9f, 1f) : new Color(1f, 0.88f, 0.74f));
        }
        View(cam, new Vector3(0f, 2.6f, 6.5f), new Vector3(0f, 0.8f, 13.8f), "soldiers_all", 70f);
        View(cam, new Vector3(-7.9f, 1.4f, 12.1f), new Vector3(-7.9f, 1.0f, 13.8f), "soldiers_close_1", 50f);
        View(cam, new Vector3(-3.5f, 1.4f, 12.1f), new Vector3(-3.5f, 0.9f, 13.8f), "soldiers_close_2", 50f);
        View(cam, new Vector3(0.9f, 1.4f, 12.1f), new Vector3(0.9f, 0.9f, 13.8f), "soldiers_close_3", 50f);
        View(cam, new Vector3(5.3f, 1.2f, 12.1f), new Vector3(5.3f, 0.5f, 13.8f), "soldiers_close_4", 50f);
        View(cam, new Vector3(8.6f, 1.4f, 12.3f), new Vector3(8.6f, 1.0f, 13.8f), "soldiers_close_5", 45f);
        Object.DestroyImmediate(group);

        // what you see in a match: your soldier from over the right shoulder, aiming down the hall
        var me = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
        me.transform.SetPositionAndRotation(new Vector3(-2f, 0, -14.3f), Quaternion.identity);
        me.EditorPose(Vector3.zero, false, false, 0f, 0f, null, 1f);
        var enemy = (Soldier)PrefabUtility.InstantiatePrefab(prefab);
        enemy.transform.SetPositionAndRotation(new Vector3(1f, 0, -2f), Quaternion.Euler(0, 190f, 0));
        enemy.EditorPose(new Vector3(Soldier.RunSpeed * 0.7f, 0, Soldier.RunSpeed * 0.7f), false, false, 0f, 0f, null, 0.9f);
        enemy.SetTeamLook(new Color(1f, 0.88f, 0.74f));
        Quaternion look = Quaternion.Euler(4f, 0, 0);
        cam.transform.SetPositionAndRotation(me.transform.position + Vector3.up * 1.65f + look * new Vector3(0.55f, 0, -2.6f), look);
        Render(cam, "match_view", 62f);
        cam.transform.SetPositionAndRotation(me.transform.position + Vector3.up * 1.65f + look * new Vector3(0.42f, 0, -1.15f), look);
        Render(cam, "match_aim", 44f);
        cam.transform.SetPositionAndRotation(me.transform.position + new Vector3(1.6f, 1.4f, 1.2f), Quaternion.LookRotation(me.transform.position + Vector3.up * 1.2f - (me.transform.position + new Vector3(1.6f, 1.4f, 1.2f))));
        Render(cam, "gun_hold", 40f);
        Debug.Log("[Trial] pictures saved in " + Path.GetFullPath(Dir));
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
