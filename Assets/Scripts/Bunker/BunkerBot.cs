using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace Bunker
{
    /// A bot's brain for the bunker. Three parts, all its own:
    ///  - senses: it sees only what light lets it see (torches, lamps, muzzle flashes, very close shapes)
    ///    and hears with its own ears (footsteps, shots, doors, traps), through floors less;
    ///  - memory: its own belief of the map (from the 10-second preview, fading, corrected by walking it),
    ///    where it last saw or heard each enemy, traps and medkits it noticed, who hurt it, where friends died;
    ///  - decisions: every half second it scores what it could do (explore, go for the key, escape, hunt the
    ///    key carrier, ambush, investigate, regroup, retreat, heal, get above the water) with weights from
    ///    its personality, its mood and what it remembers, and keeps doing what wins.
    /// It runs entirely on the phone: no network, no online AI.
    [RequireComponent(typeof(Soldier))]
    public class BunkerBot : MonoBehaviour
    {
        public Personality p;
        public MapBelief map;
        public string thought = "";
        public float knownMap;      // how much of the layout it holds in its head, refreshed every couple of seconds
        float knownAt;
        public Goal goal = Goal.Wait;

        public enum Goal { Wait, Explore, GetKey, Escape, Escort, HuntKey, Ambush, Investigate, Regroup, Retreat, Heal, FleeWater, Fight }

        Soldier me;
        BunkerMatch match;
        CellId cell;
        bool hasCell;

        // ---- memory of other soldiers, sounds and things ----
        sealed class Contact
        {
            public Soldier who;
            public Vector3 pos;
            public float seenAt = -100f, heardAt = -100f, awareness;
            public bool visible;
            public float lastVisibility;
        }
        readonly Dictionary<Soldier, Contact> contacts = new Dictionary<Soldier, Contact>();
        struct Heard { public Vector3 pos; public float time; public SoundKind kind; public bool friend; }
        readonly List<Heard> heard = new List<Heard>();
        readonly HashSet<Trap> knownTraps = new HashSet<Trap>();
        readonly HashSet<Medkit> knownMedkits = new HashSet<Medkit>();
        readonly HashSet<GunCase> knownGuns = new HashSet<GunCase>();
        readonly Dictionary<Soldier, float> grudge = new Dictionary<Soldier, float>();
        Vector3 keySeenAt;
        bool keySeen;
        int soundCursor;
        float mood;                 // drifts slowly: a bot is braver some minutes than others
        float lastCallout = -100f;

        // ---- what it's doing ----
        float goalSince, nextThink, nextLook, ambushUntil;
        Vector3 dest;
        bool hasDest;
        Vector3 ambushFace;
        List<CellId> route = new List<CellId>();
        CellId routeGoal;
        float routeAt = -100f;
        NavMeshPath nav;
        int corner;
        Vector3 navGoal;
        float navAt = -100f;
        Vector3 lastPos;
        float stuckFor;

        // ---- fighting ----
        Soldier target;
        float burstUntil, burstPause, strafeFlip, crouchUntil, lastGrenade = -100f, sprayUntil;
        float strafe = 1f;
        Vector2 aimError;
        Vector3 lookAt;
        bool lookSet;

        static int liveBots;

        public Soldier Me => me;
        public bool HasTarget => target != null;

        CellId home;

        public void Init(Personality personality, MapBelief belief, BunkerMatch m, CellId start)
        {
            home = start;
            p = personality;
            map = belief;
            match = m;
            mood = Random.Range(-0.1f, 0.1f);
        }

        void Start()
        {
            me = GetComponent<Soldier>();
            nav = new NavMeshPath();
            lastPos = transform.position;
            soundCursor = SoundBus.Latest;
            nextThink = Time.time + Random.Range(0f, 0.5f);
        }

        // ================================================================== every frame

        void Update()
        {
            if (match == null || me == null) return;
            if (me.Dead) { target = null; me.wantFire = false; return; }
            if (!match.Running)
            {
                me.moveInput = Vector2.zero;
                me.wantFire = me.wantAim = me.wantSprint = false;
                return;
            }
            float dt = Time.deltaTime;
            map.Fade(dt, p.memory);
            mood = Mathf.Clamp(mood + Random.Range(-0.02f, 0.02f) * dt, -0.15f, 0.15f);

            TrackRoom();
            Listen();
            See(dt);

            if (Time.time >= nextThink)
            {
                nextThink = Time.time + Mathf.Lerp(0.7f, 0.25f, p.reaction) + Random.Range(0f, 0.1f);
                Think();
            }
            Torch();
            if (target != null && !target.Dead && Fighting()) Fight(dt);
            else Travel(dt);
        }

        // ================================================================== senses

        void TrackRoom()
        {
            var pos = transform.position;
            var c = MazeLayout.CellAt(pos.x, pos.y, pos.z);
            if (hasCell && c == cell) return;
            bool first = !hasCell;
            hasCell = true;
            var was = cell;
            cell = c;
            map.Observe(c, Time.time);
            routeAt = -100f;    // a new room: look at the plan again
            foreach (var mk in match.world.medkits)
                if (!mk.used && MazeLayout.CellAt(mk.transform.position.x, mk.transform.position.y, mk.transform.position.z) == c && knownMedkits.Add(mk) && me.health < 70f)
                    Say($"A medkit here. Good to know.");
            foreach (var gc in match.world.guns)
                if (gc.cell == c && knownGuns.Add(gc) && Prefers(gc.kind) && !Prefers(me.gunKind)) Say($"A {Soldier.Stats(gc.kind).name} in that case. Mine.");
            if (!first && c.l != was.l && Random.value < p.chatter * 0.5f)
                Callout(c.l > was.l ? $"Going up to level {c.l + 1}." : $"Down to level {c.l + 1}.");
        }

        void Listen()
        {
            soundCursor = SoundBus.Since(soundCursor, e =>
            {
                if (e.source == me) return;
                float ear = e.radius * (0.55f + 0.8f * p.hearing);
                Vector3 d = e.pos - transform.position;
                if (Mathf.Abs(d.y) > 2.2f) ear *= 0.35f;          // through a floor
                if (d.magnitude > ear) return;
                bool friend = e.source != null && e.source.team == me.team;
                // where it came from: less sure the further and fainter it was
                float err = d.magnitude / ear * 4f;
                var guess = e.pos + new Vector3(Random.Range(-err, err), 0, Random.Range(-err, err));
                heard.Add(new Heard { pos = guess, time = Time.time, kind = e.kind, friend = friend });
                if (heard.Count > 24) heard.RemoveAt(0);
                if (!friend && e.source != null && !e.source.Dead)
                {
                    var c = ContactFor(e.source);
                    c.heardAt = Time.time;
                    if (Time.time - c.seenAt > 1f) c.pos = guess;
                }
                if (e.kind == SoundKind.Door && !friend) Say("That's the blast door! Someone's getting out!");
                else if (e.kind == SoundKind.Trap && Random.value < 0.6f)
                {
                    foreach (var t in match.world.traps)
                        if (t.sprung && (t.centre - e.pos).sqrMagnitude < 9f) knownTraps.Add(t);
                }
            });
        }

        Contact ContactFor(Soldier s)
        {
            if (!contacts.TryGetValue(s, out var c)) { c = new Contact { who = s, pos = s.transform.position }; contacts[s] = c; }
            return c;
        }

        float seeTimer, trapTimer;

        void See(float dt)
        {
            seeTimer -= dt;
            if (seeTimer > 0f) return;
            float step = 0.15f;
            seeTimer = step;
            Vector3 eye = me.Eye;
            Vector3 look = Quaternion.Euler(-me.aimPitch, me.aimYaw, 0) * Vector3.forward;
            bool inGas = Time.time < me.inGasUntil;
            foreach (var e in Game.I.soldiers)
            {
                if (e == me || e.Dead || e.team == me.team) continue;
                var c = ContactFor(e);
                float v = Visibility(e, eye, look, inGas);
                c.lastVisibility = v;
                c.visible = false;
                if (v > 0f)
                {
                    // noticing takes time: quicker for sharp bots and for brightly lit enemies
                    c.awareness = Mathf.Min(1.5f, c.awareness + v * step * Mathf.Lerp(1.4f, 5f, p.reaction) * (1f + mood));
                    if (c.awareness > 0.35f) c.pos = e.transform.position;
                    if (c.awareness >= 1f)
                    {
                        c.visible = true;
                        if (Time.time - c.seenAt > 4f) OnSpotted(e, c);
                        c.seenAt = Time.time;
                        c.pos = e.transform.position;
                    }
                }
                else c.awareness = Mathf.Max(0f, c.awareness - step * 0.35f);
            }
            // the key glows: anyone who looks its way sees it
            var key = match.world.key;
            if (key != null && key.Loose && !keySeen)
            {
                Vector3 kp = key.transform.position;
                Vector3 d = kp - eye;
                if (d.magnitude < 22f && Vector3.Angle(look, d) < 70f && !Physics.Linecast(eye, kp, out _, ~0, QueryTriggerInteraction.Ignore))
                {
                    keySeen = true;
                    keySeenAt = kp;
                    var kc = MazeLayout.CellAt(kp.x, kp.y, kp.z);
                    map.keyGuess = kc;
                    map.keyConf = 1f;
                    Say(p.greed > 0.6f ? "THE KEY. It's mine." : "There's the key.");
                    Callout("Key spotted, " + Where(kp) + ".");
                }
            }
            trapTimer -= step;
            if (trapTimer <= 0f)
            {
                trapTimer = 0.5f;
                NoticeTraps(eye, look);
            }
        }

        float Visibility(Soldier e, Vector3 eye, Vector3 look, bool inGas)
        {
            Vector3 at = e.transform.position + Vector3.up * Mathf.Max(0.4f, e.EyeHeight - 0.3f);
            Vector3 d = at - eye;
            float dist = d.magnitude;
            if (dist > 45f) return 0f;
            float ang = Vector3.Angle(look, d);
            if (ang > (dist < 4f ? 150f : 68f)) return 0f;
            if (Physics.Linecast(eye, at, out var hit, ~0, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<Soldier>() != e) return 0f;
            float light = 0f;
            if (e.torchOn) light = 1f;                                                   // a lit torch gives you away
            if (Time.time - e.LastShotTime < 0.4f) light = 1f;                             // so does a muzzle flash
            if (me.torchOn && ang < 26f && dist < 24f) light = Mathf.Max(light, 0.95f);   // caught in my beam
            light = Mathf.Max(light, match.LightAt(e.transform.position));
            if (dist < 3.5f) light = Mathf.Max(light, 0.75f);
            if (inGas || Time.time < e.inGasUntil) light *= 0.4f;
            float range = Mathf.Lerp(1f, 0.25f, dist / 45f);
            float centre = ang < 25f ? 1f : 0.55f;
            if (e.Crouched || e.Prone) centre *= 0.75f;
            return light * range * centre;
        }

        void OnSpotted(Soldier e, Contact c)
        {
            string what = e.HasKey ? "the key carrier" : e.callsign;
            if (p.aggression > 0.7f) Say($"Got eyes on {what}. Engaging.");
            else if (p.caution > 0.7f) Say($"Contact! {what}... careful now.");
            else Say($"Enemy: {what}.");
            Callout($"Contact, {Where(e.transform.position)}{(e.HasKey ? ", they've got the key!" : ".")}");
            // tell the squad (those who listen)
            foreach (var mate in match.Squadmates(me))
            {
                var bb = mate.GetComponent<BunkerBot>();
                if (bb != null && Random.value < 0.4f + p.chatter * 0.6f) bb.HearCallout(e, e.transform.position);
            }
        }

        /// A squadmate called out an enemy.
        public void HearCallout(Soldier enemy, Vector3 at)
        {
            var c = ContactFor(enemy);
            if (Time.time - c.seenAt > 2f) { c.pos = at; c.heardAt = Time.time; }
        }

        void NoticeTraps(Vector3 eye, Vector3 look)
        {
            foreach (var t in match.world.traps)
            {
                if (knownTraps.Contains(t)) continue;
                Vector3 d = t.centre + Vector3.up * (t.kind == TrapKind.Ceiling ? 3.5f : 0.2f) - eye;
                if (d.magnitude > (t.kind == TrapKind.Gas ? 14f : 9f)) continue;
                bool lit = t.kind == TrapKind.Gas || match.LightAt(t.centre) > 0.3f || (me.torchOn && Vector3.Angle(look, d) < 30f);
                if (!lit || Physics.Linecast(eye, eye + d * 0.95f, out _, ~0, QueryTriggerInteraction.Ignore)) continue;
                float chance = t.kind == TrapKind.Gas ? 1f : 0.12f + p.caution * 0.35f + p.curiosity * 0.1f + p.reaction * 0.1f;
                if (Random.value > chance) continue;
                knownTraps.Add(t);
                map.danger[t.cell.Index] += t.kind == TrapKind.Gas ? 6f : 1.5f + p.caution * 2f;
                string say = t.kind switch
                {
                    TrapKind.Hatch => "Loose bolts on that hatch. Not stepping there.",
                    TrapKind.Ceiling => "That ceiling's cracked. Don't stand under it.",
                    TrapKind.Gas => "Gas. Going round.",
                    _ => "Tripwire across that doorway. Step over slow.",
                };
                Say(say);
                Callout(t.kind == TrapKind.Tripwire ? "Watch it, tripwire." : t.kind == TrapKind.Gas ? "Gas leak here." : "Trap here, careful.");
            }
        }

        // ================================================================== decisions

        void Think()
        {
            if (Time.time - knownAt > 2f) { knownAt = Time.time; knownMap = map.Known(); }
            // pick the enemy to deal with: someone visible, the key carrier first, then whoever hurt me, then the closest
            target = null;
            float best = -1f;
            foreach (var c in contacts.Values)
            {
                if (c.who.Dead || Time.time - c.seenAt > 1.2f) continue;
                float d = Vector3.Distance(c.pos, transform.position);
                float s = 50f - d;
                if (c.who.HasKey) s += 30f * (0.5f + p.greed);
                if (grudge.TryGetValue(c.who, out var g)) s += g * p.vengeance * 0.5f;
                if (c.visible) s += 20f;
                if (s > best) { best = s; target = c.who; }
            }
            if (target != null && (me.ammo == 0 || (me.ammo < 10 && !contacts[target].visible && Random.value < 0.5f))) me.Reload();
            else if (target == null && me.ammo < me.Mag * (0.4f + p.discipline * 0.5f)) me.Reload();

            // was I just hurt? remember who
            if (Time.time - me.lastHitTime < 0.6f && me.lastAttacker != null)
            {
                grudge.TryGetValue(me.lastAttacker, out var g);
                grudge[me.lastAttacker] = g + 25f;
                var c = ContactFor(me.lastAttacker);
                if (Time.time - c.seenAt > 0.5f) { c.pos = me.lastHitFrom; c.heardAt = Time.time; c.awareness = Mathf.Max(c.awareness, 0.8f); }
            }

            var scores = new Dictionary<Goal, float>();
            float hp = me.health / 100f;
            var keyItem = match.world.key;
            Soldier holder = keyItem != null ? keyItem.holder : null;
            bool iHaveKey = holder == me;
            bool mateHasKey = holder != null && holder != me && holder.team == me.team;
            bool enemyHasKey = holder != null && holder.team != me.team;
            float threat = Threat(out var nearest, out float nearestDist);
            float time = match.MatchTime;

            scores[Goal.Explore] = 0.3f + p.curiosity * 0.35f;
            if (holder == null) scores[Goal.GetKey] = p.greed * 0.8f + (keySeen ? 0.35f : 0f) + Mathf.Clamp01((time - 60f) / 180f) * 0.3f - p.caution * 0.15f;
            if (iHaveKey) scores[Goal.Escape] = 2.0f + (1f - p.aggression) * 0.3f;
            if (mateHasKey) scores[Goal.Escort] = 0.6f + p.loyalty * 0.8f;
            if (enemyHasKey) scores[Goal.HuntKey] = 0.6f + p.greed * 0.5f + p.aggression * 0.3f + p.cunning * 0.2f;
            if (target == null)
            {
                Heard? h = LatestHeard(12f, out _);
                if (h.HasValue && !h.Value.friend && (h.Value.kind == SoundKind.Gunshot || h.Value.kind == SoundKind.Explosion || h.Value.kind == SoundKind.Step || h.Value.kind == SoundKind.Splash))
                    scores[Goal.Investigate] = 0.25f + p.curiosity * 0.35f + p.aggression * 0.4f - p.caution * 0.35f;
                if (h.HasValue && h.Value.friend && h.Value.kind == SoundKind.Gunshot)
                    scores[Goal.Regroup] = 0.4f + p.loyalty * 0.7f;     // a squadmate is in a fight: help
            }
            var lead = match.LeaderOf(me);
            if (lead != null && lead != me)
            {
                float far = Vector3.Distance(lead.transform.position, transform.position);
                float r = Mathf.Clamp01((far - 7f) / 15f);
                scores.TryGetValue(Goal.Regroup, out var cur);
                scores[Goal.Regroup] = Mathf.Max(cur, p.loyalty * (0.35f + r) * (lead.isPlayer ? 1.25f : 1f));
            }
            // your order to your squad: "follow me" weighs on them (some listen more than others)
            if (match.squadFollow && match.player != null && !match.player.Dead && me.team == match.player.team)
            {
                float far = Vector3.Distance(match.player.transform.position, transform.position);
                scores.TryGetValue(Goal.Regroup, out var rg);
                scores[Goal.Regroup] = Mathf.Max(rg, 0.5f + p.loyalty * 0.6f + Mathf.Clamp01((far - 5f) / 10f) * 0.6f);
            }
            if (p.patience > 0.45f && threat > 0.1f && target == null)
                scores[Goal.Ambush] = p.patience * 0.6f + p.cunning * 0.25f + p.discipline * 0.1f - p.curiosity * 0.2f;
            // the opening minute: the patient ones hold their start room and listen before moving
            if (time < 50f && p.patience > 0.7f && p.curiosity < 0.5f && !keySeen)
                scores[Goal.Ambush] = Mathf.Max(scores.TryGetValue(Goal.Ambush, out var a1) ? a1 : 0f, 0.55f + p.patience * 0.3f);
            if (enemyHasKey && p.cunning > 0.5f && map.exitConf > 0.5f)
                scores[Goal.Ambush] = Mathf.Max(scores.TryGetValue(Goal.Ambush, out var a0) ? a0 : 0f, 0.7f + p.cunning * 0.6f);
            if (hp < 0.45f && (threat > 0.2f || target != null))
                scores[Goal.Retreat] = (1f - hp) * (p.caution * 1.1f + (1f - p.nerve) * 0.6f);
            if (hp < 0.65f && KnownMedkit(out _))
                scores[Goal.Heal] = (1f - hp) * (0.6f + p.caution * 0.5f);
            float flood = FloodWorry();
            if (flood > 0f) scores[Goal.FleeWater] = flood * (1.1f + (1f - p.nerve) * 0.6f);

            // stick with what it's doing (patient bots more), plus today's mood
            if (scores.ContainsKey(goal)) scores[goal] += 0.12f + p.patience * 0.15f;
            Goal pick = Goal.Explore;
            float top = float.MinValue;
            foreach (var kv in scores)
            {
                float v = kv.Value + Random.Range(-0.04f, 0.04f) + (kv.Key == Goal.Investigate || kv.Key == Goal.HuntKey ? mood : 0f);
                if (v > top) { top = v; pick = kv.Key; }
            }
            if (goal == Goal.Ambush && pick == Goal.Ambush && Time.time > ambushUntil) pick = Goal.Explore;   // waited long enough
            if (pick != goal) SetGoal(pick, holder, nearest);
            else Refresh(holder, nearest);
            // a passing thought fades back to what it's doing
            if (Time.time - thoughtAt > 9f && target == null && goalThought.Length > 0) thought = goalThought;
        }

        float Threat(out Soldier nearest, out float nearestDist)
        {
            float t = 0f;
            nearest = null;
            nearestDist = 1e9f;
            foreach (var c in contacts.Values)
            {
                if (c.who.Dead) continue;
                float age = Time.time - Mathf.Max(c.seenAt, c.heardAt);
                if (age > 25f) continue;
                float d = Vector3.Distance(c.pos, transform.position);
                t += Mathf.Clamp01(1f - d / 35f) * Mathf.Clamp01(1f - age / 25f);
                if (d < nearestDist) { nearestDist = d; nearest = c.who; }
            }
            return t;
        }

        Heard? LatestHeard(float maxAge, out float age)
        {
            age = 0f;
            for (int i = heard.Count - 1; i >= 0; i--)
            {
                if (Time.time - heard[i].time > maxAge) break;
                if (heard[i].kind == SoundKind.Reload) continue;
                age = Time.time - heard[i].time;
                return heard[i];
            }
            return null;
        }

        bool KnownMedkit(out Medkit best)
        {
            best = null;
            float bd = 1e9f;
            foreach (var m in knownMedkits)
            {
                if (m.used) continue;
                float d = Vector3.Distance(m.transform.position, transform.position);
                if (d < bd) { bd = d; best = m; }
            }
            return best != null;
        }

        /// How worried it is about the water: none until it starts rising; then it grows on the lower levels.
        float FloodWorry()
        {
            float wy = match.WaterY;
            float floor = cell.l * MazeLayout.LevelHeight;
            if (cell.l >= MazeLayout.Levels - 1) return 0f;
            float rising = match.WaterRising ? 1f : 0f;
            // everyone was told the flood starts at minute 4: careful bots on the bottom level head up early
            if (!match.WaterRising && cell.l == 0 && match.MatchTime > BunkerMatch.FloodStart - 50f)
                return 0.25f + p.caution * 0.3f + (1f - p.nerve) * 0.2f;
            float gap = floor + 1.2f - wy;         // how far below knee height the water is
            if (gap > 4f || (rising == 0f && gap > 0f)) return 0f;
            return Mathf.Clamp01(1f - gap / 4f) * (0.6f + rising * 0.4f);
        }

        void SetGoal(Goal g, Soldier holder, Soldier nearest)
        {
            goal = g;
            goalSince = Time.time;
            hasDest = false;
            routeAt = -100f;
            switch (g)
            {
                case Goal.Explore:
                    Say(p.aggression > 0.7f ? "Quiet down here. Let's go find someone." : p.curiosity > 0.7f ? "Rooms I haven't seen yet. Let's look." : p.caution > 0.7f ? "Slow. Check every doorway." : "Keep moving.");
                    break;
                case Goal.GetKey:
                    Say(keySeen ? "Going for the key." : p.greed > 0.7f ? "The key's somewhere on level 2. I want it." : "Let's look for the key on level 2.");
                    break;
                case Goal.Escape:
                    Say(map.exitConf > 0.6f ? "I've got the key. Straight to the blast door." : "I've got the key... the door was up top, on the edge. I think.");
                    Callout("I have the key! Heading for the door.");
                    break;
                case Goal.Escort:
                    Say(p.loyalty > 0.7f ? $"{holder.callsign} has the key. I've got your back." : $"Stick with {holder.callsign}.");
                    break;
                case Goal.HuntKey:
                    Say(p.cunning > 0.6f && map.exitConf > 0.5f ? "They'll have to bring the key to the door." : $"{holder.callsign} has the key. Hunt them down.");
                    break;
                case Goal.Ambush:
                    ambushUntil = Time.time + 12f + p.patience * 40f;
                    Say(p.discipline > 0.6f ? "Quiet now. Let them walk into me." : "I'll wait here.");
                    break;
                case Goal.Investigate:
                    Say(p.aggression > 0.6f ? "Shots. That's where the fight is." : "Heard something. Checking it out.");
                    break;
                case Goal.Regroup:
                    var lead = match.LeaderOf(me);
                    Say(lead != null && lead.isPlayer ? "Right behind you, boss." : "Back to the squad.");
                    break;
                case Goal.Retreat:
                    Say(p.nerve < 0.4f ? "I'm hit bad... get out, get out!" : "Hurt. Falling back.");
                    Callout("I'm hit, falling back.");
                    break;
                case Goal.Heal:
                    Say("Need that medkit.");
                    break;
                case Goal.FleeWater:
                    Say(p.nerve < 0.4f ? "The water's coming up! Up, up!" : "Water's rising. Time to go up a level.");
                    break;
            }
            goalThought = thought;
            Refresh(holder, nearest);
        }

        /// Where to go for the current goal (called every think).
        void Refresh(Soldier holder, Soldier nearest)
        {
            switch (goal)
            {
                case Goal.Explore:
                    if (!Prefers(me.gunKind))
                        foreach (var gc in knownGuns)
                            if (Prefers(gc.kind) && Vector3.Distance(gc.transform.position, transform.position) < 25f) { Dest(gc.transform.position); return; }
                    if (!hasDest || Arrived(4f)) PickFrontier(-1);
                    break;
                case Goal.GetKey:
                    if (keySeen && match.world.key.Loose) Dest(match.world.key.transform.position);
                    else if (!hasDest || Arrived(3f))
                    {
                        if (cell == map.keyGuess && !keySeen) { map.keyConf = 0f; NextKeyGuess(); }
                        Dest(BunkerWorld.Centre(map.keyGuess));
                    }
                    break;
                case Goal.Escape:
                    if (cell == match.layout.exitCell) Dest(match.world.door.inside);
                    else if (map.exitConf > 0.2f) Dest(BunkerWorld.Centre(map.exitGuess));
                    else if (!hasDest || Arrived(4f)) PickFrontier(MazeLayout.Levels - 1);
                    break;
                case Goal.Escort:
                    if (holder != null) Dest(holder.transform.position - holder.transform.forward * 3f + holder.transform.right * (p.handed * 1.5f));
                    break;
                case Goal.HuntKey:
                    if (holder == null) break;
                    var hc = contacts.TryGetValue(holder, out var c) ? c : null;
                    if (hc != null && Time.time - Mathf.Max(hc.seenAt, hc.heardAt) < 15f) Dest(hc.pos);
                    else if (map.exitConf > 0.3f) Dest(BunkerWorld.Centre(map.exitGuess));
                    else if (!hasDest || Arrived(4f)) PickFrontier(match.KeyAlertLevel);
                    break;
                case Goal.Ambush:
                    if (!hasDest) PickAmbushSpot(holder);
                    break;
                case Goal.Investigate:
                    var h = LatestHeard(12f, out _);
                    if (h.HasValue) Dest(h.Value.pos);
                    break;
                case Goal.Regroup:
                    var lead = match.LeaderOf(me);
                    if (lead != null && lead != me) Dest(lead.transform.position - lead.transform.forward * 2.5f + lead.transform.right * (p.handed * 2f));
                    else
                    {
                        var fh = LatestHeard(12f, out _);
                        if (fh.HasValue) Dest(fh.Value.pos);
                    }
                    break;
                case Goal.Retreat:
                    if (KnownMedkit(out var mk)) Dest(mk.transform.position);
                    else if (nearest != null && (!hasDest || Arrived(3f))) RetreatFrom(contacts[nearest].pos);
                    break;
                case Goal.Heal:
                    if (KnownMedkit(out var m2)) Dest(m2.transform.position);
                    break;
                case Goal.FleeWater:
                    if (!hasDest || Arrived(3f) || (dest.y < cell.l * MazeLayout.LevelHeight + 2f && routeGoal.l <= cell.l)) PickUpstairs();
                    break;
            }
        }

        void Dest(Vector3 at)
        {
            dest = at;
            hasDest = true;
        }

        bool Arrived(float r)
        {
            Vector3 d = dest - transform.position;
            return Mathf.Abs(d.y) < 2f && new Vector2(d.x, d.z).magnitude < r;
        }

        void NextKeyGuess()
        {
            // search level 2, closest rooms it hasn't been in first
            var costs = Costs();
            var dist = map.Search(cell, costs, out _);
            float best = float.MaxValue;
            var pick = map.keyGuess;
            for (int x = 0; x < MazeLayout.Size; x++)
                for (int y = 0; y < MazeLayout.Size; y++)
                {
                    var c = new CellId(1, x, y);
                    if (map.Visited(c)) continue;
                    float d = dist[c.Index] + Random.Range(0f, 1f);
                    if (d < best) { best = d; pick = c; }
                }
            if (best == float.MaxValue) pick = new CellId(1, Random.Range(1, 6), Random.Range(1, 6));
            map.keyGuess = pick;
            map.keyConf = 0.3f;
        }

        void PickFrontier(int level)
        {
            var dist = map.Search(cell, Costs(), out _);
            float best = float.MaxValue;
            CellId pick = cell;
            int n = MazeLayout.Levels * MazeLayout.Size * MazeLayout.Size;
            for (int i = 0; i < n; i++)
            {
                if (dist[i] == float.MaxValue || i == cell.Index) continue;
                var c = MapBelief.FromIndex(i);
                if (level >= 0 && c.l != level) continue;
                if (level == MazeLayout.Levels - 1 && c.x != 0 && c.y != 0 && c.x != MazeLayout.Size - 1 && c.y != MazeLayout.Size - 1) continue;   // the exit is on an outer wall
                float seen = map.visitedAt[i];
                float s = dist[i];
                if (seen >= 0f) s += 8f + 20f * Mathf.Clamp01(1f - (Time.time - seen) / 120f);
                // a hand it favours at junctions, and a pull towards the middle for those who want the key
                Vector3 to = BunkerWorld.Centre(c) - transform.position;
                float side = Vector3.Dot(Vector3.Cross(Vector3.up, transform.forward), to.normalized);
                s -= side * p.handed * 0.8f;
                s += Mathf.Abs(c.x - 3) * 0.2f * p.greed + Random.Range(0f, 2f) * (1f - p.patience);
                if (match.LevelFlooding(c.l)) s += 15f;
                // early on, squads search their own corner of the bunker before heading out (the curious and greedy less so)
                float early = Mathf.Clamp01(1f - match.MatchTime / 120f) * (1.2f - p.curiosity * 0.5f - p.greed * 0.4f);
                s += (Mathf.Abs(c.x - home.x) + Mathf.Abs(c.y - home.y)) * early * 1.5f;
                s -= c.l * Mathf.Clamp01((match.MatchTime - 100f) / 140f) * 4f;     // as the flood nears, explore higher up
                if (s < best) { best = s; pick = c; }
            }
            Dest(BunkerWorld.Centre(pick) + new Vector3(Random.Range(-2f, 2f), 0, Random.Range(-2f, 2f)));
        }

        void PickUpstairs()
        {
            var dist = map.Search(cell, Costs(), out _);
            float best = float.MaxValue;
            CellId pick = cell;
            int n = MazeLayout.Levels * MazeLayout.Size * MazeLayout.Size;
            for (int i = 0; i < n; i++)
            {
                var c = MapBelief.FromIndex(i);
                if (c.l <= cell.l || dist[i] == float.MaxValue) continue;
                if (dist[i] < best) { best = dist[i]; pick = c; }
            }
            if (best == float.MaxValue) { PickFrontier(cell.l); return; }
            Dest(BunkerWorld.Centre(pick));
        }

        void RetreatFrom(Vector3 threat)
        {
            // the neighbouring room furthest from the threat that it believes it can get into
            float best = -1f;
            Vector3 pick = transform.position - (threat - transform.position).normalized * 6f;
            for (int d = 0; d < MapBelief.Dirs; d++)
            {
                if (map.Get(cell, d) <= 0.25f || !MapBelief.Neighbour(cell, d, out var n)) continue;
                var at = BunkerWorld.Centre(n);
                float s = Vector3.Distance(at, threat) + Random.Range(0f, 2f);
                if (s > best) { best = s; pick = at; }
            }
            Dest(pick);
        }

        void PickAmbushSpot(Soldier holder)
        {
            // near the blast door if the enemy has the key and it remembers the way; else a corner of this room
            // facing the doorway threats come from
            Vector3 face;
            if (holder != null && holder.team != me.team && map.exitConf > 0.5f)
            {
                var ec = map.exitGuess;
                var at = BunkerWorld.Centre(ec) + new Vector3(Random.Range(-3f, 3f), 0, Random.Range(-3f, 3f));
                Dest(at);
                face = BunkerWorld.Centre(ec);
            }
            else if (p.patience > 0.8f && (match.layout.StairTopAt(cell, out var guardStair)))
            {
                // sentinels like the top of a stair: anyone coming up has to come through there
                var head = BunkerWorld.StairHead(guardStair);
                Dest(head + new Vector3(guardStair.dir * 0.8f, 0, (p.handed) * 2.5f));
                face = BunkerWorld.StairFoot(guardStair) + Vector3.up * 1.2f;
                Say("Anyone coming up these stairs is mine.");
            }
            else
            {
                Vector3 best = transform.position;
                float bs = -1f;
                foreach (var (c, pos) in match.world.cover)
                {
                    if (c != cell) continue;
                    float s = Random.value;
                    if (s > bs) { bs = s; best = pos; }
                }
                var h = LatestHeard(30f, out _);
                face = h.HasValue ? h.Value.pos : BunkerWorld.Centre(cell) + transform.forward * 5f;
                Dest(best + (best - face).normalized * 1.2f);
            }
            ambushFace = face;
        }

        MapBelief.Costs Costs()
        {
            float now = Time.time;
            return new MapBelief.Costs
            {
                unknown = Mathf.Max(0.8f, 2.6f - p.risk * 1.2f - p.curiosity * 0.5f),
                stair = 0.4f,
                extra = c =>
                {
                    float x = 0f;
                    if (match.LevelFlooding(c.l)) x += 6f + (1f - p.nerve) * 4f;
                    // rooms where it saw enemies lately: a careful bot avoids them, a hunter doesn't mind
                    foreach (var ct in contacts.Values)
                    {
                        if (ct.who.Dead || now - ct.seenAt > 20f) continue;
                        var cc = MazeLayout.CellAt(ct.pos.x, ct.pos.y, ct.pos.z);
                        if (cc == c) x += (p.caution - p.aggression * 0.7f) * 2f;
                    }
                    return Mathf.Max(0f, x);
                },
            };
        }

        // ================================================================== moving

        void Travel(float dt)
        {
            me.wantFire = false;
            me.wantAim = false;
            me.hasAimPoint = false;
            me.leanTarget = 0;
            bool still = goal == Goal.Ambush && hasDest && Arrived(1.2f);
            if (still)
            {
                // waiting: crouched, aiming at the doorway they'll come through
                me.moveInput = Vector2.zero;
                me.SetCrouch(p.caution > 0.4f || p.discipline > 0.5f);
                FaceTowards(ambushFace, dt, 120f);
                me.wantAim = true;
                return;
            }
            if (!hasDest) { me.moveInput = Vector2.zero; LookAround(dt); return; }
            // at the key: stay put while it comes loose, watching the doorways
            var key = match.world.key;
            if (goal == Goal.GetKey && key != null && key.Loose)
            {
                Vector3 kd = key.transform.position - transform.position;
                if (Mathf.Abs(kd.y) < 1.5f && new Vector2(kd.x, kd.z).magnitude < 1.0f)
                {
                    me.moveInput = Vector2.zero;
                    me.SetCrouch(p.caution > 0.5f);
                    if (key.prying == me && thought != "Prying the key loose... cover me!") { Say("Prying the key loose... cover me!"); Callout("Getting the key, cover me!"); }
                    LookAround(dt);
                    return;
                }
            }

            Vector3 next = NextWaypoint();
            Vector3 to = next - transform.position;
            to.y = 0;
            // crouch-walk when sneaking up on a heard enemy, or over a tripwire it knows about
            bool sneaking = (p.discipline > 0.6f || goal == Goal.Ambush) && RecentThreatNear(18f) && goal != Goal.Escape && goal != Goal.FleeWater && goal != Goal.Retreat;
            bool carefulStep = NearKnownTrap(out var trapPush);
            me.SetCrouch((sneaking && p.caution > 0.5f) || carefulStep);
            bool urgent = goal == Goal.Escape || goal == Goal.FleeWater || goal == Goal.Retreat || (goal == Goal.GetKey && p.greed > 0.7f) || (goal == Goal.Regroup && Vector3.Distance(dest, transform.position) > 15f);
            // pace: nobody runs blind through a dark bunker unless they're in a hurry or that's who they are
            float pace = urgent ? 1f
                : goal == Goal.Investigate || goal == Goal.HuntKey ? (p.aggression > 0.5f ? 1f : 0.5f)
                : goal == Goal.GetKey ? (p.greed > 0.55f || p.risk > 0.6f ? 1f : 0.5f)
                : goal == Goal.Regroup || goal == Goal.Escort ? (Vector3.Distance(dest, transform.position) > 6f ? 1f : 0.5f)
                : (p.aggression > 0.85f || p.risk > 0.9f ? 1f : 0.5f);
            float speed = sneaking || carefulStep ? 0.5f : pace;
            me.wantSprint = urgent && !sneaking && !carefulStep && !RecentThreatNear(12f);
            if (to.magnitude < 0.2f) { me.moveInput = Vector2.zero; LookAround(dt); return; }
            Vector3 world = (to.normalized + trapPush).normalized;

            // look where it's going, but glance at what it heard
            Vector3 look = LookTarget(out bool alert);
            if (alert) FaceTowards(look, dt, 200f + p.reaction * 200f);
            else FaceTowards(transform.position + world * 5f + Vector3.up * 1.5f, dt, 240f);
            Vector3 local = Quaternion.Euler(0, -me.aimYaw, 0) * world;
            me.moveInput = new Vector2(local.x, local.z) * speed;
            if (me.wantSprint) me.moveInput = me.moveInput.normalized;

            // stuck against something? sidestep, then rethink the route
            stuckFor = (transform.position - lastPos).magnitude < 0.4f * dt * 3f ? stuckFor + dt : 0f;
            lastPos = transform.position;
            if (stuckFor > 1.5f)
            {
                stuckFor = 0f;
                stuckCount++;
                navAt = -100f;
                routeAt = -100f;
                me.moveInput = new Vector2(Random.value < 0.5f ? -1 : 1, -0.3f);
                if (Random.value < 0.3f) me.wantJump = true;
            }
        }

        bool RecentThreatNear(float r)
        {
            foreach (var c in contacts.Values)
                if (!c.who.Dead && Time.time - Mathf.Max(c.heardAt, c.seenAt) < 8f && Vector3.Distance(c.pos, transform.position) < r) return true;
            return false;
        }

        bool NearKnownTrap(out Vector3 push)
        {
            push = Vector3.zero;
            bool careful = false;
            foreach (var t in knownTraps)
            {
                if (t.sprung && t.kind != TrapKind.Hatch) continue;
                if (!t.SameLevel(me)) continue;
                Vector3 d = transform.position - t.centre;
                d.y = 0;
                if (t.kind == TrapKind.Tripwire)
                {
                    if (d.magnitude < 1.6f) careful = true;
                    continue;
                }
                float keep = t.kind == TrapKind.Hatch ? 1.6f : t.kind == TrapKind.Ceiling ? 2.2f : 0f;
                if (d.magnitude < keep) push += d.normalized * (keep - d.magnitude) * 1.5f;
            }
            return careful;
        }

        /// The next point to walk to: the next room on its believed route (through a doorway or up a stair),
        /// then a navmesh path inside that room.
        Vector3 NextWaypoint()
        {
            var destCell = MazeLayout.CellAt(dest.x, dest.y, dest.z);
            if (destCell == cell) return NavTo(dest);
            if (Time.time - routeAt > 2.5f || routeGoal != destCell)
            {
                routeAt = Time.time;
                routeGoal = destCell;
                route = map.Plan(cell, destCell, Costs());
                if (route.Count < 2)
                {
                    // it doesn't know a way: explore towards it
                    if (goal != Goal.Explore) Say("I don't know the way... I'll find one.");
                    PickFrontier(-1);
                    destCell = MazeLayout.CellAt(dest.x, dest.y, dest.z);
                    route = map.Plan(cell, destCell, Costs());
                    if (route.Count < 2) return NavTo(dest);
                }
            }
            if (route.Count < 2 || route[0] != cell) { routeAt = -100f; return NavTo(dest); }
            var nextCell = route[1];
            int d = MapBelief.DirTo(cell, nextCell);
            if (d < 0 || !map.TrulyOpen(cell, d))
            {
                // the route was wrong: it remembered a door that isn't there
                if (d >= 0) map.Observe(cell, Time.time);
                if (Random.value < 0.5f) Say(p.memory > 0.6f ? "Huh. I was sure there was a door here." : "Wrong way. Again.");
                routeAt = -100f;
                return NavTo(BunkerWorld.Centre(cell));
            }
            if (d < 4)
            {
                // line up in front of the doorway first, then go through (straight at it if the navmesh can't help)
                var door = BunkerWorld.DoorPoint(match.layout, cell, d);
                var step = new Vector3(MazeLayout.DX[d], 0, MazeLayout.DY[d]);
                var before = door - step * 1.3f;
                var through = door + step * 1.8f;
                Vector3 me2 = transform.position;
                float along = Vector3.Dot(me2 - door, step);
                float across = (me2 - door - step * along).magnitude;
                return (along > -1.6f && across < 0.8f) ? NavTo(through) : NavTo(before);
            }
            if (d == 4 && match.layout.StairBottomAt(cell, out var up))
            {
                // to the foot of the stair, then (once at it or on it) up to the top
                var foot = BunkerWorld.StairFoot(up);
                bool started = OnStair(up) || new Vector2(transform.position.x - foot.x, transform.position.z - foot.z).magnitude < 1.5f;
                return started ? NavTo(BunkerWorld.StairHead(up)) : NavTo(foot);
            }
            if (d == 5 && match.layout.StairTopAt(cell, out var down))
            {
                var head = BunkerWorld.StairHead(down);
                bool started = OnStair(down) || new Vector2(transform.position.x - head.x, transform.position.z - head.z).magnitude < 1.5f;
                return started ? NavTo(BunkerWorld.StairFoot(down)) : NavTo(head);
            }
            return NavTo(dest);
        }

        /// Standing on the ramp itself (between its two ends, within its width).
        bool OnStair(Stair st)
        {
            var c = BunkerWorld.Centre(st.bottom);
            float lx = transform.position.x - c.x, lz = transform.position.z - c.z;
            float x0 = -st.dir * MazeLayout.StairLow, x1 = st.dir * MazeLayout.StairHigh;
            float y = transform.position.y - c.y;
            return Mathf.Abs(lz) < MazeLayout.StairHalfWidth + 0.2f && lx > Mathf.Min(x0, x1) - 0.3f && lx < Mathf.Max(x0, x1) + 0.3f && y > 0.15f && y < MazeLayout.LevelHeight - 0.15f;
        }

        Vector3 NavTo(Vector3 goalPos)
        {
            if ((goalPos - navGoal).sqrMagnitude > 1f || Time.time - navAt > 1.2f)
            {
                navAt = Time.time;
                navGoal = goalPos;
                corner = 1;
                navFails++;
                if (!NavMesh.SamplePosition(goalPos, out var hit, 3f, NavMesh.AllAreas) ||
                    !NavMesh.SamplePosition(transform.position, out var from, 2f, NavMesh.AllAreas) ||
                    !NavMesh.CalculatePath(from.position, hit.position, NavMesh.AllAreas, nav) || nav.corners.Length < 2 ||
                    nav.status == NavMeshPathStatus.PathInvalid)
                {
                    nav.ClearCorners();
                    return goalPos;
                }
                navFails--;
            }
            var cs = nav.corners;
            if (cs.Length < 2) return goalPos;
            while (corner < cs.Length - 1)
            {
                Vector3 d = cs[corner] - transform.position;
                d.y = 0;
                if (d.magnitude > 0.6f) break;
                corner++;
            }
            return cs[Mathf.Min(corner, cs.Length - 1)];
        }

        Vector3 LookTarget(out bool alert)
        {
            alert = false;
            // something half noticed in the dark, or a fresh sound: look that way
            Contact best = null;
            foreach (var c in contacts.Values)
            {
                if (c.who.Dead) continue;
                bool fresh = c.awareness > 0.25f || Time.time - c.heardAt < 2.5f;
                if (!fresh) continue;
                if (best == null || c.awareness > best.awareness) best = c;
            }
            if (best != null) { alert = true; return best.pos + Vector3.up * 1.2f; }
            if (Time.time < nextLook && lookSet) { alert = true; return lookAt; }
            lookSet = false;
            return transform.position + transform.forward * 5f;
        }

        void LookAround(float dt)
        {
            // standing: careful bots scan the doorways, others look at the room
            if (Time.time > nextLook)
            {
                nextLook = Time.time + Random.Range(1.2f, 3.5f) * (1.5f - p.caution);
                int d = Random.Range(0, 4);
                lookAt = match.layout.LinkTo(cell, d) != Link.Wall ? BunkerWorld.DoorPoint(match.layout, cell, d) + Vector3.up * 1.4f : BunkerWorld.Centre(cell) + Random.insideUnitSphere * 4f + Vector3.up * 1.4f;
                lookSet = true;
            }
            FaceTowards(lookAt, dt, 90f);
        }

        void FaceTowards(Vector3 at, float dt, float rate)
        {
            Vector3 d = at - me.Eye;
            if (d.sqrMagnitude < 0.01f) return;
            float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            float pitch = Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
            me.aimYaw = Mathf.MoveTowardsAngle(me.aimYaw, yaw, rate * dt);
            me.aimPitch = Mathf.MoveTowards(me.aimPitch, Mathf.Clamp(pitch, -40f, 40f), rate * 0.5f * dt);
        }

        // ================================================================== fighting

        bool Fighting()
        {
            // running for the door with the key, or fleeing the water: only shoot what's right there
            var c = contacts[target];
            float d = Vector3.Distance(c.pos, transform.position);
            if ((goal == Goal.Escape || goal == Goal.FleeWater) && d > 10f && !c.visible) return false;
            // ghosts let an enemy walk past if it hasn't noticed them
            if (p.aggression < 0.35f && p.discipline > 0.7f && d > 9f && Time.time - me.lastHitTime > 4f && !target.HasKey)
            {
                if (thought != "They haven't seen me. Let them pass.") Say("They haven't seen me. Let them pass.");
                return false;
            }
            return Time.time - c.seenAt < 1.2f + p.aggression * 1.5f;
        }

        float panicUntil;

        void Fight(float dt)
        {
            var c = contacts[target];
            // rookies and shaky nerves: a hit can make them freeze for a moment
            if (Time.time - me.lastHitTime < 0.1f && p.nerve < 0.4f && Random.value < (0.4f - p.nerve) * 1.5f)
            {
                panicUntil = Time.time + Random.Range(0.5f, 1.3f);
                Say("I'm hit! I'm hit!");
            }
            if (Time.time < panicUntil)
            {
                me.wantFire = Random.value < 0.15f;      // a wild shot or two
                me.moveInput = Vector2.zero;
                return;
            }
            bool visible = c.visible;
            Vector3 aimAt = (visible ? target.transform.position : c.pos) + Vector3.up * Mathf.Max(0.5f, target.EyeHeight - 0.35f);
            // aim error: shrinks the longer it aims, grows when it's hit (flinch), when it's moving, and for careless bots
            float wobble = Mathf.Lerp(3.8f, 0.55f, p.aim) * (1f + me.Flinch * 1.5f) * (1f + me.Velocity.magnitude * 0.12f);
            if (Time.time - c.seenAt < 0.25f) wobble *= 1.4f;
            aimError = Vector2.Lerp(aimError, new Vector2(Random.Range(-wobble, wobble), Random.Range(-wobble, wobble)), dt * 2f);
            Vector3 d = aimAt - me.Eye;
            float wantYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg + aimError.x;
            float wantPitch = Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg + aimError.y;
            float turn = Mathf.Lerp(110f, 380f, p.reaction);
            me.aimYaw = Mathf.MoveTowardsAngle(me.aimYaw, wantYaw, turn * dt);
            me.aimPitch = Mathf.MoveTowards(me.aimPitch, wantPitch, turn * dt);
            me.aimPoint = me.Eye + Quaternion.Euler(-me.aimPitch, me.aimYaw, 0) * Vector3.forward * d.magnitude;
            me.hasAimPoint = true;
            me.wantAim = d.magnitude > 8f || p.discipline > 0.5f;
            bool onTarget = Mathf.Abs(Mathf.DeltaAngle(me.aimYaw, wantYaw)) < 6f;

            // shooting: bursts when it can see them; a short spray where they were if it's aggressive
            if (!visible && Time.time - c.seenAt < 0.15f && p.aggression > 0.6f) sprayUntil = Time.time + 0.4f + p.aggression * 0.5f;
            bool canShoot = visible || Time.time < sprayUntil;
            if (Time.time > burstUntil + burstPause && onTarget && canShoot)
            {
                burstUntil = Time.time + p.burst * Random.Range(0.7f, 1.4f) * (d.magnitude > 20f ? 0.6f : 1f);
                burstPause = Random.Range(0.25f, 0.8f) * (1.3f - p.aim) * (0.6f + p.discipline * 0.6f);
            }
            me.wantFire = Time.time < burstUntil && onTarget && canShoot && me.ammo > 0;

            // grenade round the corner where they went
            if (!visible && me.grenades != 0 && Time.time - lastGrenade > 8f && Time.time - c.seenAt < 4f && p.cunning > 0.45f)
            {
                float dist = new Vector2(c.pos.x - transform.position.x, c.pos.z - transform.position.z).magnitude;
                if (dist > 6f && dist < 18f && Mathf.Abs(c.pos.y - transform.position.y) < 2f && Random.value < p.cunning * 0.4f)
                {
                    lastGrenade = Time.time;
                    float sin2 = Mathf.Clamp(dist * 20f / (14f * 14f), 0f, 1f);
                    float angle = 0.5f * Mathf.Asin(sin2) * Mathf.Rad2Deg;
                    me.aimYaw = Mathf.Atan2(c.pos.x - transform.position.x, c.pos.z - transform.position.z) * Mathf.Rad2Deg;
                    me.aimPitch = angle - 18f;
                    me.ThrowGrenade();
                    Say("Grenade! Round the corner.");
                    Callout("Frag out!");
                }
            }

            // shooting the cracked ceiling over an enemy: cunning bots use traps on purpose
            if (visible && p.cunning > 0.6f)
                foreach (var t in knownTraps)
                    if (!t.sprung && t.kind == TrapKind.Ceiling && (new Vector2(target.transform.position.x - t.centre.x, target.transform.position.z - t.centre.z)).magnitude < 1.6f && t.SameLevel(target))
                    {
                        me.aimPoint = t.centre + Vector3.up * 4f;
                        me.wantFire = true;
                        if (Random.value < 0.1f) Say("Bring the roof down on them.");
                    }

            // moving: hunters push in, careful ones hold at range or back off, everyone strafes
            float dist2 = d.magnitude;
            float want = Mathf.Lerp(18f, 5f, p.aggression) * (me.health < 40f ? 1.5f : 1f);
            Vector3 toT = (c.pos - transform.position);
            toT.y = 0;
            Vector3 move = Vector3.zero;
            if (goal == Goal.Retreat || (me.health < 35f && p.caution > 0.6f)) move = -toT.normalized;
            else if (dist2 > want + 3f || !visible) move = (NextTowards(c.pos) - transform.position).normalized;
            else if (dist2 < want - 4f && p.caution > 0.5f) move = -toT.normalized * 0.6f;
            strafeFlip -= dt;
            if (strafeFlip <= 0f)
            {
                strafeFlip = Random.Range(0.6f, 1.8f);
                strafe = Random.value < 0.5f ? -1f : 1f;
                if (Random.value < 0.25f + p.caution * 0.3f) crouchUntil = Time.time + Random.Range(1.2f, 3f);
            }
            bool crouch = Time.time < crouchUntil && move == Vector3.zero;
            me.SetCrouch(crouch);
            Vector3 right = Quaternion.Euler(0, me.aimYaw, 0) * Vector3.right;
            if (!crouch && visible) move += right * strafe * (0.3f + p.aggression * 0.3f);
            Vector3 local = Quaternion.Euler(0, -me.aimYaw, 0) * move;
            me.moveInput = Vector2.ClampMagnitude(new Vector2(local.x, local.z), 1f);
            me.wantSprint = false;
            me.leanTarget = 0;
        }

        Vector3 NextTowards(Vector3 at)
        {
            var c = MazeLayout.CellAt(at.x, at.y, at.z);
            if (c == cell) return NavTo(at);
            dest = at;
            hasDest = true;
            return NextWaypoint();
        }

        void Torch()
        {
            if (me.torch == null) { me.torchOn = false; return; }      // the bunker is lit: no torches
            // disciplined bots go dark when they're waiting or sneaking; berserkers never bother
            bool off = p.discipline > 0.55f && (goal == Goal.Ambush || (RecentThreatNear(20f) && target == null));
            if (target != null && p.discipline < 0.7f) off = false;
            me.torchOn = !off;
        }

        // ================================================================== talking

        /// What it's thinking right now (shown over its head when BRAINS is on).
        void Say(string s)
        {
            thought = s;
            thoughtAt = Time.time;
        }

        float thoughtAt;
        string goalThought = "";

        void Callout(string s)
        {
            if (Time.time - lastCallout < 6f || Random.value > p.chatter) return;
            lastCallout = Time.time;
            match.Radio(me, s);
        }

        string Where(Vector3 at)
        {
            Vector3 d = at - transform.position;
            string dir = Mathf.Abs(d.x) > Mathf.Abs(d.z) ? (d.x > 0 ? "east" : "west") : (d.z > 0 ? "north" : "south");
            int l = MazeLayout.CellAt(at.x, at.y, at.z).l + 1;
            return d.magnitude < 6f ? "right here" : $"{dir}, level {l}";
        }

        /// Called by the match when a squadmate dies: the room feels dangerous now, and some want revenge.
        public void MateDown(Soldier mate, Soldier killer)
        {
            var c = MazeLayout.CellAt(mate.transform.position.x, mate.transform.position.y, mate.transform.position.z);
            map.danger[c.Index] += p.caution * 2.5f;
            if (killer != null && killer.team != me.team)
            {
                grudge.TryGetValue(killer, out var g);
                grudge[killer] = g + 40f * p.vengeance;
                if (p.vengeance > 0.7f) Say($"They got {mate.callsign}. {killer.callsign} is MINE.");
                else if (p.nerve < 0.4f) Say($"{mate.callsign}'s down... oh no, oh no.");
                else Say($"Lost {mate.callsign}.");
                mood += p.vengeance * 0.1f - (1f - p.nerve) * 0.1f;
            }
        }

        /// The alert when anyone picks up the key: everyone knows which level it was on.
        public void KeyAlert(Soldier holder)
        {
            if (holder.team == me.team) return;
            if (p.greed > 0.6f) Say("Someone took the key! Not for long.");
            else if (p.caution > 0.7f) Say("They've got the key... they'll be desperate now.");
        }

        /// The kind of gun this bot likes: brawlers want close range, the patient and steady want a marksman rifle.
        public Soldier.Gun Favourite()
        {
            if (p.aggression > 0.8f && p.caution < 0.35f) return Soldier.Gun.Shotgun;
            if (p.aggression > 0.65f) return Soldier.Gun.Smg;
            if (p.patience > 0.65f && p.aim > 0.45f) return Soldier.Gun.Marksman;
            return Soldier.Gun.Rifle;
        }

        public bool Prefers(Soldier.Gun g) => g == Favourite();

        public void SayGun(Soldier.Gun g) => Say($"{Soldier.Stats(g).name}. That's more like it.");

        int navFails, stuckCount;
        Vector3 loggedAt;

        /// For the test match log: where it is, where it's heading, and whether it's getting stuck.
        public string Trace()
        {
            float moved = (transform.position - loggedAt).magnitude;
            loggedAt = transform.position;
            var dc = MazeLayout.CellAt(dest.x, dest.y, dest.z);
            return $"at {cell} ({transform.position.x:0},{transform.position.y:0.0},{transform.position.z:0}) moved {moved:0}m | dest {(hasDest ? dc.ToString() : "-")} route {route.Count} nav {nav?.corners.Length ?? 0} {nav?.status} | stuck {stuckCount} navfail {navFails} | in {me.moveInput.magnitude:0.0}";
        }

        public string Status => $"{me.callsign} [{p.archetype}, {p.TierName}] {goal}: {thought}";
    }
}
