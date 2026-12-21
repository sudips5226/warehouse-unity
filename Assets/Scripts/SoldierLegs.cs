using System.Collections.Generic;
using UnityEngine;

/// The soldier's legs, after the Animator has posed the body. Soldier.LateUpdate calls Prepare (which also moves
/// the hips), then bends the body its own ways (running lean, crouch lean, peeking), then calls Solve.
/// - Each foot stands on what is really under it: rays at its heel, the back of its heel, its ball and its toe tip
///   find the floor and, on stairs, the step tops (thin trigger boxes on FootLayer that only these rays see; the
///   capsule still walks the smooth ramp). Toes never poke into a step: the foot moves back from the riser.
/// - A foot the move puts down is held where it landed (foot locking): it rolls from heel to ball the way the move
///   rolls it, and turns with the body only past a small twist, until the move lifts it; then it catches up with
///   the move during the swing.
/// - The hips ride the real ground the way the move rides its own, so the knees keep the move's bend; a foot that
///   carries the body and can't be reached pulls them lower, while a foot about to push off rises onto its toes
///   (or lets go) instead. Each leg is then bent with two-bone IK in the plane the move bends it.
public class SoldierLegs
{
    /// The step tops' layer: seen only by the foot rays (every other ray in the game ignores triggers).
    public const int FootLayer = 30;

    const float PlantBelow = 0.03f, LiftAbove = 0.05f;            // moving: the move's lowest sole point within 3 cm of its own ground plants the foot, 5 cm lifts it
    const float StillPlantBelow = 0.08f, StillLiftAbove = 0.10f;  // standing still (some still moves hold a foot a little off the floor on our soldier)
    const float MaxHold = 0.3f;        // a held foot lets go if the move's foot gets this far from it (m)
    const float MaxTwist = 25f;        // a held foot turns with the body past this twist (degrees)
    const float MaxDrop = 0.5f, MaxRise = 0.3f;   // how far the hips may go down or up (m)
    const float HighestStep = 0.45f;   // solid ground this far over the soldier's feet line is a wall or a crate, not a step (m)
    const float HighestStair = 1.0f;   // a stair's step top can be this far over it (the capsule rides a ramp under the steps, and a foot reaches ahead up a steep stair)
    const float Reach = 0.985f;        // how straight a leg may get (share of thigh + shin)
    const float MaxHeelLift = 40f;     // how far a stretched foot may rise onto its toes (degrees)
    const float StepTime = 0.3f, StepLift = 0.06f;   // a settling step, standing: how long it takes (s) and how high the foot goes (m)

    sealed class Leg
    {
        public Transform thigh, shin, foot, toes;
        public Vector3 heelLocal, heelBackLocal, ballLocal, toeLocal;   // heel points in foot space, ball and toe tip in toes space
        public float length;           // thigh + shin (m)

        // the move's pose this frame (world)
        public Vector3 ankle, heel, heelBack, ball, toe;
        public Quaternion rot;
        Vector3 prevHeel, prevBall;
        bool havePrev;

        public bool planted;
        public float plant;            // 0 = following the move, 1 = standing where it landed (eased)
        float pivot = 0.5f;            // the foot rolls on: 0 = its heel, 1 = its ball
        Vector3 lockC;                 // where the contact point is held (world; height unused)
        float lockYaw;                 // the heading the foot landed with (degrees)
        Vector3 hold;                  // flat offset from the move's foot: holding it, or catching up after a lift
        float yawFix;                  // degrees the foot is turned back toward its landing heading
        float riser;                   // how far the foot is moved back (+) or forward (-) so no step's riser cuts into it (m)
        int riserSide;                 // the way it was last moved for a step edge: 1 back, -1 forward, 0 none
        bool waitLift;                 // let go because the leg couldn't reach: not held again until the move lifts it
        float late;                    // 0..1 how far behind the body it is (about to push off), last frame
        public bool stepping;          // standing, a held foot steps over to where the stance wants it (instead of sliding)
        Vector3 stepFrom;              // ...from this offset from the move's foot
        float stepP, offT;             // ...how far through the step (0..1); how long it has been left out of place (s)
        float groundY, groundVel;
        bool haveGround;

        public Vector3 target;         // where the ankle goes (world)
        public Quaternion targetRot;
        public Vector3 placedBall, footDir;
        public float support;          // 0..1 how much this foot carries the body (planted, and not about to push off)
        public bool stretched;         // last frame the leg couldn't reach even on its toes
        public float slide;            // how fast the move's own foot slides over the ground (m/s), for the lab
        // this foot's own lowest over the last 1.2 s on the ground, over the feet line (re-targeted moves can put
        // one foot's steps a few cm higher than the other's)
        public readonly float[] lowBuckets = new float[12];
        public float low;

        public void Reset()
        {
            planted = false; plant = 0f; havePrev = false; hold = Vector3.zero; yawFix = 0f; riser = 0f; riserSide = 0;
            waitLift = false; late = 0f; stepping = false; stepP = 0f; offT = 0f;
            haveGround = false; pivot = 0.5f; support = 0f; stretched = false;
        }

        public void Read()
        {
            ankle = foot.position;
            rot = foot.rotation;
            var front = toes != null ? toes : foot;
            heel = foot.TransformPoint(heelLocal);
            heelBack = foot.TransformPoint(heelBackLocal);
            ball = front.TransformPoint(ballLocal);
            toe = front.TransformPoint(toeLocal);
        }

        public float LowestSole => Mathf.Min(Mathf.Min(heel.y, heelBack.y), Mathf.Min(ball.y, toe.y));

        /// Stride warping: the move's foot moved along the way the body goes, as if its distance ahead of (or
        /// behind) the hips were w times as long; the foot keeps its shape and height.
        public void Warp(Vector3 pivot, Vector3 dir, float w)
        {
            Vector3 off = dir * ((w - 1f) * Vector3.Dot(Flat(ankle - pivot), dir));
            ankle += off; heel += off; heelBack += off; ball += off; toe += off;
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
        static float Yaw(Vector3 from, Vector3 to) => Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;

        public void Plan(float dt, SoldierLegs legs, float animGround, float ownGround, float groundedW, bool canPlant, bool still, float bodySpeed, Vector3 moveDir, Vector3 rootPos)
        {
            float heelH = heel.y - animGround, ballH = ball.y - animGround;
            float soleH = LowestSole - ownGround;
            float plantBelow = still ? StillPlantBelow : PlantBelow, liftAbove = still ? StillLiftAbove : LiftAbove;
            // the contact point rolls from the heel to the ball as the move rolls the foot
            float pivotWant = Mathf.InverseLerp(-0.012f, 0.012f, heelH - ballH);
            Vector3 cBefore = Vector3.Lerp(heel, ball, pivot);
            pivot = Mathf.MoveTowards(pivot, pivotWant, dt * 12f);
            Vector3 c = Vector3.Lerp(heel, ball, pivot);
            slide = havePrev && dt > 0f ? Flat(c - Vector3.Lerp(prevHeel, prevBall, pivot)).magnitude / dt : 0f;
            prevHeel = heel; prevBall = ball; havePrev = true;
            float yawNow = Yaw(heel, ball);

            bool released = false;
            if (planted)
            {
                // rolling moves the contact point along the foot: the held point moves along with it
                lockC += Quaternion.AngleAxis(yawFix, Vector3.up) * Flat(c - cBefore);
                Vector3 shift = Flat(lockC - c);
                // a foot about to push off that the leg can't reach even on its toes lets go (one in front waits for
                // the hips to come down to it)
                bool tooFar = stretched && late > 0.2f;
                // standing still with the foot well away from where the stance wants it: it steps over (one foot at a time)
                offT = still && legs.SettleDist > 0f && shift.magnitude > legs.SettleDist ? offT + dt : 0f;
                bool settle = offT > 0.25f && legs.MayStep(this);
                if (!canPlant || soleH > liftAbove || shift.magnitude > MaxHold || slide > 4f || tooFar || settle)
                {
                    planted = false;
                    released = true;
                    waitLift |= tooFar;
                    hold = shift;
                    offT = 0f;
                    // slow or still, a foot that has to go somewhere is lifted and put down there, not slid
                    if (canPlant && !tooFar && bodySpeed < 0.5f && (settle || shift.magnitude > MaxHold)) { stepping = true; stepP = 0f; stepFrom = shift; }
                }
                else
                {
                    hold = shift;
                    // keep the heading it landed with, but turn with the body past a small twist
                    float twist = Mathf.DeltaAngle(yawNow, lockYaw);
                    if (Mathf.Abs(twist) > MaxTwist) lockYaw = yawNow + Mathf.Sign(twist) * MaxTwist;
                    yawFix = Mathf.DeltaAngle(yawNow, lockYaw);
                }
            }
            // ...the move has lifted it, or swings it (shuffling side steps barely lift the foot), or the body stopped
            float slideMax = Mathf.Max(0.5f, 0.6f * bodySpeed);
            if (waitLift && (soleH > liftAbove || slide > 1.5f * slideMax || still)) waitLift = false;
            bool landing = false;
            if (!planted && !released && !waitLift && !stepping && canPlant && soleH < plantBelow && slide < slideMax)
            {
                planted = landing = true;
                lockC = c + hold;              // held where it shows now (with any catching up still left)
                lockYaw = yawNow + yawFix;
            }
            stretched = false;
            if (stepping)
            {
                stepP += dt / StepTime;
                hold = stepFrom * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(stepP)));
                yawFix = Mathf.Lerp(yawFix, 0f, dt > 0f ? 1f - Mathf.Exp(-dt / 0.1f) : 0f);
                if (stepP >= 1f || !canPlant) { stepping = false; hold = Vector3.zero; }
            }
            else if (!planted)
            {
                // lifted: catch up with the move during the swing
                float k = dt > 0f ? 1f - Mathf.Exp(-dt / 0.07f) : 0f;
                hold = Vector3.Lerp(hold, Vector3.zero, k);
                yawFix = Mathf.Lerp(yawFix, 0f, k);
            }
            plant = Mathf.MoveTowards(plant, planted ? 1f : 0f, dt / (planted ? 0.05f : 0.1f));

            // where the foot will be, flat, and what is under it
            Quaternion yq = Quaternion.AngleAxis(yawFix, Vector3.up);
            Vector3 dir = Flat(yq * (ball - heel));
            footDir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.forward;
            Vector3 at0 = c + hold;
            Vector3 Place(Vector3 p, float back) => at0 - footDir * back + yq * (p - c);
            if (!planted || landing)
            {
                // a step's edge under the foot: the foot stands on the tread under its ball, and the heel or the toes
                // may hang over a lower one, but no riser may cut into it. Of the two ways to get there (onto the
                // tread behind the edge or the one in front), the shorter; the side once chosen is kept while it's not
                // clearly longer. In the swing it eases in as the foot comes down; landing, it is set at once (and
                // held with the foot).
                Vector3 hb0 = Place(heelBack, 0f), b0 = Place(ball, 0f), t0 = Place(toe, 0f) + footDir * 0.02f;
                float gBack = legs.Ground(hb0, animGround), gFront = legs.Ground(t0, animGround);
                float want = 0f;
                if (Mathf.Abs(gFront - gBack) > 0.03f)
                {
                    float lo = 0f, hi = 1f;      // the edge lies between these shares of the way from heel back to toe
                    for (int i = 0; i < 6; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Mathf.Abs(legs.Ground(Vector3.Lerp(hb0, t0, mid), animGround) - gBack) > 0.03f) hi = mid; else lo = mid;
                    }
                    float len = Flat(t0 - hb0).magnitude, e = 0.5f * (lo + hi) * len;
                    float bpos = Vector3.Dot(Flat(b0 - hb0), footDir);
                    const float m = 0.02f;
                    float back, fwd;
                    if (gFront > gBack)
                    {
                        back = len - e + m;                     // the toes back from the riser: all on the lower tread
                        fwd = Mathf.Max(0f, e - bpos + m);      // the ball onto the higher tread, the heel over the edge
                    }
                    else
                    {
                        back = Mathf.Max(0f, bpos - e + m);     // the ball back on the higher tread, the toes over the edge
                        fwd = e + m;                            // the back of the heel past the edge: all on the lower tread
                    }
                    bool goBack = back < fwd;
                    if (riserSide != 0 && Mathf.Abs(back - fwd) < 0.04f) goBack = riserSide > 0;
                    riserSide = goBack ? 1 : -1;
                    want = goBack ? back : -fwd;
                }
                else riserSide = 0;
                if (landing || dt <= 0f) riser = want;
                else
                {
                    float near = 1f - Mathf.InverseLerp(0.04f, 0.15f, soleH);
                    riser = Mathf.MoveTowards(riser, want * near, dt * 1.5f);
                }
            }
            Vector3 pH = Place(heel, riser), pHB = Place(heelBack, riser), pB = Place(ball, riser), pT = Place(toe, riser);
            float gH = legs.Ground(pH, animGround), gHB = legs.Ground(pHB, animGround), gB = legs.Ground(pB, animGround), gT = legs.Ground(pT, animGround);
            float under = Mathf.Max(Mathf.Max(gH, gHB), gB);
            // the lowest the foot can go: every sole point on or over the ground under it
            float onGround = Mathf.Max(Mathf.Max(gH - pH.y, gHB - pHB.y), Mathf.Max(gB - pB.y, gT - pT.y));
            float clear = onGround;
            // swinging, the toe also clears the edge of a step just in front of it
            if (!planted) clear = Mathf.Max(clear, legs.Ground(pT + footDir * 0.05f, animGround) - pT.y);
            // swinging, the ground the foot heads for counts a moment early (it lifts over a step before reaching it)
            float gAhead = Mathf.Max(under, gT);
            if (!planted && moveDir.sqrMagnitude > 0.01f)
                gAhead = Mathf.Max(gAhead, legs.Ground(pT + moveDir * Mathf.Clamp(0.05f + slide * 0.08f, 0.05f, 0.4f), animGround));
            if (!haveGround || planted || dt <= 0f) { groundY = under; groundVel = 0f; haveGround = true; }
            else groundY = Mathf.SmoothDamp(groundY, gAhead, ref groundVel, gAhead > groundY ? 0.02f : 0.06f, Mathf.Infinity, dt);
            // swinging: as high over the real ground as the move has it over its own (only while on the ground)
            float swing = Mathf.Max((groundY - ownGround) * groundedW, clear + 0.005f);
            if (stepping) swing += StepLift * Mathf.Sin(Mathf.PI * Mathf.Clamp01(stepP));
            float dy = Mathf.Lerp(swing, onGround, plant);
            target = at0 - footDir * riser + yq * (ankle - c) + Vector3.up * dy;
            targetRot = yq * rot;
            placedBall = pB + Vector3.up * dy;

            // how much it carries the body: planted, and not yet far behind (about to push off)
            float behind = Vector3.Dot(Flat(rootPos - target), moveDir);
            late = bodySpeed > 0.3f ? Mathf.InverseLerp(0.12f, 0.35f, behind) : 0f;
            support = plant * (1f - late);
        }
    }

    readonly Transform root, hips;
    readonly Animator anim;
    // how low each move puts each foot (measured by the builder): the playing moves' own ground, blended as they blend
    readonly Dictionary<AnimationClip, Vector2> moveGround = new Dictionary<AnimationClip, Vector2>();
    readonly List<AnimatorClipInfo> clipsNow = new List<AnimatorClipInfo>(), clipsNext = new List<AnimatorClipInfo>();
    readonly Leg[] legs;
    readonly RaycastHit[] hits = new RaycastHit[12];
    // the move's own ground: the lowest the soles have come lately, over the soldier's feet line (crouched, the
    // Mixamo moves sit lower on our soldier than standing); only counted on the ground. Each foot keeps its own.
    int bucket;
    float bucketT;
    bool haveLow;
    int lowPosture = -1;
    float low;
    float baseOff, baseVel;           // the hips' height from the ground under the soldier (before any foot pulls them lower)
    bool haveBase;
    float pelvis, pelvisVel;
    float weight;                     // 0 = the legs as the move has them, 1 = planted
    float groundedW;                  // 0 in the air, 1 on the ground (eased)
    float warp = 1f;                  // stride warping now (eased)

    public float Low => low;
    public float Pelvis => pelvis;
    public float Weight => weight;
    public float Stride => warp;
    /// How far the hips sink for the body's weight (a hard start or stop), m; set by the soldier each frame.
    public float Dip;
    /// Standing still, a held foot this far (m) from where the stance wants it steps over; 0 = never.
    public float SettleDist = 0.12f;

    bool MayStep(Leg g)
    {
        var other = legs[0] == g ? legs[1] : legs[0];
        return other.planted && !other.stepping;
    }
    public bool Planted(int side) => legs != null && legs[side].planted;
    public float Slide(int side) => legs != null ? legs[side].slide : 0f;

    /// soles: for the left foot then the right, its heel, the back of its heel, its ball and its toe tip (heel points
    /// in the foot bone's space, the others in the toes bone's), as SoldierBuilder measures them on the body's mesh;
    /// missing, they are guessed from the rest pose.
    public SoldierLegs(Transform soldier, Animator anim, Vector3[] soles, AnimationClip[] groundClips = null, Vector2[] groundLows = null)
    {
        root = soldier;
        this.anim = anim;
        if (groundClips != null && groundLows != null)
            for (int i = 0; i < groundClips.Length && i < groundLows.Length; i++)
                if (groundClips[i] != null) moveGround[groundClips[i]] = groundLows[i];
        hips = anim.GetBoneTransform(HumanBodyBones.Hips);
        var l = MakeLeg(anim, HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
        var r = MakeLeg(anim, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
        if (hips == null || l == null || r == null) return;
        legs = new[] { l, r };
        for (int k = 0; k < 2; k++)
        {
            var g = legs[k];
            g.length = (g.shin.position - g.thigh.position).magnitude + (g.foot.position - g.shin.position).magnitude;
            var front = g.toes != null ? g.toes : g.foot;
            if (soles != null && soles.Length == 8)
            {
                g.heelLocal = soles[4 * k]; g.heelBackLocal = soles[4 * k + 1];
                g.ballLocal = soles[4 * k + 2]; g.toeLocal = soles[4 * k + 3];
            }
            else
            {
                // no measurement: the heel under the ankle and the ball under the toes joint, on the feet line
                float floor = soldier.position.y;
                Vector3 fwd = soldier.forward;
                g.heelLocal = g.foot.InverseTransformPoint(new Vector3(g.foot.position.x, floor, g.foot.position.z));
                g.heelBackLocal = g.foot.InverseTransformPoint(new Vector3(g.foot.position.x, floor, g.foot.position.z) - fwd * 0.05f);
                g.ballLocal = front.InverseTransformPoint(new Vector3(front.position.x, floor, front.position.z));
                g.toeLocal = front.InverseTransformPoint(new Vector3(front.position.x, floor, front.position.z) + fwd * 0.07f);
            }
        }
    }

    static Leg MakeLeg(Animator a, HumanBodyBones thigh, HumanBodyBones shin, HumanBodyBones foot, HumanBodyBones toes)
    {
        var g = new Leg { thigh = a.GetBoneTransform(thigh), shin = a.GetBoneTransform(shin), foot = a.GetBoneTransform(foot), toes = a.GetBoneTransform(toes) };
        return g.thigh != null && g.shin != null && g.foot != null ? g : null;
    }

    public bool Ok => legs != null;

    public void Reset()
    {
        if (legs == null) return;
        foreach (var g in legs) g.Reset();
        haveLow = haveBase = false;
        pelvis = pelvisVel = 0f;
        weight = 0f;
    }

    /// Reads the move's pose, works out where each foot goes and moves the hips up or down so the legs can reach.
    /// Returns how far the hips moved (m, up positive): the rifle has to go along.
    /// want: 0..1 how much to plant (0 = lying down, dead...); still: standing still and not turning on the spot;
    /// posture: 0 standing, 1 crouched (the moves' own ground differs); stride: how much longer than the move's own
    /// the steps must be for the feet to keep up with the body (the move plays slower or faster than the ground needs).
    public float Prepare(float dt, float want, bool grounded, bool still, Vector3 velocity, int posture, float stride = 1f)
    {
        if (legs == null) return 0f;
        weight = dt > 0f ? Mathf.MoveTowards(weight, want, dt / 0.15f) : want;
        groundedW = dt > 0f ? Mathf.MoveTowards(groundedW, grounded ? 1f : 0f, dt / 0.1f) : (grounded ? 1f : 0f);
        if (weight <= 0f)
        {
            foreach (var g in legs) g.Reset();
            haveLow = haveBase = false;
            pelvis = pelvisVel = 0f;
            return 0f;
        }
        foreach (var g in legs) g.Read();
        Vector3 rootPos = root.position;
        float baseY = rootPos.y;
        Vector3 flatVel = new Vector3(velocity.x, 0f, velocity.z);
        float speed = flatVel.magnitude;
        Vector3 moveDir = speed > 0.2f ? flatVel / speed : Vector3.zero;
        // stride warping: longer or shorter steps along the way the body goes, about the hips (eased in with the speed)
        warp = dt > 0f ? Mathf.MoveTowards(warp, Mathf.Clamp(stride, 0.6f, 1.5f), dt * 2f) : Mathf.Clamp(stride, 0.6f, 1.5f);
        float w = Mathf.Lerp(1f, warp, Mathf.InverseLerp(0.2f, 0.6f, speed));
        if (moveDir != Vector3.zero && Mathf.Abs(w - 1f) > 1e-3f)
            foreach (var g in legs) g.Warp(hips.position, moveDir, w);

        // the move's own ground: each foot's lowest sole point over the last 1.2 s on the ground (started afresh on
        // crouching or standing up; in the air the legs tuck up, which says nothing about the ground)
        bool fresh = !haveLow || posture != lowPosture;
        bool next = false;
        if (fresh) { haveLow = true; lowPosture = posture; bucketT = 0f; }
        else if (grounded)
        {
            bucketT += dt;
            if (bucketT >= 0.1f) { bucketT -= 0.1f; bucket = (bucket + 1) % 12; next = true; }
        }
        foreach (var g in legs)
        {
            float lowest = g.LowestSole - baseY;
            if (fresh) for (int i = 0; i < g.lowBuckets.Length; i++) g.lowBuckets[i] = lowest;
            else if (grounded) g.lowBuckets[bucket] = next ? lowest : Mathf.Min(g.lowBuckets[bucket], lowest);
            g.low = float.MaxValue;
            foreach (var v in g.lowBuckets) g.low = Mathf.Min(g.low, v);
            g.low = Mathf.Clamp(g.low, -0.35f, 0.15f);
        }
        // the moves playing now say exactly where their own ground is (the window above is for moves not measured)
        if (MovesGround(out Vector2 known))
        {
            legs[0].low = Mathf.Clamp(known.x, -0.35f, 0.15f);
            legs[1].low = Mathf.Clamp(known.y, -0.35f, 0.15f);
        }
        low = Mathf.Min(legs[0].low, legs[1].low);
        float animGround = baseY + low;

        bool canPlant = grounded && weight > 0.5f;
        foreach (var g in legs) g.Plan(dt, this, animGround, baseY + g.low, groundedW, canPlant, still, speed, moveDir, rootPos);

        // the hips ride the real ground under the soldier the way the move rides its own (the knees keep its bend):
        // the ground a little ahead and behind, averaged, so the steps of a stair make a smooth climb
        Vector3 along = moveDir.sqrMagnitude > 0f ? moveDir : root.forward;
        float g0 = 0f;
        for (int i = 0; i < 4; i++) g0 += Ground(rootPos + along * (-0.27f + 0.18f * i), baseY);
        g0 *= 0.25f;
        if (!haveBase || dt <= 0f) { baseOff = g0 - animGround; baseVel = 0f; haveBase = true; }
        else baseOff = Mathf.SmoothDamp(baseOff, g0 - animGround, ref baseVel, 0.12f, Mathf.Infinity, dt);
        // ...and lower where a foot that carries the body couldn't be reached from there
        float wantPelvis = baseOff;
        foreach (var g in legs)
        {
            if (g.support <= 0.01f) continue;
            float need = ReachNeed(g);
            wantPelvis = Mathf.Min(wantPelvis, Mathf.Lerp(baseOff, Mathf.Min(baseOff, need), g.support));
        }
        wantPelvis = Mathf.Clamp(wantPelvis - Dip, -MaxDrop, MaxRise) * weight * groundedW;
        if (dt > 0f) pelvis = Mathf.SmoothDamp(pelvis, wantPelvis, ref pelvisVel, wantPelvis < pelvis ? 0.04f : 0.08f, Mathf.Infinity, dt);
        else pelvis = wantPelvis;
        hips.position += Vector3.up * pelvis;
        return pelvis;
    }

    /// The playing moves' own ground for each foot, blended by how much each move shows; false if most of what
    /// plays wasn't measured.
    bool MovesGround(out Vector2 low)
    {
        low = Vector2.zero;
        if (moveGround.Count == 0 || anim == null || !anim.isActiveAndEnabled) return false;
        float wNow = 1f, wNext = 0f;
        anim.GetCurrentAnimatorClipInfo(0, clipsNow);
        clipsNext.Clear();
        if (anim.IsInTransition(0))
        {
            anim.GetNextAnimatorClipInfo(0, clipsNext);
            wNext = Mathf.Clamp01(anim.GetAnimatorTransitionInfo(0).normalizedTime);
            wNow = 1f - wNext;
        }
        Vector2 sum = Vector2.zero;
        float known = 0f;
        Add(clipsNow, wNow);
        Add(clipsNext, wNext);
        if (known < 0.5f) return false;
        low = sum / known;
        return true;

        void Add(List<AnimatorClipInfo> list, float share)
        {
            float total = 0f;
            foreach (var c in list) total += c.weight;
            if (total <= 1e-4f || share <= 0f) return;
            foreach (var c in list)
            {
                if (c.clip == null || !moveGround.TryGetValue(c.clip, out var v)) continue;
                float w = share * c.weight / total;
                sum += v * w;
                known += w;
            }
        }
    }

    /// The highest the hips may be moved (m, up positive) for this leg to still reach its foot.
    static float ReachNeed(Leg g)
    {
        Vector3 hip = g.thigh.position, t = g.target;
        float max = g.length * Reach;
        float dh = new Vector2(t.x - hip.x, t.z - hip.z).magnitude;
        if (dh >= max) return t.y - hip.y;
        return t.y - hip.y + Mathf.Sqrt(max * max - dh * dh);
    }

    /// Bends each leg so its foot lands on its target (after the body's own bends).
    public void Solve()
    {
        if (legs == null || weight <= 0f) return;
        foreach (var g in legs) SolveLeg(g, weight);
    }

    static void SolveLeg(Leg g, float w)
    {
        Vector3 a = g.thigh.position, b = g.shin.position, c = g.foot.position;
        Vector3 t = g.target;
        Quaternion tRot = g.targetRot;
        // out of reach: the foot rises onto its toes (turning about its ball), as a foot pushing off does
        float max = g.length * Reach;
        float heelUp = 0f;
        Vector3 axis = Vector3.Cross(Vector3.up, g.footDir);            // turning about it by + lifts the heel
        if ((t - a).magnitude > max)
        {
            Vector3 pivot = g.placedBall, arm = t - pivot;
            float Dist(float deg) => (pivot + Quaternion.AngleAxis(deg, axis) * arm - a).magnitude;
            if (Dist(MaxHeelLift) > max)
            {
                heelUp = MaxHeelLift;
                g.stretched = Dist(MaxHeelLift) > max + 0.03f;   // still too far: the foot lets go next frame
            }
            else
            {
                float lo = 0f, hi = MaxHeelLift;
                for (int i = 0; i < 6; i++)
                {
                    float mid = 0.5f * (lo + hi);
                    if (Dist(mid) > max) lo = mid; else hi = mid;
                }
                heelUp = hi;
            }
            var lift = Quaternion.AngleAxis(heelUp, axis);
            t = pivot + lift * arm;
            tRot = lift * tRot;
        }
        t = Vector3.Lerp(c, t, w);
        Vector3 at = t - a;
        float d = at.magnitude;
        float l1 = (b - a).magnitude, l2 = (c - b).magnitude;
        if (d < 1e-4f || l1 < 1e-4f || l2 < 1e-4f) return;
        Vector3 n = at / d;
        float dc = Mathf.Clamp(d, Mathf.Abs(l1 - l2) + 1e-3f, (l1 + l2) * 0.9995f);
        // the knee bends the way the move bends it (towards where its knee is now); a straight leg, the way the toes point
        Vector3 bend = (b - a) - n * Vector3.Dot(b - a, n);
        if (bend.sqrMagnitude < 1e-6f)
        {
            bend = g.footDir - n * Vector3.Dot(g.footDir, n);
            if (bend.sqrMagnitude < 1e-8f) return;
        }
        bend.Normalize();
        float cosA = Mathf.Clamp((l1 * l1 + dc * dc - l2 * l2) / (2f * l1 * dc), -1f, 1f);
        float sinA = Mathf.Sqrt(Mathf.Max(0f, 1f - cosA * cosA));
        Vector3 knee = a + l1 * (n * cosA + bend * sinA);
        g.thigh.rotation = Quaternion.FromToRotation(b - a, knee - a) * g.thigh.rotation;
        Vector3 c2 = g.foot.position;
        Vector3 goal = a + n * dc;
        g.shin.rotation = Quaternion.FromToRotation(c2 - knee, goal - knee) * g.shin.rotation;
        g.foot.rotation = Quaternion.Slerp(g.foot.rotation, tRot, w);
        // up on its toes, the toes bend back and stay on the ground
        if (heelUp > 0f && g.toes != null) g.toes.rotation = Quaternion.AngleAxis(-heelUp * w, axis) * g.toes.rotation;
    }

    /// The height of what the foot would stand on at p: the floor, a crate top, or a step top (the stairs' smooth
    /// ramp is under the steps, so the step top wins). Nothing within reach: the given height.
    float Ground(Vector3 p, float fallback)
    {
        float top = Mathf.Max(p.y, root.position.y) + HighestStair + 0.05f;
        float limit = root.position.y + HighestStep, stairLimit = root.position.y + HighestStair;
        float best = float.NegativeInfinity;
        // one ray sees both the solid world and the step tops; other triggers (and soldiers) don't count
        int n = Physics.RaycastNonAlloc(new Vector3(p.x, top, p.z), Vector3.down, hits, top - p.y + 1.2f, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < n; i++)
        {
            var h = hits[i];
            var col = h.collider;
            if (col.isTrigger ? col.gameObject.layer != FootLayer : (col is CharacterController || col.attachedRigidbody != null)) continue;
            if (h.point.y <= (col.isTrigger ? stairLimit : limit) && h.point.y > best) best = h.point.y;
        }
        return float.IsNegativeInfinity(best) ? fallback : best;
    }

    /// The soles, measured on the body's mesh in its rest pose. For each foot (left, then right): the lowest point
    /// under the heel and the back of the heel (in the foot bone's space), and the ball and the toe tip (in the
    /// toes bone's space).
    public static Vector3[] MeasureSoles(Animator a, SkinnedMeshRenderer[] skins, Vector3 forward, System.Text.StringBuilder log = null)
    {
        var res = new Vector3[8];
        var verts = new List<Vector3>();
        for (int k = 0; k < 2; k++)
        {
            var foot = a.GetBoneTransform(k == 0 ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
            var toes = a.GetBoneTransform(k == 0 ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
            if (foot == null) return null;
            var front = toes != null ? toes : foot;
            var pts = new List<Vector3>();
            foreach (var skin in skins)
            {
                if (skin == null || skin.sharedMesh == null) continue;
                var bones = skin.bones;
                var weights = skin.sharedMesh.boneWeights;
                var mesh = new Mesh();
                skin.BakeMesh(mesh);
                mesh.GetVertices(verts);
                for (int i = 0; i < weights.Length && i < verts.Count; i++)
                {
                    var w = weights[i];
                    int bi = w.weight0 >= w.weight1 ? w.boneIndex0 : w.boneIndex1;
                    if (bi >= 0 && bi < bones.Length && (bones[bi] == foot || bones[bi] == toes)) pts.Add(skin.transform.TransformPoint(verts[i]));
                }
                if (Application.isPlaying) Object.Destroy(mesh); else Object.DestroyImmediate(mesh);
            }
            if (pts.Count == 0) return null;
            float sole = float.MaxValue;
            foreach (var v in pts) sole = Mathf.Min(sole, v.y);
            Vector3 heel = foot.position, back = foot.position, ball = front.position, tip = front.position;
            float heelY = float.MaxValue, ballY = float.MaxValue, backD = float.MaxValue, tipD = float.MinValue;
            foreach (var v in pts)
            {
                float along = Vector3.Dot(v - foot.position, forward);
                if (along < 0f && v.y < heelY) { heelY = v.y; heel = v; }
                Vector3 d = v - front.position; d.y = 0f;
                if (d.magnitude < 0.05f && v.y < ballY) { ballY = v.y; ball = v; }
                if (v.y < sole + 0.02f)
                {
                    if (along < backD) { backD = along; back = v; }
                    if (along > tipD) { tipD = along; tip = v; }
                }
            }
            res[4 * k] = foot.InverseTransformPoint(heel);
            res[4 * k + 1] = foot.InverseTransformPoint(back);
            res[4 * k + 2] = front.InverseTransformPoint(ball);
            res[4 * k + 3] = front.InverseTransformPoint(tip);
            log?.AppendLine($"{(k == 0 ? "left" : "right")} foot: ankle {foot.position.y:0.000} m up; heel {heel.y:0.000} at {Vector3.Dot(heel - foot.position, forward):0.00} m, back of heel {back.y:0.000} at {backD:0.00}, ball {ball.y:0.000} at {Vector3.Dot(ball - foot.position, forward):0.00}, toe tip {tip.y:0.000} at {tipD:0.00} ({pts.Count} vertices)");
        }
        return res;
    }
}
