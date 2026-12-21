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

    [Header("Move stick (bunker)")]
    [Tooltip("How far the stick must be pushed before the soldier runs (0.85 = the outer 15%); less than that walks")]
    [Range(0.5f, 1f)] public float runFromStick = 0.85f;

    [Header("Camera (PUBG style)")]
    [Range(0.8f, 4f)] public float cameraDistance = 1.6f;
    [Range(-0.5f, 1f)] public float cameraRight = 0.3f;
    [Range(-0.3f, 1f)] public float cameraAboveHead = 0.3f;
    [Range(30f, 80f)] public float fieldOfView = 50f;
    [Range(0.5f, 2f)] public float aimDistance = 1.05f;
    [Range(-0.5f, 1f)] public float aimRight = 0.4f;
    [Range(20f, 70f)] public float aimFieldOfView = 38f;
}
