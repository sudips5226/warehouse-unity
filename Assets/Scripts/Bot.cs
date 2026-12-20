using UnityEngine;
using UnityEngine.AI;

/// A simple bot: roams the warehouse along the navmesh, and when it sees an enemy it turns, aims
/// (with a delay and wobble that depend on its skill), fires bursts, crouches or strafes, and reloads.
[RequireComponent(typeof(Soldier))]
public class Bot : MonoBehaviour
{
    public float skill = 0.5f;          // 0 = clumsy, 1 = sharp

    Soldier me;
    Soldier target;
    NavMeshPath path;
    int corner;
    Vector3 goal;
    float repath, think, burstUntil, burstPause, strafeFlip, crouchUntil;
    float strafe = 1f;
    Vector2 aimError;

    void Start()
    {
        me = GetComponent<Soldier>();
        path = new NavMeshPath();
        PickGoal();
    }

    void PickGoal()
    {
        var g = Game.I;
        for (int i = 0; i < 10; i++)
        {
            var p = new Vector3(Random.Range(-g.halfX + 2, g.halfX - 2), 0, Random.Range(-g.halfZ + 2, g.halfZ - 2));
            if (NavMesh.SamplePosition(p, out var hit, 2f, NavMesh.AllAreas))
            {
                goal = hit.position;
                break;
            }
        }
        repath = 0f;
    }

    bool CanSee(Soldier s)
    {
        Vector3 from = me.Eye, to = s.transform.position + Vector3.up * (s.EyeHeight - 0.2f);
        if (Vector3.Distance(from, to) > 45f) return false;
        if (!Physics.Linecast(from, to, out var hit, ~0, QueryTriggerInteraction.Ignore)) return true;
        return hit.collider.GetComponentInParent<Soldier>() == s;
    }

    void Update()
    {
        if (Game.I.Waiting)
        {
            me.moveInput = Vector2.zero;
            me.wantFire = me.wantAim = false;
            return;
        }
        if (me.Dead)
        {
            target = null;
            me.wantFire = false;
            return;
        }
        float dt = Time.deltaTime;
        think -= dt;
        if (think <= 0f)
        {
            think = 0.25f;
            target = null;
            float best = 1e9f;
            foreach (var e in Game.I.Enemies(me.team))
            {
                float d = Vector3.Distance(e.transform.position, transform.position);
                if (d < best && CanSee(e)) { best = d; target = e; }
            }
            if (target != null && (me.ammo == 0 || (me.ammo < 8 && Random.value < 0.2f))) me.Reload();
        }

        Vector3 moveWorld = Vector3.zero;
        if (target != null)
        {
            // fight: aim at the chest, with an error that shrinks the longer it keeps aiming
            Vector3 aimAt = target.transform.position + Vector3.up * (target.EyeHeight - 0.35f);
            float wobble = Mathf.Lerp(3.5f, 0.6f, skill);
            aimError = Vector2.Lerp(aimError, new Vector2(Random.Range(-wobble, wobble), Random.Range(-wobble, wobble)), dt * 2f);
            Vector3 d = aimAt - me.Eye;
            float wantYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg + aimError.x;
            float wantPitch = Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg + aimError.y;
            float turn = Mathf.Lerp(120f, 360f, skill);
            me.aimYaw = Mathf.MoveTowardsAngle(me.aimYaw, wantYaw, turn * dt);
            me.aimPitch = Mathf.MoveTowards(me.aimPitch, wantPitch, turn * dt);
            me.aimPoint = me.Eye + Quaternion.Euler(-me.aimPitch, me.aimYaw, 0) * Vector3.forward * d.magnitude;
            me.hasAimPoint = true;
            bool onTarget = Mathf.Abs(Mathf.DeltaAngle(me.aimYaw, wantYaw)) < 6f;

            // bursts of 3-7 shots
            if (Time.time > burstUntil + burstPause && onTarget)
            {
                burstUntil = Time.time + Random.Range(0.25f, 0.6f);
                burstPause = Random.Range(0.3f, 0.9f) * (1.4f - skill);
            }
            me.wantFire = Time.time < burstUntil && onTarget;
            me.wantAim = true;

            // strafe side to side, sometimes crouch
            strafeFlip -= dt;
            if (strafeFlip <= 0f)
            {
                strafeFlip = Random.Range(0.8f, 2f);
                strafe = Random.value < 0.5f ? -1f : 1f;
                if (Random.value < 0.3f * skill) crouchUntil = Time.time + Random.Range(1.5f, 3f);
            }
            me.SetCrouch(Time.time < crouchUntil);
            me.moveInput = Time.time < crouchUntil ? Vector2.zero : new Vector2(strafe * 0.5f, 0f);
            return;
        }

        // roam
        me.wantFire = false;
        me.wantAim = false;
        me.hasAimPoint = false;
        if (me.Crouched) me.SetCrouch(false);
        repath -= dt;
        if (repath <= 0f)
        {
            repath = 1.5f;
            if (NavMesh.CalculatePath(transform.position, goal, NavMesh.AllAreas, path) && path.corners.Length > 1) corner = 1;
            else PickGoal();
        }
        if (path.corners.Length > corner)
        {
            Vector3 c = path.corners[corner];
            Vector3 to = c - transform.position;
            to.y = 0;
            if (to.magnitude < 0.6f)
            {
                corner++;
                if (corner >= path.corners.Length) PickGoal();
            }
            moveWorld = to.normalized;
        }
        if (moveWorld != Vector3.zero)
        {
            float yaw = Mathf.Atan2(moveWorld.x, moveWorld.z) * Mathf.Rad2Deg;
            me.aimYaw = Mathf.MoveTowardsAngle(me.aimYaw, yaw, 240f * dt);
            me.aimPitch = Mathf.MoveTowards(me.aimPitch, 0f, 60f * dt);
            me.moveInput = new Vector2(0, 1f);
        }
        else me.moveInput = Vector2.zero;
    }
}
