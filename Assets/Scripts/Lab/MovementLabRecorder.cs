#if UNITY_EDITOR
using UnityEngine;

/// Runs after every soldier's LateUpdate, so the movement lab measures the final pose of each frame.
[DefaultExecutionOrder(500)]
public class MovementLabRecorder : MonoBehaviour
{
    public MovementLabRunner runner;

    void LateUpdate()
    {
        if (runner != null) runner.AfterFrame();
    }
}
#endif
