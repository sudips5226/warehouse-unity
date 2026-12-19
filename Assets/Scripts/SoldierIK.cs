using UnityEngine;

/// Sits next to the Animator (Unity only calls OnAnimatorIK there) and hands the IK pass to the Soldier.
[ExecuteAlways]
public class SoldierIK : MonoBehaviour
{
    public Soldier owner;

    void OnAnimatorIK(int layerIndex)
    {
        if (owner != null) owner.OnIK(layerIndex);
    }
}
