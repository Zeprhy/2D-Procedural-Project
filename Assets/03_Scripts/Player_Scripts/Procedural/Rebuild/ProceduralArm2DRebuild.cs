using UnityEngine;

/// <summary>
/// Runtime procedural arm controller for 2D characters.
/// Handles reach spring, aim lag, two-bone IK, shoulder offset, recoil, and idle/rest poses.
/// Designed to be driven by RightHandController2D / OffHandController2D via simple API calls.
///
/// Stage 1 (arm-pose source separation): _handTarget may point to a procedural proxy transform.
/// Stage 2 (blend): ArmPoseBlendController reads ProceduralHandPosition / ProceduralHandGfxAngle
/// and pushes a blended angle back via SetPendingHandGfxAngle before post-IK commit.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(120)]
[AddComponentMenu("Procedural Animation/Procedural Arm 2D Rebuild")]
public class ProceduralArm2DRebuild : MonoBehaviour
{
    #region Inspector References

    [Header("References")]
    [SerializeField, Tooltip("Shoulder pivot transform (root of arm hierarchy)")]
    private Transform _shoulderPivot;

    [SerializeField, Tooltip("Pose output transform. After Stage 1: procedural proxy (Procedural_R_Hand / Procedural_L_Hand).")]
    private Transform _handTarget;

    [SerializeField, Tooltip("Visual hand bone transform (receives rotation)")]
    private Transform _handBone;

    [SerializeField, Tooltip("Graphics transform for facing direction (scale.x sign)")]
    private Transform _gfxTransform;

    [Header("Optional: Elbow Hint for Two-Bone IK")]
    [SerializeField, Tooltip("Optional transform used as pole vector for elbow bend direction")]
    private Transform _elbowHint;

    [Header("Optional: Angle Space Reference")]
    [SerializeField, Tooltip("Reference space for GFX-normalized hand angle. Empty -> use _gfxTransform.")]
    private Transform _handAngleSpaceReference;

    #endregion

    #region Inspector Config - Reach Spring

    [Header("Reach Spring")]
    [SerializeField, Min(0f)] private float _minReach = 0.20f;
    [SerializeField, Min(0f)] private float _maxReach = 0.58f;
    [SerializeField, Min(0f)] private float _springStiffness = 130f;
    [SerializeField, Min(0f)] private float _springDamping = 14f;
    [SerializeField, Min(0f)] private float _mouseNearDist = 0.8f;
    [SerializeField, Min(0f)] private float _mouseFarDist = 2.2f;

    #endregion

    #region Inspector Config - Aim Lag

    [Header("Aim Lag")]
    [SerializeField] private float _minAimAngle = -55f;
    [SerializeField] private float _maxAimAngle = 70f;
    [SerializeField, Min(0f)] private float _aimLagTime = 0.12f;

    #endregion

    #region Inspector Config - Pose

    [Header("Pose")]
    [SerializeField] private float _handAngleOffset = -20f;
    [SerializeField] private Vector2 _idleOffset = new(0.12f, -0.35f);
    [SerializeField] private float _idleAngle = -65f;

    #endregion

    #region Inspector Config - Two-Bone IK (Optional)

    [Header("Two-Bone IK (Optional)")]
    [SerializeField] private bool _useTwoBoneIK = false;
    [SerializeField, Min(0.01f)] private float _upperArmLength = 0.30f;
    [SerializeField, Min(0.01f)] private float _forearmLength = 0.35f;

    #endregion

    #region Inspector Config - Shoulder Offset

    [Header("Shoulder Auto-Offset")]
    [SerializeField] private bool _useShoulderOffset = true;
    [SerializeField, Min(0f)] private float _maxShoulderUpOffset = 0.15f;
    [SerializeField, Min(0f)] private float _maxShoulderDownOffset = 0.10f;
    [SerializeField] private float _shoulderUpThreshold = 30f;
    [SerializeField] private float _shoulderDownThreshold = -45f;
    [SerializeField, Min(0f)] private float _shoulderOffsetSpeed = 8f;

    #endregion

    #region Inspector Config - Recoil

    [Header("Recoil")]
    [SerializeField, Min(0f)] private float _recoilRecoverySpeed = 120f;
    [SerializeField, Min(0f)] private float _maxRecoilAngle = 15f;

    #endregion

    #region Runtime State

    private struct DefaultArmConfig
    {
        public float minReach;
        public float maxReach;
        public float springStiffness;
        public float springDamping;
        public float minAimAngle;
        public float maxAimAngle;
        public float aimLagTime;
        public float handAngleOffset;
        public Vector2 idleOffset;
        public float idleAngle;
    }

    private DefaultArmConfig _defaultConfig;
    private bool _hasCachedDefaultConfig;

    private float _currentReach;
    private float _reachVelocity;
    private float _currentAimAngle;
    private float _aimAngleVelocity;
    private Vector3 _currentHandTargetPos;
    private Vector3 _handVelocity;
    private float _currentShoulderOffset;
    private float _currentRecoil;
    private bool _isAiming;
    private Vector2 _lastAimTarget;

    private float _currentHandGfxAngle;
    private float _pendingHandGfxAngle;
    private bool _hasPendingHandRotation;
    private bool _pendingAngleOverridden; // Stage 2: true if ArmPoseBlendController set a blended angle this frame
    private bool _loggedInvalidHandHierarchy;

    // Config structs (built from inspector values)
    private ProceduralArmMath2DRebuild.ReachSpringConfig _reachConfig;
    private ProceduralArmMath2DRebuild.AimLagConfig _aimConfig;
    private ProceduralArmMath2DRebuild.TwoBoneIKConfig _ikConfig;
    private ProceduralArmMath2DRebuild.ShoulderOffsetConfig _shoulderConfig;
    private ProceduralArmMath2DRebuild.RecoilConfig _recoilConfig;

    #endregion

    #region Public Properties

    public float FacingDirection
    {
        get
        {
            if (_gfxTransform == null || Mathf.Abs(_gfxTransform.localScale.x) < 0.0001f)
                return 1f;
            return Mathf.Sign(_gfxTransform.localScale.x);
        }
    }

    public Vector2 AimDirection
    {
        get
        {
            if (!_isAiming || _shoulderPivot == null) return Vector2.right * FacingDirection;
            Vector2 dir = _lastAimTarget - (Vector2)_shoulderPivot.position;
            return dir.sqrMagnitude > 0.0001f ? dir.normalized : Vector2.right * FacingDirection;
        }
    }

    public Vector3 HandTargetPosition => _handTarget != null ? _handTarget.position : _currentHandTargetPos;
    public bool IsAiming => _isAiming;

    /// <summary>Stage 1: current procedural output world position (proxy or internal fallback).</summary>
    public Vector3 ProceduralHandPosition => _handTarget != null ? _handTarget.position : _currentHandTargetPos;

    /// <summary>Stage 1: current procedural output hand angle in GFX-normalized space (degrees).</summary>
    public float ProceduralHandGfxAngle => _hasPendingHandRotation ? _pendingHandGfxAngle : _currentHandGfxAngle;

    /// <summary>Reference transform for GFX-normalized angle space. Null only if neither field assigned.</summary>
    public Transform HandAngleSpaceReference => _handAngleSpaceReference != null ? _handAngleSpaceReference : _gfxTransform;

    #endregion

    #region Unity Lifecycle

    private void Awake()
    {
        CacheDefaultConfig();
        BuildConfigs();
        CacheInitialState();
    }

    private void OnValidate()
    {
        BuildConfigs();
    }

    private void LateUpdate()
    {
        if (_shoulderPivot == null || _handTarget == null) return;

        float facingDir = FacingDirection;
        float dt = Time.deltaTime;

        if (_isAiming)
            UpdateAiming(facingDir, dt);
        else
            UpdateIdle(facingDir, dt);

        if (_useShoulderOffset && _shoulderPivot != null)
        {
            Vector3 localPos = _shoulderPivot.localPosition;
            localPos.y = _currentShoulderOffset;
            _shoulderPivot.localPosition = localPos;
        }
    }

    #endregion

    #region Public API

    public void SetAimTarget(Vector2 mouseWorldPos, bool isAiming)
    {
        _lastAimTarget = mouseWorldPos;
        _isAiming = isAiming;
    }

    public void AddRecoil(float recoilDegrees)
    {
        _currentRecoil = ProceduralArmMath2DRebuild.UpdateRecoil(_currentRecoil, recoilDegrees, _recoilConfig, 0f);
    }

    public void ApplyWeaponConfig(WeaponLogic weapon)
    {
        if (weapon == null) return;

        BaseWeaponSO data = weapon.WeaponData;
        if (data == null || !data.OverrideArmConfig) return;

        _minReach = data.MinReach;
        _maxReach = data.MaxReach;
        _springStiffness = data.SpringStiffness;
        _springDamping = data.SpringDamping;
        _minAimAngle = data.MinAimAngle;
        _maxAimAngle = data.MaxAimAngle;
        _aimLagTime = data.AimLagTime;
        _handAngleOffset = data.HandAngleOffset;
        _idleOffset = data.IdleOffset;
        _idleAngle = data.IdleAngle;

        BuildConfigs();
    }

    public void ResetToDefaultConfig()
    {
        if (_hasCachedDefaultConfig)
        {
            _minReach = _defaultConfig.minReach;
            _maxReach = _defaultConfig.maxReach;
            _springStiffness = _defaultConfig.springStiffness;
            _springDamping = _defaultConfig.springDamping;
            _minAimAngle = _defaultConfig.minAimAngle;
            _maxAimAngle = _defaultConfig.maxAimAngle;
            _aimLagTime = _defaultConfig.aimLagTime;
            _handAngleOffset = _defaultConfig.handAngleOffset;
            _idleOffset = _defaultConfig.idleOffset;
            _idleAngle = _defaultConfig.idleAngle;
        }

        BuildConfigs();
    }

    public void SnapToAimTarget(Vector2 mouseWorldPos)
    {
        if (_shoulderPivot == null || _handTarget == null) return;

        float facingDir = FacingDirection;
        Vector2 toMouse = mouseWorldPos - (Vector2)_shoulderPivot.position;
        float dist = toMouse.magnitude;

        _currentReach = ProceduralArmMath2DRebuild.UpdateSpringReach(dist, _reachConfig, ref _reachVelocity, _currentReach, 0f);
        _currentAimAngle = ProceduralArmMath2DRebuild.UpdateAimAngle(toMouse, facingDir, _aimConfig, ref _aimAngleVelocity, _currentAimAngle);

        Vector3 targetPos = ProceduralArmMath2DRebuild.GetHandWorldPos(_shoulderPivot.position, _currentReach, _currentAimAngle, facingDir);
        _currentHandTargetPos = targetPos;
        _handTarget.position = targetPos;

        if (_handBone != null)
        {
            _currentHandGfxAngle = _currentAimAngle + _handAngleOffset;
            _pendingHandGfxAngle = _currentHandGfxAngle;
            _hasPendingHandRotation = true;
            _pendingAngleOverridden = false;
        }
        else
        {
            _hasPendingHandRotation = false;
        }

        _isAiming = true;
        _lastAimTarget = mouseWorldPos;
    }

    /// <summary>Stage 2: ArmPoseBlendController supplies the blended GFX-space angle before post-IK commit.</summary>
    public void SetPendingHandGfxAngle(float blendedGfxAngle)
    {
        if (_handBone == null) return;
        _pendingHandGfxAngle = blendedGfxAngle;
        _hasPendingHandRotation = true;
        _pendingAngleOverridden = true;
    }

    /// <summary>Stage 2: clear the override so the next LateUpdate recomputes procedural angle.</summary>
    public void ClearPendingHandGfxAngleOverride()
    {
        _pendingAngleOverridden = false;
    }

    public void CommitHandBoneRotation()
    {
        if (!_hasPendingHandRotation) return;

        if (_handBone == null || _gfxTransform == null)
        {
            _hasPendingHandRotation = false;
            return;
        }

        if (_handBone == _gfxTransform || !_handBone.IsChildOf(_gfxTransform))
        {
            if (!_loggedInvalidHandHierarchy)
            {
                Debug.LogError(
                    $"<color=red>[ProceduralArm2DRebuild]</color> '{_handBone.name}' harus merupakan child di bawah GFX '{_gfxTransform.name}' agar konversi Post-IK valid.",
                    this);
                _loggedInvalidHandHierarchy = true;
            }
            _hasPendingHandRotation = false;
            return;
        }

        Quaternion parentInGfx = Quaternion.identity;
        Transform cursor = _handBone.parent;
        while (cursor != null && cursor != _gfxTransform)
        {
            parentInGfx = cursor.localRotation * parentInGfx;
            cursor = cursor.parent;
        }

        if (cursor != _gfxTransform)
        {
            _hasPendingHandRotation = false;
            return;
        }

        Quaternion targetInGfx = Quaternion.Euler(0f, 0f, _pendingHandGfxAngle);
        _handBone.localRotation = Quaternion.Inverse(parentInGfx) * targetInGfx;
        _hasPendingHandRotation = false;
        _pendingAngleOverridden = false;
    }

    #endregion

    #region Internal Update Logic

    private void UpdateAiming(float facingDir, float dt)
    {
        Vector2 toMouse = _lastAimTarget - (Vector2)_shoulderPivot.position;
        float dist = toMouse.magnitude;

        _currentReach = ProceduralArmMath2DRebuild.UpdateSpringReach(dist, _reachConfig, ref _reachVelocity, _currentReach, dt);
        _currentAimAngle = ProceduralArmMath2DRebuild.UpdateAimAngle(toMouse, facingDir, _aimConfig, ref _aimAngleVelocity, _currentAimAngle);
        _currentRecoil = ProceduralArmMath2DRebuild.UpdateRecoil(_currentRecoil, 0f, _recoilConfig, dt);

        float finalAimAngle = _currentAimAngle + _currentRecoil;

        Vector3 desiredHandPos = ProceduralArmMath2DRebuild.GetHandWorldPos(_shoulderPivot.position, _currentReach, finalAimAngle, facingDir);
        _currentHandTargetPos = Vector3.SmoothDamp(_currentHandTargetPos, desiredHandPos, ref _handVelocity, 0.04f);
        _handTarget.position = _currentHandTargetPos;

        if (_handBone != null)
        {
            float straightPercent = Mathf.InverseLerp(_minReach, _maxReach, _currentReach);
            float effectiveOffset = Mathf.Lerp(_handAngleOffset, _handAngleOffset * 0.2f, straightPercent);
            _currentHandGfxAngle = _currentAimAngle + effectiveOffset;

            if (!_pendingAngleOverridden)
            {
                _pendingHandGfxAngle = _currentHandGfxAngle + _currentRecoil;
                _hasPendingHandRotation = true;
            }
        }
        else
        {
            _hasPendingHandRotation = false;
        }

        if (_useShoulderOffset)
            _currentShoulderOffset = ProceduralArmMath2DRebuild.UpdateShoulderOffset(_currentAimAngle, _shoulderConfig, ref _currentShoulderOffset, dt);

        if (_useTwoBoneIK && _elbowHint != null)
        {
            var (elbowPos, _, _, _) = ProceduralArmMath2DRebuild.SolveTwoBoneIK(_shoulderPivot.position, _currentHandTargetPos, _ikConfig);
            _elbowHint.position = elbowPos;
        }
    }

    private void UpdateIdle(float facingDir, float dt)
    {
        Vector3 idlePos = ProceduralArmMath2DRebuild.GetIdleHandPos(_shoulderPivot.position, _idleOffset, facingDir);
        _currentHandTargetPos = Vector3.Lerp(_currentHandTargetPos, idlePos, dt * 10f);
        _handTarget.position = _currentHandTargetPos;

        if (_handBone != null)
        {
            _currentHandGfxAngle = Mathf.LerpAngle(_currentHandGfxAngle, _idleAngle, dt * 10f);

            if (!_pendingAngleOverridden)
            {
                _pendingHandGfxAngle = _currentHandGfxAngle + _currentRecoil;
                _hasPendingHandRotation = true;
            }
        }
        else
        {
            _hasPendingHandRotation = false;
        }

        _currentReach = Mathf.MoveTowards(_currentReach, _minReach, dt * 5f);

        if (_useShoulderOffset)
            _currentShoulderOffset = Mathf.MoveTowards(_currentShoulderOffset, 0f, _shoulderOffsetSpeed * dt);

        _currentRecoil = ProceduralArmMath2DRebuild.UpdateRecoil(_currentRecoil, 0f, _recoilConfig, dt);
    }

    #endregion

    #region Helpers

    private void CacheDefaultConfig()
    {
        _defaultConfig = new DefaultArmConfig
        {
            minReach = _minReach,
            maxReach = _maxReach,
            springStiffness = _springStiffness,
            springDamping = _springDamping,
            minAimAngle = _minAimAngle,
            maxAimAngle = _maxAimAngle,
            aimLagTime = _aimLagTime,
            handAngleOffset = _handAngleOffset,
            idleOffset = _idleOffset,
            idleAngle = _idleAngle
        };
        _hasCachedDefaultConfig = true;
    }

    private void BuildConfigs()
    {
        _reachConfig = new ProceduralArmMath2DRebuild.ReachSpringConfig(_minReach, _maxReach, _mouseNearDist, _mouseFarDist, _springStiffness, _springDamping);
        _aimConfig = new ProceduralArmMath2DRebuild.AimLagConfig(_minAimAngle, _maxAimAngle, _aimLagTime);
        _ikConfig = new ProceduralArmMath2DRebuild.TwoBoneIKConfig(_upperArmLength, _forearmLength, _elbowHint != null, _elbowHint != null ? _elbowHint.position : default);
        _shoulderConfig = new ProceduralArmMath2DRebuild.ShoulderOffsetConfig(_maxShoulderUpOffset, _maxShoulderDownOffset, _shoulderUpThreshold, _shoulderDownThreshold, _shoulderOffsetSpeed);
        _recoilConfig = new ProceduralArmMath2DRebuild.RecoilConfig(_recoilRecoverySpeed, _maxRecoilAngle);
    }

    private void CacheInitialState()
    {
        _currentReach = _minReach;
        _reachVelocity = 0f;
        _currentAimAngle = 0f;
        _aimAngleVelocity = 0f;
        _currentShoulderOffset = 0f;
        _currentRecoil = 0f;
        _currentHandGfxAngle = _idleAngle;
        _pendingHandGfxAngle = _idleAngle;
        _hasPendingHandRotation = false;
        _pendingAngleOverridden = false;
        _loggedInvalidHandHierarchy = false;

        if (_handTarget != null)
            _currentHandTargetPos = _handTarget.position;
        else if (_shoulderPivot != null)
            _currentHandTargetPos = _shoulderPivot.position;
    }

    #endregion

    #region Gizmos

    private void OnDrawGizmosSelected()
    {
        if (_shoulderPivot == null) return;

        Gizmos.color = Color.cyan;
        Gizmos.DrawWireSphere(_shoulderPivot.position, 0.05f);

        if (_handTarget != null)
        {
            Gizmos.color = Color.green;
            Gizmos.DrawLine(_shoulderPivot.position, _handTarget.position);
            Gizmos.DrawWireSphere(_handTarget.position, 0.04f);
        }

        if (_useTwoBoneIK && _elbowHint != null)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(_shoulderPivot.position, _elbowHint.position);
            Gizmos.DrawLine(_elbowHint.position, _handTarget != null ? _handTarget.position : _shoulderPivot.position);
            Gizmos.DrawWireSphere(_elbowHint.position, 0.03f);
        }

        Gizmos.color = new Color(1f, 0.5f, 0f, 0.3f);
        Gizmos.DrawWireSphere(_shoulderPivot.position, _maxReach);
        Gizmos.color = new Color(1f, 0f, 0f, 0.3f);
        Gizmos.DrawWireSphere(_shoulderPivot.position, _minReach);
    }

    #endregion
}