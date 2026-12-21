using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// Shots, muzzle flashes, tracers, bullet hits, sounds and grenades. One in the scene.
public class Fx : MonoBehaviour
{
    public static Fx I;

    public Material flashMat, tracerMat, sparkMat, bloodMat, smokeMat, grenadeMat, holeMat;
    public AudioClip[] rifle;
    public AudioClip[] steps;
    public AudioClip hit, hurt, kill, headshot, magOut, magIn, empty, land, pin, bounce, explosion;

    readonly Queue<LineRenderer> tracers = new Queue<LineRenderer>();
    readonly Queue<AudioSource> voices = new Queue<AudioSource>();
    ParticleSystem sparks, blood, smoke;
    Mesh quad;

    void Awake()
    {
        I = this;
        quad = MakeQuad();
        for (int i = 0; i < 24; i++)
        {
            var go = new GameObject("Tracer");
            go.transform.SetParent(transform);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = tracerMat;
            lr.widthMultiplier = 0.025f;
            lr.positionCount = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.enabled = false;
            tracers.Enqueue(lr);
        }
        for (int i = 0; i < 32; i++)
        {
            var go = new GameObject("Sound");
            go.transform.SetParent(transform);
            var a = go.AddComponent<AudioSource>();
            a.playOnAwake = false;
            a.spatialBlend = 1f;
            a.rolloffMode = AudioRolloffMode.Linear;
            a.minDistance = 3f;
            a.maxDistance = 70f;
            voices.Enqueue(a);
        }
        sparks = MakeBurst("Sparks", sparkMat, 0.02f, 0.05f, 6f, 0.25f, new Color(1f, 0.8f, 0.45f), 2f);
        blood = MakeBurst("Blood", bloodMat, 0.05f, 0.12f, 2.5f, 0.35f, new Color(0.45f, 0.03f, 0.02f), 6f);
        smoke = MakeBurst("Dust", smokeMat, 0.25f, 0.6f, 0.8f, 1.2f, new Color(0.55f, 0.52f, 0.48f, 0.5f), 0.3f);
    }

    static Mesh MakeQuad()
    {
        var m = new Mesh();
        m.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
        m.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
        m.triangles = new[] { 0, 2, 1, 2, 3, 1 };
        m.RecalculateBounds();
        return m;
    }

    ParticleSystem MakeBurst(string name, Material mat, float sizeMin, float sizeMax, float speed, float life, Color color, float gravity)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.playOnAwake = false;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(life * 0.5f, life);
        main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.4f, speed);
        main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
        main.startColor = color;
        main.gravityModifier = gravity;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 400;
        var em = ps.emission;
        em.enabled = false;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 35f;
        shape.radius = 0.02f;
        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0), new GradientColorKey(Color.white, 1) },
                  new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 1) });
        col.color = g;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return ps;
    }

    static void Burst(ParticleSystem ps, Vector3 at, Vector3 normal, int count)
    {
        ps.transform.SetPositionAndRotation(at, Quaternion.LookRotation(normal));
        var p = new ParticleSystem.EmitParams { applyShapeToPosition = true };
        ps.Emit(p, count);
    }

    public void Impact(Vector3 at, Vector3 normal)
    {
        Burst(sparks, at + normal * 0.02f, normal, 8);
        Burst(smoke, at + normal * 0.05f, normal, 2);
    }

    /// A bullet hitting the bunker: sparks off metal (doors, barrels, rails, lockers), a puff of dust off
    /// concrete, and a bullet hole that stays (the oldest go once there are many).
    public void Impact(RaycastHit hit)
    {
        string n = hit.collider.name;
        bool metal = n.Contains("door") || n.Contains("barrel") || n.Contains("rail") || n.Contains("locker") || n.Contains("case") || n.Contains("steel");
        if (metal)
        {
            Burst(sparks, hit.point + hit.normal * 0.02f, hit.normal, 12);
            Burst(smoke, hit.point + hit.normal * 0.05f, hit.normal, 1);
        }
        else
        {
            Burst(sparks, hit.point + hit.normal * 0.02f, hit.normal, 2);
            Burst(smoke, hit.point + hit.normal * 0.05f, hit.normal, 5);
        }
        Hole(hit);
    }

    const int MaxHoles = 80;
    readonly Queue<Transform> holes = new Queue<Transform>();

    void Hole(RaycastHit hit)
    {
        if (holeMat == null || hit.collider.GetComponentInParent<Soldier>() != null) return;
        Transform h;
        if (holes.Count >= MaxHoles) h = holes.Dequeue();
        else
        {
            var go = new GameObject("Bullet hole");
            go.AddComponent<MeshFilter>().sharedMesh = quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = holeMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            h = go.transform;
        }
        h.SetParent(hit.collider.transform.lossyScale == Vector3.one ? hit.collider.transform : transform, true);
        h.SetPositionAndRotation(hit.point + hit.normal * 0.006f, Quaternion.LookRotation(-hit.normal) * Quaternion.Euler(0, 0, Random.Range(0f, 360f)));
        h.localScale = Vector3.one;
        float size = Random.Range(0.07f, 0.11f);
        h.localScale = new Vector3(size / Mathf.Max(1e-4f, h.lossyScale.x), size / Mathf.Max(1e-4f, h.lossyScale.y), 1f);
        holes.Enqueue(h);
    }

    public void Blood(Vector3 at, Vector3 normal) => Burst(blood, at, normal, 10);

    /// A cloud of concrete dust (a ceiling coming down).
    public void Dust(Vector3 at) => Burst(smoke, at, Vector3.down, 40);

    static PhysicsMaterial bouncy;

    public void Shot(Soldier who, Transform muzzle, Vector3 end)
    {
        if (rifle != null && rifle.Length > 0)
            Play(rifle[Random.Range(0, rifle.Length)], muzzle.position, who.isPlayer ? 0.75f : 0.6f, Random.Range(0.95f, 1.05f));
        StartCoroutine(Flash(muzzle));
        var lr = tracers.Dequeue();
        tracers.Enqueue(lr);
        StartCoroutine(Tracer(lr, muzzle.position + muzzle.forward * 0.05f, end));
    }

    IEnumerator Flash(Transform muzzle)
    {
        var mpb = new MaterialPropertyBlock();
        float roll = Random.Range(0f, 360f);
        float size = Random.Range(0.18f, 0.28f);
        var go = new GameObject("Flash");
        var light = go.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(1f, 0.75f, 0.4f);
        light.range = 6f;
        light.intensity = 6f;
        light.shadows = LightShadows.None;
        go.transform.position = muzzle.position;
        for (int f = 0; f < 2; f++)
        {
            Matrix4x4 m = Matrix4x4.TRS(muzzle.position + muzzle.forward * 0.08f,
                Quaternion.LookRotation(Camera.main.transform.position - muzzle.position) * Quaternion.Euler(0, 0, roll), Vector3.one * size);
            Graphics.DrawMesh(quad, m, flashMat, 0, null, 0, mpb, false, false);
            Matrix4x4 side = Matrix4x4.TRS(muzzle.position + muzzle.forward * 0.16f, muzzle.rotation * Quaternion.Euler(0, 90, 0), new Vector3(0.3f, size * 0.6f, 1));
            Graphics.DrawMesh(quad, side, flashMat, 0, null, 0, mpb, false, false);
            yield return null;
        }
        Destroy(go);
    }

    IEnumerator Tracer(LineRenderer lr, Vector3 from, Vector3 to)
    {
        lr.enabled = true;
        float len = Vector3.Distance(from, to);
        Vector3 dir = (to - from) / Mathf.Max(len, 0.01f);
        float t = 0f, speed = 400f;
        while (t * speed < len)
        {
            float head = Mathf.Min(len, t * speed + 4f);
            float tail = Mathf.Max(0f, head - 5f);
            lr.SetPosition(0, from + dir * tail);
            lr.SetPosition(1, from + dir * head);
            t += Time.deltaTime;
            yield return null;
        }
        lr.enabled = false;
    }

    public void Play(AudioClip clip, Vector3 at, float volume = 1f, float pitch = 1f)
    {
        if (clip == null) return;
        var a = voices.Dequeue();
        voices.Enqueue(a);
        a.transform.position = at;
        a.pitch = pitch;
        a.PlayOneShot(clip, volume);
    }

    public void Play2D(AudioClip clip, float volume = 1f)
    {
        if (clip == null || Camera.main == null) return;
        Play(clip, Camera.main.transform.position, volume);
    }

    // ------------------------------------------------------------------ grenades

    public IEnumerator ThrowLater(Soldier who, float delay, Vector3 dir)
    {
        Play(pin, who.transform.position, 0.5f);
        yield return new WaitForSeconds(delay);
        if (who.Dead) yield break;
        var g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        g.name = "Grenade";
        g.transform.localScale = Vector3.one * 0.09f;
        g.GetComponent<Renderer>().sharedMaterial = grenadeMat;
        g.transform.position = who.Eye + dir * 0.5f + who.transform.right * 0.2f;
        var rb = g.AddComponent<Rigidbody>();
        rb.mass = 0.4f;
        rb.linearDamping = 0.1f;
        rb.angularDamping = 1f;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.linearVelocity = dir * 14f + who.Velocity;
        var col = g.GetComponent<Collider>();
        foreach (var c in who.GetComponentsInChildren<Collider>()) Physics.IgnoreCollision(col, c);
        // grenades bounce off concrete
        if (bouncy == null) bouncy = new PhysicsMaterial("grenade") { bounciness = 0.45f, bounceCombine = PhysicsMaterialCombine.Maximum, dynamicFriction = 0.4f, staticFriction = 0.5f };
        col.sharedMaterial = bouncy;
        g.AddComponent<GrenadeClink>();
        yield return new WaitForSeconds(2.6f);
        Explode(g.transform.position, who);
        Destroy(g);
    }

    void Explode(Vector3 at, Soldier thrower) => Explode(at, thrower, 7f, 150f);

    /// A blast: grenades (7 m, 150 at the centre) and tripwire charges. Walls stop it.
    public void Explode(Vector3 at, Soldier thrower, float radius, float damage)
    {
        if (Bunker.BunkerMatch.I != null) Bunker.SoundBus.Emit(at, 80f, Bunker.SoundKind.Explosion, thrower);
        Play(explosion, at, 1f);
        Burst(smoke, at + Vector3.up * 0.2f, Vector3.up, 30);
        Burst(sparks, at + Vector3.up * 0.1f, Vector3.up, 40);
        var go = new GameObject("Blast");
        var l = go.AddComponent<Light>();
        l.type = LightType.Point;
        l.range = 12f;
        l.intensity = 25f;
        l.color = new Color(1f, 0.7f, 0.35f);
        go.transform.position = at + Vector3.up * 0.5f;
        Destroy(go, 0.12f);
        foreach (var s in Game.I.soldiers)
        {
            if (s.Dead) continue;
            float d = Vector3.Distance(s.transform.position + Vector3.up, at);
            if (d > radius) continue;
            if (Physics.Linecast(at + Vector3.up * 0.3f, s.Eye, out var h, ~0, QueryTriggerInteraction.Ignore) && h.collider.GetComponentInParent<Soldier>() != s) continue;
            s.TakeHit(Mathf.Lerp(damage, 10f, d / radius), thrower, false);
        }
    }
}

/// The clink of a grenade bouncing off a wall or the floor (and a noise bots can hear).
public class GrenadeClink : MonoBehaviour
{
    float last;

    void OnCollisionEnter(Collision c)
    {
        if (Time.time - last < 0.12f || c.relativeVelocity.magnitude < 1.5f) return;
        last = Time.time;
        Fx.I.Play(Fx.I.bounce, transform.position, Mathf.Clamp01(c.relativeVelocity.magnitude / 10f));
        if (Bunker.BunkerMatch.I != null) Bunker.SoundBus.Emit(transform.position, 10f, Bunker.SoundKind.Grenade, null);
    }
}
