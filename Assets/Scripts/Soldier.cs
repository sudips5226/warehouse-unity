using UnityEngine;

/// One soldier: moves with a CharacterController, plays the Mixamo moves through the Animator,
/// holds the rifle with both hands (IK), shoots, gets hit, dies and comes back.
/// The player's touch controls or a bot fill in the "wants" fields every frame.
[RequireComponent(typeof(CharacterController))]
public class Soldier : MonoBehaviour
{
    // ---- set up by the scene builder ----
    public Animator anim;
    public Transform gun;           // rifle, origin at the right-hand grip, pointing along +z
    public Transform muzzle;
    public Transform foregrip;      // where the left hand holds the rifle
    public Renderer[] bodyRenderers;
    public float turnClipLength;        // the turn-on-the-spot moves' length (s); 0 = no such moves, the body just swings round
    public float crouchTurnClipLength;
    public float proneTurnClipLength;   // lying down: the turn moves' length (s) and how far they turn the body (degrees); 0 = none
    public float proneTurnAngle;
    public float freeWalkClipSpeed, freeRunClipSpeed;   // running free: the walk and run moves' own speeds (m/s) if not Mixamo's (0 = Mixamo's)
    public Vector3[] soles;             // the soles under the heels and balls of the feet, measured by the builder (SoldierLegs)
    public AnimationClip[] groundClips; // ...and how low each move puts each foot on this soldier (x left, y right; m over the feet line)
    public Vector2[] groundLows;

    // ---- who ----
    public int team;
    public string callsign = "BOT";
    public bool isPlayer;

    // ---- wants, filled in by the player or a bot ----
    [HideInInspector] public Vector2 moveInput;   // stick: x right, y forward (relative to aimYaw), length 0..1
    [HideInInspector] public float aimYaw;        // degrees, world
    [HideInInspector] public float aimPitch;      // degrees, up is positive
    [HideInInspector] public bool wantSprint, wantFire, wantAim, wantJump;
    [HideInInspector] public bool wantWalk;       // walk, however far the stick is pushed
    [HideInInspector] public Vector3 aimPoint;    // what the shots fly to
    [HideInInspector] public bool hasAimPoint;
    [HideInInspector] public int leanTarget;      // peeking: -1 left, 0 straight, 1 right

    // ---- state ----
    public float health = 100f;
    public bool Dead { get; private set; }
    public bool Crouched { get; private set; }
    public bool Prone { get; private set; }
    public int ammo = 30;
    public bool Reloading => reloadLeft > 0f;
    public int kills, deaths;
    public float lastHitTime = -10f;
    public Vector3 lastHitFrom;

    // ---- bunker extras (battle royale) ----
    public bool noRespawn;                 // dead stays dead
    public int grenades = -1;              // -1 = as many as you like
    public Light torch;                    // a head torch (PlaceTorch keeps it on the head, shining where the head looks)
    public bool torchOn;
    public float speedScale = 1f;          // wading through water slows you
    [HideInInspector] public float inGasUntil;
    [HideInInspector] public Soldier lastAttacker;
    [HideInInspector] public string deathCause;
    float flinch;                          // 1 just after a hit, gone about half a second later
    public float Flinch => flinch;
    public float LastShotTime => lastShot;
    public bool HasKey => Bunker.BunkerMatch.I != null && Bunker.BunkerMatch.I.world != null && Bunker.BunkerMatch.I.world.key != null && Bunker.BunkerMatch.I.world.key.holder == this;
    public const float LimpBelow = 10f;

    // ---- guns (the bunker has a few; the warehouse uses the rifle) ----
    public enum Gun { Rifle, Smg, Marksman, Shotgun }
    public struct GunStats
    {
        public string name;
        public float interval, damage, hipSpread, aimSpread, reload, falloff;
        public float climb, drift;     // recoil per shot (degrees): up, and right (times the gun's fixed side pattern)
        public int mag, pellets;
    }
    public static GunStats Stats(Gun g)
    {
        switch (g)
        {
            case Gun.Smg: return new GunStats { name = "SMG", interval = 0.066f, damage = 15f, hipSpread = 1.9f, aimSpread = 0.6f, reload = 1.9f, falloff = 22f, mag = 35, pellets = 1, climb = 0.38f, drift = 0.14f };
            case Gun.Marksman: return new GunStats { name = "MARKSMAN", interval = 0.32f, damage = 46f, hipSpread = 2.2f, aimSpread = 0.08f, reload = 2.6f, falloff = 80f, mag = 12, pellets = 1, climb = 2.4f, drift = 0.35f };
            case Gun.Shotgun: return new GunStats { name = "SHOTGUN", interval = 0.85f, damage = 13f, hipSpread = 3.6f, aimSpread = 3.0f, reload = 3.0f, falloff = 10f, mag = 6, pellets = 9, climb = 3.2f, drift = 0.4f };
            default: return new GunStats { name = "RIFLE", interval = 0.09f, damage = 20f, hipSpread = 1.4f, aimSpread = 0.25f, reload = 2.2f, falloff = 45f, mag = 30, pellets = 1, climb = 0.55f, drift = 0.16f };
        }
    }
    /// The side kick of shots 1, 2, 3... of a spray (times the gun's drift): mostly right, the same every time,
    /// so a player can learn to pull against it, PUBG style.
    static readonly float[] SidePattern = { 0.2f, 0.6f, 1.0f, 0.8f, 0.3f, -0.3f, 0.4f, 0.9f, 1.2f, 0.6f, -0.2f, 0.3f, 0.8f, 1.0f, 0.2f, -0.4f };
    int burstShot;                 // shots in this spray
    Vector2 recoilPending;         // degrees (up, right) the player's view still has to climb
    Vector2 botKick;               // bots: how far their shots have climbed off their aim (eases back when they stop)
    /// The player: how far the view climbs from the shots since the last call (degrees up, degrees right).
    public Vector2 TakeRecoil() { var r = recoilPending; recoilPending = Vector2.zero; return r; }
    public int ShotsFired { get; private set; }

    public Gun gunKind = Gun.Rifle;
    public GunStats G => Stats(gunKind);
    public int Mag => G.mag;

    /// Swap to another gun (a full magazine of it).
    public void TakeGun(Gun g)
    {
        gunKind = g;
        ammo = Stats(g).mag;
        reloadLeft = 0f;
    }
    public bool Limping => !Dead && health < LimpBelow;

    // natural pace (Sudip, Dec 21): the speeds the Mixamo moves' own steps carry the soldier at, each move
    // played at its normal speed (measured on our soldier by the build; before, the moves were sped up to
    // walk 1.77, run 4.42, sprint 6.63 and crouch 1.88 m/s)
    public const float WalkSpeed = 1.64f, RunSpeed = 4.27f, SprintSpeed = 5.48f;
    public const float CrouchSpeed = 1.61f, ProneForward = 0.22f, ProneBack = 0.41f;
    // facing the aim (in a fight, aiming or crouched), how fast each direction's steps go compared with going
    // forward: forward, forward left, left, back left, back, back right, right, forward right (measured too)
    static readonly float[] RunDirs = { 1f, 0.6f, 0.91f, 1f, 1f, 0.98f, 0.89f, 0.88f };
    static readonly float[] WalkDirs = { 1f, 1f, 1f, 1f, 0.97f, 1f, 1f, 1f };
    static readonly float[] CrouchDirs = { 1f, 0.63f, 0.85f, 0.6f, 0.64f, 1f, 0.67f, 1f };

    /// The share of the forward speed this soldier's steps carry it in the stick's direction (natural pace).
    static float DirFactor(float[] table, Vector2 move)
    {
        if (move.sqrMagnitude < 1e-4f) return 1f;
        // 0 = forward, counting round to the left, in eighths
        float a = Mathf.Repeat(Mathf.Atan2(-move.x, move.y) * Mathf.Rad2Deg, 360f) / 45f;
        int i = Mathf.FloorToInt(a) % 8;
        return Mathf.Lerp(table[i], table[(i + 1) % 8], a - Mathf.Floor(a));
    }
    /// Running free, the arms swing at this share of the legs' pace (1 = in step with the legs).
    public const float ArmSwing = 0.67f;
    const float Gravity = 20f, JumpSpeed = 5.2f;
    public const int MagSize = 30;
    const float ShotInterval = 0.09f, ReloadTime = 2.2f;

    CharacterController cc;
    float vy;
    Vector3 velocity;            // world, horizontal
    float bodyYaw;
    float bodyAimYaw, bodyAimPitch;   // where the head and rifle point: they follow the aim a moment behind (weight)
    float lastShot = -10f, combatUntil;
    float reloadLeft, throwLeft, proneSwitch;
    float respawnAt;
    Vector3 spawnPos;
    float spawnYaw;
    float ikWeight = 1f;          // both hands on the rifle
    float lowered;                // 0 = rifle up, 1 = rifle carried low (running out of a fight)
    float freeLook;               // 0 = head and chest follow the aim, 1 = they look the way the body faces (running free)
    Vector3 shoulderLocal = new Vector3(0.18f, 1.42f, 0.05f);   // right shoulder, in this soldier's space
    Matrix4x4 gunInHand = Matrix4x4.identity;
    bool haveGunInHand;
    Pose gunPose;                 // rifle pose from the IK pass, in this soldier's space
    bool haveGunPose;             // false until the IK pass has run once (an empty Pose has an invalid rotation)
    Transform rHand, rUpperArm, head;
    float kick;
    float lean;                   // -1..1, smoothed from leanTarget
    float crouchLean;             // degrees the back bends forward when crouched (PUBG style)
    Transform[] spineBones;       // bent sideways when peeking
    Transform chestTop;           // the last of them: the arms hang from it

    // peeking (from the Godot build): the upper body bends about 28 degrees at the waist, the head stays a little more upright
    static MoveTuning T => MoveTuning.I;     // the numbers you can tune by eye (Trial > Move tuning sliders)

    static readonly int MoveX = Animator.StringToHash("MoveX"), MoveZ = Animator.StringToHash("MoveZ");
    static readonly int CrouchP = Animator.StringToHash("Crouch"), ProneP = Animator.StringToHash("Prone");
    static readonly int GroundedP = Animator.StringToHash("Grounded"), DeadP = Animator.StringToHash("Dead");
    static readonly int DeathIndexP = Animator.StringToHash("DeathIndex"), ReloadP = Animator.StringToHash("Reload");
    static readonly int ThrowP = Animator.StringToHash("Throw"), HitP = Animator.StringToHash("Hit");
    static readonly int CombatP = Animator.StringToHash("Combat"), SpeedP = Animator.StringToHash("Speed"), PaceP = Animator.StringToHash("Pace");
    static readonly int ArmPaceP = Animator.StringToHash("ArmPace"), GaitP = Animator.StringToHash("Gait");
    float gait = 1f;              // how much faster than their own pace the moving moves play (PaceFor, within PlayMin..PlayMax)
    float strideWarp = 1f;        // how much longer than the moves' own the steps are made (SoldierLegs): the rest of the speed
    /// How much slower or faster than recorded a move may play: past these it looks like slow motion or like
    /// cartoonish quick steps, so the rest of a speed gap is made up with longer or shorter steps (stride warping).
    public const float PlayMin = 0.9f, PlayMax = 1.12f;
    static readonly int TurnP = Animator.StringToHash("Turn"), TurnPaceP = Animator.StringToHash("TurnPace");
    int armsLayer = -1;           // the slower arm swing (SoldierBuilder), -1 if the controller hasn't got it

    // turning on the spot: standing still, the chest twists after the aim; past a limit the feet step round
    // (the Mixamo turn moves) while the body turns over the same time, smoothly from start to stop
    float turnT = -1f;            // 0..1 through a turn, -1 = not turning
    float turnFrom, turnAmount, turnDur, turnPace = 1f, turnCooldown;
    float aimSteady, lastAimYaw;  // how long the aim has stayed put (s)
    public bool TurningOnSpot => turnT >= 0f;

    // leaning while running out of a fight: into turns, forward when speeding up, back when stopping
    float bank, tiltFwd, lastBodyYaw;
    Vector3 lastVelocity;
    float weightDip;              // how far the hips sink as the body takes a start or a stop (m)
    float landDip, landV;         // landing: how far the knees give (m), and how fast they are coming back
    float hipsStand = -1f;        // how high the hips are over the feet standing or running (m), followed as the soldier moves
    bool jumping;                 // took off and not yet landed
    static readonly int InAirS = Animator.StringToHash("In the air");
    float hipYaw;                 // orientation warping: how far the hips and legs turn towards the way the body goes, facing the aim (degrees)
    float legDir;                 // ...the one of the 8 moves (forward, forward right, ... every 45 degrees) the legs play
    static readonly int StandingS = Animator.StringToHash("Standing"), FreeRunS = Animator.StringToHash("Free run"), CrouchingS = Animator.StringToHash("Crouching");
    Transform hips;

    // the legs: feet on the real ground, held where they land, hips down or up to reach (SoldierLegs)
    SoldierLegs legs;
    public SoldierLegs Legs => legs;
    bool posedNow;                // the Animator posed the body this frame (LateUpdate may bend it further)
    Vector3 hipsAfter;            // where LateUpdate left the hips: still there next frame = the Animator didn't pose the body

    public bool InCombat => Time.time < combatUntil;
    /// Keep fighting (body on the aim, 8-way moves) for at least this long, as a shot would; the movement lab uses it.
    public void StayInFight(float seconds) => combatUntil = Mathf.Max(combatUntil, Time.time + seconds);
    /// The Animator posed the bones this frame (it skips that for soldiers off screen): only then may the
    /// script bend them further, or the bends would pile up frame after frame.
    bool Posed => (anim.cullingMode == AnimatorCullingMode.AlwaysAnimate ||
                   (bodyRenderers != null && bodyRenderers.Length > 0 && bodyRenderers[0] != null && bodyRenderers[0].isVisible))
                  && (hips == null || hips.localPosition != hipsAfter);
    public Vector3 Eye => transform.position + Vector3.up * EyeHeight + transform.right * (lean * T.peekShift);
    public float Lean => lean;
    public float EyeHeight => Prone ? 0.45f : Crouched ? 1.15f : 1.6f;
    public Vector3 Velocity => velocity;

    void Awake() => Init();

    void Init()
    {
        cc = GetComponent<CharacterController>();
        spawnPos = transform.position;
        spawnYaw = transform.eulerAngles.y;
        bodyYaw = aimYaw = bodyAimYaw = spawnYaw;
        rHand = anim.GetBoneTransform(HumanBodyBones.RightHand);
        rUpperArm = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
        head = anim.GetBoneTransform(HumanBodyBones.Head);
        hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        lastAimYaw = lastBodyYaw = bodyYaw;
        var spine = new System.Collections.Generic.List<Transform>();
        foreach (var b in new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest })
        {
            var t = anim.GetBoneTransform(b);
            if (t != null) spine.Add(t);
        }
        spineBones = spine.ToArray();
        chestTop = spineBones.Length > 0 ? spineBones[spineBones.Length - 1] : null;
        var relay = anim.gameObject.GetComponent<SoldierIK>();
        if (relay == null) relay = anim.gameObject.AddComponent<SoldierIK>();
        relay.owner = this;
        armsLayer = anim.GetLayerIndex("Arms");
        legs = new SoldierLegs(transform, anim, soles, groundClips, groundLows);
        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
    }

    public void SetSpawn(Vector3 pos, float yaw)
    {
        spawnPos = pos;
        spawnYaw = yaw;
    }

    // ------------------------------------------------------------------ movement

    void Update()
    {
        float dt = Time.deltaTime;
        if (Dead)
        {
            if (!noRespawn && Time.time > respawnAt) Respawn();
            return;
        }
        if (wantFire || wantAim) combatUntil = Time.time + 1.2f;

        // where to go: the stick is relative to where the soldier aims
        Vector3 fwd = Quaternion.Euler(0, aimYaw, 0) * Vector3.forward;
        Vector3 right = Quaternion.Euler(0, aimYaw, 0) * Vector3.right;
        Vector3 wish = fwd * moveInput.y + right * moveInput.x;
        float stick = Mathf.Clamp01(moveInput.magnitude);
        if (wish.sqrMagnitude > 1e-4f) wish.Normalize();

        bool sprinting = wantSprint && !Limping && !Crouched && !Prone && !InCombat && !Reloading && stick > 0.5f && moveInput.y > 0.6f * stick;
        float top;
        // the tuned speeds (Move tuning sliders, PUBG-like); the moves are played faster to match (PaceFor)
        if (Prone) top = (moveInput.y >= 0 ? ProneForward : ProneBack) * (T.proneSpeed / ProneForward);
        else if (Crouched) top = T.crouchSpeed;
        else if (sprinting) top = T.sprintSpeed;
        else top = (stick < 0.55f || wantWalk) ? T.walkSpeed : T.runSpeed;
        if (wantAim && !Prone) top = Mathf.Min(top, Crouched ? T.crouchSpeed : T.walkSpeed);
        // facing the aim, sideways and backwards steps carry the soldier at their own share of the speed
        if (!Prone && (InCombat || wantAim || Crouched) && !sprinting)
            top *= DirFactor(Crouched ? CrouchDirs : top > T.walkSpeed + 0.1f ? RunDirs : WalkDirs, moveInput);
        // wading slows you; below 10% health you limp: a little slower, with an uneven stride
        top *= speedScale;
        if (Limping) top *= 0.8f * (0.8f + 0.2f * Mathf.Abs(Mathf.Sin(Time.time * 5.5f)));
        if (Prone && Mathf.Abs(moveInput.y) < 0.2f) wish = Vector3.zero;   // no crawling sideways
        if (Prone) wish = fwd * Mathf.Sign(moveInput.y) * (wish == Vector3.zero ? 0 : 1);
        if (Time.time < proneSwitch) wish = Vector3.zero;                 // getting down or up

        Vector3 target = wish * top * Mathf.Clamp01(stick * 1.6f);
        // weight: about half a second to get up to a run, a little less to stop
        // weight: the Move tuning sliders say how long it takes to get up to a run and to stop from one
        float accel = !cc.isGrounded ? 3f : target.sqrMagnitude > velocity.sqrMagnitude
            ? T.runSpeed / Mathf.Max(0.05f, T.speedUpTime) : T.runSpeed / Mathf.Max(0.05f, T.stopTime);
        bool wasStill = velocity.sqrMagnitude < 0.0025f;
        velocity = Vector3.MoveTowards(velocity, target, accel * dt);
        // the first step from standing: the walk or run starts where the foot ahead holds the ground and the one
        // behind pushes off (the blends start their moves with the left foot leading: 0, or the right: 0.5)
        if (wasStill && velocity.sqrMagnitude >= 0.0025f && cc.isGrounded && !Prone && turnT < 0f && dt > 0f) FirstStep(target);

        // facing. Standing still: the chest twists after the aim and the feet step round past a limit (turning
        // on the spot). Moving: in a fight the body faces the aim; otherwise it turns to run the way it's going.
        float aimRate = Mathf.Abs(Mathf.DeltaAngle(lastAimYaw, aimYaw)) / Mathf.Max(dt, 1e-4f);
        aimSteady = aimRate < 20f ? aimSteady + dt : 0f;
        lastAimYaw = aimYaw;
        float turnLen = Prone ? proneTurnClipLength : Crouched ? crouchTurnClipLength : turnClipLength;
        bool still = cc.isGrounded && Time.time >= proneSwitch && target.sqrMagnitude < 0.01f && velocity.sqrMagnitude < 0.09f
                     && (!Prone || proneTurnAngle > 1f);
        if (still && turnLen > 0f) TurnOnSpot(dt, turnLen);
        else
        {
            turnT = -1f;
            float wantYaw = bodyYaw;
            if (InCombat || Prone || wantAim) wantYaw = aimYaw;
            else if (velocity.sqrMagnitude > 0.3f) wantYaw = Mathf.Atan2(velocity.x, velocity.z) * Mathf.Rad2Deg;
            float turnRate = Prone ? 90f : 540f;
            bodyYaw = Mathf.MoveTowardsAngle(bodyYaw, wantYaw, turnRate * dt);
        }
        transform.rotation = Quaternion.Euler(0, bodyYaw, 0);

        // orientation warping: facing the aim, the legs play just one of the 8 moves (the nearest to the way the body
        // goes) and the hips and legs turn the rest of the way (up to hipTurn), the spine turning back so the chest
        // and rifle stay on the aim. Two moves blended half and half step out of time with each other (the legs
        // scissor); one move turned a little steps cleanly. The move changes only 8 degrees past half way to the next.
        float wantHip = 0f;
        float moving = velocity.magnitude;
        if ((InCombat || wantAim) && !Prone && cc.isGrounded && turnT < 0f && moving > 0.3f && T.hipTurn > 0.5f)
        {
            float a = Mathf.DeltaAngle(bodyYaw, Mathf.Atan2(velocity.x, velocity.z) * Mathf.Rad2Deg);
            if (Mathf.Abs(Mathf.DeltaAngle(legDir, a)) > 22.5f + 8f) legDir = Mathf.Round(a / 45f) * 45f;
            wantHip = Mathf.Clamp(Mathf.DeltaAngle(legDir, a), -T.hipTurn, T.hipTurn) * Mathf.InverseLerp(0.3f, 1.2f, moving);
        }
        hipYaw = dt > 0f ? Mathf.MoveTowardsAngle(hipYaw, wantHip, 150f * dt) : wantHip;

        // jumping and falling
        if (cc.isGrounded)
        {
            vy = -2f;
            jumping = false;
            if (wantJump && !Prone)
            {
                if (Crouched) SetCrouch(false);
                else { vy = JumpSpeed; jumping = true; }
            }
        }
        else vy -= Gravity * dt;
        wantJump = false;
        bool wasGrounded = cc.isGrounded;
        float fallSpeed = -vy;
        cc.Move((velocity + Vector3.up * vy) * dt);
        // landing: the knees give with the fall (deeper the harder it lands), then push back up
        if (!wasGrounded && cc.isGrounded && fallSpeed > 3f && !Prone)
            landV = Mathf.Max(landV, 26f * Mathf.Min(0.16f, (fallSpeed - 2f) * T.landingDip));   // (peaks ~0.1 s later at about the given depth)
        // down stairs and slopes the capsule would leave the ground for a moment at every bump (the jump pose
        // flickered on): hold it onto ground that is within a step below
        if (wasGrounded && !cc.isGrounded && vy <= 0f && dt > 0f)
        {
            float r = cc.radius * 0.9f;
            Vector3 o = transform.position + Vector3.up * (r + 0.05f);
            if (Physics.SphereCast(o, r, Vector3.down, out var below, cc.stepOffset + 0.05f, ~0, QueryTriggerInteraction.Ignore)
                && below.normal.y > 0.5f && !(below.collider is CharacterController))
                cc.Move(Vector3.down * below.distance);
        }

        // shooting and reloading
        if (reloadLeft > 0f)
        {
            reloadLeft -= dt;
            if (reloadLeft <= 0f) ammo = Mag;
        }
        if (throwLeft > 0f) throwLeft -= dt;
        if (wantFire && !Reloading && throwLeft <= 0f && Time.time - lastShot >= G.interval && Time.time > proneSwitch)
        {
            if (ammo > 0) Shoot();
            else Reload();
        }
        kick = Mathf.MoveTowards(kick, 0f, dt * 3f);
        if (Time.time - lastShot > 0.15f) botKick = Vector2.MoveTowards(botKick, Vector2.zero, dt * 12f);
        // the head and rifle swing after the aim, a fraction of a second behind
        float follow = 1f - Mathf.Exp(-16f * dt);
        bodyAimYaw = Mathf.LerpAngle(bodyAimYaw, aimYaw, follow);
        bodyAimPitch = Mathf.Lerp(bodyAimPitch, aimPitch, follow);
        flinch = Mathf.MoveTowards(flinch, 0f, dt * 1.8f);

        // hands: both on the rifle except while reloading or throwing
        float wantIk = (Reloading || throwLeft > 0f) ? 0f : 1f;
        ikWeight = Mathf.MoveTowards(ikWeight, wantIk, dt * (wantIk > ikWeight ? 3f : 6f));
        float wantLow = (!InCombat && !wantAim && velocity.magnitude > T.carryFromSpeed && !Prone) ? 1f : 0f;
        lowered = Mathf.MoveTowards(lowered, wantLow, dt * 3f);
        // out of a fight the body turns to face the way it moves; the head goes with it instead of staying on the camera
        bool lookFree = !(InCombat || wantAim || Crouched || Prone) && velocity.magnitude > 0.3f;
        freeLook = Mathf.MoveTowards(freeLook, lookFree ? 1f : 0f, dt * T.headTurnSpeed);

        // peeking: not while lying down, running free or dead
        float wantLean = (Prone || (!InCombat && !wantAim && velocity.magnitude > 2.5f)) ? 0f : Mathf.Clamp(leanTarget, -1, 1);
        lean = Mathf.MoveTowards(lean, wantLean, dt * 4f);
        crouchLean = Mathf.MoveTowards(crouchLean, CrouchLeanFor(velocity.magnitude), dt * 60f);

        // animation: the move in the soldier's own frame, in metres a second (the blend trees use the clip speeds)
        // the blend trees pick moves by the speeds their own steps go at, so they're told the speed divided by
        // the pace, and the moves play at that pace (Gait): same steps, quicker, feet still planted
        // ...but never past PlayMin..PlayMax of their own pace: in the 8-way blends a clamped pace just moves the
        // blend to the neighbouring moves' speeds; running free, the steps are lengthened or shortened instead
        gait = Mathf.Clamp(PaceFor(velocity.magnitude), PlayMin, PlayMax);
        Vector3 local = Quaternion.Euler(0, -(bodyYaw + hipYaw), 0) * velocity / gait;
        float warp = SetMoveParams(local, !(InCombat || wantAim || Crouched || Prone), dt);
        anim.SetFloat(GaitP, gait);
        anim.SetBool(CrouchP, Crouched);
        anim.SetBool(ProneP, Prone);
        // grounded for the moves: on the ground, or just bumping down a stair or a slope (not the top of a jump), or
        // about to land (the legs reach for the ground over the last tenth of a second instead of after it)
        anim.SetBool(GroundedP, cc.isGrounded || !jumping && vy > -3f && vy < 0f || LandingSoon());
        anim.speed = StrideFor(velocity.magnitude);
        // the stride sliders play the moves faster or slower than the ground needs: the steps get shorter or longer
        strideWarp = warp / Mathf.Max(0.1f, anim.speed);
        // running free the animated arms carry the rifle: they swing slower than the legs (the arms layer)
        if (armsLayer >= 0) anim.SetLayerWeight(armsLayer, lowered * ikWeight * T.runningArmsCarry);
        anim.SetInteger(TurnP, turnT >= 0f ? (turnAmount < 0f ? -1 : 1) : 0);
        anim.SetFloat(TurnPaceP, turnPace);
        RunLean(dt);
    }

    /// Standing still. The aim can swing a little past the body (the chest twists and the rifle follows);
    /// past the limit, or in a fight once the aim has stayed put, the feet step round and the body turns to
    /// face the aim, starting and stopping smoothly over the turn move's own time. A fast swipe drags the
    /// body round at once (the steps play faster) so the rifle never points too far off the chest.
    void TurnOnSpot(float dt, float clipLen)
    {
        bool fight = InCombat || wantAim;
        float off = Mathf.DeltaAngle(bodyYaw, aimYaw);
        float start = Prone ? T.proneTurnStart : Crouched ? T.crouchTurnStart : fight ? T.turnStart : T.turnStartRelaxed;
        float most = Prone ? T.proneTurnStart + 15f : T.turnMax;        // lying down the chest can't twist far: the body is dragged sooner
        turnCooldown -= dt;
        if (turnT < 0f && turnCooldown <= 0f)
        {
            bool settle = fight && Mathf.Abs(off) > T.settleAngle && aimSteady > T.settleAfter;
            if (Mathf.Abs(off) > start || settle) BeginTurn(off, clipLen);
        }
        bool dragged = false;
        if (turnT >= 0f)
        {
            turnT += dt / turnDur;
            float k = Mathf.Clamp01(turnT);
            k = k * k * (3f - 2f * k);                       // ease in and out
            float along = turnFrom + turnAmount * k;
            // only ever forward through the turn (a swipe may already have dragged the body further)
            if (Mathf.DeltaAngle(bodyYaw, along) * turnAmount > 0f) bodyYaw = along;
            if (turnT >= 1f) { turnT = -1f; turnCooldown = 0.15f; }
        }
        off = Mathf.DeltaAngle(bodyYaw, aimYaw);
        if (Mathf.Abs(off) > most)
        {
            if (turnT < 0f) BeginTurn(off, clipLen);
            bodyYaw = aimYaw - Mathf.Sign(off) * most;
            dragged = true;
        }
        // the turning steps keep up with the body (quick turns play them fast); turnStepCap can hold them nearer the
        // move's own pace (1.12), at the cost of planted feet sliding a little more as the body turns ahead of them
        turnPace = turnT < 0f ? 1f : Mathf.Clamp((clipLen / turnDur) * (dragged ? 1.6f : 1f), PlayMin, T.turnStepCap);
    }

    void BeginTurn(float off, float clipLen)
    {
        turnFrom = bodyYaw;
        turnAmount = Mathf.Clamp(off, -120f, 120f);
        // the moves turn 90 degrees (lying down, their own angle); smaller turns take a little less time, bigger
        // ones a little more. Lying down the turn plays at the move's own pace (a crawl round can't be hurried).
        float moveAngle = Prone ? Mathf.Max(10f, proneTurnAngle) : 90f;
        turnDur = clipLen * Mathf.Clamp(Mathf.Abs(turnAmount) / moveAngle, 0.6f, 1.2f) / (Prone ? 1f : Mathf.Max(0.1f, T.turnSpeed));
        turnT = 0f;
    }

    /// Running out of a fight, the whole body (from the feet up) leans into turns like a runner does, forward
    /// as it speeds up and back as it stops. Worked out here, put on the bones in LateUpdate (ApplyBodyTilt).
    void RunLean(float dt)
    {
        float yawRate = Mathf.DeltaAngle(lastBodyYaw, bodyYaw) / Mathf.Max(dt, 1e-4f);
        lastBodyYaw = bodyYaw;
        Vector3 accel = (velocity - lastVelocity) / Mathf.Max(dt, 1e-4f);
        lastVelocity = velocity;
        float speed = velocity.magnitude;
        float wantBank = 0f, wantTilt = 0f;
        bool free = !(InCombat || wantAim || Crouched || Prone) && cc.isGrounded && turnT < 0f;
        // weight: a hard start or stop sinks the hips a little (the legs take the body's push), then they come back
        float push = cc.isGrounded && !Prone ? Mathf.Clamp01(Mathf.Abs(Vector3.Dot(accel, speed > 0.2f ? velocity / speed : (accel.sqrMagnitude > 1e-4f ? accel.normalized : Vector3.zero))) / 20f) : 0f;
        float wantDip = push * T.weightDip;
        weightDip = Mathf.Lerp(weightDip, wantDip, 1f - Mathf.Exp(-(wantDip > weightDip ? 14f : 5f) * dt));
        // the landing give: the knees bend and spring back (about a third of a second, a touch of overshoot)
        landV += (-landDip * 120f - landV * 18f) * dt;
        landDip = Mathf.Max(-0.01f, landDip + landV * dt);
        if (free)
        {
            // sideways push of the turn (m/s2); a runner leans about half as far as the physics would say
            float side = speed * yawRate * Mathf.Deg2Rad;
            wantBank = Mathf.Clamp(Mathf.Atan2(side, 9.81f) * Mathf.Rad2Deg * 0.5f, -T.runBank, T.runBank);
            Vector3 ahead = speed > 0.2f ? velocity / speed : transform.forward;
            wantTilt = Mathf.Clamp(Vector3.Dot(accel, ahead) / 9f, -1f, 1f) * T.accelLean;
        }
        float f = 1f - Mathf.Exp(-8f * dt);
        bank = Mathf.Lerp(bank, wantBank, f);
        tiltFwd = Mathf.Lerp(tiltFwd, wantTilt, f);
    }

    /// Free running (out of a fight): the body turns to run the way it's going and plays the forward moves,
    /// the long-stride sprint slowed down for a run, the way the Godot build does it. In a fight (or crouched):
    /// the 8-way moves, with the body facing the aim.
    /// Returns how much longer the steps must be than the free-run moves' own for their feet to keep up with the
    /// ground (1 in a fight, where the blend already picks moves whose steps match).
    float SetMoveParams(Vector3 local, bool free, float dt)
    {
        float damp = dt > 0f ? 0.08f : 0f;
        float speed = new Vector2(local.x, local.z).magnitude;
        if (dt > 0f)
        {
            anim.SetFloat(MoveX, local.x, damp, dt);
            anim.SetFloat(MoveZ, local.z, damp, dt);
            anim.SetFloat(SpeedP, speed, damp, dt);
        }
        else
        {
            anim.SetFloat(MoveX, local.x);
            anim.SetFloat(MoveZ, local.z);
            anim.SetFloat(SpeedP, speed);
        }
        anim.SetBool(CombatP, !free);
        // the free-run tree: idle at 0, walk at WalkSpeed, sprint clip from RunSpeed; play the clips at the pace that keeps the feet planted
        float walkClip = freeWalkClipSpeed > 0.1f ? freeWalkClipSpeed : WalkSpeed;     // other moves (MoCap Online trial) step at their own speeds
        float runClip = freeRunClipSpeed > 0.1f ? freeRunClipSpeed : SprintSpeed;
        float clipSpeed;
        if (speed <= WalkSpeed) clipSpeed = walkClip;
        else if (speed < RunSpeed) clipSpeed = Mathf.Lerp(walkClip, runClip, (speed - WalkSpeed) / (RunSpeed - WalkSpeed));
        else clipSpeed = runClip;
        // up to a walk the blend with standing still shortens the steps by itself: the walk plays at its own pace
        float pace = speed > WalkSpeed ? Mathf.Clamp(speed / clipSpeed, 0.5f, 2.2f) : 1f;
        float ideal = pace * gait, play = free ? Mathf.Clamp(ideal, PlayMin, PlayMax) : gait;
        anim.SetFloat(PaceP, play);
        anim.SetFloat(ArmPaceP, free ? play * ArmSwing : gait);
        return free ? ideal / play : 1f;
    }

    /// What the soldier is doing, in words, for the practice ground (so you can say which move looks wrong).
    public string MoveReport()
    {
        if (Dead) return "DEAD";
        string posture = Prone ? (Time.time < proneSwitch ? "GETTING DOWN/UP" : "PRONE") : Crouched ? "CROUCHED" : !cc.isGrounded ? "IN THE AIR" : "STANDING";
        Vector3 local = Quaternion.Euler(0, -bodyYaw, 0) * velocity;
        float speed = new Vector2(local.x, local.z).magnitude;
        string gaitName = speed < 0.3f ? "still" : Prone ? "crawl" : Crouched ? "crouch walk" : speed < (T.walkSpeed + T.runSpeed) * 0.5f ? "walk"
                        : speed < (T.runSpeed + T.sprintSpeed) * 0.5f ? "run" : "sprint";
        string dir = "";
        if (speed >= 0.3f)
        {
            float a = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            string[] names = { "forward", "forward right", "right", "back right", "back", "back left", "left", "forward left" };
            dir = " " + names[Mathf.RoundToInt(Mathf.Repeat(a, 360f) / 45f) % 8];
        }
        bool free = !(InCombat || wantAim || Crouched || Prone);
        string mode = Prone || Crouched ? "" : free ? "  |  FREE (rifle down, body turns to run)" : "  |  FIGHT (faces aim, 8-way)";
        string extra = (turnT >= 0f ? (turnAmount < 0f ? "  |  TURN L" : "  |  TURN R") : "")
                     + (Mathf.Abs(bank) > 1f ? $"  |  LEAN {bank:0}" : "")
                     + (wantAim ? "  |  AIM" : "") + (Mathf.Abs(lean) > 0.05f ? (lean > 0 ? "  |  PEEK R" : "  |  PEEK L") : "")
                     + (Reloading ? "  |  RELOAD" : "") + (throwLeft > 0f ? "  |  GRENADE" : "") + (wantFire ? "  |  FIRE" : "");
        return $"{posture}  |  {gaitName}{dir}  {speed:0.0} m/s (steps x{gait:0.00}){mode}{extra}";
    }

    public void SetCrouch(bool on)
    {
        if (Dead) return;
        if (Prone && on) { SetProne(false); return; }
        Crouched = on;
        ResizeCapsule();
    }

    public void SetProne(bool on)
    {
        if (Dead || on == Prone) return;
        Prone = on;
        Crouched = !on && Crouched;
        if (!on) Crouched = true;          // getting up goes through a crouch first
        proneSwitch = Time.time + (on ? 1.1f : 1.3f);
        ResizeCapsule();
    }

    void ResizeCapsule()
    {
        float h = Prone ? 0.6f : Crouched ? 1.25f : 1.8f;
        cc.height = h;
        cc.radius = 0.3f;
        cc.center = new Vector3(0, h / 2f, 0);
    }

    // ------------------------------------------------------------------ guns

    void Shoot()
    {
        var gs = G;
        if (Time.time - lastShot > gs.interval * 2.5f + 0.2f) burstShot = 0;   // a new spray starts the pattern again
        lastShot = Time.time;
        ShotsFired++;
        combatUntil = Time.time + 1.2f;
        ammo--;
        var g = G;
        kick = Mathf.Min(1f, kick + (gunKind == Gun.Shotgun || gunKind == Gun.Marksman ? 0.8f : 0.35f));
        Vector3 from = muzzle.position;
        Vector3 to = hasAimPoint ? aimPoint : from + gun.forward * 100f;
        Vector3 aimDir = (to - from).normalized;
        // recoil: bots' shots climb off their aim (they only partly pull it back); the player's view climbs instead
        if (!isPlayer && botKick.sqrMagnitude > 1e-4f)
            aimDir = Quaternion.LookRotation(aimDir) * Quaternion.Euler(-botKick.x * 0.6f, botKick.y * 0.6f, 0) * Vector3.forward;
        float stance = wantAim ? 0.8f : 1f;
        if (Crouched) stance *= 0.8f;
        if (Prone) stance *= 0.55f;
        Vector2 step = new Vector2(gs.climb * (burstShot < 8 ? 1f : 0.75f), gs.drift * SidePattern[burstShot % SidePattern.Length]) * stance;
        burstShot++;
        recoilPending += step;
        botKick += step;
        float spread = (wantAim ? g.aimSpread : g.hipSpread) + velocity.magnitude * 0.35f;
        if (Crouched || Prone) spread *= 0.7f;
        spread *= 1f + 0.11f * flinch;                 // a hit shakes your aim: about 10% less accurate for a moment
        Vector3 end = from + aimDir * 120f;
        for (int p = 0; p < g.pellets; p++)
        {
            Vector3 dir = Quaternion.Euler(Random.Range(-spread, spread), Random.Range(-spread, spread), 0) * aimDir;
            Vector3 hitEnd = from + dir * 120f;
            if (Physics.Raycast(from, dir, out var hit, 120f, ~0, QueryTriggerInteraction.Ignore))
            {
                hitEnd = hit.point;
                var trap = hit.collider.GetComponentInParent<Bunker.Trap>();
                if (trap != null) trap.Shot(this);
                var other = hit.collider.GetComponentInParent<Soldier>();
                if (other != null && other != this)
                {
                    bool headshot = hit.point.y > other.transform.position.y + other.cc.height * 0.86f;
                    float dmg = headshot ? g.damage * 2f : g.damage;
                    float dist = Vector3.Distance(from, hit.point);
                    if (dist > g.falloff) dmg *= Mathf.Lerp(1f, 0.6f, (dist - g.falloff) / g.falloff);
                    other.TakeHit(dmg, this, headshot);
                    Fx.I.Blood(hit.point, hit.normal);
                }
                else Fx.I.Impact(hit);
            }
            if (p == 0) end = hitEnd;
        }
        Fx.I.Shot(this, muzzle, end);
        if (Bunker.BunkerMatch.I != null) Bunker.SoundBus.Emit(from, gunKind == Gun.Smg ? 50f : 65f, Bunker.SoundKind.Gunshot, this);
    }

    public void Reload()
    {
        if (Reloading || ammo >= Mag || Dead) return;
        reloadLeft = G.reload;
        anim.SetTrigger(ReloadP);
        Fx.I.Play(Fx.I.magOut, transform.position, 0.6f);
        if (Bunker.BunkerMatch.I != null) Bunker.SoundBus.Emit(transform.position, 7f, Bunker.SoundKind.Reload, this);
    }

    public void ThrowGrenade()
    {
        if (throwLeft > 0f || Dead || Reloading || grenades == 0) return;
        if (grenades > 0) grenades--;
        throwLeft = 1.4f;
        anim.SetTrigger(ThrowP);
        Vector3 dir = Quaternion.Euler(-Mathf.Clamp(aimPitch + 18f, -10f, 60f), aimYaw, 0) * Vector3.forward;
        StartCoroutine(Fx.I.ThrowLater(this, 0.55f, dir));
    }

    float protectedUntil;

    public void TakeHit(float dmg, Soldier from, bool headshot)
    {
        if (Dead) return;
        var g = Game.I;
        if (g != null && (g.Waiting || (g.IsPractice && isPlayer))) return;
        if (Time.time < protectedUntil) return;     // a few safe seconds after coming back
        health -= dmg;
        lastHitTime = Time.time;
        lastHitFrom = from != null ? from.transform.position : transform.position;
        if (from != null && from != this) lastAttacker = from;
        flinch = 1f;
        if (from == null) deathCause = "a trap";
        combatUntil = Time.time + 2f;
        anim.SetTrigger(HitP);
        if (health <= 0f) Die(from, headshot);
        else if (isPlayer) Fx.I.Play(Fx.I.hurt, transform.position, 0.5f);
    }

    /// Damage from the bunker itself (water, gas): no flinch, no hit animation.
    public void Hurt(float dmg, string cause)
    {
        if (Dead) return;
        var g = Game.I;
        if (g != null && g.Waiting) return;
        health -= dmg;
        if (health <= 0f)
        {
            deathCause = cause;
            Die(null, false);
        }
    }

    public void Heal(float amount)
    {
        if (!Dead) health = Mathf.Min(100f, health + amount);
    }

    void Die(Soldier killer, bool headshot)
    {
        Dead = true;
        health = 0;
        deaths++;
        if (killer != null && killer != this) killer.kills++;
        Vector3 toKiller = killer != null ? (killer.transform.position - transform.position) : -transform.forward;
        float side = Vector3.SignedAngle(transform.forward, toKiller, Vector3.up);
        int index = Mathf.Abs(side) < 60f ? 0 : Mathf.Abs(side) > 120f ? 1 : 2;   // front, back, side
        if (Prone || Crouched) index = 3;
        anim.SetInteger(DeathIndexP, index);
        anim.SetBool(DeadP, true);
        cc.enabled = false;
        // the body goes limp and falls, pushed the way the last hit came from
        Vector3 push = (transform.position - lastHitFrom);
        push.y = 0f;
        push = (push.sqrMagnitude > 0.01f ? push.normalized : -transform.forward) * 3.5f + Vector3.up * 0.6f;
        if (!Ragdoll.GoLimp(this, push)) { /* no humanoid bones: the death animation plays instead */ }
        respawnAt = Time.time + 5f;
        Game.I.OnKill(killer, this, headshot);
    }

    void Respawn()
    {
        Dead = false;
        protectedUntil = Time.time + 3f;
        health = 100f;
        ammo = Mag;
        reloadLeft = throwLeft = 0f;
        Prone = Crouched = false;
        velocity = Vector3.zero;
        transform.SetPositionAndRotation(spawnPos, Quaternion.Euler(0, spawnYaw, 0));
        bodyYaw = aimYaw = bodyAimYaw = spawnYaw;
        lastAimYaw = lastBodyYaw = spawnYaw;
        turnT = -1f; turnPace = 1f; bank = tiltFwd = 0f; lastVelocity = Vector3.zero;
        legs?.Reset();
        aimPitch = bodyAimPitch = 0;
        burstShot = 0; botKick = recoilPending = Vector2.zero;
        ResizeCapsule();
        cc.enabled = true;
        Ragdoll.Remove(this);
        anim.enabled = true;
        anim.SetBool(DeadP, false);
        anim.Rebind();
        anim.Update(0f);
    }

    // ------------------------------------------------------------------ hands and rifle (IK)

    Vector3 AimDirLocal()
    {
        // standing still the aim may be off the body (turning on the spot); the arms can only follow so far
        return Quaternion.Euler(-Mathf.Clamp(bodyAimPitch, -60f, 60f), Mathf.Clamp(Mathf.DeltaAngle(bodyYaw, bodyAimYaw), -75f, 75f), 0) * Vector3.forward;
    }

    /// Called from the Animator's IK pass (SoldierIK sits next to the Animator).
    public void OnIK(int layer)
    {
        if (layer != 0) return;
        Transform root = transform;
        if (Dead)
        {
            anim.SetLookAtWeight(0);
            anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, 0);
            anim.SetIKPositionWeight(AvatarIKGoal.RightHand, 0);
            return;
        }

        // the body leans to look where the rifle points (spine, chest and head)
        Vector3 aimL = AimDirLocal();
        // running free: look ahead the way the body faces (keeping a little of the aim's up/down)
        Vector3 aheadL = Quaternion.Euler(-Mathf.Clamp(aimPitch, -60f, 60f) * 0.3f, 0, 0) * Vector3.forward;
        Vector3 lookL = Vector3.Slerp(aimL, aheadL, freeLook).normalized;
        Vector3 dirL = lookL;           // the rifle points the same way
        Vector3 eyeW = root.TransformPoint(shoulderLocal + new Vector3(-0.18f, 0.2f, 0));
        anim.SetLookAtPosition(eyeW + root.TransformDirection(lookL) * 20f);
        anim.SetLookAtWeight(1f - lowered * 0.7f, 0.55f, 0.9f, 0f, 0.6f);

        // rifle: stock in the right shoulder, pointing along the aim; carried low when running out of a fight
        Vector3 up = Vector3.up;
        Vector3 lowDir = Quaternion.Euler(38f, -32f, 0) * Vector3.forward;
        Vector3 dir = Vector3.Slerp(dirL, lowDir, lowered).normalized;
        Vector3 g = T.gripFromShoulder;
        Vector3 grip = shoulderLocal + new Vector3(g.x, g.y, 0) + dir * g.z;
        grip += Vector3.Lerp(Vector3.zero, new Vector3(-0.12f, -0.12f, 0.1f), lowered);
        grip -= dir * kick * 0.04f;                                // recoil pushes the rifle back
        Quaternion rot = Quaternion.LookRotation(dir, up) * Quaternion.Euler(-kick * 4f, 0, 0);
        gunPose = new Pose(grip, rot);
        haveGunPose = true;

        Vector3 gripW = root.TransformPoint(grip);
        Quaternion rotW = root.rotation * rot;
        // wrist positions: just behind the pistol grip, and under the handguard
        Vector3 rWrist = gripW + rotW * new Vector3(0.02f, -0.03f, -0.07f);
        Vector3 lWrist = root.TransformPoint(grip) + rotW * (foregripLocal + new Vector3(-0.03f, -0.05f, -0.04f));
        anim.SetIKPosition(AvatarIKGoal.RightHand, rWrist);
        anim.SetIKPosition(AvatarIKGoal.LeftHand, lWrist);
        // running free the animation's own arms carry the rifle (they pump with the stride), so IK lets go
        float handIk = ikWeight * (1f - lowered * T.runningArmsCarry);
        anim.SetIKPositionWeight(AvatarIKGoal.RightHand, handIk);
        anim.SetIKPositionWeight(AvatarIKGoal.LeftHand, handIk);
        // elbows down and out, the way soldiers hold a carbine
        anim.SetIKHintPosition(AvatarIKHint.RightElbow, root.TransformPoint(shoulderLocal + new Vector3(0.25f, -0.35f, 0.05f)));
        anim.SetIKHintPosition(AvatarIKHint.LeftElbow, root.TransformPoint(shoulderLocal + new Vector3(-0.2f, -0.4f, 0.25f)));
        anim.SetIKHintPositionWeight(AvatarIKHint.RightElbow, handIk * T.elbowPull);
        anim.SetIKHintPositionWeight(AvatarIKHint.LeftElbow, handIk * T.elbowPull);
    }

    Vector3 foregripLocal = new Vector3(0, 0.05f, 0.36f);

    void Start()
    {
        if (foregrip != null) foregripLocal = gun.InverseTransformPoint(foregrip.position);
        ResizeCapsule();
    }

    void LateUpdate()
    {
        float dt = Application.isPlaying ? Time.deltaTime : 1f / 30f;
        posedNow = Posed;
        if (rUpperArm != null)
            shoulderLocal = Vector3.Lerp(shoulderLocal, transform.InverseTransformPoint(rUpperArm.position), 0.5f);
        if (gun == null || rHand == null) return;
        PlaceGun();
        ApplyHipTurn();
        AirLift();
        bool legsOn = legs != null && legs.Ok && posedNow;
        if (legsOn)
        {
            // feet on the real ground and held where they land; the hips (and the rifle with them) go down or up to reach
            bool stand = velocity.sqrMagnitude < 0.09f && turnT < 0f;
            legs.Dip = weightDip + landDip;
            legs.SettleDist = T.settleStep;
            float lift = legs.Prepare(dt, LegsWanted, cc.isGrounded, stand, velocity, Crouched ? 1 : 0, strideWarp);
            if (lift != 0f) gun.position += Vector3.up * lift;
        }
        else legs?.Reset();
        ApplyBodyTilt();
        ApplyCrouchLean();
        ApplyLean();
        if (legsOn) legs.Solve();
        PlaceTorch();
        if (hips != null) hipsAfter = hips.localPosition;
    }

    /// How much the legs plant the feet: not lying down or getting down or up (the crawl drags them), not dead.
    float LegsWanted => (Dead || Prone || Time.time < proneSwitch) ? 0f : T.footPlanting;

    /// The torch sits on the helmet, a little above and in front of the eyes, and shines where the head looks:
    /// along the aim in a fight, ahead the way the body faces when running free.
    public void PlaceTorch()
    {
        if (torch == null) return;
        if (head == null) head = anim.GetBoneTransform(HumanBodyBones.Head);
        Vector3 lookL = Vector3.Slerp(AimDirLocal(), Quaternion.Euler(-Mathf.Clamp(aimPitch, -60f, 60f) * 0.3f, 0, 0) * Vector3.forward, freeLook).normalized;
        Vector3 look = transform.TransformDirection(lookL);
        Vector3 top = head != null ? head.position : transform.position + Vector3.up * EyeHeight;
        Vector3 flat = Vector3.ProjectOnPlane(look, Vector3.up);
        if (flat.sqrMagnitude < 1e-4f) flat = transform.forward;
        torch.transform.SetPositionAndRotation(top + Vector3.up * 0.14f + flat.normalized * 0.1f, Quaternion.LookRotation(look, Vector3.up));
    }

    /// The running lean (RunLean): the whole body, feet included, tips about the spot it stands on, and the
    /// rifle goes along with the chest so the hands stay on it.
    void ApplyBodyTilt()
    {
        if (hips == null || Dead || (Mathf.Abs(bank) < 0.05f && Mathf.Abs(tiltFwd) < 0.05f)) return;
        // off screen the Animator stops posing the bones (CullUpdateTransforms), so the tilt would pile up
        if (!posedNow) return;
        Transform carrier = chestTop != null ? chestTop : hips;
        Matrix4x4 before = carrier.localToWorldMatrix;
        Quaternion r = Quaternion.AngleAxis(-bank, transform.forward) * Quaternion.AngleAxis(tiltFwd, transform.right);
        Vector3 pivot = transform.position;
        hips.SetPositionAndRotation(pivot + r * (hips.position - pivot), r * hips.rotation);
        Matrix4x4 moved = carrier.localToWorldMatrix * before.inverse;
        gun.SetPositionAndRotation(moved.MultiplyPoint3x4(gun.position), moved.rotation * gun.rotation);
    }

    void FirstStep(Vector3 towards)
    {
        var lf = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
        var rf = anim.GetBoneTransform(HumanBodyBones.RightFoot);
        if (lf == null || rf == null || anim.IsInTransition(0) || towards.sqrMagnitude < 1e-4f) return;
        var st = anim.GetCurrentAnimatorStateInfo(0);
        if (st.shortNameHash != StandingS && st.shortNameHash != FreeRunS && st.shortNameHash != CrouchingS) return;
        float lead = Vector3.Dot(lf.position - rf.position, towards.normalized);
        anim.CrossFade(st.shortNameHash, 0.1f / Mathf.Max(0.1f, st.length), 0, lead >= 0f ? 0f : 0.5f);
    }

    /// Orientation warping: the hips (and with them the legs) turn by hipYaw about the vertical, and the spine
    /// turns back as much, spread over its bones, so the chest, arms, head and rifle still face the aim.
    void ApplyHipTurn()
    {
        if (Mathf.Abs(hipYaw) < 0.05f || hips == null || chestTop == null || Dead || !posedNow) return;
        Matrix4x4 before = chestTop.localToWorldMatrix;
        hips.rotation = Quaternion.AngleAxis(hipYaw, Vector3.up) * hips.rotation;
        float each = -hipYaw / spineBones.Length;
        foreach (var b in spineBones) b.rotation = Quaternion.AngleAxis(each, Vector3.up) * b.rotation;
        Matrix4x4 moved = chestTop.localToWorldMatrix * before.inverse;
        gun.SetPositionAndRotation(moved.MultiplyPoint3x4(gun.position), moved.rotation * gun.rotation);
    }

    bool LandingSoon()
    {
        if (cc.isGrounded || vy > -0.5f) return false;
        float r = cc.radius * 0.9f;
        Vector3 o = transform.position + Vector3.up * (r + 0.05f);
        return Physics.SphereCast(o, r, Vector3.down, out var hit, 0.05f - vy * 0.1f, ~0, QueryTriggerInteraction.Ignore)
            && hit.normal.y > 0.5f && !(hit.collider is CharacterController);
    }

    /// In the air the jump move tucks the legs up under hips that sit half a metre lower than standing (the
    /// move was made to rise by itself). Here the body rises with the jump instead: the hips stay at their
    /// standing height over the soldier's feet line and the legs tuck up under them; the rifle comes along.
    void AirLift()
    {
        if (hips == null || Dead || !posedNow || Prone) return;
        float h = hips.position.y - transform.position.y;
        var cur = anim.GetCurrentAnimatorStateInfo(0);
        float air = cur.shortNameHash == InAirS ? 1f : 0f;
        if (anim.IsInTransition(0))
        {
            float k = anim.GetAnimatorTransitionInfo(0).normalizedTime;
            air = air * (1f - k) + (anim.GetNextAnimatorStateInfo(0).shortNameHash == InAirS ? k : 0f);
        }
        if (air <= 0f)
        {
            if (cc.isGrounded && !Crouched) hipsStand = hipsStand < 0f ? h : Mathf.Lerp(hipsStand, h, 1f - Mathf.Exp(-2f * Time.deltaTime));
            return;
        }
        if (hipsStand < 0f) return;
        float up = air * Mathf.Max(0f, hipsStand - h) * T.airHipsLift;
        if (up <= 0f) return;
        hips.position += Vector3.up * up;
        gun.position += Vector3.up * up;
    }

    float CrouchLeanFor(float speed) => (Crouched && !Prone && !Dead) ? (speed > 0.4f ? T.crouchLeanMoving : T.crouchLeanStill) : 0f;

    /// How much faster than their own pace the moves must play so their steps carry the soldier at this speed:
    /// the tuned speeds (MoveTuning) against the speeds the moves' own steps go at (WalkSpeed... measured on
    /// our soldier). Standing, it slides smoothly from the walk's ratio to the run's to the sprint's.
    float PaceFor(float speed)
    {
        if (speed < 0.05f) return 1f;
        if (Prone) return Mathf.Max(0.2f, T.proneSpeed / ProneForward);
        if (Crouched) return Mathf.Max(0.2f, T.crouchSpeed / CrouchSpeed);
        float own;                                    // the speed the moves' own steps would go at
        if (speed <= T.walkSpeed) own = speed * WalkSpeed / T.walkSpeed;
        else if (speed <= T.runSpeed) own = Mathf.Lerp(WalkSpeed, RunSpeed, (speed - T.walkSpeed) / Mathf.Max(0.01f, T.runSpeed - T.walkSpeed));
        else own = Mathf.Lerp(RunSpeed, SprintSpeed, (speed - T.runSpeed) / Mathf.Max(0.01f, T.sprintSpeed - T.runSpeed));
        return Mathf.Clamp(speed / Mathf.Max(0.05f, own), 0.2f, 4f);
    }

    /// Playback speed of the moves for the way the soldier is moving (the stride sliders; 1 = feet match the ground).
    float StrideFor(float speed)
    {
        if (Dead || speed < 0.3f) return 1f;
        if (Prone) return T.proneStride;
        if (Crouched) return T.crouchStride;
        if (speed < (T.walkSpeed + T.runSpeed) * 0.5f) return T.walkStride;
        return speed < (T.runSpeed + T.sprintSpeed) * 0.5f ? T.runStride : T.sprintStride;
    }

    /// Crouched: the lower back bends forward over the knees while the chest above it keeps its angle, so
    /// the shoulders, arms and rifle move forward and down together and the rifle still points where you look.
    void ApplyCrouchLean()
    {
        if (crouchLean < 0.5f || spineBones.Length < 2 || Dead || !posedNow) return;
        Vector3 before = chestTop.position;
        Vector3 axis = transform.right;
        var bottom = spineBones[0];
        bottom.rotation = Quaternion.AngleAxis(crouchLean, axis) * bottom.rotation;
        chestTop.rotation = Quaternion.AngleAxis(-crouchLean, axis) * chestTop.rotation;
        gun.position += chestTop.position - before;
    }

    /// Peeking: bend the spine sideways (the legs stay put), and take the rifle along with the chest so
    /// the hands stay on it. The head bends back a little so the eyes stay level-ish.
    void ApplyLean()
    {
        if (Mathf.Abs(lean) < 0.001f || chestTop == null || Dead || !posedNow) return;
        Matrix4x4 before = chestTop.localToWorldMatrix;
        Vector3 axis = transform.forward;
        float each = -lean * T.peekAngle / spineBones.Length;     // negative = towards the soldier's right
        foreach (var b in spineBones) b.rotation = Quaternion.AngleAxis(each, axis) * b.rotation;
        if (head != null) head.rotation = Quaternion.AngleAxis(lean * T.peekAngle * 0.3f, axis) * head.rotation;
        Matrix4x4 moved = chestTop.localToWorldMatrix * before.inverse;
        gun.SetPositionAndRotation(moved.MultiplyPoint3x4(gun.position), moved.rotation * gun.rotation);
    }

    void PlaceGun()
    {
        if (Dead)
        {
            if (haveGunInHand) Apply(rHand.localToWorldMatrix * gunInHand);
            return;
        }
        // a soldier whose hands haven't been posed yet (off screen since the start): leave the rifle be
        if (!haveGunPose) return;
        Matrix4x4 ikWorld = Matrix4x4.TRS(transform.TransformPoint(gunPose.position), transform.rotation * gunPose.rotation, Vector3.one);
        Vector3 p; Quaternion q;
        if (ikWeight >= 0.999f || !haveGunInHand)
        {
            p = ikWorld.GetColumn(3); q = ikWorld.rotation;
            if (lowered < 0.01f)
            {
                gunInHand = rHand.worldToLocalMatrix * ikWorld;
                haveGunInHand = true;
            }
        }
        else
        {
            // reloading or throwing: the rifle goes with the right hand
            Matrix4x4 inHand = rHand.localToWorldMatrix * gunInHand;
            p = Vector3.Lerp(inHand.GetColumn(3), ikWorld.GetColumn(3), ikWeight);
            q = Quaternion.Slerp(inHand.rotation, ikWorld.rotation, ikWeight);
        }
        // running free: the rifle sits in the animated hands, pistol grip in the right palm, handguard in the left
        float carry = lowered * ikWeight * T.runningArmsCarry;
        if (carry > 0.001f && HandsPose(out var hp, out var hq))
        {
            p = Vector3.Lerp(p, hp, carry);
            q = Quaternion.Slerp(q, hq, carry);
        }
        gun.SetPositionAndRotation(p, q);
    }

    Transform rPalm, lPalm, lHand;

    /// Where the rifle goes if both animated hands hold it: grip at the right palm, pointing so the
    /// handguard lies in the left palm, top of the rifle kept as upright as the hands allow.
    bool HandsPose(out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.zero; rot = Quaternion.identity;
        if (lHand == null) lHand = anim.GetBoneTransform(HumanBodyBones.LeftHand);
        if (rPalm == null) rPalm = anim.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
        if (lPalm == null) lPalm = anim.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
        if (lHand == null || rHand == null) return false;
        Vector3 r = rPalm != null ? Vector3.Lerp(rHand.position, rPalm.position, 0.6f) : rHand.position;
        Vector3 l = lPalm != null ? Vector3.Lerp(lHand.position, lPalm.position, 0.6f) : lHand.position;
        Vector3 along = l - r;
        if (along.sqrMagnitude < 0.01f) return false;
        Vector3 up = Vector3.ProjectOnPlane(transform.up, along.normalized);
        // the handguard sits a little above the line from the grip (foregripLocal), so tilt by that much
        Quaternion toGrip = Quaternion.FromToRotation(foregripLocal.normalized, Vector3.forward);
        rot = Quaternion.LookRotation(along.normalized, up) * toGrip;
        pos = r - rot * new Vector3(0, -0.02f, 0);
        return true;
    }

    void Apply(Matrix4x4 m)
    {
        gun.SetPositionAndRotation(m.GetColumn(3), m.rotation);
    }

#if UNITY_EDITOR
    /// For pictures made in the Editor (TrialShots): put this soldier in a pose without playing the game.
    /// local = the move in the soldier's own frame (m/s); lowered = rifle carried low; trigger = "Reload" or "Throw".
    public void EditorPose(Vector3 local, bool crouch, bool prone, float lowRifle, float pitch, string trigger, float seconds, float leanTo = 0f)
    {
        Init();
        Start();
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        foreach (var r in bodyRenderers) if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
        Crouched = crouch;
        Prone = prone;
        lowered = lowRifle;
        freeLook = lowRifle > 0.5f && !crouch && !prone ? 1f : 0f;
        aimPitch = pitch;
        aimYaw = bodyYaw = bodyAimYaw = transform.eulerAngles.y;
        bodyAimPitch = pitch;
        ikWeight = trigger == null ? 1f : 0f;
        anim.Rebind();
        anim.SetBool(CrouchP, crouch);
        anim.SetBool(ProneP, prone);
        anim.SetBool(GroundedP, true);
        lean = leanTo;
        crouchLean = CrouchLeanFor(local.magnitude);
        SetMoveParams(local, lowRifle > 0.5f && !crouch && !prone, 0f);
        if (armsLayer >= 0) anim.SetLayerWeight(armsLayer, trigger == null ? lowered * T.runningArmsCarry : 0f);
        float t = 0f;
        bool fired = false;
        while (t < seconds)
        {
            if (!fired && trigger != null && t > seconds - 1.2f) { anim.SetTrigger(trigger); fired = true; }
            anim.Update(1f / 30f);
            LateUpdate();
            t += 1f / 30f;
        }
    }
#endif

    Renderer[] gunRenderers;
    bool hidden;

    /// Stop drawing this soldier (and its rifle) or draw it again: enemies your soldier can't see, or
    /// yourself in first person.
    public void SetDrawn(bool on)
    {
        if (hidden == !on) return;
        hidden = !on;
        if (gunRenderers == null) gunRenderers = gun != null ? gun.GetComponentsInChildren<Renderer>(true) : new Renderer[0];
        foreach (var r in bodyRenderers) if (r != null) r.forceRenderingOff = hidden;
        foreach (var r in gunRenderers) if (r != null) r.forceRenderingOff = hidden;
    }

    public void SetTeamLook(Color tint)
    {
        foreach (var r in bodyRenderers)
        {
            var mpb = new MaterialPropertyBlock();
            r.GetPropertyBlock(mpb);
            mpb.SetColor("_BaseColor", tint);
            r.SetPropertyBlock(mpb);
        }
    }
}

/// Ragdoll deaths: the animation stops and the body's bones become physics parts joined at the hips, chest,
/// head, shoulders, elbows, hips and knees, so a dead soldier slumps and falls the way the hit pushed them.
/// Built when the soldier dies (so live soldiers have no extra colliders) and taken away if they come back.
public static class Ragdoll
{
    struct Part { public HumanBodyBones bone, parent, end; public float mass, radius; public int shape; }   // shape 0 capsule, 1 sphere

    static readonly Part[] Parts =
    {
        new Part { bone = HumanBodyBones.Hips, parent = HumanBodyBones.LastBone, end = HumanBodyBones.Spine, mass = 12f, radius = 0.15f, shape = 1 },
        new Part { bone = HumanBodyBones.Chest, parent = HumanBodyBones.Hips, end = HumanBodyBones.Neck, mass = 12f, radius = 0.16f, shape = 0 },
        new Part { bone = HumanBodyBones.Head, parent = HumanBodyBones.Chest, end = HumanBodyBones.LastBone, mass = 5f, radius = 0.12f, shape = 1 },
        new Part { bone = HumanBodyBones.LeftUpperArm, parent = HumanBodyBones.Chest, end = HumanBodyBones.LeftLowerArm, mass = 2.5f, radius = 0.06f },
        new Part { bone = HumanBodyBones.LeftLowerArm, parent = HumanBodyBones.LeftUpperArm, end = HumanBodyBones.LeftHand, mass = 2f, radius = 0.05f },
        new Part { bone = HumanBodyBones.RightUpperArm, parent = HumanBodyBones.Chest, end = HumanBodyBones.RightLowerArm, mass = 2.5f, radius = 0.06f },
        new Part { bone = HumanBodyBones.RightLowerArm, parent = HumanBodyBones.RightUpperArm, end = HumanBodyBones.RightHand, mass = 2f, radius = 0.05f },
        new Part { bone = HumanBodyBones.LeftUpperLeg, parent = HumanBodyBones.Hips, end = HumanBodyBones.LeftLowerLeg, mass = 7f, radius = 0.09f },
        new Part { bone = HumanBodyBones.LeftLowerLeg, parent = HumanBodyBones.LeftUpperLeg, end = HumanBodyBones.LeftFoot, mass = 4f, radius = 0.07f },
        new Part { bone = HumanBodyBones.RightUpperLeg, parent = HumanBodyBones.Hips, end = HumanBodyBones.RightLowerLeg, mass = 7f, radius = 0.09f },
        new Part { bone = HumanBodyBones.RightLowerLeg, parent = HumanBodyBones.RightUpperLeg, end = HumanBodyBones.RightFoot, mass = 4f, radius = 0.07f },
    };

    static readonly System.Collections.Generic.Dictionary<Soldier, System.Collections.Generic.List<Component>> built =
        new System.Collections.Generic.Dictionary<Soldier, System.Collections.Generic.List<Component>>();

    static Transform Bone(Animator a, HumanBodyBones b)
    {
        if (b == HumanBodyBones.LastBone) return null;
        var t = a.GetBoneTransform(b);
        if (t == null && b == HumanBodyBones.Chest) t = a.GetBoneTransform(HumanBodyBones.Spine);
        if (t == null && b == HumanBodyBones.Neck) t = a.GetBoneTransform(HumanBodyBones.Head);
        return t;
    }

    public static bool GoLimp(Soldier s, Vector3 push)
    {
        var a = s.anim;
        if (a == null || !a.isHuman || Bone(a, HumanBodyBones.Hips) == null) return false;
        Remove(s);
        var made = new System.Collections.Generic.List<Component>();
        var bodies = new System.Collections.Generic.Dictionary<HumanBodyBones, Rigidbody>();
        var cols = new System.Collections.Generic.List<Collider>();
        Vector3 vel = s.Velocity;
        foreach (var p in Parts)
        {
            var t = Bone(a, p.bone);
            if (t == null || t.GetComponent<Rigidbody>() != null) continue;
            float scale = Mathf.Max(1e-4f, t.lossyScale.x);
            var rb = t.gameObject.AddComponent<Rigidbody>();
            rb.mass = p.mass;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.linearDamping = 0.1f;
            rb.angularDamping = 0.6f;
            rb.linearVelocity = vel;
            rb.solverIterations = 12;
            bodies[p.bone] = rb;
            Collider c;
            var end = Bone(a, p.end);
            if (p.shape == 1 || end == null)
            {
                var sc = t.gameObject.AddComponent<SphereCollider>();
                sc.radius = p.radius / scale;
                Vector3 centreW = p.bone == HumanBodyBones.Head ? t.position + Vector3.up * 0.08f : t.position;
                sc.center = t.InverseTransformPoint(centreW);
                c = sc;
            }
            else
            {
                var cap = t.gameObject.AddComponent<CapsuleCollider>();
                Vector3 local = t.InverseTransformPoint(end.position);
                Vector3 abs = new Vector3(Mathf.Abs(local.x), Mathf.Abs(local.y), Mathf.Abs(local.z));
                cap.direction = abs.x > abs.y && abs.x > abs.z ? 0 : abs.y > abs.z ? 1 : 2;
                cap.center = local * 0.5f;
                cap.radius = p.radius / scale;
                cap.height = local.magnitude + 2f * cap.radius;
                c = cap;
            }
            cols.Add(c);
            made.Add(c);
            made.Add(rb);
        }
        // joints, from each part to its parent part
        foreach (var p in Parts)
        {
            if (p.parent == HumanBodyBones.LastBone || !bodies.TryGetValue(p.bone, out var rb) || !bodies.TryGetValue(p.parent, out var parentRb)) continue;
            var j = rb.gameObject.AddComponent<CharacterJoint>();
            j.connectedBody = parentRb;
            bool hinge = p.bone == HumanBodyBones.LeftLowerArm || p.bone == HumanBodyBones.RightLowerArm || p.bone == HumanBodyBones.LeftLowerLeg || p.bone == HumanBodyBones.RightLowerLeg;
            j.lowTwistLimit = new SoftJointLimit { limit = hinge ? -10f : -25f };
            j.highTwistLimit = new SoftJointLimit { limit = hinge ? 10f : 25f };
            j.swing1Limit = new SoftJointLimit { limit = hinge ? 80f : 40f };
            j.swing2Limit = new SoftJointLimit { limit = p.bone == HumanBodyBones.Head ? 30f : hinge ? 5f : 35f };
            j.enableProjection = true;
            made.Insert(0, j);    // joints go first when taking the ragdoll apart
        }
        // the parts don't push each other, and the living walk through bodies instead of tripping on them
        for (int i = 0; i < cols.Count; i++)
            for (int k = i + 1; k < cols.Count; k++) Physics.IgnoreCollision(cols[i], cols[k]);
        if (Game.I != null)
            foreach (var other in Game.I.soldiers)
            {
                if (other == null || other == s) continue;
                var cc = other.GetComponent<CharacterController>();
                if (cc == null) continue;
                foreach (var c in cols) Physics.IgnoreCollision(c, cc);
            }
        foreach (var r in s.bodyRenderers) if (r is SkinnedMeshRenderer smr) smr.updateWhenOffscreen = true;
        a.enabled = false;
        if (bodies.TryGetValue(HumanBodyBones.Chest, out var chest)) chest.AddForce(push * 6f, ForceMode.Impulse);
        else if (bodies.TryGetValue(HumanBodyBones.Hips, out var hips)) hips.AddForce(push * 6f, ForceMode.Impulse);
        built[s] = made;
        return true;
    }

    /// Takes the physics parts off again (the soldier comes back to life).
    public static void Remove(Soldier s)
    {
        if (!built.TryGetValue(s, out var made)) return;
        foreach (var c in made) if (c != null) Object.DestroyImmediate(c);
        built.Remove(s);
    }
}
