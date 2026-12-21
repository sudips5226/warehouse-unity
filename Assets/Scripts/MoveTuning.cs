using UnityEngine;

/// The numbers you can tune by eye. In the Unity editor: menu Trial > Move tuning sliders, then drag the
/// sliders in the Inspector while the game is playing. Changes are saved in Assets/Resources/MoveTuning.asset,
/// so they stay after you stop playing and go into the phone builds once you commit that file.
[CreateAssetMenu(menuName = "Trial/Move tuning")]
public class MoveTuning : ScriptableObject
{
    static MoveTuning instance;
    public static MoveTuning I
    {
        get
        {
            if (instance == null) instance = Resources.Load<MoveTuning>("MoveTuning");
            if (instance == null) instance = CreateInstance<MoveTuning>();
            return instance;
        }
    }

    [Header("Crouching")]
    [Tooltip("How far the back leans forward while crouch walking (degrees)")]
    [Range(0, 50)] public float crouchLeanMoving = 28f;
    [Tooltip("How far the back leans forward while crouched and still (degrees)")]
    [Range(0, 50)] public float crouchLeanStill = 14f;

    [Header("Peeking (PEEK L / PEEK R)")]
    [Tooltip("How far the upper body tilts sideways (degrees)")]
    [Range(0, 50)] public float peekAngle = 28f;
    [Tooltip("How far the eyes and the camera move sideways (metres)")]
    [Range(0, 1)] public float peekShift = 0.42f;

    [Header("Speeds (m/s). The moves' own: walk 1.64, run 4.27, sprint 5.48, crouch 1.61, crawl 0.22. More than ~15% over looks cartoonish")]
    [Tooltip("The moves play faster to match, so the feet stay planted: a quicker step, not a longer one")]
    [Range(1f, 2.5f)] public float walkSpeed = 1.65f;
    [Range(3f, 6f)] public float runSpeed = 4.5f;
    [Range(4.5f, 7.5f)] public float sprintSpeed = 6.0f;
    [Range(1f, 3.5f)] public float crouchSpeed = 1.61f;
    [Tooltip("Crawling forward (backward goes about twice this, like the move)")]
    [Range(0.2f, 1.2f)] public float proneSpeed = 0.25f;

    [Header("Trial: MoCap Online demo moves (Assets/Art/AnimsMCO)")]
    [Tooltip("Running out of a fight uses MoCap Online's demo walk, jog and idle instead of Mixamo's. Ticking or unticking it stops the game, rebuilds the soldier and plays again by itself.")]
    public bool tryMocapDemo = false;

#if UNITY_EDITOR
    /// Set by the Editor (TrialBuild): rebuilds the soldier, since the moves are built into it.
    public static System.Action MocapSwitched;
    [System.NonSerialized] bool mocapSeen, lastMocap;

    void OnValidate()
    {
        if (!mocapSeen) { mocapSeen = true; lastMocap = tryMocapDemo; return; }
        if (lastMocap == tryMocapDemo) return;
        lastMocap = tryMocapDemo;
        MocapSwitched?.Invoke();
    }
#endif

    [Header("Feet")]
    [Tooltip("1 = feet stand on the real ground (steps too) and stay where they land, the hips dip so the legs reach; 0 = the moves' own feet, to compare")]
    [Range(0, 1)] public float footPlanting = 1f;
    [Tooltip("How far the hips sink when the soldier takes a hard start or stop (m): the legs taking the body's weight")]
    [Range(0, 0.08f)] public float weightDip = 0.03f;
    [Tooltip("Standing still, a foot left this far from where the stance wants it steps over to it (m); 0 = never")]
    [Range(0, 0.4f)] public float settleStep = 0.12f;
    [Tooltip("In a fight, moving at an angle between the 8 moves: the legs play the nearest move and the hips turn the rest of the way (up to this, degrees) while the chest and rifle stay on the aim; 0 = blend two moves instead")]
    [Range(0, 45)] public float hipTurn = 30f;
    [Tooltip("Turning on the spot: the fastest the turning steps may play compared with how they were recorded. 3 = they keep up with the body (feet stay put best); 1.12 = the move's own pace, but planted feet slide a little as the body turns ahead of them")]
    [Range(1.12f, 3)] public float turnStepCap = 3f;
    [Tooltip("Landing from a jump or a drop: how far the knees give for each m/s of fall speed over 2 (m); 0 = land stiff")]
    [Range(0, 0.04f)] public float landingDip = 0.02f;
    [Tooltip("In the air: how far the body rises with the jump (1 = the hips stay at standing height and the legs tuck up under them; 0 = the jump move's own low, squatting body)")]
    [Range(0, 1)] public float airHipsLift = 1f;
    [Tooltip("Lying down and still: how far the aim may swing off the body before the soldier turns round with the prone turn move (degrees)")]
    [Range(5, 60)] public float proneTurnStart = 20f;

    [Header("Weight (PUBG is snappy)")]
    [Tooltip("Seconds from standing to a full run")]
    [Range(0.05f, 1f)] public float speedUpTime = 0.25f;
    [Tooltip("Seconds from a full run to a stop")]
    [Range(0.05f, 1f)] public float stopTime = 0.2f;

    [Header("Stride speed (1 = steps match the ground exactly; higher = quicker steps)")]
    [Range(0.6f, 1.6f)] public float walkStride = 1f;
    [Range(0.6f, 1.6f)] public float runStride = 1f;
    [Range(0.6f, 1.6f)] public float sprintStride = 1f;
    [Range(0.6f, 1.6f)] public float crouchStride = 1f;
    [Range(0.6f, 1.6f)] public float proneStride = 1f;

    [Header("Arms and rifle")]
    [Tooltip("Running out of a fight: 1 = the running arms carry the rifle and pump with the stride, 0 = rifle held still")]
    [Range(0, 1)] public float runningArmsCarry = 1f;
    [Tooltip("Running speed (m/s) from which the rifle is carried by the running arms")]
    [Range(0.5f, 6f)] public float carryFromSpeed = 2.5f;
    [Tooltip("Rifle held up: where the grip sits from the right shoulder (x right, y up, z forward, metres)")]
    public Vector3 gripFromShoulder = new Vector3(-0.05f, -0.06f, 0.27f);
    [Tooltip("How strongly the elbows are pulled down and out when holding the rifle up")]
    [Range(0, 1)] public float elbowPull = 0.6f;
    [Tooltip("How quickly the head and rifle turn to look ahead when you run free (per second)")]
    [Range(0.5f, 12f)] public float headTurnSpeed = 4f;

    [Header("Turning on the spot (standing still)")]
    [Tooltip("In a fight or aiming: how far the aim can swing past the body (the chest twists) before the feet step round (degrees)")]
    [Range(15, 90)] public float turnStart = 50f;
    [Tooltip("Out of a fight: the same, so looking around doesn't make the soldier shuffle (degrees)")]
    [Range(15, 120)] public float turnStartRelaxed = 80f;
    [Tooltip("Crouched: the same (degrees)")]
    [Range(15, 90)] public float crouchTurnStart = 45f;
    [Tooltip("Fast swipes: the body is dragged round so the rifle never points more than this far off it (degrees)")]
    [Range(30, 120)] public float turnMax = 90f;
    [Tooltip("In a fight: once the aim has stayed put this long, the body steps round to line up behind the rifle (seconds)")]
    [Range(0.2f, 3f)] public float settleAfter = 0.6f;
    [Tooltip("...if the aim is at least this far off the body (degrees)")]
    [Range(5, 60)] public float settleAngle = 20f;
    [Tooltip("How fast the turn plays (1 = the move's own speed)")]
    [Range(0.6f, 3f)] public float turnSpeed = 1.8f;

    [Header("Leaning while running (out of a fight)")]
    [Tooltip("Most the whole body leans into a turn (degrees; 0 = off)")]
    [Range(0, 20)] public float runBank = 8f;
    [Tooltip("Most the body leans forward when speeding up and back when stopping (degrees; 0 = off)")]
    [Range(0, 15)] public float accelLean = 5f;

    [Header("Camera (PUBG style)")]
    [Range(0.8f, 4f)] public float cameraDistance = 1.6f;
    [Range(-0.5f, 1f)] public float cameraRight = 0.3f;
    [Range(-0.3f, 1f)] public float cameraAboveHead = 0.3f;
    [Range(30f, 80f)] public float fieldOfView = 50f;
    [Range(0.5f, 2f)] public float aimDistance = 1.05f;
    [Range(-0.5f, 1f)] public float aimRight = 0.4f;
    [Range(20f, 70f)] public float aimFieldOfView = 38f;
}
