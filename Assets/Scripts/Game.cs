using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

/// Runs the trial match: you and 3 bots against 4 bots in the warehouse, team deathmatch to 40 kills.
public class Game : MonoBehaviour
{
    public static Game I;

    public Soldier soldierPrefab;
    public ReflectionProbe roomProbe;
    public Light sun;
    public UnityEngine.Rendering.Universal.ScriptableRendererFeature ssao;
    public Color blueTint = new Color(0.82f, 0.9f, 1.0f);
    public Color orangeTint = new Color(1.0f, 0.88f, 0.74f);
    public float halfX = 20f, halfZ = 16f;
    public int killsToWin = 40;

    [HideInInspector] public List<Soldier> soldiers = new List<Soldier>();
    [HideInInspector] public Soldier player;
    public int[] score = new int[2];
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
        BuildNavMesh();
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
                    b.skill = 0.35f + 0.15f * (i % 4);       // mixed skill
                }
                soldiers.Add(s);
            }
        }
        if (roomProbe != null) roomProbe.RenderProbe();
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

    public void OnKill(Soldier killer, Soldier victim, bool headshot)
    {
        if (killer != null && killer.team != victim.team) score[killer.team]++;
        string k = killer != null ? killer.callsign : "?";
        feed.Add($"{k}  {(headshot ? "[HEADSHOT]" : ">")}  {victim.callsign}");
        if (feed.Count > 4) feed.RemoveAt(0);
        feedClear = Time.time + 6f;
        if (killer != null && killer.isPlayer) Fx.I.Play2D(headshot ? Fx.I.headshot : Fx.I.kill, 0.8f);
    }

    void Update()
    {
        if (feed.Count > 0 && Time.time > feedClear)
        {
            feed.RemoveAt(0);
            feedClear = Time.time + 2f;
        }
        if (score[0] >= killsToWin || score[1] >= killsToWin)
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
