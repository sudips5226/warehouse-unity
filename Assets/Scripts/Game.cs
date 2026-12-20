using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

/// Runs the trial: a start screen, then either the practice ground (you alone with three practice
/// targets that never shoot back) or a match (you and 3 bots against 4 bots, team deathmatch to 40 kills)
/// with a countdown to get ready before anyone can shoot.
public class Game : MonoBehaviour
{
    public enum Mode { Menu, Practice, Match, Bunker }
    public static Game I;
    public static Mode mode = Mode.Menu;
    public static bool easyBots = true;
    public bool IsPractice => mode == Mode.Practice;

    public const float GetReadySeconds = 10f;
    float matchStartsAt;
    /// Before the match starts: bots wait, nobody can be hurt.
    public bool Waiting => (mode == Mode.Match && Time.time < matchStartsAt) || (bunker != null && bunker.Waiting);
    public float SecondsToStart => Mathf.Max(0f, matchStartsAt - Time.time);
    Camera menuCam;
    float menuAngle;

    public Soldier soldierPrefab;
    public Bunker.BunkerMatch bunker;      // set in the Bunker scene (the battle royale), empty in the warehouse
    public ReflectionProbe roomProbe;
    public Light sun;
    public UnityEngine.Rendering.Universal.ScriptableRendererFeature ssao;
    public Color blueTint = new Color(0.82f, 0.9f, 1.0f);
    public Color orangeTint = new Color(1.0f, 0.88f, 0.74f);
    public float halfX = 20f, halfZ = 16f;
    public int killsToWin = 40;

    [HideInInspector] public List<Soldier> soldiers = new List<Soldier>();
    [HideInInspector] public Soldier player;
    public int[] score = new int[4];
    public readonly List<string> feed = new List<string>();
    float feedClear;

    static readonly string[] Names = { "VIPER", "GHOST", "HAWK", "RAVEN", "BISON", "COBRA", "WOLF" };

    void Awake()
    {
        I = this;
        Application.targetFrameRate = 60;
        QualitySettings.vSyncCount = 0;
        Screen.sleepTimeout = SleepTimeout.NeverSleep;
    }

    void Start()
    {
        if (bunker != null)
        {
            // the bunker battle royale: a fresh maze, then the start screen or straight into a new match
            Time.timeScale = 1f;
            bunker.simulation = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-bunkerSim") >= 0;
            bunker.Boot();
            if (bunker.simulation) { mode = Mode.Bunker; bunker.StartMatch(); return; }
            if (mode == Mode.Bunker) bunker.StartMatch();
            else { mode = Mode.Menu; Menu.Create(); }
            return;
        }
        BuildNavMesh();
        if (roomProbe != null) roomProbe.RenderProbe();
        Time.timeScale = 1f;
        if (mode == Mode.Menu) { menuCam = Camera.main; Menu.Create(); }
        else Begin(mode);
    }

    /// Called by the start screen (and on Start when coming back from it).
    public void Begin(Mode m)
    {
        mode = m;
        menuCam = null;
        if (m == Mode.Bunker) { bunker.StartMatch(); return; }
        if (m == Mode.Practice) StartPractice();
        else StartMatch();
    }

    /// Back to the start screen (reloads the warehouse so everything starts fresh).
    public static void BackToMenu()
    {
        mode = Mode.Menu;
        Time.timeScale = 1f;
        SceneManager.LoadScene(SceneManager.GetActiveScene().buildIndex);
    }

    void StartPractice()
    {
        // you in the middle of the hall, facing three targets at the far end (they stand still and never shoot)
        var me = Spawn(new Vector3(-2f, 0.05f, -8f), 0f, 0, "YOU");
        me.isPlayer = true;
        player = me;
        me.gameObject.AddComponent<PlayerDriver>();
        float[] xs = { -6f, -2f, 3f };
        for (int i = 0; i < xs.Length; i++)
            Spawn(new Vector3(xs[i], 0.05f, 10f), 180f, 1, "TARGET " + (i + 1));
    }

    Soldier Spawn(Vector3 pos, float yaw, int team, string callsign)
    {
        var s = Instantiate(soldierPrefab, pos, Quaternion.Euler(0, yaw, 0));
        s.team = team;
        s.SetSpawn(pos, yaw);
        s.SetTeamLook(team == 0 ? blueTint : orangeTint);
        s.callsign = s.name = callsign;
        soldiers.Add(s);
        return s;
    }

    void StartMatch()
    {
        matchStartsAt = Time.time + GetReadySeconds;
        int n = 0;
        for (int team = 0; team < 2; team++)
        {
            float side = team == 0 ? -1f : 1f;
            float[] xs = { -6f, -2f, 2f, 6f };
            for (int i = 0; i < 4; i++)
            {
                var pos = new Vector3(xs[i] * -side, 0.05f, (halfZ - 1.7f) * side);
                float yaw = team == 0 ? 0f : 180f;
                var s = Instantiate(soldierPrefab, pos, Quaternion.Euler(0, yaw, 0));
                s.team = team;
                s.SetSpawn(pos, yaw);
                s.SetTeamLook(team == 0 ? blueTint : orangeTint);
                bool isPlayer = team == 0 && i == 1;
                s.isPlayer = isPlayer;
                s.callsign = isPlayer ? "YOU" : Names[n++ % Names.Length];
                s.name = s.callsign;
                if (isPlayer)
                {
                    player = s;
                    s.gameObject.AddComponent<PlayerDriver>();
                }
                else
                {
                    var b = s.gameObject.AddComponent<Bot>();
                    b.skill = easyBots ? 0.1f + 0.08f * (i % 4) : 0.35f + 0.15f * (i % 4);       // mixed skill
                }
                soldiers.Add(s);
            }
        }
    }

    void BuildNavMesh()
    {
        var sources = new List<NavMeshBuildSource>();
        var bounds = new Bounds(Vector3.zero, new Vector3(halfX * 2 + 4, 4, halfZ * 2 + 4));
        NavMeshBuilder.CollectSources(bounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, new List<NavMeshBuildMarkup>(), sources);
        // soldiers aren't part of the map
        sources.RemoveAll(s => s.component != null && s.component.GetComponentInParent<Soldier>() != null);
        var settings = NavMesh.GetSettingsByID(0);
        settings.agentRadius = 0.45f;
        settings.agentHeight = 1.8f;
        settings.agentClimb = 0.3f;
        var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
        NavMesh.AddNavMeshData(data);
    }

    /// The warehouse trial lives in the second scene; the bunker is the first.
    public static void LoadWarehouse()
    {
        mode = Mode.Menu;
        Time.timeScale = 1f;
        SceneManager.LoadScene(1);
    }

    public static void LoadBunker(bool play)
    {
        mode = play ? Mode.Bunker : Mode.Menu;
        Time.timeScale = 1f;
        SceneManager.LoadScene(0);
    }

    public void AddFeed(string line, float seconds = 6f)
    {
        feed.Add(line);
        if (feed.Count > 5) feed.RemoveAt(0);
        feedClear = Mathf.Max(feedClear, Time.time + seconds);
    }

    public void OnKill(Soldier killer, Soldier victim, bool headshot)
    {
        if (killer != null && killer.team != victim.team && killer.team < score.Length) score[killer.team]++;
        string k = killer != null ? killer.callsign : (victim.deathCause ?? "?");
        feed.Add($"{k}  {(headshot ? "[HEADSHOT]" : ">")}  {victim.callsign}");
        if (feed.Count > 4) feed.RemoveAt(0);
        feedClear = Time.time + 6f;
        if (killer != null && killer.isPlayer) Fx.I.Play2D(headshot ? Fx.I.headshot : Fx.I.kill, 0.8f);
        if (bunker != null) bunker.OnDeath(victim, killer);
    }

    void Update()
    {
        if (menuCam != null && bunker == null)
        {
            // the start screen: the camera circles slowly round the hall
            menuAngle += Time.deltaTime * 6f;
            Vector3 eye = Quaternion.Euler(0, menuAngle, 0) * new Vector3(0, 0, -15f) + Vector3.up * 5f;
            menuCam.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(new Vector3(0, 1f, 0) - eye));
            return;
        }
        if (feed.Count > 0 && Time.time > feedClear)
        {
            feed.RemoveAt(0);
            feedClear = Time.time + 2f;
        }
        if (bunker == null && (score[0] >= killsToWin || score[1] >= killsToWin))
        {
            score[0] = score[1] = 0;      // trial: just start counting again
            feed.Add("NEW ROUND");
        }
    }

    public IEnumerable<Soldier> Enemies(int team)
    {
        foreach (var s in soldiers)
            if (s.team != team && !s.Dead) yield return s;
    }
}
