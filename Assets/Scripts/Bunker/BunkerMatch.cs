using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;

namespace Bunker
{
    /// Runs a bunker match: a new random maze, 4 squads of 3 (you and two bot teammates against three bot
    /// squads), the map shown for 10 seconds and then hidden, one key, the blast door, water rising from
    /// minute 4, and the win: last squad standing, or the first squad out through the door. 10 minutes at most.
    public class BunkerMatch : MonoBehaviour
    {
        public static BunkerMatch I;

        public BunkerKit kit;
        public BunkerWorld world;
        public MazeLayout layout;

        public const float PreviewSeconds = 0f,   // the big map at the start: off (Sudip, Dec 22); the corner map stays all match
            MatchSeconds = 600f, FloodStart = 240f, HalfFlooded = 480f;
        public static readonly Color[] SquadColors =
        {
            new Color(0.82f, 0.9f, 1.0f), new Color(1.0f, 0.86f, 0.72f), new Color(0.8f, 1.0f, 0.8f), new Color(0.95f, 0.82f, 1.0f),
        };
        public static readonly string[] SquadNames = { "BLUE", "ORANGE", "GREEN", "VIOLET" };
        public static readonly string[] SquadHex = { "#8fc0ff", "#ffb070", "#8fe08f", "#d6a0ff" };
        static readonly string[] Callsigns = { "VIPER", "GHOST", "HAWK", "RAVEN", "BISON", "COBRA", "WOLF", "MOTH", "ANVIL", "JACKAL", "SPARROW", "ONYX", "FLINT", "LYNX", "BADGER", "RUST" };

        public enum Phase { Menu, Preview, Playing, Over }
        public Phase phase = Phase.Menu;
        public bool Running => phase == Phase.Playing;
        public bool Waiting => phase == Phase.Preview;
        public float MatchTime { get; private set; }
        public float PreviewLeft { get; private set; }
        public float WaterY { get; private set; } = -0.8f;
        public bool WaterRising => MatchTime >= FloodStart;
        public int KeyAlertLevel { get; private set; } = 1;
        public bool simulation;          // no player: 12 bots, for testing on the build machine
        public bool squadFollow;         // your order to your two teammates: stay with me (or play their own game)

        public readonly List<Soldier>[] squads = new List<Soldier>[MazeLayout.Squads];
        public readonly Soldier[] leaders = new Soldier[MazeLayout.Squads];
        readonly List<int> outOrder = new List<int>();     // squads in the order they were wiped out
        public int winner = -1;
        public string resultTitle = "", resultLine = "";
        public string banner = "";
        public float bannerUntil;
        public Soldier player;
        float[] cellLight;
        Renderer[][] levelRenderers;
        Camera cam;
        Color fogColor;
        float fogDensity;
        AudioSource hum, drip;
        float nextDrip;
        readonly StringBuilder log = new StringBuilder();
        float nextLog;
        int lastSoldierLevel = -1;

        void Awake()
        {
            I = this;
            for (int i = 0; i < squads.Length; i++) squads[i] = new List<Soldier>();
        }

        // ------------------------------------------------------------------ setting up

        /// Builds a fresh bunker (a new seed every time) and points the camera into it for the start screen.
        public void Boot(int seed = 0)
        {
            if (seed == 0) seed = System.Environment.TickCount & 0x7fffffff;
            if (world != null) Destroy(world.root.gameObject);
            SoundBus.Clear();
            layout = new MazeLayout(seed);
            world = BunkerBuilder.Build(layout, kit, transform);
            LightsOn();
            cellLight = new float[MazeLayout.Levels * MazeLayout.Size * MazeLayout.Size];
            foreach (var lamp in layout.lamps)
                cellLight[lamp.cell.Index] = Mathf.Max(cellLight[lamp.cell.Index], lamp.kind == 1 ? 0.85f : lamp.kind == 2 ? 0.6f : 0.35f);
            // the whole bunker is lit now (no torches): bots can see you anywhere, brightest under a working lamp
            for (int i = 0; i < cellLight.Length; i++) cellLight[i] = Mathf.Max(cellLight[i], 0.8f);
            levelRenderers = new Renderer[MazeLayout.Levels][];
            for (int l = 0; l < MazeLayout.Levels; l++) levelRenderers[l] = world.levelRoots[l].GetComponentsInChildren<Renderer>(true);
            cam = Camera.main;
            fogColor = RenderSettings.fogColor;
            fogDensity = RenderSettings.fogDensity;
            Ambience();
            phase = Phase.Menu;
            Log($"bunker seed {seed}: {layout.stairs.Count} stairs, key {layout.keyCell}, exit {layout.exitCell} side {layout.exitSide}");
        }

        void Ambience()
        {
            hum = gameObject.AddComponent<AudioSource>();
            hum.clip = SoundSynth.Hum;
            hum.loop = true;
            hum.volume = 0.18f;
            hum.spatialBlend = 0f;
            hum.Play();
            drip = gameObject.AddComponent<AudioSource>();
            drip.spatialBlend = 0f;
            // concrete everywhere: every shot and step echoes
            var reverb = gameObject.AddComponent<AudioReverbZone>();
            reverb.reverbPreset = AudioReverbPreset.StoneCorridor;
            reverb.minDistance = 500f;
            reverb.maxDistance = 600f;
        }

        public void StartMatch()
        {
            if (world == null) Boot();
            BuildNavMesh();
            var rng = new System.Random(MazeLayout.Mix(layout.seed ^ 0x5bd1e995));
            var deal = Personality.Deal(MazeLayout.Squads * 3, rng);
            int dealt = 0, named = 0;
            for (int s = 0; s < MazeLayout.Squads; s++)
            {
                var start = layout.starts[s];
                var centre = BunkerWorld.Centre(new CellId(start.l, MazeLayout.Size / 2, MazeLayout.Size / 2));
                Vector3[] spots = { new Vector3(-1.6f, 0, -1.2f), new Vector3(1.6f, 0, -1.0f), new Vector3(0.2f, 0, 1.8f) };
                for (int i = 0; i < 3; i++)
                {
                    var pos = BunkerWorld.At(start, spots[i].x, spots[i].z, 0.05f);
                    var dir = centre - pos; dir.y = 0;
                    float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                    var sol = Instantiate(Game.I.soldierPrefab, pos, Quaternion.Euler(0, yaw, 0));
                    sol.team = s;
                    sol.noRespawn = true;
                    sol.grenades = 2;
                    sol.SetSpawn(pos, yaw);
                    sol.SetTeamLook(SquadColors[s]);
                    bool isPlayer = !simulation && s == 0 && i == 0;
                    sol.isPlayer = isPlayer;
                    sol.callsign = sol.name = isPlayer ? "YOU" : Callsigns[named++ % Callsigns.Length];
                    sol.gameObject.AddComponent<Footsteps>();
                    if (isPlayer)
                    {
                        player = sol;
                        Game.I.player = sol;
                        sol.gameObject.AddComponent<PlayerDriver>();
                    }
                    else
                    {
                        int tier = Game.easyBots ? (dealt % 3 == 2 ? 1 : 0) : dealt % 3;
                        var pers = Personality.Make(deal[dealt], tier, rng);
                        dealt++;
                        var belief = new MapBelief(layout);
                        belief.Memorize(pers, start, rng);
                        var bot = sol.gameObject.AddComponent<BunkerBot>();
                        bot.Init(pers, belief, this, start);
                        // most start with the rifle; some bring the gun they like
                        var fav = bot.Favourite();
                        if (fav != Soldier.Gun.Rifle && rng.NextDouble() < 0.5) sol.TakeGun(fav);
                        Log($"{sol.callsign} squad {SquadNames[s]}: {pers.archetype} ({pers.TierName}) - {pers.Summary()}; memory {pers.memory:0.00}; {sol.G.name}");
                    }
                    Game.I.soldiers.Add(sol);
                    squads[s].Add(sol);
                }
                PickLeader(s);
            }
            if (player != null) BunkerHud.Create(this, player);
            if (simulation) { Time.timeScale = 2f; simStarted = Time.unscaledTime; }
            phase = Phase.Preview;
            PreviewLeft = PreviewSeconds;
            MatchTime = 0f;
            if (PreviewSeconds <= 0f)
            {
                // no big map first: straight into the match
                phase = Phase.Playing;
                Show("GO! FIND THE KEY. GET OUT.", 2.5f);
                Log("match started");
            }
        }

        void PickLeader(int s)
        {
            Soldier best = null;
            float bs = -1f;
            foreach (var m in squads[s])
            {
                if (m.Dead) continue;
                if (m.isPlayer) { best = m; break; }
                var b = m.GetComponent<BunkerBot>();
                float v = b != null ? b.p.aggression + b.p.cunning + b.p.nerve - b.p.loyalty * 0.5f : 0f;
                if (v > bs) { bs = v; best = m; }
            }
            leaders[s] = best;
        }

        void BuildNavMesh()
        {
            NavMesh.RemoveAllNavMeshData();
            var sources = new List<NavMeshBuildSource>();
            float half = MazeLayout.Size * MazeLayout.Cell * 0.5f + 2f;
            var bounds = new Bounds(new Vector3(0, MazeLayout.Levels * MazeLayout.LevelHeight * 0.5f, 0), new Vector3(half * 2f, MazeLayout.Levels * MazeLayout.LevelHeight + 2f, half * 2f));
            NavMeshBuilder.CollectSources(bounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, new List<NavMeshBuildMarkup>(), sources);
            sources.RemoveAll(s => s.component != null && (s.component.GetComponentInParent<Soldier>() != null || s.component.GetComponentInParent<KeyItem>() != null));
            var settings = NavMesh.GetSettingsByID(0);
            settings.agentRadius = 0.4f;
            settings.agentHeight = 1.8f;
            settings.agentClimb = 0.35f;
            settings.agentSlope = 40f;
            var data = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            NavMesh.AddNavMeshData(data);
            var tri = NavMesh.CalculateTriangulation();
            Log($"navmesh: {sources.Count} colliders, {tri.indices.Length / 3} triangles");
        }

        // ------------------------------------------------------------------ queries for bots and the HUD

        public static int LevelOf(float y) => Mathf.Clamp(Mathf.FloorToInt((y + 1.2f) / MazeLayout.LevelHeight), 0, MazeLayout.Levels - 1);

        /// Lights on everywhere (Sudip: darkness is boring and hard): an even light from all sides plus a soft
        /// light from above with no shadows, so it reaches every room on every level. The lamps and the red
        /// emergency lights still glow on top. Used by the game and by the build machine's pictures.
        public static void LightsOn()
        {
            var sh = new SphericalHarmonicsL2();
            sh.AddAmbientLight(new Color(0.5f, 0.51f, 0.5f));
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = sh;
            RenderSettings.ambientIntensity = 1f;
            var go = GameObject.Find("Bunker fill light");
            if (go == null) go = new GameObject("Bunker fill light");
            var li = go.GetComponent<Light>();
            if (li == null) li = go.AddComponent<Light>();
            li.type = LightType.Directional;
            li.color = new Color(1f, 0.97f, 0.9f);
            li.intensity = 0.75f;
            li.shadows = LightShadows.None;
            go.transform.rotation = Quaternion.Euler(55f, 35f, 0f);
        }

        public float LightAt(Vector3 p)
        {
            if (cellLight == null) return 0f;
            var c = MazeLayout.CellAt(p.x, p.y, p.z);
            return cellLight[c.Index];
        }

        public bool LevelFlooding(int l) => WaterY > l * MazeLayout.LevelHeight + 0.3f;

        public float WaterDepthAt(Vector3 feet) => WaterY - feet.y;

        public IEnumerable<Soldier> Squadmates(Soldier s)
        {
            foreach (var m in squads[s.team]) if (m != s && !m.Dead) yield return m;
        }

        public Soldier LeaderOf(Soldier s)
        {
            var l = leaders[s.team];
            if (l == null || l.Dead) { PickLeader(s.team); l = leaders[s.team]; }
            return l;
        }

        public Soldier SpectateTarget(Soldier me)
        {
            foreach (var m in squads[me.team]) if (!m.Dead) return m;
            foreach (var s in Game.I.soldiers) if (!s.Dead) return s;
            return me;
        }

        public int AliveIn(int s)
        {
            int n = 0;
            foreach (var m in squads[s]) if (!m.Dead) n++;
            return n;
        }

        // ------------------------------------------------------------------ events

        public void Radio(Soldier who, string text)
        {
            if (simulation) { Log($"radio {who.callsign}: {text}"); return; }
            if (player == null || who.team != player.team) return;       // you only hear your own squad
            Game.I.AddFeed($"<color={SquadHex[who.team]}>{who.callsign}:</color> {text}", 5f);
        }

        public void KeyTaken(Soldier s)
        {
            KeyAlertLevel = LevelOf(s.transform.position.y);
            Show($"{SquadNames[s.team]} SQUAD HAS THE KEY  (level {KeyAlertLevel + 1})", 5f);
            Fx.I.Play2D(SoundSynth.Alert, 0.7f);
            SoundBus.Emit(s.transform.position, 12f, SoundKind.KeyAlarm, s);
            foreach (var sol in Game.I.soldiers)
            {
                var b = sol.GetComponent<BunkerBot>();
                if (b != null && !sol.Dead) b.KeyAlert(s);
            }
            Log($"{MatchTime:0}s KEY taken by {s.callsign} ({SquadNames[s.team]})");
        }

        public void KeyDropped(Soldier was, Vector3 at)
        {
            Show($"THE KEY WAS DROPPED  (level {LevelOf(at.y) + 1})", 4f);
            Log($"{MatchTime:0}s key dropped by {was.callsign}");
        }

        public void DoorOpened(Soldier s)
        {
            if (phase == Phase.Over) return;
            winner = s.team;
            Log($"{MatchTime:0}s DOOR opened by {s.callsign} - {SquadNames[s.team]} escapes");
            End(player != null && s.team == player.team ? "YOUR SQUAD ESCAPED" : $"{SquadNames[s.team]} SQUAD ESCAPED",
                player != null && s.team == player.team ? "First out through the blast door." : "They got the key out before you.");
        }

        public void TrapSprung(Trap t, Soldier by)
        {
            Log($"{MatchTime:0}s trap {t.kind} sprung by {(by != null ? by.callsign : "?")} at {t.cell}");
        }

        public void MedkitUsed(Medkit m, Soldier s) => Log($"{MatchTime:0}s {s.callsign} used a medkit");

        /// Every death (called by Game.OnKill).
        public void OnDeath(Soldier victim, Soldier killer)
        {
            Log($"{MatchTime:0}s {victim.callsign} ({SquadNames[victim.team]}) killed by {(killer != null ? killer.callsign : victim.deathCause ?? "?")}" +
                (killer != null ? $" from {Vector3.Distance(killer.transform.position, victim.transform.position):0} m, {MazeLayout.CellAt(killer.transform.position.x, killer.transform.position.y, killer.transform.position.z)} -> {MazeLayout.CellAt(victim.transform.position.x, victim.transform.position.y, victim.transform.position.z)}" : ""));
            foreach (var m in squads[victim.team])
            {
                var b = m.GetComponent<BunkerBot>();
                if (b != null && !m.Dead) b.MateDown(victim, killer);
            }
            if (leaders[victim.team] == victim) PickLeader(victim.team);
            if (AliveIn(victim.team) == 0 && !outOrder.Contains(victim.team))
            {
                outOrder.Add(victim.team);
                Show($"{SquadNames[victim.team]} SQUAD ELIMINATED", 3f);
            }
            CheckEnd();
        }

        void CheckEnd()
        {
            if (phase != Phase.Playing) return;
            int alive = 0, last = -1;
            for (int s = 0; s < squads.Length; s++) if (AliveIn(s) > 0) { alive++; last = s; }
            if (alive <= 1)
            {
                winner = last;
                bool you = player != null && last == player.team;
                End(you ? "LAST SQUAD STANDING" : last >= 0 ? $"{SquadNames[last]} SQUAD WINS" : "NOBODY MADE IT", you ? "Every other squad is down." : "");
                return;
            }
            if (player != null && AliveIn(player.team) == 0)
            {
                int place = squads.Length - outOrder.IndexOf(player.team);
                End("YOUR SQUAD IS OUT", $"You placed #{place} of {squads.Length}.");
            }
        }

        void End(string title, string line)
        {
            if (phase == Phase.Over) return;
            phase = Phase.Over;
            resultTitle = title;
            resultLine = line;
            Log($"END at {MatchTime:0}s: {title}. {line}");
            if (simulation) DumpBrains();
        }

        void Show(string text, float seconds)
        {
            banner = text;
            bannerUntil = Time.time + seconds;
        }

        public void Log(string s)
        {
            log.AppendLine(s);
            Debug.Log("[Bunker] " + s);
        }

        void DumpBrains()
        {
            foreach (var s in Game.I.soldiers)
            {
                var b = s.GetComponent<BunkerBot>();
                if (b == null) continue;
                Log($"brain {b.Status} | rooms seen {b.map.VisitedCount()} | knows {b.map.Known() * 100f:0}% of the map | hp {s.health:0} | kills {s.kills}{(s.Dead ? " | DEAD" : "")}");
                if (!s.Dead) Log($"   body {s.callsign}: {b.Trace()}");
            }
        }

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (world == null) return;
            if (cam == null) cam = Camera.main;
            float dt = Time.deltaTime;
            switch (phase)
            {
                case Phase.Menu:
                    MenuCamera();
                    break;
                case Phase.Preview:
                    PreviewLeft -= dt;
                    if (PreviewLeft <= 0f)
                    {
                        phase = Phase.Playing;
                        Show("GO! FIND THE KEY. GET OUT.", 2.5f);
                        Log("match started");
                    }
                    break;
                case Phase.Playing:
                    MatchTime += dt;
                    Flood(dt);
                    if (MatchTime >= MatchSeconds) TimeUp();
                    if (simulation && Time.time > nextLog) { nextLog = Time.time + 30f; Log($"--- {MatchTime:0}s, water {WaterY:0.0} m"); DumpBrains(); }
                    break;
            }
            Water();
            Cull();
            Atmosphere(dt);
            SimulationEnd();
        }

        void Flood(float dt)
        {
            float t = MatchTime;
            float top = MazeLayout.Levels * MazeLayout.LevelHeight;
            if (t < FloodStart) WaterY = -0.8f;
            else if (t < HalfFlooded) WaterY = Mathf.Lerp(-0.8f, top * 0.5f, (t - FloodStart) / (HalfFlooded - FloodStart));
            else WaterY = Mathf.Lerp(top * 0.5f, 2f * MazeLayout.LevelHeight + 0.4f, (t - HalfFlooded) / (MatchSeconds - HalfFlooded));
            if (t >= FloodStart && t - dt < FloodStart) { Show("THE BUNKER IS FLOODING", 4f); Fx.I.Play2D(SoundSynth.Alarm, 0.5f); Log("flood started"); }
            foreach (var s in Game.I.soldiers)
            {
                if (s.Dead) continue;
                float depth = WaterY - s.transform.position.y;
                s.speedScale = depth > 0.1f ? Mathf.Lerp(1f, 0.5f, Mathf.Clamp01(depth / 1.3f)) : 1f;
                // ankle deep drains you slowly; out of your depth it's drowning
                if (depth > 0.15f) s.Hurt((depth > 1.5f ? 9f : depth > 0.6f ? 4.5f : 2f) * dt, "water");
            }
        }

        void TimeUp()
        {
            // the water's at the top: the squad with the most left standing (then the most health) wins
            int best = -1;
            float bs = -1f;
            for (int s = 0; s < squads.Length; s++)
            {
                float v = AliveIn(s) * 1000f;
                foreach (var m in squads[s]) if (!m.Dead) v += m.health;
                if (AliveIn(s) > 0 && v > bs) { bs = v; best = s; }
            }
            winner = best;
            bool you = player != null && best == player.team;
            End("TIME'S UP", best < 0 ? "Nobody made it out." : you ? "Your squad held on the longest. You win." : $"{SquadNames[best]} squad held on the longest.");
        }

        void Water()
        {
            world.water.position = new Vector3(0, WaterY, 0);
        }

        /// Only the lamps on the level you're on are lit (they'd shine through the floors otherwise), and only
        /// the levels next to yours are drawn.
        void Cull()
        {
            if (cam == null) return;
            int camLevel = LevelOf(cam.transform.position.y - 1f);
            if (player != null && !player.Dead) camLevel = LevelOf(player.transform.position.y);
            for (int l = 0; l < MazeLayout.Levels; l++)
            {
                bool lit = l == camLevel;
                foreach (var li in world.levelLights[l]) if (li != null) li.enabled = lit;
                if (camLevel != lastSoldierLevel)
                {
                    bool draw = Mathf.Abs(l - camLevel) <= 1;
                    foreach (var r in levelRenderers[l]) if (r != null) r.enabled = draw;
                }
            }
            lastSoldierLevel = camLevel;
            foreach (var s in Game.I.soldiers)
                if (s.torch != null) s.torch.enabled = s.torchOn && !s.Dead && LevelOf(s.transform.position.y) == camLevel;
            if (world.key != null) world.key.glow.enabled = LevelOf(world.key.transform.position.y) == camLevel;
        }

        void Atmosphere(float dt)
        {
            if (cam == null) return;
            bool under = cam.transform.position.y < WaterY;
            RenderSettings.fogColor = under ? new Color(0.03f, 0.08f, 0.07f) : fogColor;
            RenderSettings.fogDensity = under ? 0.35f : fogDensity;
            if (Time.time > nextDrip && drip != null)
            {
                nextDrip = Time.time + Random.Range(1.5f, 6f);
                drip.pitch = Random.Range(0.8f, 1.3f);
                drip.PlayOneShot(SoundSynth.Drip, Random.Range(0.05f, 0.2f));
            }
        }

        float menuT, simStarted, overAt = -1f;

        /// Test matches on the build machine: quit when the match is over (or after 12 real minutes).
        void SimulationEnd()
        {
            if (!simulation) return;
            if (phase == Phase.Over && overAt < 0f) overAt = Time.unscaledTime;
            bool done = (overAt > 0f && Time.unscaledTime - overAt > 2f) || Time.unscaledTime - simStarted > 720f;
            if (!done) return;
            if (phase != Phase.Over) { Log("simulation stopped (out of time)"); DumpBrains(); }
            Log("SIMULATION DONE");
            Application.Quit(0);
        }

        void MenuCamera()
        {
            if (cam == null) return;
            // drift slowly through a lit room of the bottom level
            menuT += Time.deltaTime;
            var c = new CellId(0, 3, 3);
            foreach (var lamp in layout.lamps) if (lamp.kind == 1 && lamp.cell.l == 0) { c = lamp.cell; break; }
            Vector3 centre = BunkerWorld.Centre(c);
            Vector3 eye = centre + new Vector3(Mathf.Sin(menuT * 0.12f) * 3f, 1.7f, -3.5f + Mathf.Cos(menuT * 0.1f));
            cam.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(centre + new Vector3(Mathf.Sin(menuT * 0.07f) * 4f, 1.2f, 5f) - eye));
            cam.fieldOfView = 62f;
        }

        public string LogText => log.ToString();

        // ------------------------------------------------------------------ HUD text

        /// Top of the screen: the clock, each squad's soldiers left, and the water.
        public string ScoreLine()
        {
            var sb = new StringBuilder();
            float left = phase == Phase.Preview ? MatchSeconds : Mathf.Max(0f, MatchSeconds - MatchTime);
            sb.Append($"{(int)left / 60}:{(int)left % 60:00}    ");
            for (int s = 0; s < squads.Length; s++)
            {
                int a = AliveIn(s);
                sb.Append($"<color={SquadHex[s]}>{(player != null && s == player.team ? "YOU " : "")}{a}</color>  ");
            }
            if (MatchTime >= FloodStart) sb.Append("   <color=#6fd0e0>WATER RISING</color>");
            else if (phase == Phase.Playing && MatchTime > FloodStart - 30f) sb.Append($"   <color=#6fd0e0>flood in {Mathf.CeilToInt(FloodStart - MatchTime)}</color>");
            return sb.ToString();
        }

        /// Middle of the screen: the countdown, alerts, or what happened to you.
        public string CenterLine(Soldier me)
        {
            if (phase == Phase.Preview) return "";
            if (phase == Phase.Over) return "";
            if (me != null && me.Dead)
            {
                var t = SpectateTarget(me);
                return $"YOU WERE KILLED\n<size=30>watching {t.callsign}</size>";
            }
            if (Time.time < bannerUntil) return banner;
            var key = world.key;
            if (me != null && key != null && key.prying == me && key.progress > 0f)
                return $"<size=34><color=#ffd070>PRYING THE KEY LOOSE {Mathf.RoundToInt(key.progress * 100f)}%</color></size>";
            if (me != null && me.HasKey)
            {
                var door = world.door;
                string at = door.progress > 0f ? $"UNLOCKING {Mathf.RoundToInt(door.progress * 100f)}%" : "YOU HAVE THE KEY: get to the blast door";
                return $"<size=34><color=#ffd070>{at}</color></size>";
            }
            if (me != null && WaterDepthAt(me.transform.position) > 0.15f) return "<size=32><color=#6fd0e0>GET OUT OF THE WATER</color></size>";
            if (me != null && Time.time < me.inGasUntil) return "<size=32><color=#a0e060>GAS!</color></size>";
            return "";
        }
    }
}
