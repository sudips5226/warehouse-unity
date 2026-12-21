using UnityEngine;

/// Turns your touches (or keyboard and mouse in the Editor) into the soldier's wants, and runs the
/// over-the-shoulder camera, PUBG style: drag the right side to look, the left stick to move,
/// push the stick to the top to sprint.
[RequireComponent(typeof(Soldier))]
public class PlayerDriver : MonoBehaviour
{
    Soldier me;
    Camera cam;
    Hud hud;
    float yaw, pitch;
    float camDist = 1.6f;
    float fov;
    Vector3 pivotSmooth;
    float lastStep;
    bool stepLeft;
    int keyPeek;

    const float LookSens = 0.16f;          // degrees per screen point dragged
    // PUBG-style framing (from your BGMI screenshot): close behind, a little to the right and above the head,
    // so the soldier fills the lower middle of the screen and the crosshair sits just above the helmet
    // (the numbers are in MoveTuning, so they can be tuned with sliders: Trial > Move tuning sliders)
    static MoveTuning T => MoveTuning.I;

    void Start()
    {
        me = GetComponent<Soldier>();
        cam = Camera.main;
        hud = Hud.Create(me);
        yaw = transform.eulerAngles.y;
        fov = T.fieldOfView;
        pivotSmooth = transform.position + Vector3.up * 1.6f;
    }

    void Update()
    {
        // ---- look ----
        Vector2 look = hud.TakeLook();
#if UNITY_EDITOR || UNITY_STANDALONE
        if (Input.GetMouseButton(1) || Cursor.lockState == CursorLockMode.Locked)
            look += new Vector2(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y")) * 6f;
#endif
        float sens = me.wantAim ? LookSens * 0.55f : LookSens;
        yaw += look.x * sens;
        pitch = Mathf.Clamp(pitch + look.y * sens, -70f, 75f);

        // ---- move ----
        Vector2 stick = hud.Stick;
#if UNITY_EDITOR || UNITY_STANDALONE
        var keys = new Vector2((Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0),
                               (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0));
        if (keys != Vector2.zero) stick = keys.normalized * (Input.GetKey(KeyCode.LeftShift) ? 1f : 0.9f);
        if (Input.GetKeyDown(KeyCode.C)) me.SetCrouch(!me.Crouched);
        if (Input.GetKeyDown(KeyCode.Z)) me.SetProne(!me.Prone);
        if (Input.GetKeyDown(KeyCode.R)) me.Reload();
        if (Input.GetKeyDown(KeyCode.G)) me.ThrowGrenade();
        if (Input.GetKeyDown(KeyCode.F)) me.torchOn = !me.torchOn;
        if (Input.GetKeyDown(KeyCode.Space)) me.wantJump = true;
        if (Input.GetKeyDown(KeyCode.Q)) keyPeek = keyPeek == -1 ? 0 : -1;
        if (Input.GetKeyDown(KeyCode.E)) keyPeek = keyPeek == 1 ? 0 : 1;
        bool mouseFire = Input.GetMouseButton(0);
#else
        bool mouseFire = false;
#endif
        if (Game.I.Waiting && Game.I.bunker != null) { stick = Vector2.zero; mouseFire = false; }   // the map is up: stand still
        me.moveInput = stick;
        // bunker: WALK on, or the stick pushed less than about two thirds of the way, walks
        bool bunker = Bunker.BunkerMatch.I != null;
        bool walkKey = false;
#if UNITY_EDITOR || UNITY_STANDALONE
        walkKey = Input.GetKey(KeyCode.LeftControl);
#endif
        me.wantWalk = bunker && (hud.Walking || walkKey || stick.magnitude < 0.65f);
        me.wantSprint = !(bunker && (hud.Walking || walkKey)) && (hud.Sprinting || stick.magnitude > 0.97f && stick.y > 0.85f);
        me.wantFire = (hud.Firing || mouseFire) && !(Game.I.Waiting && Game.I.bunker != null);
        me.wantAim = hud.Aiming;
        me.aimYaw = yaw;
        me.aimPitch = pitch;
        me.leanTarget = hud.Peek != 0 ? hud.Peek : keyPeek;

        if (hud.TakeJump()) me.wantJump = true;
        if (hud.TakeCrouch()) me.SetCrouch(!me.Crouched);
        if (hud.TakeProne()) me.SetProne(!me.Prone);
        if (hud.TakeReload()) me.Reload();
        if (hud.TakeGrenade()) me.ThrowGrenade();

        Footsteps();
    }

    void LateUpdate()
    {
        if (cam == null) return;
        if (me.Dead && Bunker.BunkerMatch.I != null) { Spectate(); return; }
        // the camera sits behind your right shoulder; closer and tighter when aiming
        float eye = me.Dead ? 1.0f : me.EyeHeight;
        Vector3 pivot = transform.position + Vector3.up * (eye + (me.wantAim ? 0.12f : T.cameraAboveHead));
        // peeking: the view slides to that side with the head, cut short by a wall there
        if (Mathf.Abs(me.Lean) > 0.01f)
        {
            Vector3 sideDir = transform.right * Mathf.Sign(me.Lean);
            float want = Mathf.Abs(me.Lean) * T.peekShift;
            if (Physics.SphereCast(pivot, 0.15f, sideDir, out var wall, want + 0.2f, ~0, QueryTriggerInteraction.Ignore)
                && wall.collider.GetComponentInParent<Soldier>() != me)
                want = Mathf.Min(want, Mathf.Max(0f, wall.distance - 0.2f));
            pivot += sideDir * want;
        }
        pivotSmooth = Vector3.Lerp(pivotSmooth, pivot, 1f - Mathf.Exp(-14f * Time.deltaTime));
        float wantDist = me.wantAim ? T.aimDistance : (me.Prone ? T.cameraDistance + 0.4f : T.cameraDistance);
        float shoulder = me.wantAim ? T.aimRight : T.cameraRight;
        // a hit jolts the view a little (the aim itself is about 10% shakier for a moment)
        float jolt = me.Flinch * me.Flinch;
        Quaternion rot = Quaternion.Euler(-pitch + jolt * 1.6f * Mathf.Sin(Time.time * 47f), yaw + jolt * 1.2f * Mathf.Sin(Time.time * 31f), 0);
        // practice ground: look at your soldier from the side or the front to check the moves
        int view = hud.View;
        if (view != 0)
        {
            // round the body (which turns to run the way it goes), not round where you aim
            rot = Quaternion.Euler(12f, transform.eulerAngles.y + (view == 1 ? -90f : 180f), 0);
            wantDist = me.Prone ? 2.6f : 3.4f;
            shoulder = 0f;
            pivotSmooth = transform.position + Vector3.up * (me.Prone ? 0.5f : me.Crouched ? 0.8f : 1.05f);
        }
        Vector3 side = rot * Vector3.right * shoulder;
        Vector3 back = rot * Vector3.back;
        // keep the camera out of walls
        float dist = wantDist;
        if (Physics.SphereCast(pivotSmooth + side * 0.5f, 0.2f, back, out var hit, wantDist, ~0, QueryTriggerInteraction.Ignore)
            && hit.collider.GetComponentInParent<Soldier>() == null)
            dist = Mathf.Max(0.3f, hit.distance - 0.05f);
        camDist = dist < camDist ? dist : Mathf.Lerp(camDist, dist, 1f - Mathf.Exp(-6f * Time.deltaTime));
        cam.transform.SetPositionAndRotation(pivotSmooth + side + back * camDist, rot);
        fov = Mathf.Lerp(fov, me.wantAim ? T.aimFieldOfView : T.fieldOfView, 1f - Mathf.Exp(-12f * Time.deltaTime));
        cam.fieldOfView = fov;

        if (view != 0)
        {
            // the camera isn't behind you: shots go where the soldier aims
            me.aimPoint = me.Eye + Quaternion.Euler(-pitch, yaw, 0) * Vector3.forward * 100f;
            me.hasAimPoint = true;
            return;
        }
        // what the crosshair points at, so bullets go where you look (not where the rifle happens to point)
        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f));
        ray.origin += ray.direction * (camDist + 0.4f);
        me.aimPoint = Physics.Raycast(ray, out var aimHit, 200f, ~0, QueryTriggerInteraction.Ignore) && aimHit.collider.GetComponentInParent<Soldier>() != me
            ? aimHit.point : ray.origin + ray.direction * 200f;
        me.hasAimPoint = true;
    }

    /// Bunker: after you die, the camera follows a squadmate (or whoever is left).
    void Spectate()
    {
        var t = Bunker.BunkerMatch.I.SpectateTarget(me);
        float ty = t != null ? t.aimYaw : yaw;
        Vector3 pivot = (t != null ? t.transform.position : transform.position) + Vector3.up * 1.7f;
        Quaternion rot = Quaternion.Euler(14f, ty, 0);
        Vector3 back = rot * Vector3.back;
        float dist = 3.2f;
        if (Physics.SphereCast(pivot, 0.2f, back, out var hit, dist, ~0, QueryTriggerInteraction.Ignore) && hit.collider.GetComponentInParent<Soldier>() == null)
            dist = Mathf.Max(0.4f, hit.distance - 0.05f);
        pivotSmooth = Vector3.Lerp(pivotSmooth, pivot, 1f - Mathf.Exp(-8f * Time.deltaTime));
        cam.transform.SetPositionAndRotation(pivotSmooth + back * dist + rot * Vector3.right * 0.4f, rot);
        cam.fieldOfView = T.fieldOfView;
    }

    void Footsteps()
    {
        if (Bunker.BunkerMatch.I != null) return;     // the bunker gives every soldier footsteps
        float speed = me.Velocity.magnitude;
        if (speed < 0.5f || me.Prone || me.Dead || Fx.I.steps == null || Fx.I.steps.Length == 0) return;
        float interval = Mathf.Lerp(0.6f, 0.28f, Mathf.InverseLerp(1.5f, 6.6f, speed));
        if (Time.time - lastStep < interval) return;
        lastStep = Time.time;
        stepLeft = !stepLeft;
        float vol = me.Crouched ? 0.15f : Mathf.Lerp(0.25f, 0.6f, speed / 6.6f);
        Fx.I.Play(Fx.I.steps[Random.Range(0, Fx.I.steps.Length)], transform.position, vol, stepLeft ? 0.97f : 1.03f);
    }
}
