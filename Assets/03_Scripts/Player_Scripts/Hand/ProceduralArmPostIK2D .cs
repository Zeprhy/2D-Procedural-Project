using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(200)]
[AddComponentMenu("Procedural Animation/Procedural Arm Post IK 2D")]
public class ProceduralArmPostIK2D : MonoBehaviour
{
    [Header("Procedural Arm References")]
    [SerializeField] private ProceduralArm2DRebuild _rightArm;
    [SerializeField] private ProceduralArm2DRebuild _leftArm;

    [Header("Stage 2: Blend Controller (optional)")]
    [SerializeField, Tooltip("Jika diisi, blended hand angle dari ArmPoseBlendController dipakai sebelum commit. Jika kosong, perilaku procedural-only seperti sebelumnya.")]
    private ArmPoseBlendController _blendController;

    private void LateUpdate()
    {
        // Order 200: berjalan setelah ProceduralArm2DRebuild (120) dan ArmPoseBlendController (150).
        // Blend controller sudah memanggil SetPendingHandGfxAngle pada arm sebelum titik ini,
        // sehingga CommitHandBoneRotation memakai pending angle yang sudah di-blend.
        // Jika blend controller tidak terpasang, arm memakai pending angle procedural (perilaku lama).
        if (_rightArm != null && _rightArm.isActiveAndEnabled)
            _rightArm.CommitHandBoneRotation();

        if (_leftArm != null && _leftArm.isActiveAndEnabled)
            _leftArm.CommitHandBoneRotation();
    }
}