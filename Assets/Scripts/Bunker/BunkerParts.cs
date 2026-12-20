using UnityEngine;
using UnityEngine.AI;

namespace Bunker
{
    /// A trap: a floor hatch, a cracked ceiling, a gas leak or a tripwire. Each can be seen by anyone who
    /// looks closely (loose bolts, cracks, green haze, a glint of wire) and each can be set off on purpose.
    public class Trap : MonoBehaviour
    {
        public TrapKind kind;
        public CellId cell;
        public Vector3 centre;
        public float radius;
        public Vector3 wireA, wireB;
        public Material debrisMat, gasMat;
        public bool sprung;
        float armedAt = -1f;
        Soldier armedBy;
        ParticleSystem haze;
        AudioSource loop;

        void Start()
        {
            if (kind == TrapKind.Gas) MakeHaze();
        }

        void MakeHaze()
        {
            var go = new GameObject("haze");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.up * 0.8f;
            haze = go.AddComponent<ParticleSystem>();
            var main = haze.main;
            main.loop = true;
            main.startLifetime = 6f;
            main.startSpeed = 0.15f;
            main.startSize = new ParticleSystem.MinMaxCurve(1.6f, 3f);
            main.startColor = new Color(0.55f, 0.85f, 0.3f, 0.18f);
            main.maxParticles = 60;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = haze.emission;
            em.rateOverTime = 8f;
            var sh = haze.shape;
            sh.shapeType = ParticleSystemShapeType.Box;
            sh.scale = new Vector3(radius * 1.4f, 1.2f, radius * 1.4f);
            var col = haze.colorOverLifetime;
            col.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                      new[] { new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.3f), new GradientAlphaKey(0, 1) });
            col.color = g;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = gasMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            haze.Play();
            loop = gameObject.AddComponent<AudioSource>();
            loop.clip = SoundSynth.Hiss;
            loop.loop = true;
            loop.spatialBlend = 1f;
            loop.rolloffMode = AudioRolloffMode.Linear;
            loop.maxDistance = 12f;
            loop.volume = 0.5f;
            loop.Play();
        }

        /// Someone shot the charge, the hatch or the cracked ceiling.
        public void Shot(Soldier by)
        {
            if (sprung || kind == TrapKind.Gas) return;
            Spring(by, kind == TrapKind.Ceiling ? 0.3f : 0.05f);
        }

        void Spring(Soldier by, float delay)
        {
            if (sprung || armedAt > 0f) return;
            armedAt = Time.time + delay;
            armedBy = by;
            if (kind == TrapKind.Ceiling) Fx.I.Play(SoundSynth.Hatch, centre + Vector3.up * 3.5f, 0.5f, 0.6f);   // a creak first: a chance to jump clear
        }

        public bool SameLevel(Soldier s) => Mathf.Abs(s.transform.position.y - cell.l * MazeLayout.LevelHeight) < 1.5f;

        void Update()
        {
            var g = Game.I;
            if (g == null || BunkerMatch.I == null || !BunkerMatch.I.Running) return;
            float dt = Time.deltaTime;
            if (kind == TrapKind.Gas)
            {
                foreach (var s in g.soldiers)
                {
                    if (s.Dead || !SameLevel(s)) continue;
                    var d = s.transform.position - centre; d.y = 0;
                    if (d.magnitude < radius) { s.Hurt(7f * dt, "gas"); s.inGasUntil = Time.time + 0.3f; }
                }
                return;
            }
            if (sprung) return;
            if (armedAt > 0f)
            {
                if (Time.time >= armedAt) Fire();
                return;
            }
            foreach (var s in g.soldiers)
            {
                if (s.Dead || !SameLevel(s)) continue;
                Vector3 p = s.transform.position;
                switch (kind)
                {
                    case TrapKind.Hatch:
                    {
                        var d = p - centre; d.y = 0;
                        if (Mathf.Abs(d.x) < radius && Mathf.Abs(d.z) < radius) Spring(s, 0.25f);
                        break;
                    }
                    case TrapKind.Ceiling:
                    {
                        var d = p - centre; d.y = 0;
                        if (d.magnitude < radius * 0.8f) Spring(s, 0.7f);
                        break;
                    }
                    case TrapKind.Tripwire:
                    {
                        // stepping carefully (crouched, slowly) gets you over the wire
                        float dist = DistToSegment(new Vector2(p.x, p.z), new Vector2(wireA.x, wireA.z), new Vector2(wireB.x, wireB.z));
                        bool careful = (s.Crouched || s.Prone) && s.Velocity.magnitude < 2.2f;
                        if (dist < 0.3f && !careful) Spring(s, 0.2f);
                        break;
                    }
                }
            }
        }

        static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-4f));
            return Vector2.Distance(p, a + ab * t);
        }

        void Fire()
        {
            sprung = true;
            var bus = BunkerMatch.I;
            switch (kind)
            {
                case TrapKind.Hatch:
                {
                    foreach (var c in GetComponents<Collider>()) c.enabled = false;
                    // the plate swings down on its hinge
                    foreach (Transform child in transform) child.localRotation = Quaternion.Euler(80f, 0, 0);
                    Fx.I.Play(SoundSynth.Hatch, centre, 1f);
                    SoundBus.Emit(centre, 30f, SoundKind.Trap, armedBy);
                    Carve(new Vector3(radius * 2.4f, 1f, radius * 2.4f), centre);
                    break;
                }
                case TrapKind.Ceiling:
                {
                    foreach (var c in GetComponents<Collider>()) c.enabled = false;
                    foreach (Transform child in transform) child.gameObject.SetActive(false);
                    Fx.I.Play(SoundSynth.Collapse, centre + Vector3.up * 2f, 1f);
                    SoundBus.Emit(centre, 45f, SoundKind.Trap, armedBy);
                    Rubble();
                    foreach (var s in Game.I.soldiers)
                    {
                        if (s.Dead || !SameLevel(s)) continue;
                        var d = s.transform.position - centre; d.y = 0;
                        if (d.magnitude < radius + 0.4f) s.TakeHit(Mathf.Lerp(90f, 40f, d.magnitude / (radius + 0.4f)), armedBy != null && armedBy.team != s.team ? armedBy : null, false);
                    }
                    break;
                }
                case TrapKind.Tripwire:
                {
                    GetComponent<LineRenderer>().enabled = false;
                    foreach (Transform child in transform) child.gameObject.SetActive(false);
                    Fx.I.Explode(centre + Vector3.up * 0.3f, armedBy, 6f, 120f);
                    break;
                }
            }
            if (bus != null) bus.TrapSprung(this, armedBy);
        }

        void Rubble()
        {
            var k = new MeshKit();
            var rnd = new System.Random(GetInstanceID());
            var pile = new GameObject("rubble");
            pile.transform.SetParent(transform.parent, false);
            for (int i = 0; i < 9; i++)
            {
                float a = (float)rnd.NextDouble() * Mathf.PI * 2f, r = (float)rnd.NextDouble() * 1.2f;
                var size = new Vector3(0.5f + (float)rnd.NextDouble() * 0.6f, 0.25f + (float)rnd.NextDouble() * 0.35f, 0.4f + (float)rnd.NextDouble() * 0.5f);
                var p = centre + new Vector3(Mathf.Cos(a) * r, size.y * 0.5f + (i > 5 ? 0.3f : 0f), Mathf.Sin(a) * r);
                var rot = Quaternion.Euler((float)rnd.NextDouble() * 20, (float)rnd.NextDouble() * 180, (float)rnd.NextDouble() * 20);
                k.Box(debrisMat, p, size, rot, 1f);
                var go = new GameObject("chunk");
                go.transform.SetParent(pile.transform, false);
                go.transform.SetPositionAndRotation(p, rot);
                go.AddComponent<BoxCollider>().size = size;
            }
            k.Flush(pile.transform, "rubble");
            Fx.I.Dust(centre + Vector3.up * 1.5f);
            Carve(new Vector3(2.6f, 1.2f, 2.6f), centre);
        }

        void Carve(Vector3 size, Vector3 at)
        {
            var go = new GameObject("blocked");
            go.transform.SetParent(transform.parent, false);
            go.transform.position = at;
            var o = go.AddComponent<NavMeshObstacle>();
            o.shape = NavMeshObstacleShape.Box;
            o.size = size;
            o.carving = true;
        }
    }

    /// The one key to the blast door, locked to its stand: whoever stands at it for 3 seconds pries it loose
    /// (a loud scrape that carries), and it drops where its carrier dies (then it's free to grab).
    public class KeyItem : MonoBehaviour
    {
        public Light glow;
        public Vector3 home;
        public Soldier holder;
        public float progress;               // prying it off the stand (0..1)
        public Soldier prying;
        bool onStand = true;
        float spin, lastScrape;
        public const float PrySeconds = 3f;

        void Update()
        {
            var bus = BunkerMatch.I;
            if (bus == null) return;
            if (holder != null)
            {
                if (holder.Dead)
                {
                    var p = holder.transform.position + Vector3.up * 0.15f;
                    var was = holder;
                    holder = null;
                    transform.position = p;
                    bus.KeyDropped(was, p);
                    return;
                }
                // carried on the back, glowing faintly
                transform.position = holder.transform.position + Vector3.up * 1.25f - holder.transform.forward * 0.25f;
                transform.rotation = holder.transform.rotation;
                glow.intensity = 0.6f;
                return;
            }
            glow.intensity = 2.5f;
            spin += Time.deltaTime * 60f;
            transform.rotation = Quaternion.Euler(0, spin, 0);
            if (!bus.Running) return;
            // who is at the key; two squads at once and nobody gets it
            Soldier at = null;
            bool contested = false;
            foreach (var s in Game.I.soldiers)
            {
                if (s.Dead) continue;
                Vector3 d = s.transform.position + Vector3.up * 0.9f - transform.position;
                if (Mathf.Abs(d.y) < 1.3f && new Vector2(d.x, d.z).magnitude < 1.2f)
                {
                    if (at != null && at.team != s.team) contested = true;
                    if (at == null || s == prying) at = s;
                }
            }
            if (at == null || contested) { progress = Mathf.Max(0f, progress - Time.deltaTime / PrySeconds); if (at == null) prying = null; return; }
            if (!onStand) { Take(at, bus); return; }
            if (prying != null && prying.team != at.team) progress = 0f;
            prying = at;
            progress += Time.deltaTime / PrySeconds;
            if (Time.time - lastScrape > 0.5f)
            {
                lastScrape = Time.time;
                Fx.I.Play(SoundSynth.Hatch, transform.position, 0.35f, 1.6f);
                SoundBus.Emit(transform.position, 25f, SoundKind.Trap, at);
            }
            if (progress >= 1f) Take(at, bus);
        }

        void Take(Soldier s, BunkerMatch bus)
        {
            holder = s;
            onStand = false;
            progress = 0f;
            prying = null;
            bus.KeyTaken(s);
        }

        public bool Loose => holder == null;
    }

    /// The way out. The key's carrier stands at it for 3 seconds to unlock it (loud: everyone nearby hears),
    /// then it grinds open and that squad gets out.
    public class BlastDoor : MonoBehaviour
    {
        public Transform leaf;
        public Light daylight, lamp;
        public Vector3 outward, inside;
        public float progress;
        public bool open;
        float openT, lastNoise;
        Vector3 closedPos;
        AudioSource grind;
        public const float UnlockSeconds = 5f;

        void Start()
        {
            closedPos = leaf.position;
            grind = gameObject.AddComponent<AudioSource>();
            grind.spatialBlend = 1f;
            grind.rolloffMode = AudioRolloffMode.Linear;
            grind.maxDistance = 40f;
        }

        void Update()
        {
            var bus = BunkerMatch.I;
            if (bus == null) return;
            if (open)
            {
                openT += Time.deltaTime;
                leaf.position = closedPos + Vector3.up * Mathf.SmoothStep(0, 3.3f, openT / 2.5f);
                daylight.intensity = Mathf.Lerp(0f, 60f, openT / 2.5f);
                return;
            }
            var k = bus.world.key;
            bool unlocking = false;
            if (bus.Running && k != null && k.holder != null && !k.holder.Dead)
            {
                Vector3 d = k.holder.transform.position - inside;
                if (Mathf.Abs(d.y) < 1.5f && new Vector2(d.x, d.z).magnitude < 2.6f) unlocking = true;
            }
            progress = Mathf.Clamp01(progress + (unlocking ? Time.deltaTime / UnlockSeconds : -Time.deltaTime / UnlockSeconds));
            lamp.color = unlocking ? Color.Lerp(new Color(1f, 0.6f, 0.1f), new Color(0.2f, 1f, 0.35f), Mathf.PingPong(Time.time * 4f, 1f)) : new Color(0.2f, 1f, 0.35f);
            if (unlocking && Time.time - lastNoise > 0.6f)
            {
                lastNoise = Time.time;
                SoundBus.Emit(inside, 50f, SoundKind.Door, k.holder);
                if (!grind.isPlaying) { grind.clip = SoundSynth.DoorGrind; grind.Play(); }
            }
            if (progress >= 1f)
            {
                open = true;
                Fx.I.Play(SoundSynth.Alarm, inside, 1f);
                bus.DoorOpened(k.holder);
            }
        }
    }

    /// A first-aid case on the floor: heals 60 when someone hurt walks over it.
    public class Medkit : MonoBehaviour
    {
        public bool used;

        void Update()
        {
            if (used || BunkerMatch.I == null || !BunkerMatch.I.Running) return;
            foreach (var s in Game.I.soldiers)
            {
                if (s.Dead || s.health > 85f) continue;
                Vector3 d = s.transform.position - transform.position;
                if (Mathf.Abs(d.y) < 1f && new Vector2(d.x, d.z).magnitude < 1.0f)
                {
                    s.Heal(60f);
                    used = true;
                    gameObject.SetActive(false);
                    Fx.I.Play(Fx.I.magIn, transform.position, 0.6f, 1.3f);
                    BunkerMatch.I.MedkitUsed(this, s);
                    return;
                }
            }
        }
    }

    /// A case with a different gun: walk up and swap yours for it (bots swap for the kind they like).
    public class GunCase : MonoBehaviour
    {
        public Soldier.Gun kind;
        public CellId cell;
        float lastSwap;

        public bool Near(Soldier s)
        {
            Vector3 d = s.transform.position - transform.position;
            return Mathf.Abs(d.y) < 1f && new Vector2(d.x, d.z).magnitude < 1.4f;
        }

        /// Takes the gun and leaves yours in the case.
        public void Swap(Soldier s)
        {
            if (Time.time - lastSwap < 1f || s.gunKind == kind) return;
            lastSwap = Time.time;
            var mine = s.gunKind;
            s.TakeGun(kind);
            kind = mine;
            Fx.I.Play(Fx.I.magIn, transform.position, 0.7f);
        }

        void Update()
        {
            var bus = BunkerMatch.I;
            if (bus == null || !bus.Running) return;
            foreach (var s in Game.I.soldiers)
            {
                if (s.Dead || s.isPlayer || !Near(s)) continue;
                var b = s.GetComponent<BunkerBot>();
                if (b != null && b.Prefers(kind) && !b.Prefers(s.gunKind)) { Swap(s); b.SayGun(kind); }
            }
        }
    }

    /// Old lamps: fluorescent tubes that blink out now and then, and emergency lights that pulse.
    public class Flicker : MonoBehaviour
    {
        public int mode;
        Light li;
        float baseIntensity, nextBlink, blinkEnd;

        void Start()
        {
            li = GetComponent<Light>();
            baseIntensity = li.intensity;
        }

        void Update()
        {
            if (mode == 1)
            {
                li.intensity = baseIntensity * (0.55f + 0.45f * Mathf.Sin(Time.time * 2.2f + transform.position.x));
                return;
            }
            if (Time.time > nextBlink)
            {
                blinkEnd = Time.time + Random.Range(0.04f, 0.4f);
                nextBlink = Time.time + Random.Range(0.3f, 4f);
            }
            li.intensity = Time.time < blinkEnd ? baseIntensity * Random.Range(0f, 0.25f) : baseIntensity;
        }
    }

    /// Footsteps for every soldier: real sound near the camera, and a noise the bots can hear.
    public class Footsteps : MonoBehaviour
    {
        Soldier me;
        float last;
        bool left;

        void Start() => me = GetComponent<Soldier>();

        void Update()
        {
            if (me.Dead || me.Prone) return;
            float speed = me.Velocity.magnitude;
            if (speed < 0.5f) return;
            float interval = Mathf.Lerp(0.6f, 0.28f, Mathf.InverseLerp(1.5f, 6.6f, speed));
            if (Time.time - last < interval) return;
            last = Time.time;
            left = !left;
            bool wet = BunkerMatch.I != null && BunkerMatch.I.WaterDepthAt(transform.position) > 0.05f;
            // crouch walking is near silent; sprinting carries far down the corridors
            float radius = me.Crouched ? 4f : speed < 2.5f ? 9f : speed < 5f ? 16f : 24f;
            if (wet) radius += 6f;
            SoundBus.Emit(transform.position, radius, wet ? SoundKind.Splash : SoundKind.Step, me);
            var cam = Camera.main;
            if (cam == null || (cam.transform.position - transform.position).sqrMagnitude > 30f * 30f) return;
            float vol = me.Crouched ? 0.12f : Mathf.Lerp(0.22f, 0.55f, speed / 6.6f);
            if (!me.isPlayer) vol *= 0.85f;
            if (wet) Fx.I.Play(SoundSynth.Splash, transform.position, vol * 1.3f, Random.Range(0.85f, 1.15f));
            else if (Fx.I.steps != null && Fx.I.steps.Length > 0)
                Fx.I.Play(Fx.I.steps[Random.Range(0, Fx.I.steps.Length)], transform.position, vol, left ? 0.97f : 1.03f);
        }
    }
}
