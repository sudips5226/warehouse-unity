#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

/// One scripted test for the movement lab: what the "player" does at each moment, and where.
public class LabCase
{
    public string name, about;
    public string where = "flat";              // flat, up (at the foot of the stair, facing up), down (at its top, facing down)
    public float length;                       // seconds
    public Action<Soldier, float> drive;       // fills in the soldier's wants at time t (seconds from the start)
    public readonly List<(float t, string kind, float yaw)> events = new List<(float, string, float)>();
    public float[] shots;                      // picture times; null = spread over the case
    public float yaw0;                         // the way the soldier (and the camera) faces at the start, degrees
    public LabCase Ev(float t, string kind, float yaw = 0f) { events.Add((t, kind, yaw)); return this; }
    public LabCase Shots(float from, float every) { shots = new float[8]; for (int i = 0; i < 8; i++) shots[i] = from + every * i; return this; }
    public LabCase ShotsAt(params float[] t) { shots = t; return this; }
}

/// The movement lab (Editor only; started by MovementLab in Assets/Editor, headless or from the Trial menu).
/// Drives one soldier at a time through scripted moves on a flat floor and on a bunker stair, at a steady 60
/// frames a second, and measures what the feet do: how far a planted foot slides, whether the legs pass through
/// each other, how long starts, stops and turns take, how well the feet sit on the floor and the steps, and how
/// fast the moves play compared with how they were recorded. Writes report.txt, summary.csv, one CSV per case,
/// and a strip of pictures per case (top row from behind, middle row from the soldier's side, bottom row a close-up of the feet).
[DefaultExecutionOrder(-500)]
public class MovementLabRunner : MonoBehaviour
{
    public Soldier prefab;
    public string outDir = "MovementLab/latest";
    public string only = "";                   // case names, comma separated (empty = all)
    public bool pictures = true;
    public bool quitWhenDone = true;
    public string tune = "";                   // slider overrides for this run, e.g. "walkStride=1,runSpeed=4.2" (the saved sliders are left alone)

    const float Dt = 1f / 60f;
    const int Cols = 8, TileW = 240, TileH = 300;
    const float Warmup = 0.5f;                 // seconds at the start of each case that aren't measured

    // the stair (BunkerBuilder.StairUp), running along +x from its low end
    static readonly Bunker.Stair LabStairDef = new Bunker.Stair { bottom = new Bunker.CellId(0, 3, 10), dir = 1 };
    Vector3 stairLow;
    float stairRun, stairRise, stairLen, stairHalfWidth;
    int stairSteps;

    readonly List<LabCase> cases = new List<LabCase>();
    int caseIndex = -1;
    LabCase cur;
    Soldier s;
    int frame;
    bool finishing;
    readonly List<Frame> frames = new List<Frame>();
    Camera cam;
    Texture2D strip;
    RenderTexture tile;
    float[] shotTimes;
    int nextShot;
    int pendingShot = -1;
    readonly StringBuilder report = new StringBuilder();
    readonly StringBuilder summary = new StringBuilder();
    float realStart;

    // the soles: a point under the heel (in the foot bone's space) and under the ball of the foot (toes bone)
    readonly Vector3[] heelLocal = new Vector3[2], ballLocal = new Vector3[2];
    bool soleKnown;
    readonly List<int>[] footVerts = { new List<int>(), new List<int>() };
    Mesh baked;
    readonly List<Vector3> bakedVerts = new List<Vector3>();
    SkinnedMeshRenderer skin;

    struct Frame
    {
        public float t;
        public Vector3 pos, vel;
        public float bodyYaw, aimYaw;
        public bool grounded, crouch, prone;
        public Vector3 hips;
        public Vector3 lKnee, lAnkle, lHeel, lBall, rKnee, rAnkle, rHeel, rBall;
        public Vector3 lThigh, rThigh;        // where the legs leave the hips (the hips' own left-right line)
        public float lClear, rClear;          // lowest point of each foot (mesh) above the ground under it, m
        public int state;
        public float normTime, clipLen, clipWeight;
        public string clip;
        public bool inTransition;
        public float animSpeed;
        public float low, pelvis;            // the legs: the move's own ground (m over the feet line) and how far the hips moved
        public bool lHeld, rHeld;            // ...and whether they hold each foot where it landed
        public float stride;                 // ...and how much longer than the move's own they make the steps (stride warping)
        public float lWorstAlong, rWorstAlong, lFootX, lFootY, rFootX, rFootY, lFootZ, rFootZ;   // the foot's lowest point: how far along the foot; the ankle's x and height
    }

    // ------------------------------------------------------------------ set-up

    void Awake()
    {
        if (!string.IsNullOrEmpty(tune))
        {
            // a copy of the sliders, so the saved asset is never touched
            var copy = Instantiate(MoveTuning.I);
            typeof(MoveTuning).GetField("instance", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).SetValue(null, copy);
            foreach (var kv in tune.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = kv.Split('=');
                var field = typeof(MoveTuning).GetField(p[0].Trim());
                if (field == null || field.FieldType != typeof(float)) { Debug.LogError("[Lab] no slider " + p[0]); continue; }
                field.SetValue(copy, float.Parse(p[1], CultureInfo.InvariantCulture));
                Debug.Log($"[Lab] slider {field.Name} = {field.GetValue(copy)} for this run");
            }
        }
        Time.captureDeltaTime = Dt;
        realStart = Time.realtimeSinceStartup;
        BuildWorld();
    }

    void Start()
    {
        DefineCases();
        if (!string.IsNullOrEmpty(only))
        {
            var want = new HashSet<string>(only.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries));
            cases.RemoveAll(c => !want.Contains(c.name));
        }
        Directory.CreateDirectory(outDir);
        Directory.CreateDirectory(Path.Combine(outDir, "cases"));
        report.AppendLine($"Movement lab, {DateTime.Now:yyyy-MM-dd HH:mm}, {cases.Count} cases, 60 frames a second");
        var T = MoveTuning.I;
        report.AppendLine($"tuning: walk {T.walkSpeed} run {T.runSpeed} sprint {T.sprintSpeed} crouch {T.crouchSpeed} crawl {T.proneSpeed} m/s; strides walk {T.walkStride} run {T.runStride} sprint {T.sprintStride} crouch {T.crouchStride} prone {T.proneStride}; speed-up {T.speedUpTime}s stop {T.stopTime}s");
        summary.AppendLine("case,slip_mean_cm,slip_max_cm,slip_rate_cms,stance_clear_cm,float_pct,pen_pct,swing_pen_pct,clip_pct,min_gap_cm,cross_pct,rate_p10,rate_mean,rate_p90,fast_pct,slow_pct,drag_cms,events");
        NextCase();
    }

    void BuildWorld()
    {
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        // a checked floor, so sliding feet show in the pictures (0.5 m squares)
        var check = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
        check.SetPixels(new[] { new Color(0.55f, 0.55f, 0.55f), new Color(0.35f, 0.36f, 0.38f), new Color(0.35f, 0.36f, 0.38f), new Color(0.55f, 0.55f, 0.55f) });
        check.Apply();
        var floorMat = new Material(lit) { mainTexture = check, mainTextureScale = new Vector2(200, 200) };
        floorMat.SetFloat("_Smoothness", 0.2f);
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.name = "floor";
        floor.transform.position = new Vector3(0, -0.5f, 0);
        floor.transform.localScale = new Vector3(400, 1, 400);
        floor.GetComponent<Renderer>().sharedMaterial = floorMat;

        // the stair, built by the bunker's own code, and a landing at its top
        var stairMat = new Material(lit) { color = new Color(0.62f, 0.6f, 0.56f) };
        var steelMat = new Material(lit) { color = new Color(0.25f, 0.26f, 0.28f) };
        var kitGo = new GameObject("kit");
        var kit = kitGo.AddComponent<Bunker.BunkerKit>();
        kit.stairs = stairMat; kit.steel = steelMat;
        var stairRoot = new GameObject("stair").transform;
        Bunker.BunkerBuilder.LabStair(kit, stairRoot, LabStairDef);
        stairSteps = 18;
        stairRise = Bunker.MazeLayout.LevelHeight / stairSteps;
        stairLen = Bunker.MazeLayout.StairLow + Bunker.MazeLayout.StairHigh;
        stairRun = stairLen / stairSteps;
        stairHalfWidth = Bunker.MazeLayout.StairHalfWidth;
        stairLow = Bunker.BunkerWorld.At(LabStairDef.bottom, -Bunker.MazeLayout.StairLow, 0, 0);
        var landing = GameObject.CreatePrimitive(PrimitiveType.Cube);
        landing.name = "landing";
        float H = Bunker.MazeLayout.LevelHeight;
        landing.transform.position = new Vector3(stairLow.x + stairLen + 6f, H - 0.5f, stairLow.z);
        landing.transform.localScale = new Vector3(12f, 1f, 12f);
        landing.GetComponent<Renderer>().sharedMaterial = floorMat;

        // light
        var sun = new GameObject("sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = 1.6f;
        sun.shadows = LightShadows.Soft;
        sun.transform.rotation = Quaternion.Euler(52f, -35f, 0f);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.55f, 0.56f, 0.6f);
        RenderSettings.fog = false;

        cam = new GameObject("lab camera").AddComponent<Camera>();
        cam.enabled = false;
        cam.fieldOfView = 40f;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 200f;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.62f, 0.68f, 0.75f);
        tile = new RenderTexture(TileW, TileH, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
        tile.Create();
    }

    /// Height of the visible floor or step under a point (the lab knows its own floor exactly).
    float GroundY(Vector3 p)
    {
        float dx = p.x - stairLow.x, dz = Mathf.Abs(p.z - stairLow.z);
        if (dz <= stairHalfWidth && dx >= 0f && dx < stairLen) return (Mathf.Floor(dx / stairRun) + 1f) * stairRise;
        if (dx >= stairLen && dx < stairLen + 12f && dz < 6f) return stairSteps * stairRise;
        return 0f;
    }

    // ------------------------------------------------------------------ the cases

    static Vector2 Stick(float deg) => new Vector2(Mathf.Sin(deg * Mathf.Deg2Rad), Mathf.Cos(deg * Mathf.Deg2Rad));

    LabCase Add(string name, string about, float length, Action<Soldier, float> drive, string where = "flat")
    {
        var c = new LabCase { name = name, about = about, length = length, drive = drive, where = where };
        c.yaw0 = where == "up" ? 90f : where == "down" ? -90f : 0f;
        cases.Add(c);
        return c;
    }

    void DefineCases()
    {
        // ---- out of a fight (the body turns to run the way it goes) ----
        Add("walk", "walk forward from still (W), then let go", 5.5f, (s, t) =>
        {
            if (t >= 0.6f && t < 4f) { s.moveInput = Vector2.up; s.wantWalk = true; }
        }).Ev(0.6f, "start").Ev(4f, "stop");
        Add("run", "run forward from still (Shift+W), then let go", 5f, (s, t) =>
        {
            if (t >= 0.6f && t < 3.6f) s.moveInput = Vector2.up;
        }).Ev(0.6f, "start").Ev(3.6f, "stop");
        Add("sprint", "sprint forward from still (Alt+W), then let go", 5f, (s, t) =>
        {
            if (t >= 0.6f && t < 3.6f) { s.moveInput = Vector2.up; s.wantSprint = true; }
        }).Ev(0.6f, "start").Ev(3.6f, "stop");
        // starts and stops up close: the pictures cover the first steps, then the stop
        Add("run_start", "run from still (Shift+W): pictures every 0.08 s from the start", 2.2f, (s, t) =>
        {
            if (t >= 0.6f) s.moveInput = Vector2.up;
        }).Ev(0.6f, "start").Shots(0.6f, 0.08f);
        Add("run_stop", "run, then let go: pictures every 0.12 s from letting go", 3.8f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.6f) s.moveInput = Vector2.up;
        }).Ev(0.6f, "start").Ev(2.6f, "stop").Shots(2.6f, 0.12f);
        Add("walk_start_stop", "walk from still and stop (W): 4 pictures of the start, 4 of the stop", 4.2f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.6f) { s.moveInput = Vector2.up; s.wantWalk = true; }
        }).Ev(0.6f, "start").Ev(2.6f, "stop").ShotsAt(0.6f, 0.75f, 0.9f, 1.05f, 2.6f, 2.85f, 3.1f, 3.35f);
        Add("fight_start_stop", "in a fight: strafe right from still, stop, then back: 4 pictures of each", 4.6f, (s, t) =>
        {
            s.StayInFight(0.3f);
            if (t >= 0.6f && t < 2.0f) s.moveInput = Vector2.right;
            else if (t >= 2.8f && t < 3.8f) s.moveInput = Vector2.down;
        }).Ev(0.6f, "start").Ev(2.0f, "stop").ShotsAt(0.6f, 0.75f, 2.0f, 2.15f, 2.3f, 2.8f, 2.95f, 3.8f);
        Add("run_turn90", "run forward, then turn right 90 degrees, then stop", 5f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.2f) s.moveInput = Vector2.up;
            else if (t >= 2.2f && t < 3.8f) s.moveInput = Vector2.right;
        }).Ev(0.6f, "start").Ev(2.2f, "turn", 90f).Ev(3.8f, "stop");
        Add("run_turn180", "run forward, then straight back (180 degrees), then stop", 5f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.2f) s.moveInput = Vector2.up;
            else if (t >= 2.2f && t < 3.8f) s.moveInput = Vector2.down;
        }).Ev(0.6f, "start").Ev(2.2f, "turn", 180f).Ev(3.8f, "stop");
        Add("walk_turn180", "walk forward, then straight back, then stop", 6.2f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.6f) { s.moveInput = Vector2.up; s.wantWalk = true; }
            else if (t >= 2.6f && t < 4.8f) { s.moveInput = Vector2.down; s.wantWalk = true; }
        }).Ev(0.6f, "start").Ev(2.6f, "turn", 180f).Ev(4.8f, "stop");

        // ---- in a fight (the body keeps facing the aim: 8-way moves) ----
        Add("fight_strafe", "in a fight: run right, then sharply left, then stop", 5f, (s, t) =>
        {
            s.StayInFight(0.3f);
            if (t >= 0.6f && t < 2.2f) s.moveInput = Vector2.right;
            else if (t >= 2.2f && t < 3.8f) s.moveInput = Vector2.left;
        }).Ev(0.6f, "start", 90f).Ev(2.2f, "turn", -90f).Ev(3.8f, "stop").ShotsAt(1.3f, 1.42f, 1.54f, 2.2f, 2.32f, 2.44f, 2.56f, 3.2f);
        Add("fight_fwd_back", "in a fight: run forward, then backpedal (180 reversal), then stop", 5f, (s, t) =>
        {
            s.StayInFight(0.3f);
            if (t >= 0.6f && t < 2.0f) s.moveInput = Vector2.up;
            else if (t >= 2.0f && t < 3.6f) s.moveInput = Vector2.down;
        }).Ev(0.6f, "start").Ev(2.0f, "turn", 180f).Ev(3.6f, "stop").ShotsAt(1.7f, 2.0f, 2.1f, 2.2f, 2.3f, 2.4f, 2.5f, 3.1f);
        Add("fight_8way", "in a fight: run in all 8 directions, 0.8 s each, facing the same way", 8f, (s, t) =>
        {
            s.StayInFight(0.3f);
            if (t >= 0.6f && t < 7f) s.moveInput = Stick(45f * Mathf.Floor((t - 0.6f) / 0.8f));
        }).Ev(0.6f, "start").Ev(1.4f, "turn", 45f).Ev(2.2f, "turn", 90f).Ev(3.0f, "turn", 135f).Ev(3.8f, "turn", 180f)
          .Ev(4.6f, "turn", 225f).Ev(5.4f, "turn", 270f).Ev(6.2f, "turn", 315f).Ev(7f, "stop");

        // ---- aiming (walk speed, 8-way) ----
        Add("fight_sweep", "in a fight: run with the stick turning slowly all the way round (every angle between the 8 moves), facing the same way", 7.6f, (s, t) =>
        {
            s.StayInFight(0.3f);
            if (t >= 0.6f && t < 6.6f) s.moveInput = Stick(60f * (t - 0.6f) + 10f);
        }).Ev(0.6f, "start").Ev(6.6f, "stop").Shots(1.2f, 0.6f);

        Add("aim_circle", "aiming: strafe right round a point 3 m ahead (circle strafe)", 7.5f, (s, t) =>
        {
            s.wantAim = true;
            Vector3 centre = new Vector3(0f, 0f, -7f);
            Vector3 d = centre - s.transform.position;
            s.aimYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            if (t >= 0.6f && t < 6.6f) s.moveInput = Vector2.right;
        }).Ev(0.6f, "start", 90f).Ev(6.6f, "stop");
        Add("aim_backpedal", "aiming: walk straight back", 4.5f, (s, t) =>
        {
            s.wantAim = true;
            if (t >= 0.6f && t < 3.6f) s.moveInput = Vector2.down;
        }).Ev(0.6f, "start", 180f).Ev(3.6f, "stop");
        Add("aim_8way", "aiming: walk in all 8 directions, 0.8 s each", 8f, (s, t) =>
        {
            s.wantAim = true;
            if (t >= 0.6f && t < 7f) s.moveInput = Stick(45f * Mathf.Floor((t - 0.6f) / 0.8f));
        }).Ev(0.6f, "start").Ev(1.4f, "turn", 45f).Ev(2.2f, "turn", 90f).Ev(3.0f, "turn", 135f).Ev(3.8f, "turn", 180f)
          .Ev(4.6f, "turn", 225f).Ev(5.4f, "turn", 270f).Ev(6.2f, "turn", 315f).Ev(7f, "stop");

        // ---- crouched ----
        Add("crouch_walk", "crouched: forward, right, back, stop", 6.6f, (s, t) =>
        {
            if (!s.Crouched) s.SetCrouch(true);
            if (t >= 0.8f && t < 2.6f) s.moveInput = Vector2.up;
            else if (t >= 2.6f && t < 4.0f) s.moveInput = Vector2.right;
            else if (t >= 4.0f && t < 5.4f) s.moveInput = Vector2.down;
        }).Ev(0.8f, "start").Ev(2.6f, "turn", 90f).Ev(4.0f, "turn", 180f).Ev(5.4f, "stop");

        // ---- standing still, the camera swiped round ----
        Add("swipes", "standing: swipe the view 90 right fast, 180 left, 30 more, then in a fight 45 and hold", 8.6f, (s, t) =>
        {
            float y = 0f;
            if (t < 0.6f) y = 0f;
            else if (t < 0.85f) y = Mathf.Lerp(0f, 90f, (t - 0.6f) / 0.25f);
            else if (t < 2.4f) y = 90f;
            else if (t < 2.75f) y = Mathf.Lerp(90f, -90f, (t - 2.4f) / 0.35f);
            else if (t < 4.4f) y = -90f;
            else if (t < 4.7f) y = Mathf.Lerp(-90f, -60f, (t - 4.4f) / 0.3f);
            else if (t < 6.0f) y = -60f;
            else if (t < 6.2f) y = Mathf.Lerp(-60f, -15f, (t - 6.0f) / 0.2f);
            else y = -15f;
            s.aimYaw = y;
            if (t >= 6.0f) s.StayInFight(0.3f);
        }).Ev(0.6f, "swipe").Ev(2.4f, "swipe").Ev(4.4f, "swipe").Ev(6.0f, "swipe");

        // ---- jumps ----
        bool jumped = false;
        Add("jump_still", "jump on the spot", 2.6f, (s, t) =>
        {
            if (t < 0.1f) jumped = false;
            if (t >= 0.8f && !jumped) { s.wantJump = true; jumped = true; }
        }).Ev(0.8f, "jump").ShotsAt(0.8f, 0.95f, 1.1f, 1.25f, 1.35f, 1.42f, 1.5f, 1.65f);
        Add("jump_run", "run, jump while running, keep running, stop", 4.8f, (s, t) =>
        {
            if (t < 0.1f) jumped = false;
            if (t >= 0.6f && t < 3.8f) s.moveInput = Vector2.up;
            if (t >= 2.0f && !jumped) { s.wantJump = true; jumped = true; }
        }).Ev(0.6f, "start").Ev(2.0f, "jump").Ev(3.8f, "stop").ShotsAt(2.0f, 2.15f, 2.3f, 2.45f, 2.55f, 2.62f, 2.7f, 2.85f);

        // ---- lying down ----
        Add("crawl", "lie down, crawl forward, stop, crawl back, stop", 7.6f, (s, t) =>
        {
            if (!s.Prone && t < 0.2f) s.SetProne(true);
            if (t >= 1.6f && t < 4.6f) s.moveInput = Vector2.up;
            else if (t >= 5.2f && t < 6.7f) s.moveInput = Vector2.down;
        }).Ev(1.6f, "start").Ev(4.6f, "stop").Ev(5.2f, "start", 180f).Ev(6.7f, "stop");

        Add("prone_turn", "lie down, swing the view 90 right, then 60 left, then hold", 6.6f, (s, t) =>
        {
            if (!s.Prone && t < 0.2f) s.SetProne(true);
            float y = t < 1.8f ? 0f : t < 2.1f ? Mathf.Lerp(0f, 90f, (t - 1.8f) / 0.3f) : t < 3.8f ? 90f : t < 4.0f ? Mathf.Lerp(90f, 30f, (t - 3.8f) / 0.2f) : 30f;
            s.aimYaw = y;
        }).Ev(1.8f, "swipe").Ev(3.8f, "swipe").ShotsAt(1.8f, 2.1f, 2.4f, 2.7f, 3.0f, 3.8f, 4.2f, 4.6f);

        // ---- the stair ----
        Add("stairs_walk_up", "walk up the stair", 7.6f, (s, t) =>
        {
            if (t >= 0.6f && t < 6.6f) { s.moveInput = Vector2.up; s.wantWalk = true; }
        }, "up").Ev(0.6f, "start").Ev(6.6f, "stop");
        Add("stairs_run_up", "run up the stair", 3.8f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.8f) s.moveInput = Vector2.up;
        }, "up").Ev(0.6f, "start").Ev(2.8f, "stop");
        Add("stairs_walk_down", "walk down the stair", 7.6f, (s, t) =>
        {
            if (t >= 0.6f && t < 6.6f) { s.moveInput = Vector2.up; s.wantWalk = true; }
        }, "down").Ev(0.6f, "start").Ev(6.6f, "stop");
        Add("stairs_run_down", "run down the stair", 3.8f, (s, t) =>
        {
            if (t >= 0.6f && t < 2.8f) s.moveInput = Vector2.up;
        }, "down").Ev(0.6f, "start").Ev(2.8f, "stop");
    }

    // ------------------------------------------------------------------ running them

    void NextCase()
    {
        caseIndex++;
        if (caseIndex >= cases.Count) { Finish(); return; }
        cur = cases[caseIndex];
        frames.Clear();
        frame = 0;
        finishing = false;
        nextShot = 0;
        pendingShot = -1;
        Vector3 at = cur.where == "up" ? stairLow - new Vector3(2.2f, 0, 0)
                   : cur.where == "down" ? stairLow + new Vector3(stairLen + 2.2f, stairSteps * stairRise, 0)
                   : new Vector3(0, 0, -10f);
        s = Instantiate(prefab, at + Vector3.up * 0.02f, Quaternion.Euler(0, cur.yaw0, 0));
        s.name = "soldier " + cur.name;
        s.anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        skin = s.GetComponentInChildren<SkinnedMeshRenderer>();
        if (skin != null) skin.updateWhenOffscreen = true;
        if (!soleKnown) MeasureSoles();
        shotTimes = cur.shots ?? Enumerable.Range(0, Cols).Select(i => Mathf.Lerp(0.6f, cur.length - 0.15f, i / (float)(Cols - 1))).ToArray();
        if (pictures)
        {
            if (strip != null) Destroy(strip);
            strip = new Texture2D(Cols * TileW, 3 * TileH, TextureFormat.RGB24, false);
        }
        Debug.Log($"[Lab] case {caseIndex + 1}/{cases.Count}: {cur.name} ({cur.about})");
    }

    /// The soles, from the body's mesh in its rest pose (before the Animator first moves it): the lowest point
    /// under the heel and under the ball of each foot, kept in the foot and toe bones' own space.
    void MeasureSoles()
    {
        soleKnown = true;
        var a = s.anim;
        if (skin == null || a.GetBoneTransform(HumanBodyBones.LeftToes) == null) { Debug.LogWarning("[Lab] no feet to measure"); return; }
        baked = new Mesh();
        skin.BakeMesh(baked);
        baked.GetVertices(bakedVerts);
        var bones = skin.bones;
        var weights = skin.sharedMesh.boneWeights;
        for (int k = 0; k < 2; k++)
        {
            var foot = a.GetBoneTransform(k == 0 ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
            var toes = a.GetBoneTransform(k == 0 ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
            for (int i = 0; i < weights.Length; i++)
            {
                var w = weights[i];
                int b = w.weight0 >= w.weight1 ? w.boneIndex0 : w.boneIndex1;
                if (b >= 0 && b < bones.Length && (bones[b] == foot || bones[b] == toes)) footVerts[k].Add(i);
            }
            // the heel is the lowest point behind the ankle, the ball the lowest point near the toes bone
            Vector3 fwd = s.transform.forward;
            Vector3 heel = foot.position, ball = toes.position;
            float heelY = float.MaxValue, ballY = float.MaxValue;
            foreach (int i in footVerts[k])
            {
                Vector3 v = skin.transform.TransformPoint(bakedVerts[i]);
                if (Vector3.Dot(v - foot.position, fwd) < 0f && v.y < heelY) { heelY = v.y; heel = v; }
                Vector3 d = v - toes.position; d.y = 0f;
                if (d.magnitude < 0.05f && v.y < ballY) { ballY = v.y; ball = v; }
            }
            heelLocal[k] = foot.InverseTransformPoint(heel);
            ballLocal[k] = toes.InverseTransformPoint(ball);
            float soleY = Mathf.Min(heelY, ballY);
            report.AppendLine($"{(k == 0 ? "left" : "right")} sole (rest pose): ankle {foot.position.y - soleY:0.000} m above it, ball joint {toes.position.y - soleY:0.000} m; heel point {heel.y - s.transform.position.y:0.000} m, ball point {ball.y - s.transform.position.y:0.000} m above the soldier's feet line; {footVerts[k].Count} foot vertices");
        }
    }

    void Update()
    {
        try
        {
            if (Time.realtimeSinceStartup - realStart > 1500f) { Debug.LogError("[Lab] took too long, giving up"); Quit(3); return; }
            if (cur == null || s == null) return;
            if (pendingShot >= 0) { Shoot(pendingShot); pendingShot = -1; }
            if (finishing) { EndCase(); return; }
            float t = frame * Dt;
            // the player lets go of everything unless the case says otherwise
            s.moveInput = Vector2.zero;
            s.wantWalk = s.wantSprint = s.wantAim = s.wantFire = false;
            s.leanTarget = 0;
            s.aimYaw = cur.yaw0;
            cur.drive(s, t);
        }
        catch (Exception e) { Debug.LogError("[Lab] " + e); Quit(1); }
    }

    /// After the soldier's own LateUpdate (MovementLabRecorder calls this): the final pose of the frame.
    public void AfterFrame()
    {
        if (cur == null || s == null || finishing) return;
        try
        {
            float t = frame * Dt;
            frames.Add(Capture(t));
            if (pictures && nextShot < shotTimes.Length && t >= shotTimes[nextShot] - Dt * 0.5f) pendingShot = nextShot++;
            frame++;
            if (frame * Dt >= cur.length) finishing = true;      // one more frame so the last picture can be taken
        }
        catch (Exception e) { Debug.LogError("[Lab] " + e); Quit(1); }
    }

    Frame Capture(float t)
    {
        var a = s.anim;
        Transform B(HumanBodyBones b) => a.GetBoneTransform(b);
        var f = new Frame
        {
            t = t, pos = s.transform.position, vel = s.Velocity, bodyYaw = s.transform.eulerAngles.y, aimYaw = s.aimYaw,
            grounded = s.GetComponent<CharacterController>().isGrounded, crouch = s.Crouched, prone = s.Prone,
            hips = B(HumanBodyBones.Hips).position,
            lThigh = B(HumanBodyBones.LeftUpperLeg).position, rThigh = B(HumanBodyBones.RightUpperLeg).position,
            lKnee = B(HumanBodyBones.LeftLowerLeg).position, lAnkle = B(HumanBodyBones.LeftFoot).position,
            rKnee = B(HumanBodyBones.RightLowerLeg).position, rAnkle = B(HumanBodyBones.RightFoot).position,
            animSpeed = a.speed,
        };
        if (s.Legs != null) { f.low = s.Legs.Low; f.pelvis = s.Legs.Pelvis; f.lHeld = s.Legs.Planted(0); f.rHeld = s.Legs.Planted(1); f.stride = s.Legs.Stride; }
        var lt = B(HumanBodyBones.LeftToes); var rt = B(HumanBodyBones.RightToes);
        f.lHeel = B(HumanBodyBones.LeftFoot).TransformPoint(heelLocal[0]);
        f.lBall = lt != null ? lt.TransformPoint(ballLocal[0]) : f.lAnkle;
        f.rHeel = B(HumanBodyBones.RightFoot).TransformPoint(heelLocal[1]);
        f.rBall = rt != null ? rt.TransformPoint(ballLocal[1]) : f.rAnkle;
        // the lowest point of each foot over the ground under it, from the skinned mesh
        f.lClear = f.rClear = float.NaN;
        if (baked != null && skin != null)
        {
            skin.BakeMesh(baked);
            baked.GetVertices(bakedVerts);
            for (int k = 0; k < 2; k++)
            {
                float m = float.MaxValue;
                Vector3 worst = Vector3.zero;
                foreach (int i in footVerts[k])
                {
                    Vector3 v = skin.transform.TransformPoint(bakedVerts[i]);
                    float c = v.y - GroundY(v);
                    if (c < m) { m = c; worst = v; }
                }
                // where on the foot the lowest point is: along the foot from the ankle (m), and its height
                var ankleT = B(k == 0 ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
                var toesT = B(k == 0 ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
                Vector3 fdir = toesT != null ? toesT.position - ankleT.position : s.transform.forward;
                fdir.y = 0f;
                float along = fdir.sqrMagnitude > 1e-6f ? Vector3.Dot(worst - ankleT.position, fdir.normalized) : 0f;
                if (k == 0) { f.lClear = m; f.lWorstAlong = along; f.lFootX = ankleT.position.x; f.lFootY = ankleT.position.y; f.lFootZ = ankleT.position.z; }
                else { f.rClear = m; f.rWorstAlong = along; f.rFootX = ankleT.position.x; f.rFootY = ankleT.position.y; f.rFootZ = ankleT.position.z; }
            }
        }
        var st = a.GetCurrentAnimatorStateInfo(0);
        f.state = st.shortNameHash;
        f.normTime = st.normalizedTime;
        f.inTransition = a.IsInTransition(0);
        var clips = a.GetCurrentAnimatorClipInfo(0);
        float best = -1f;
        foreach (var ci in clips)
            if (ci.weight > best && ci.clip != null) { best = ci.weight; f.clip = ci.clip.name; f.clipLen = ci.clip.length; f.clipWeight = ci.weight; }
        return f;
    }

    void Shoot(int col)
    {
        if (!pictures || s == null || strip == null) return;
        Vector3 p = s.transform.position;
        Vector3 side = cur.where == "flat" ? s.transform.right : Vector3.back;
        Vector3 back = cur.where == "flat" ? -s.transform.forward : (cur.where == "up" ? Vector3.left : Vector3.right);
        float h = s.Prone ? 0.35f : s.Crouched ? 0.6f : 0.85f;
        // texture rows count from the bottom: 0 = feet close-up (bottom of the picture), 1 = side, 2 = behind (top)
        Render(p + back * 3.2f + Vector3.up * (h + 0.35f), p + Vector3.up * (h - 0.15f), col, 2);
        Render(p + side * 3.6f + Vector3.up * (h + 0.15f), p + Vector3.up * h, col, 1);
        float footY = s.Legs != null ? Mathf.Min(s.anim.GetBoneTransform(HumanBodyBones.LeftFoot).position.y, s.anim.GetBoneTransform(HumanBodyBones.RightFoot).position.y) : p.y;
        // on the stair, from higher up so the steps beside the feet don't hide them
        float camUp = cur.where == "flat" ? 0.1f : 0.6f, camOut = cur.where == "flat" ? 1.5f : 2.0f;
        Render(p + side * camOut + Vector3.up * (camUp + footY - p.y), p + Vector3.up * (0.12f + footY - p.y), col, 0);
    }

    void Render(Vector3 from, Vector3 at, int col, int row)
    {
        cam.transform.SetPositionAndRotation(from, Quaternion.LookRotation(at - from));
        var req = new RenderPipeline.StandardRequest { destination = tile };
        if (RenderPipeline.SupportsRenderRequest(cam, req)) RenderPipeline.SubmitRenderRequest(cam, req);
        else { cam.targetTexture = tile; cam.Render(); cam.targetTexture = null; }
        var prev = RenderTexture.active;
        RenderTexture.active = tile;
        strip.ReadPixels(new Rect(0, 0, TileW, TileH), col * TileW, row * TileH);
        RenderTexture.active = prev;
    }

    void EndCase()
    {
        if (pictures && strip != null)
        {
            strip.Apply();
            File.WriteAllBytes(Path.Combine(outDir, cur.name + ".jpg"), strip.EncodeToJPG(90));
        }
        Analyse();
        Destroy(s.gameObject);
        s = null;
        NextCase();
    }

    // ------------------------------------------------------------------ the numbers

    struct Stance { public int foot, from, to; public float slip, maxStep; }

    void Analyse()
    {
        int n = frames.Count;
        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine($"== {cur.name}: {cur.about}");

        // which frames each foot is planted: low (its lowest sole point within 6 cm of the ground) and not
        // swinging (its contact point moves slower than half the body's speed, and at least 0.4 m/s slower)
        var planted = new bool[2, n];
        var contactPt = new Vector3[2, n];
        for (int i = 1; i < n; i++)
        {
            var f = frames[i]; var g = frames[i - 1];
            for (int k = 0; k < 2; k++)
            {
                Vector3 heel = k == 0 ? f.lHeel : f.rHeel, ball = k == 0 ? f.lBall : f.rBall;
                Vector3 heel0 = k == 0 ? g.lHeel : g.rHeel, ball0 = k == 0 ? g.lBall : g.rBall;
                float hs = heel.y - GroundY(heel), bs = ball.y - GroundY(ball);
                bool heelDown = hs <= bs + 0.01f;
                Vector3 p = heelDown ? heel : ball, p0 = heelDown ? heel0 : ball0;
                contactPt[k, i] = p;
                Vector3 d = p - p0; d.y = 0f;
                float v = d.magnitude / Dt;
                float body = new Vector2(f.vel.x, f.vel.z).magnitude;
                planted[k, i] = f.t >= Warmup && !f.prone && Mathf.Min(hs, bs) < 0.06f && v < Mathf.Max(0.4f, 0.5f * body) && Mathf.Abs((p.y - p0.y) / Dt) < 0.6f;
            }
        }
        // slides: within each planted stretch, how far the planted point moved over the ground
        var stances = new List<Stance>();
        for (int k = 0; k < 2; k++)
        {
            int i = 1;
            while (i < n)
            {
                if (!planted[k, i]) { i++; continue; }
                int a = i;
                float slip = 0f, maxStep = 0f;
                while (i + 1 < n && planted[k, i + 1])
                {
                    var f = frames[i + 1]; var g = frames[i];
                    Vector3 h1 = k == 0 ? f.lHeel : f.rHeel, h0 = k == 0 ? g.lHeel : g.rHeel;
                    Vector3 b1 = k == 0 ? f.lBall : f.rBall, b0 = k == 0 ? g.lBall : g.rBall;
                    float dh = Flat(h1 - h0), db = Flat(b1 - b0);
                    float hs = h1.y - GroundY(h1), bs = b1.y - GroundY(b1);
                    // a flat foot slides by the less-moving of its two points (it may pivot on the other)
                    float step = Mathf.Abs(hs - bs) < 0.02f ? Mathf.Min(dh, db) : (hs < bs ? dh : db);
                    slip += step;
                    maxStep = Mathf.Max(maxStep, step);
                    i++;
                }
                if (i - a >= 3) stances.Add(new Stance { foot = k, from = a, to = i, slip = slip, maxStep = maxStep });
                i++;
            }
        }
        float slipMean = stances.Count > 0 ? stances.Average(x => x.slip) * 100f : 0f;
        float slipMax = stances.Count > 0 ? stances.Max(x => x.slip) * 100f : 0f;
        float stanceTime = stances.Sum(x => (x.to - x.from) * Dt);
        float slipRate = stanceTime > 0f ? stances.Sum(x => x.slip) * 100f / stanceTime : 0f;

        // the feet on the floor or the steps while planted: the lowest point of the foot's mesh over the ground
        var clear = new List<float>();
        int floatN = 0, penN = 0, swingPen = 0, swingN = 0;
        for (int i = 1; i < n; i++)
            for (int k = 0; k < 2; k++)
            {
                if (frames[i].t < Warmup || frames[i].prone) continue;
                float c = k == 0 ? frames[i].lClear : frames[i].rClear;
                if (float.IsNaN(c)) continue;
                if (planted[k, i])
                {
                    clear.Add(c);
                    if (c > 0.03f) floatN++;
                    if (c < -0.015f) penN++;
                }
                else if (frames[i].grounded)
                {
                    swingN++;
                    if (c < -0.02f) swingPen++;
                }
            }
        float clearMean = clear.Count > 0 ? clear.Average() * 100f : 0f;
        float floatPct = clear.Count > 0 ? 100f * floatN / clear.Count : 0f;
        float penPct = clear.Count > 0 ? 100f * penN / clear.Count : 0f;
        float swingPenPct = swingN > 0 ? 100f * swingPen / swingN : 0f;

        // legs passing through each other: the closest the shins and feet of the two legs come
        int clipN = 0, crossN = 0, moving = 0;
        float minGap = float.MaxValue;
        for (int i = 0; i < n; i++)
        {
            var f = frames[i];
            if (f.t < Warmup || f.prone) continue;
            moving++;
            float gap = Mathf.Min(Mathf.Min(SegDist(f.lKnee, f.lAnkle, f.rKnee, f.rAnkle), SegDist(f.lHeel, f.lBall, f.rHeel, f.rBall)),
                                  Mathf.Min(SegDist(f.lKnee, f.lAnkle, f.rHeel, f.rBall), SegDist(f.lHeel, f.lBall, f.rKnee, f.rAnkle)));
            minGap = Mathf.Min(minGap, gap);
            if (gap < 0.06f) clipN++;
            // crossed over: the left foot on the right of the right one, as the hips see it (the hips may be turned
            // away from where the chest faces)
            Vector3 right = Vector3.ProjectOnPlane(f.rThigh - f.lThigh, Vector3.up);
            if (right.sqrMagnitude < 1e-6f) right = Quaternion.Euler(0, f.bodyYaw, 0) * Vector3.right;
            if (Vector3.Dot(f.lAnkle - f.rAnkle, right.normalized) > 0.02f) crossN++;
        }
        float clipPct = moving > 0 ? 100f * clipN / moving : 0f;
        float crossPct = moving > 0 ? 100f * crossN / moving : 0f;

        // feet dragged along the ground (skating, legs scissoring in a blend): how far the feet move while they touch
        // the ground (lowest point under 1.5 cm), cm per second of the case
        float drag = 0f, dragT = 0f;
        for (int i = 1; i < n; i++)
        {
            var f = frames[i]; var g = frames[i - 1];
            if (f.t < Warmup || f.prone || g.prone || !f.grounded) continue;
            dragT += f.t - g.t;
            for (int k = 0; k < 2; k++)
            {
                // the part of the sole on the ground (heel or ball) in this frame, and the same part a frame before:
                // a foot rolling over its heel or ball keeps that point still, a dragged foot moves it
                Vector3 heel = k == 0 ? f.lHeel : f.rHeel, ball = k == 0 ? f.lBall : f.rBall;
                Vector3 heel0 = k == 0 ? g.lHeel : g.rHeel, ball0 = k == 0 ? g.lBall : g.rBall;
                float hs = heel.y - GroundY(heel), bs = ball.y - GroundY(ball);
                bool heelDown = hs <= bs;
                Vector3 p = heelDown ? heel : ball, p0 = heelDown ? heel0 : ball0;
                if (Mathf.Min(hs, bs) < 0.015f && p0.y - GroundY(p0) < 0.015f) drag += new Vector2(p.x - p0.x, p.z - p0.z).magnitude;
            }
        }
        float dragRate = dragT > 0f ? drag * 100f / dragT : 0f;

        // how fast the main move plays compared with how it was recorded (1 = as recorded)
        var rates = new List<float>();
        for (int i = 1; i < n; i++)
        {
            var f = frames[i]; var g = frames[i - 1];
            // only where one move clearly leads (in a blend of two, the numbers mix two clips' lengths)
            if (f.t < Warmup || f.state != g.state || f.inTransition || f.clipLen <= 0f || f.clipWeight < 0.6f || f.clip != g.clip) continue;
            if (new Vector2(f.vel.x, f.vel.z).magnitude < 0.5f && !f.prone) continue;
            if (f.prone && new Vector2(f.vel.x, f.vel.z).magnitude < 0.1f) continue;
            float r = (f.normTime - g.normTime) / Dt * f.clipLen;
            if (r > 0.05f && r < 5f) rates.Add(r);
        }
        rates.Sort();
        float Pct(float q) => rates.Count > 0 ? rates[Mathf.Clamp(Mathf.RoundToInt(q * (rates.Count - 1)), 0, rates.Count - 1)] : 0f;
        float rMin = Pct(0.1f), rMean = rates.Count > 0 ? rates.Average() : 0f, rMax = Pct(0.9f);
        float fastPct = rates.Count > 0 ? 100f * rates.Count(r => r > 1.15f) / rates.Count : 0f;
        float slowPct = rates.Count > 0 ? 100f * rates.Count(r => r < 0.85f) / rates.Count : 0f;

        // the events: starts, stops, turns, swipes, jumps
        var ev = new StringBuilder();
        for (int e = 0; e < cur.events.Count; e++)
        {
            var (te, kind, yaw) = cur.events[e];
            float tNext = e + 1 < cur.events.Count ? cur.events[e + 1].t : cur.length;
            ev.Append(EventTiming(kind, te, tNext, yaw, planted)).Append("; ");
        }

        var use = new Dictionary<string, int>();
        foreach (var f in frames) if (f.t >= Warmup && f.clip != null) use[f.clip] = use.TryGetValue(f.clip, out var u) ? u + 1 : 1;
        int measured = frames.Count(f => f.t >= Warmup);
        sb.AppendLine("  main move on screen: " + string.Join(", ", use.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key} {100f * kv.Value / Math.Max(1, measured):0}%")));
        sb.AppendLine($"  planted-foot slide: {slipMean:0.0} cm a step on average, worst step {slipMax:0.0} cm, {slipRate:0.0} cm per second planted ({stances.Count} steps)");
        foreach (var w in stances.OrderByDescending(x => x.slip).Take(3))
            sb.AppendLine($"    slide {w.slip * 100f:0.0} cm: {(w.foot == 0 ? "left" : "right")} foot, {frames[w.from].t:0.000}-{frames[w.to].t:0.000} s");
        sb.AppendLine($"  planted foot over the ground: {clearMean:0.0} cm on average; floating >3 cm {floatPct:0}% of the time, sunk >1.5 cm {penPct:0}%; swinging foot through the floor/steps {swingPenPct:0}%");
        if (minGap == float.MaxValue) minGap = float.NaN;
        sb.AppendLine($"  legs: closest {minGap * 100f:0.0} cm, touching or through each other (<6 cm) {clipPct:0.0}% of frames, crossed over {crossPct:0}%; feet dragged along the ground {dragRate:0.0} cm/s");
        sb.AppendLine(rates.Count == 0 ? "  move playback vs recorded: (no steady moving frames)"
            : $"  move playback vs recorded (1 = as recorded): mostly {rMin:0.00} to {rMax:0.00}, average {rMean:0.00}; too fast (>1.15) {fastPct:0}% of the time, slow-motion (<0.85) {slowPct:0}%");
        sb.AppendLine($"  timing: {ev}");
        report.Append(sb);
        summary.AppendLine(string.Join(",", cur.name, F(slipMean), F(slipMax), F(slipRate), F(clearMean), F(floatPct), F(penPct), F(swingPenPct),
            F(clipPct), F(minGap * 100f), F(crossPct), F(rMin, "0.00"), F(rMean, "0.00"), F(rMax, "0.00"), F(fastPct), F(slowPct), F(dragRate), "\"" + ev.ToString().Replace("\"", "'") + "\""));

        // every frame, for a closer look
        var csv = new StringBuilder("t,x,y,z,speed,body_yaw,aim_yaw,grounded,state,clip,norm,anim_speed,l_planted,r_planted,l_clear,r_clear,gap,legs_low,legs_pelvis,l_held,r_held,stride,l_worst_along,r_worst_along,l_ankle_x,l_ankle_y,r_ankle_x,r_ankle_y,l_ankle_z,r_ankle_z\n");
        for (int i = 0; i < n; i++)
        {
            var f = frames[i];
            float gap = Mathf.Min(Mathf.Min(SegDist(f.lKnee, f.lAnkle, f.rKnee, f.rAnkle), SegDist(f.lHeel, f.lBall, f.rHeel, f.rBall)),
                                  Mathf.Min(SegDist(f.lKnee, f.lAnkle, f.rHeel, f.rBall), SegDist(f.lHeel, f.lBall, f.rKnee, f.rAnkle)));
            csv.AppendLine(string.Join(",", F(f.t, "0.000"), F(f.pos.x, "0.000"), F(f.pos.y, "0.000"), F(f.pos.z, "0.000"),
                F(new Vector2(f.vel.x, f.vel.z).magnitude, "0.00"), F(f.bodyYaw, "0.0"), F(f.aimYaw, "0.0"), f.grounded ? "1" : "0",
                StateName(f.state), f.clip ?? "", F(f.normTime, "0.000"), F(f.animSpeed, "0.00"),
                (i > 0 && planted[0, i]) ? "1" : "0", (i > 0 && planted[1, i]) ? "1" : "0", F(f.lClear * 100f, "0.0"), F(f.rClear * 100f, "0.0"), F(gap * 100f, "0.0"),
                F(f.low * 100f, "0.0"), F(f.pelvis * 100f, "0.0"), f.lHeld ? "1" : "0", f.rHeld ? "1" : "0", F(f.stride, "0.00"),
                F(f.lWorstAlong * 100f, "0"), F(f.rWorstAlong * 100f, "0"), F(f.lFootX, "0.000"), F(f.lFootY, "0.000"), F(f.rFootX, "0.000"), F(f.rFootY, "0.000"), F(f.lFootZ, "0.000"), F(f.rFootZ, "0.000")));
        }
        File.WriteAllText(Path.Combine(outDir, "cases", cur.name + ".csv"), csv.ToString());
    }

    string EventTiming(string kind, float te, float tNext, float yaw, bool[,] planted)
    {
        int n = frames.Count;
        float Speed(int i) => new Vector2(frames[i].vel.x, frames[i].vel.z).magnitude;
        int Idx(float t) => Mathf.Clamp(Mathf.RoundToInt(t / Dt), 0, n - 1);
        int a = Idx(te), b = Idx(tNext);
        if (kind == "start" || kind == "turn")
        {
            // the speed it settles at: the middle of the speeds over the last third before the next event
            var tail = new List<float>();
            for (int i = a + (b - a) * 2 / 3; i < b; i++) tail.Add(Speed(i));
            tail.Sort();
            float steady = tail.Count > 0 ? tail[tail.Count / 2] : 0f;
            float target = frames[a].aimYaw + yaw;
            for (int i = a; i < b; i++)
            {
                Vector3 v = frames[i].vel;
                bool dirOk = kind == "start" ? true : Speed(i) > 0.2f && Mathf.Abs(Mathf.DeltaAngle(Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg, target)) < 15f;
                if (Speed(i) >= 0.9f * steady && dirOk)
                {
                    string face = "";
                    if (kind == "turn")
                    {
                        // out of a fight the body turns to face the new way: when did it get there
                        for (int j = a; j < b; j++)
                            if (Mathf.Abs(Mathf.DeltaAngle(frames[j].bodyYaw, target)) < 10f)
                            { face = $", body faces it in {(j - a) * Dt:0.00}s"; break; }
                    }
                    return $"{kind}{(kind == "turn" ? " " + yaw.ToString("0", CultureInfo.InvariantCulture) : "")} up to speed ({steady:0.0} m/s) in {(i - a) * Dt:0.00}s{face}";
                }
            }
            return $"{kind} never reached 90% of {steady:0.0} m/s";
        }
        if (kind == "stop")
        {
            string stop = "body never stopped", settle = "feet never settled";
            for (int i = a; i < n; i++) if (Speed(i) < 0.05f) { stop = $"body stopped in {(i - a) * Dt:0.00}s"; break; }
            // feet settled: both feet planted and still (under 3 cm/s) for a fifth of a second
            int still = 0;
            for (int i = a + 1; i < n; i++)
            {
                float vl = Flat(frames[i].lAnkle - frames[i - 1].lAnkle) / Dt, vr = Flat(frames[i].rAnkle - frames[i - 1].rAnkle) / Dt;
                bool ok = vl < 0.03f && vr < 0.03f && Mathf.Abs(frames[i].lAnkle.y - frames[i - 1].lAnkle.y) / Dt < 0.03f && Mathf.Abs(frames[i].rAnkle.y - frames[i - 1].rAnkle.y) / Dt < 0.03f;
                still = ok ? still + 1 : 0;
                if (still >= 12) { settle = $"feet settled in {(i - 11 - a) * Dt:0.00}s"; break; }
            }
            // how far the feet slid after letting go
            float slide = 0f;
            for (int i = a + 1; i < n; i++)
                for (int k = 0; k < 2; k++)
                    if (planted[k, i] && planted[k, i - 1])
                    {
                        Vector3 h1 = k == 0 ? frames[i].lHeel : frames[i].rHeel, h0 = k == 0 ? frames[i - 1].lHeel : frames[i - 1].rHeel;
                        Vector3 b1 = k == 0 ? frames[i].lBall : frames[i].rBall, b0 = k == 0 ? frames[i - 1].lBall : frames[i - 1].rBall;
                        slide += Mathf.Min(Flat(h1 - h0), Flat(b1 - b0));
                    }
            return $"stop: {stop}, {settle}, planted feet slid {slide * 100f:0.0} cm in all";
        }
        if (kind == "swipe")
        {
            float worst = 0f;
            for (int i = a; i < b; i++) worst = Mathf.Max(worst, Mathf.Abs(Mathf.DeltaAngle(frames[i].bodyYaw, frames[i].aimYaw)));
            for (int i = a + 1; i < b; i++)
            {
                bool lined = true;
                for (int j = i; j < Mathf.Min(b, i + 20); j++) if (Mathf.Abs(Mathf.DeltaAngle(frames[j].bodyYaw, frames[j].aimYaw)) > 10f) { lined = false; break; }
                if (lined && Mathf.Abs(Mathf.DeltaAngle(frames[i].aimYaw, frames[Mathf.Min(b - 1, i + 19)].aimYaw)) < 1f)
                    return $"swipe: body lined up with the aim in {(i - a) * Dt:0.00}s (worst {worst:0} deg off)";
            }
            return $"swipe: body not lined up (stays up to {worst:0} deg off, by design below the turn limit)";
        }
        if (kind == "jump")
        {
            int up = -1, down = -1;
            for (int i = a; i < n; i++) if (!frames[i].grounded) { up = i; break; }
            if (up < 0) return "jump: never left the ground";
            for (int i = up; i < n; i++) if (frames[i].grounded) { down = i; break; }
            if (down < 0) return "jump: never landed";
            float worstClear = 0f;
            for (int i = down; i < Mathf.Min(n, down + 30); i++) worstClear = Mathf.Min(worstClear, Mathf.Min(frames[i].lClear, frames[i].rClear));
            return $"jump: in the air {(down - up) * Dt:0.00}s, feet through the floor after landing {-worstClear * 100f:0.0} cm at worst";
        }
        return kind;
    }

    static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

    static float SegDist(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        if (a < 1e-8f && e < 1e-8f) return r.magnitude;
        if (a < 1e-8f) { s = 0f; t = Mathf.Clamp01(f / e); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e < 1e-8f) { t = 0f; s = Mathf.Clamp01(-c / a); }
            else
            {
                float bb = Vector3.Dot(d1, d2), denom = a * e - bb * bb;
                s = denom > 1e-8f ? Mathf.Clamp01((bb * f - c * e) / denom) : 0f;
                t = (bb * s + f) / e;
                if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else if (t > 1f) { t = 1f; s = Mathf.Clamp01((bb - c) / a); }
            }
        }
        return ((p1 + d1 * s) - (p2 + d2 * t)).magnitude;
    }

    static readonly string[] KnownStates = { "Standing", "Free run", "Crouching", "Getting down", "Prone", "Getting up", "In the air",
        "Turn left", "Turn right", "Crouched turn left", "Crouched turn right", "Jump up", "Landing", "Idle", "Free idle" };
    static string StateName(int hash)
    {
        foreach (var n in KnownStates) if (Animator.StringToHash(n) == hash) return n;
        return hash.ToString();
    }

    static string F(float v, string fmt = "0.0") => float.IsNaN(v) ? "" : v.ToString(fmt, CultureInfo.InvariantCulture);

    void Finish()
    {
        File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
        File.WriteAllText(Path.Combine(outDir, "summary.csv"), summary.ToString());
        Debug.Log("[Lab] done: " + Path.GetFullPath(outDir) + "\n" + report);
        cur = null;
        Quit(0);
    }

    void Quit(int code)
    {
        if (code != 0)
        {
            try { File.WriteAllText(Path.Combine(outDir, "report.txt"), report + "\n(stopped early, code " + code + ")\n"); } catch { }
        }
        if (quitWhenDone) UnityEditor.EditorApplication.Exit(code);
        else UnityEditor.EditorApplication.isPlaying = false;
        enabled = false;
    }
}
#endif
