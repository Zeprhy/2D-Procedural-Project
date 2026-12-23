using UnityEngine;

/// <summary>
/// Stage 2 blend controller for procedural arms.
/// Sole writer of final IK targets (R_Hand_Target / L_Hand_Target).
/// Blends position between procedural proxy and animated proxy, and blends
/// hand angle in GFX-normalized space. Default weight = 0 (procedural only).
/// Runs in LateUpdate at execution order 150: after ProceduralArm2DRebuild (120),
/// before ProceduralArmPostIK2D (200). Does NOT change IKManager2D timing (-10).
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(150)]
[AddComponentMenu("Procedural Animation/Arm Pose Blend Controller")]
public class ArmPoseBlendController : MonoBehaviour
{
    [Header("Right Arm")]
    [SerializeField] private ProceduralArm2DRebuild _rightArm;
    [SerializeField] private Transform _rightProceduralProxy;
    [SerializeField] private Transform _rightAnimatedProxy;
    [SerializeField] private Transform _rightFinalTarget;
    [SerializeField, Range(0f, 1f)] private float _rightAnimationWeight = 0f;
    [SerializeField, Tooltip("Opsional. Ruang angle untuk animated proxy. Kosong -> pakai GFX dari arm kanan.")]
    private Transform _rightBlendSpaceReference;

    [Header("Left Arm")]
    [SerializeField] private ProceduralArm2DRebuild _leftArm;
    [SerializeField] private Transform _leftProceduralProxy;
    [SerializeField] private Transform _leftAnimatedProxy;
    [SerializeField] private Transform _leftFinalTarget;
    [SerializeField, Range(0f, 1f)] private float _leftAnimationWeight = 0f;
    [SerializeField, Tooltip("Opsional. Ruang angle untuk animated proxy. Kosong -> pakai GFX dari arm kiri.")]
    private Transform _leftBlendSpaceReference;

    [Header("Blend Toggles")]
    [SerializeField] private bool _blendPosition = true;
    [SerializeField] private bool _blendAngle = true;

    [Header("Debug")]
    [SerializeField] private bool _drawDebugGizmos = false;

    // Public API untuk Stage 3 (Animator/driver) atau test manual.
    public float RightAnimationWeight
    {
        get => _rightAnimationWeight;
        set => _rightAnimationWeight = Mathf.Clamp01(value);
    }

    public float LeftAnimationWeight
    {
        get => _leftAnimationWeight;
        set => _leftAnimationWeight = Mathf.Clamp01(value);
    }

    private void LateUpdate()
    {
        ProcessArm(_rightArm, _rightProceduralProxy, _rightAnimatedProxy, _rightFinalTarget,
                   _rightAnimationWeight, _rightBlendSpaceReference);

        ProcessArm(_leftArm, _leftProceduralProxy, _leftAnimatedProxy, _leftFinalTarget,
                   _leftAnimationWeight, _leftBlendSpaceReference);
    }

    private void ProcessArm(
        ProceduralArm2DRebuild arm,
        Transform proceduralProxy,
        Transform animatedProxy,
        Transform finalTarget,
        float animationWeight,
        Transform blendSpaceOverride)
    {
        if (arm == null || finalTarget == null) return;

        // Fallback: jika proxy tidak di-assign, ambil dari arm._handTarget? Tidak.
        // Kita jaga kontrak: procedural proxy harus di-assign di inspector.
        Vector3 procPos = proceduralProxy != null ? proceduralProxy.position : arm.ProceduralHandPosition;
        float procAngle = arm.ProceduralHandGfxAngle;

        float weight = Mathf.Clamp01(animationWeight);

        Vector3 finalPos = procPos;
        float finalAngleGfx = procAngle;

        if (weight > 0.0001f && animatedProxy != null)
        {
            Vector3 animPos = animatedProxy.position;

            Transform spaceRef = blendSpaceOverride != null
                ? blendSpaceOverride
                : arm.HandAngleSpaceReference;

            float animAngleGfx = ExtractGfxAngle(animatedProxy, spaceRef, arm);

            if (_blendPosition)
                finalPos = Vector3.Lerp(procPos, animPos, weight);

            if (_blendAngle)
                finalAngleGfx = Mathf.LerpAngle(procAngle, animAngleGfx, weight);
        }

        // Tulis final IK target HANYA di sini.
        finalTarget.position = finalPos;

        // Teruskan blended angle ke arm untuk post-IK commit.
        if (arm != null && _blendAngle)
            arm.SetPendingHandGfxAngle(finalAngleGfx);
        else if (arm != null)
            arm.ClearPendingHandGfxAngleOverride();
    }

    /// <summary>
    /// Konversi rotasi animatedProxy ke angle GFX-normalized (derajat).
    /// Kontrak: animatedProxy berada di bawah hierarchy yang sama dengan GFX/spaceRef.
    /// Jika parent langsung spaceRef -> localEulerAngles.z langsung dipakai.
    /// Jika parent berotasi -> gabungkan localRotation parent chain sampai anak spaceRef lalu konversi.
    /// </summary>
    private float ExtractGfxAngle(Transform animatedProxy, Transform spaceRef, ProceduralArm2DRebuild arm)
    {
        if (animatedProxy == null) return arm != null ? arm.ProceduralHandGfxAngle : 0f;

        if (spaceRef == null)
        {
            // Tidak ada ruang referensi: fallback langsung localEulerAngles.
            return NormalizeAngle(animatedProxy.localEulerAngles.z);
        }

        if (animatedProxy == spaceRef || !animatedProxy.IsChildOf(spaceRef))
        {
            // Tidak berada di bawah spaceRef; tidak bisa konversi chain. Fallback local.
            return NormalizeAngle(animatedProxy.localEulerAngles.z);
        }

        // Hitung parentInSpace = produk localRotation dari parent animatedProxy sampai anak spaceRef.
        Quaternion parentInSpace = Quaternion.identity;
        Transform cursor = animatedProxy.parent;
        while (cursor != null && cursor != spaceRef)
        {
            parentInSpace = cursor.localRotation * parentInSpace;
            cursor = cursor.parent;
        }

        if (cursor != spaceRef)
        {
            // Chain tidak mencapai spaceRef (mis. spaceRef bukan ancestor). Fallback local.
            return NormalizeAngle(animatedProxy.localEulerAngles.z);
        }

        // Rotasi animatedProxy relatif spaceRef:
        Quaternion rotInSpace = parentInSpace * animatedProxy.localRotation;
        Vector3 euler = rotInSpace.eulerAngles;
        return NormalizeAngle(euler.z);
    }

    private static float NormalizeAngle(float angle)
    {
        angle %= 360f;
        if (angle > 180f) angle -= 360f;
        if (angle < -180f) angle += 360f;
        return angle;
    }

    private void OnDrawGizmos()
    {
        if (!_drawDebugGizmos) return;

        if (_rightFinalTarget != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(_rightFinalTarget.position, 0.05f);
        }
        if (_leftFinalTarget != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(_leftFinalTarget.position, 0.05f);
        }
        if (_rightProceduralProxy != null)
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(_rightProceduralProxy.position, 0.04f);
        }
        if (_leftProceduralProxy != null)
        {
            Gizmos.color = Color.cyan;
            Gizmos.DrawWireSphere(_leftProceduralProxy.position, 0.04f);
        }
        if (_rightAnimatedProxy != null)
        {
            Gizmos.color = Color.magenta;
            Gizmos.DrawWireSphere(_rightAnimatedProxy.position, 0.04f);
        }
        if (_leftAnimatedProxy != null)
        {
            Gizmos.color = Color.magenta;
            Gizmos.DrawWireSphere(_leftAnimatedProxy.position, 0.04f);
        }
    }
}