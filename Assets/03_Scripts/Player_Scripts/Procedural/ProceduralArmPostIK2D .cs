using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(200)]
[AddComponentMenu("Procedural Animation/Procedural Arm Post IK 2D")]
public class ProceduralArmPostIK2D  : MonoBehaviour
{
    [Header("Procedural Arm References")]
    [SerializeField] private ProceduralArm2DRebuild _rightArm;
    [SerializeField] private ProceduralArm2DRebuild _leftArm;

    private void LateUpdate()
    {
        if (_rightArm != null && _rightArm.isActiveAndEnabled)
            _rightArm.CommitHandBoneRotation();
        
        if (_leftArm != null && _leftArm.isActiveAndEnabled)
            _leftArm.CommitHandBoneRotation();
    }
      
}

