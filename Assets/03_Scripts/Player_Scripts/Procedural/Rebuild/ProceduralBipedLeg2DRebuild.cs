using System;
using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class ProceduralBipedLeg2DRebuild : MonoBehaviour
{
    public enum LocomotionState { Idle, Walking, Airborne, Landing }
    public enum FootSide { Left, Right }
    private enum FootState { Planted, Swing, NeedsReplant }

    [Header("Target IK Kaki (Limb Solver 2D Targets)")]
    [SerializeField] private Transform _leftTarget;
    [SerializeField] private Transform _rightTarget;

    [Header("Titik Referensi Stance (Foot Homes)")]
    [SerializeField] private Transform _leftHome;
    [SerializeField] private Transform _rightHome;

    [Header("Pangkal Paha (Hip Joints)")]
    [SerializeField] private Transform _leftHip;
    [SerializeField] private Transform _rightHip;

    [Header("Referensi Fisika & Karakter")]
    [SerializeField] private PlatformerMovement _movement;
    [SerializeField] private LayerMask _groundLayer;
    [SerializeField] private Transform _facingReference;

    [Header("Pengaturan Langkah")]
    [SerializeField] private float _baseStepDistance = 0.42f;
    [SerializeField] private float _speedStrideMultiplier = 0.04f;
    [SerializeField] private float _stepHeight = 0.16f;
    [SerializeField] private float _stepSpeed = 11f;
    [Tooltip("Offset sol sepatu diukur sepanjang normal permukaan")]
    [SerializeField] private float _footYOffset = 0.05f;

    [Header("Stance & Batasan")]
    [SerializeField] private float _stanceWidth = 0.22f;
    [SerializeField] private float _maxLegReach = 1.15f;
    [SerializeField] private float _maxSlopeAngle = 45f;
    [SerializeField] private float _raycastDistance = 2.5f;
    [SerializeField] private float _footAlignSpeed = 15f;

    [Header("Smart Stairs & Landing")]
    [SerializeField] private float _stairTreadProbeDistance = 0.14f;
    [SerializeField] private float _landingContactTolerance = 0.06f;
    [SerializeField] private float _landingDampSpeed = 18f;

    [Header("Stability & Anti-Jitter")]
    [SerializeField] private float _groundGraceDuration = 0.10f;
    [SerializeField] private float _airborneVelocityThreshold = 3.8f;
    [SerializeField] private float _walkEnterSpeed = 0.18f;
    [SerializeField] private float _walkExitSpeed = 0.08f;
    [SerializeField] private float _walkEnterDelay = 0.05f;
    [SerializeField] private float _walkExitDelay = 0.10f;
    [SerializeField] private float _stepRetryCooldown = 0.04f;

    [Header("Step Trigger")]
    [Tooltip("Kecepatan minimum agar arah langkah mengikuti momentum")]
    [SerializeField] private float _momentumStepSpeed = 0.4f;
    [Tooltip("Rasio jarak foot tertinggal dari home (terhadap half-stride) untuk memicu langkah")]
    [SerializeField] private float _stepTriggerRatio = 0.70f;
    [Tooltip("Legacy - tidak digunakan lagi; field dipertahankan untuk kompatibilitas Inspector")]
    [SerializeField] private float _stepRearmRatio = 0.40f;
    [Tooltip("Cooldown per-kaki setelah swing selesai sebelum kaki tersebut dapat melangkah lagi")]
    [SerializeField] private float _stepCooldown = 0.05f;
    [Tooltip("Legacy - prediksi lead kini dihitung langsung dari velocity × swing duration")]
    [SerializeField] private float _stepPredictionLead = 0.04f;
    [Tooltip("Pengurangan stride di lereng")]
    [SerializeField][Range(0f, 1f)] private float _slopeStrideScale = 0.15f;
    [Tooltip("Rotasi tambahan telapak saat ayunan")]
    [SerializeField] private float _stepSwingRoll = 0f;

    [Header("Adaptive Gait (Fase B)")]
    [Tooltip("Seberapa besar step speed diskalakan turun pada kecepatan rendah (0 = konstan, 0.5 = setengah stepSpeed pada vx=0)")]
    [SerializeField][Range(0f, 0.9f)] private float _speedStepSpeedFactor = 0.5f;
    [Tooltip("Bonus tinggi langkah pada kecepatan penuh (ditambahkan ke _stepHeight)")]
    [SerializeField] private float _speedStepHeightBonus = 0.10f;
    [Tooltip("Kecepatan referensi untuk normalisasi rasio (m/s)")]
    [SerializeField] private float _maxNormalizedSpeed = 6f;

    [Header("Footstep Events")]
    [SerializeField] private bool _enableFootstepEvents = true;

    [Header("Debug")]
    [SerializeField] private bool _drawDebugGizmos = true;

    [Header("Planted Foot Release")]
    [Tooltip("Selisih Y maksimum antara foot planted dan ground sample sebelum foot dilepas")]
    [SerializeField] private float _maxPlantedSnapY = 0.25f;
    [Tooltip("Rasio batas reach aman terhadap effective leg reach sebelum planted foot dilepas (efektif minimum 1.0)")]
    [SerializeField][Range(0.5f, 1.2f)] private float _plantedReleaseReachMargin = 1.0f;
    [Tooltip("Kecepatan blend saat replant foot ke ground/home valid")]
    [SerializeField] private float _replantBlendSpeed = 16f;

    public event Action<FootSide, Vector3> OnFootstep;

    public LocomotionState CurrentState { get; private set; } = LocomotionState.Idle;
    public float WalkCycleNormalized { get; private set; }

    public bool HasFootGroundSupport => (_leftSample.valid || _rightSample.valid ||
                                          _leftFootState == FootState.Planted || _rightFootState == FootState.Planted) &&
                                        _tickVelocity.y >= -_airborneVelocityThreshold;
    private Vector3 _leftPlantedPos;
    private Vector3 _rightPlantedPos;
    private Quaternion _leftPlantedRot = Quaternion.identity;
    private Quaternion _rightPlantedRot = Quaternion.identity;

    private FootState _leftFootState = FootState.NeedsReplant;
    private FootState _rightFootState = FootState.NeedsReplant;

    private Vector3 _leftSwingStart;
    private Vector3 _leftSwingTarget;
    private Quaternion _leftSwingStartRot = Quaternion.identity;
    private Quaternion _leftTargetRot = Quaternion.identity;

    private Vector3 _rightSwingStart;
    private Vector3 _rightSwingTarget;
    private Quaternion _rightSwingStartRot = Quaternion.identity;
    private Quaternion _rightTargetRot = Quaternion.identity;

    private float _stepProgress;
    private bool _lastSteppedLeft;
    private float _landingTimeoutTimer;
    private float _stepRetryTimer;

    // Per-foot cooldown
    private float _leftCooldownTimer;
    private float _rightCooldownTimer;

    private float _groundGraceTimer;
    private float _walkEnterTimer;
    private float _walkExitTimer;

    private bool _isInitialized;

    // Per-swing parameters
    private float _currentSwingSpeed = 10f;
    private float _currentSwingHeight = 0.16f;

    // Movement snapshot
    private Vector2 _tickVelocity;
    private bool _tickIsGrounded;
    private bool _tickIsMoving;
    private float _tickMoveInputDir;

    private FootGroundSample _leftSample;
    private FootGroundSample _rightSample;

    private FootGroundSolver _groundSolver;

    // Effective reach — auto-detected dari jarak aktual hip→ground saat home.
    // Mencegah release-before-trigger ketika _maxLegReach di Inspector lebih kecil dari tinggi hip karakter.
    private float _effectiveMaxLegReach;
    private bool _warnedAboutReach;
    private bool _warnedAboutMargin;

    public float MaxLegReach => _maxLegReach;

    public bool IsLeftFootPlanted => _leftFootState == FootState.Planted;
    public bool IsRightFootPlanted => _rightFootState == FootState.Planted;

    public Vector3 LeftFootPosition => _leftTarget != null ? _leftTarget.position : _leftPlantedPos;
    public Vector3 RightFootPosition => _rightTarget != null ? _rightTarget.position : _rightPlantedPos;

    private bool HasActiveSwing => _leftFootState == FootState.Swing || _rightFootState == FootState.Swing;

    private void Awake()
    {
        if (_movement == null)
            _movement = GetComponent<PlatformerMovement>();
        if (_facingReference == null)
            _facingReference = transform;
    }

    private void Start()
    {
        _groundSolver = new FootGroundSolver();
        _groundSolver.Configure(_groundLayer);

        // Fallback sebelum auto-detection
        _effectiveMaxLegReach = Mathf.Max(0.01f, _maxLegReach);

        if (_plantedReleaseReachMargin < 1.0f && !_warnedAboutMargin)
        {
            _warnedAboutMargin = true;
            Debug.LogWarning(
                $"[ProceduralBipedLeg2DRebuild] _plantedReleaseReachMargin ({_plantedReleaseReachMargin:F2}) < 1.0. " +
                $"Release check akan menggunakan minimum efektif 1.0 untuk mencegah release-before-trigger.", this);
        }

        InitializeStance();
    }

    private void Update()
    {
        if (!_isInitialized) return;

        CaptureMovementSnapshot();

        float dt = Time.deltaTime;
        if (_stepRetryTimer > 0f) _stepRetryTimer -= dt;
        if (_leftCooldownTimer > 0f) _leftCooldownTimer -= dt;
        if (_rightCooldownTimer > 0f) _rightCooldownTimer -= dt;

        RefreshGroundSamples();
        UpdateLocomotionState();
        ProcessCurrentState(dt);
    }

    private void LateUpdate()
    {
        if (!_isInitialized) return;
        ApplyTargetTransforms();

        // TEMP DIAGNOSTIC ORDER — HAPUS SETELAH VERIFIKASI
        if (Time.frameCount <= 3)
        {
            Debug.Log($"[LegLate TEMP] frame={Time.frameCount} " +
                    $"LTargetY={(_leftTarget != null ? _leftTarget.position.y : float.NaN):F4} " +
                    $"RTargetY={(_rightTarget != null ? _rightTarget.position.y : float.NaN):F4}");
        }
    }

    #region Safe Movement Queries

    private void CaptureMovementSnapshot()
    {
        if (_movement != null && _movement.PlayerRigidbody != null)
            _tickVelocity = _movement.PlayerRigidbody.linearVelocity;
        else
            _tickVelocity = Vector2.zero;

        _tickIsGrounded = _movement != null && _movement.IsGrounded;
        _tickIsMoving = _movement != null && _movement.IsMoving;
        _tickMoveInputDir = _movement != null ? _movement.MoveInputDirection : 0f;
    }

    private Vector2 GetVelocity() => _tickVelocity;
    private bool GetIsGrounded() => _tickIsGrounded;
    private bool GetIsMoving() => _tickIsMoving || Mathf.Abs(_tickVelocity.x) > _walkExitSpeed;

    #endregion

    private void InitializeStance()
    {
        if (_leftTarget == null || _rightTarget == null || _leftHome == null || _rightHome == null)
        {
            Debug.LogError("<color=red>[ProceduralBipedLeg2DRebuild]</color> Referensi Target atau Home belum lengkap!", this);
            return;
        }

        RefreshGroundSamples(); // juga triggers effective reach detection

        bool leftSnapped = SnapFootToGround(true, out _leftPlantedPos, out _leftPlantedRot);
        bool rightSnapped = SnapFootToGround(false, out _rightPlantedPos, out _rightPlantedRot);
        _leftFootState = leftSnapped ? FootState.Planted : FootState.NeedsReplant;
        _rightFootState = rightSnapped ? FootState.Planted : FootState.NeedsReplant;

        _leftSwingStart = _leftPlantedPos;
        _leftSwingTarget = _leftPlantedPos;
        _leftSwingStartRot = _leftPlantedRot;
        _leftTargetRot = _leftPlantedRot;

        _rightSwingStart = _rightPlantedPos;
        _rightSwingTarget = _rightPlantedPos;
        _rightSwingStartRot = _rightPlantedRot;
        _rightTargetRot = _rightPlantedRot;

        ApplyTargetTransforms();
        _isInitialized = true;
    }

    #region Ground Sampling

    private void RefreshGroundSamples()
    {
        _leftSample = SampleFootGround(true);
        _rightSample = SampleFootGround(false);
        TryUpdateEffectiveReach();
    }

    private FootGroundSample SampleFootGround(bool isLeft)
    {
        Transform home = isLeft ? _leftHome : _rightHome;
        if (home == null) return default;
        Vector2 origin = (Vector2)home.position + Vector2.up * 0.5f;
        return _groundSolver.SampleGround(origin, _raycastDistance, _maxSlopeAngle, _footYOffset, home.position.z);
    }

    private FootGroundSample SampleGroundAtX(float worldX, float originY, float z)
    {
        Vector2 origin = new Vector2(worldX, originY + 0.5f);
        return _groundSolver.SampleGround(origin, _raycastDistance, _maxSlopeAngle, _footYOffset, z);
    }

    private float GetAverageSlope()
    {
        float sum = 0f; int count = 0;
        if (_leftSample.valid) { sum += _leftSample.slopeAngle; count++; }
        if (_rightSample.valid) { sum += _rightSample.slopeAngle; count++; }
        return count > 0 ? sum / count : 0f;
    }

    public bool TryGetAverageGroundNormal(out Vector2 normal)
    {
        Vector2 sum = Vector2.zero; int count = 0;
        if (_leftSample.valid) { sum += _leftSample.normal; count++; }
        if (_rightSample.valid) { sum += _rightSample.normal; count++; }
        if (count == 0) { normal = Vector2.up; return false; }
        normal = (sum / count).normalized;
        return true;
    }

    /// <summary>
    /// Auto-detect effective leg reach dari jarak aktual hip ke ground sample saat home.
    /// Jika jarak aktual > _maxLegReach, effective reach dinaikkan agar release tidak mem-bypass trigger.
    /// </summary>
    private void TryUpdateEffectiveReach()
    {
        float maxDetected = 0f;
        if (_leftSample.valid && _leftHip != null)
            maxDetected = Mathf.Max(maxDetected, Vector3.Distance(_leftSample.point, _leftHip.position));
        if (_rightSample.valid && _rightHip != null)
            maxDetected = Mathf.Max(maxDetected, Vector3.Distance(_rightSample.point, _rightHip.position));

        if (maxDetected > 0.01f)
        {
            float candidate = maxDetected * 1.25f;
            if (candidate > _effectiveMaxLegReach)
                _effectiveMaxLegReach = candidate;

            if (!_warnedAboutReach && maxDetected > _maxLegReach * 0.85f)
            {
                _warnedAboutReach = true;
                Debug.LogWarning(
                    $"[ProceduralBipedLeg2DRebuild] Detected hip-to-ground distance ({maxDetected:F2}m) " +
                    $"approaches or exceeds _maxLegReach ({_maxLegReach:F2}m). " +
                    $"Using effective reach {_effectiveMaxLegReach:F2}m. " +
                    $"Consider raising _maxLegReach in Inspector untuk hasil yang lebih akurat.", this);
            }
        }
    }

    #endregion

    private void UpdateLocomotionState()
    {
        bool grounded = GetIsGrounded();
        Vector2 vel = GetVelocity();
        float dt = Time.deltaTime;

        bool hasGroundSample = _leftSample.valid || _rightSample.valid;
        bool fallingFast = vel.y < -_airborneVelocityThreshold;
        
        bool ascending = vel.y > 0.1f;
        bool supportedByFeet = hasGroundSample && !fallingFast && !ascending;

        if (grounded || supportedByFeet)
            _groundGraceTimer = 0f;
        else if (CurrentState != LocomotionState.Airborne)
            _groundGraceTimer += dt;

        bool isTrulyAirborne = !grounded && (CurrentState == LocomotionState.Airborne 
        || (ascending && !supportedByFeet) 
        || (_groundGraceTimer >= _groundGraceDuration || !supportedByFeet) 
        || fallingFast && !hasGroundSample);

        if (isTrulyAirborne)
        {
            if (CurrentState != LocomotionState.Airborne)
            {
                CurrentState = LocomotionState.Airborne;
                _stepProgress = 0f;
                _leftFootState = FootState.NeedsReplant;
                _rightFootState = FootState.NeedsReplant;
            }
            return;
        }

        if (CurrentState == LocomotionState.Airborne && grounded)
        {
            CurrentState = LocomotionState.Landing;
            _landingTimeoutTimer = 0.35f;
            return;
        }

        if (CurrentState == LocomotionState.Landing)
        {
            _landingTimeoutTimer -= dt;

            bool validL = _leftSample.valid;
            bool validR = _rightSample.valid;
            float dyL = validL ? Mathf.Abs(_leftPlantedPos.y - _leftSample.point.y) : float.PositiveInfinity;
            float dyR = validR ? Mathf.Abs(_rightPlantedPos.y - _rightSample.point.y) : float.PositiveInfinity;

            bool feetGrounded = (validL && dyL <= _landingContactTolerance) ||
                                (validR && dyR <= _landingContactTolerance);

            if (feetGrounded || _landingTimeoutTimer <= 0f)
            {
                if (validL) { _leftPlantedPos = _leftSample.point; _leftPlantedRot = _leftSample.rotation; }
                if (validR) { _rightPlantedPos = _rightSample.point; _rightPlantedRot = _rightSample.rotation; }

                _leftFootState = validL ? FootState.Planted : FootState.NeedsReplant;
                _rightFootState = validR ? FootState.Planted : FootState.NeedsReplant;

                CurrentState = GetIsMoving() ? LocomotionState.Walking : LocomotionState.Idle;
            }
            return;
        }

        float absVx = Mathf.Abs(vel.x);
        bool inputMoving = _tickIsMoving;
        bool wantsWalk = inputMoving || absVx > _walkEnterSpeed;
        bool wantsIdle = !inputMoving && absVx < _walkExitSpeed;

        LocomotionState targetState = CurrentState;

        if (CurrentState == LocomotionState.Walking)
        {
            if (wantsIdle) _walkExitTimer += dt; else _walkExitTimer = 0f;
            if (_walkExitTimer >= _walkExitDelay) { targetState = LocomotionState.Idle; _walkExitTimer = 0f; }
        }
        else
        {
            if (wantsWalk) _walkEnterTimer += dt; else _walkEnterTimer = 0f;
            if (_walkEnterTimer >= _walkEnterDelay) { targetState = LocomotionState.Walking; _walkEnterTimer = 0f; }
        }

        if (CurrentState != targetState)
        {
            CurrentState = targetState;
            _walkEnterTimer = 0f;
            _walkExitTimer = 0f;
        }
    }

    private void ProcessCurrentState(float dt)
    {
        switch (CurrentState)
        {
            case LocomotionState.Idle: ProcessIdleState(dt); break;
            case LocomotionState.Walking: ProcessWalkingState(dt); break;
            case LocomotionState.Airborne: ProcessAirborneState(dt); break;
            case LocomotionState.Landing: ProcessLandingState(dt); break;
        }
    }

    private void ProcessIdleState(float dt)
    {
        StickNonSwingFeet(dt);
        if (HasActiveSwing) { ProgressSwingStep(dt); return; }
        WalkCycleNormalized = 0f;
    }

    private void ProcessWalkingState(float dt)
    {
        StickNonSwingFeet(dt);

        if (HasActiveSwing)
        {
            ProgressSwingStep(dt);
            return;
        }

        if (_stepRetryTimer > 0f) return;

        Vector2 vel = GetVelocity();
        float vx = vel.x;
        float absVx = Mathf.Abs(vx);
        float facingDir = _facingReference != null ? Mathf.Sign(_facingReference.lossyScale.x) : 1f;

        float moveDir = _tickMoveInputDir;
        if (Mathf.Abs(moveDir) < 0.01f)
        {
            if (absVx > _momentumStepSpeed) moveDir = Mathf.Sign(vx);
            else if (absVx > 0.02f) moveDir = Mathf.Sign(vx);
            else moveDir = facingDir;
        }

        // Adaptive gait parameters
        float speedRatio = Mathf.Clamp01(absVx / Mathf.Max(0.01f, _maxNormalizedSpeed));
        float effectiveStepSpeed = _stepSpeed * (1f - _speedStepSpeedFactor * (1f - speedRatio));
        float swingDuration = 1f / Mathf.Max(0.01f, effectiveStepSpeed);
        float effectiveStepHeight = _stepHeight + _speedStepHeightBonus * speedRatio;

        float slopeFactor = Mathf.Lerp(1f, 1f - _slopeStrideScale, GetAverageSlope() / Mathf.Max(1f, _maxSlopeAngle));
        float stride = absVx * 2f * swingDuration;
        stride = Mathf.Clamp(stride, _baseStepDistance, _effectiveMaxLegReach * 0.85f);
        stride *= slopeFactor;

        if (moveDir != facingDir) stride *= 0.80f;

        float triggerDist = stride * 0.5f * _stepTriggerRatio;
        float bodyX = transform.position.x;

        bool leftCandidate = false;
        bool rightCandidate = false;
        float leftLag = 0f;
        float rightLag = 0f;

        if (_leftFootState == FootState.Planted && _leftCooldownTimer <= 0f)
        {
            float sideOffset = _leftHome != null ? _leftHome.position.x - bodyX : -_stanceWidth * 0.5f;
            leftLag = (bodyX + sideOffset - _leftPlantedPos.x) * moveDir;
            leftCandidate = leftLag > triggerDist;
        }

        if (_rightFootState == FootState.Planted && _rightCooldownTimer <= 0f)
        {
            float sideOffset = _rightHome != null ? _rightHome.position.x - bodyX : _stanceWidth * 0.5f;
            rightLag = (bodyX + sideOffset - _rightPlantedPos.x) * moveDir;
            rightCandidate = rightLag > triggerDist;
        }

        if (!leftCandidate && !rightCandidate) return;

        bool chooseLeft;
        if (leftCandidate && rightCandidate)
        {
            if (Mathf.Abs(leftLag - rightLag) < 0.01f)
                chooseLeft = !_lastSteppedLeft;
            else
                chooseLeft = leftLag > rightLag;
        }
        else
        {
            chooseLeft = leftCandidate;
        }

        TriggerStep(chooseLeft, moveDir, stride, effectiveStepSpeed, effectiveStepHeight, absVx, swingDuration);
    }

    private bool TriggerStep(bool isLeft, float moveDir, float stride, float effectiveStepSpeed,
                             float effectiveStepHeight, float absVx, float swingDuration)
    {
        if (_stepRetryTimer > 0f) return false;

        Vector3 bodyPos = transform.position;
        Transform home = isLeft ? _leftHome : _rightHome;
        float sideOffset = home != null
            ? home.position.x - bodyPos.x
            : (isLeft ? -1f : 1f) * (_stanceWidth * 0.5f);

        // Target prediktif: foot mendarat di +stride/2 relatif body saat landing,
        // dikompensasi perpindahan body selama swing.
        float targetAhead = stride * 0.5f + absVx * swingDuration;
        targetAhead = Mathf.Min(targetAhead, _effectiveMaxLegReach * 0.85f);

        float predictedX = bodyPos.x + sideOffset + moveDir * targetAhead;

        FootGroundSample tread = _groundSolver.SampleStairTread(
            predictedX, bodyPos.y, moveDir,
            _stairTreadProbeDistance, _raycastDistance,
            _maxSlopeAngle, _footYOffset, bodyPos.z);

        if (!tread.valid)
        {
            _stepRetryTimer = _stepRetryCooldown;
            return false;
        }

        Vector3 landingPos = tread.point;
        Quaternion landingRot = tread.rotation;

        Transform hip = isLeft ? _leftHip : _rightHip;

        // Clamp menggunakan predicted hip pada saat landing (bukan trigger time),
        // agar target yang akan tercapai saat landing tidak ter-clamp berlebihan.
        if (hip != null)
        {
            Vector3 predictedHipPos = hip.position + new Vector3(moveDir * absVx * swingDuration, 0f, 0f);
            landingPos = ClampHyperextensionSmart(landingPos, predictedHipPos);
        }

        if (isLeft)
        {
            _leftSwingStart = _leftPlantedPos;
            _leftSwingStartRot = _leftPlantedRot;
            _leftSwingTarget = landingPos;
            _leftTargetRot = landingRot;
            _leftFootState = FootState.Swing;
        }
        else
        {
            _rightSwingStart = _rightPlantedPos;
            _rightSwingStartRot = _rightPlantedRot;
            _rightSwingTarget = landingPos;
            _rightTargetRot = landingRot;
            _rightFootState = FootState.Swing;
        }

        _currentSwingSpeed = effectiveStepSpeed;
        _currentSwingHeight = effectiveStepHeight;
        _stepProgress = 0f;
        return true;
    }

    private void ProgressSwingStep(float dt)
    {
        if (!HasActiveSwing) return;

        _stepProgress += dt * _currentSwingSpeed;
        float t = Mathf.Clamp01(_stepProgress);

        bool isLeft = _leftFootState == FootState.Swing;
        Vector3 start = isLeft ? _leftSwingStart : _rightSwingStart;
        Vector3 target = isLeft ? _leftSwingTarget : _rightSwingTarget;
        Quaternion startRot = isLeft ? _leftSwingStartRot : _rightSwingStartRot;
        Quaternion targetRot = isLeft ? _leftTargetRot : _rightTargetRot;

        float elevationDelta = target.y - start.y;
        float currentStepHeight = _currentSwingHeight;
        if (elevationDelta > 0.06f)
            currentStepHeight += Mathf.Clamp(elevationDelta * 0.5f, 0f, 0.22f);

        float u = EaseOutCubic(t);
        Vector3 mid = (start + target) * 0.5f;
        Vector3 control = mid + Vector3.up * (currentStepHeight * 2f);
        Vector3 pos = EvaluateQuadraticBezier(start, control, target, u);

        float facingDir = _facingReference != null ? Mathf.Sign(_facingReference.lossyScale.x) : 1f;
        float roll = Mathf.Sin(t * Mathf.PI) * _stepSwingRoll * facingDir;
        Quaternion rot = Quaternion.Slerp(startRot, targetRot, u) * Quaternion.Euler(0f, 0f, roll);

        if (isLeft)
        {
            _leftPlantedPos = pos;
            _leftPlantedRot = rot;
            WalkCycleNormalized = t * 0.5f;
        }
        else
        {
            _rightPlantedPos = pos;
            _rightPlantedRot = rot;
            WalkCycleNormalized = 0.5f + (t * 0.5f);
        }

        if (t >= 1f)
        {
            if (isLeft)
            {
                _leftPlantedPos = _leftSwingTarget;
                _leftPlantedRot = _leftTargetRot;
                _lastSteppedLeft = true;
                _leftFootState = FootState.Planted;
                _leftCooldownTimer = _stepCooldown;
            }
            else
            {
                _rightPlantedPos = _rightSwingTarget;
                _rightPlantedRot = _rightTargetRot;
                _lastSteppedLeft = false;
                _rightFootState = FootState.Planted;
                _rightCooldownTimer = _stepCooldown;
            }

            Vector3 landedPos = isLeft ? _leftPlantedPos : _rightPlantedPos;
            if (_enableFootstepEvents)
                OnFootstep?.Invoke(isLeft ? FootSide.Left : FootSide.Right, landedPos);

            _stepProgress = 0f;
        }
    }

    private static float EaseOutCubic(float t)
    {
        float om = 1f - t;
        return 1f - (om * om * om);
    }

    private static Vector3 EvaluateQuadraticBezier(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        float om = 1f - t;
        return (om * om) * a + (2f * om * t) * b + (t * t) * c;
    }

    private void ProcessAirborneState(float dt)
    {
        _stepProgress = 0f;

        Vector3 targetLeft = _leftHome != null ? _leftHome.position : transform.position;
        Vector3 targetRight = _rightHome != null ? _rightHome.position : transform.position;

        float vy = GetVelocity().y;
        if (vy < -2.0f)
        {
            float legDrop = Mathf.Clamp(-vy * 0.025f, 0f, 0.18f);
            targetLeft.y -= legDrop;
            targetRight.y -= legDrop;
        }

        _leftPlantedPos = Vector3.Lerp(_leftPlantedPos, targetLeft, dt * 12f);
        _rightPlantedPos = Vector3.Lerp(_rightPlantedPos, targetRight, dt * 12f);

        _leftPlantedRot = Quaternion.Slerp(_leftPlantedRot, Quaternion.identity, dt * 10f);
        _rightPlantedRot = Quaternion.Slerp(_rightPlantedRot, Quaternion.identity, dt * 10f);

        WalkCycleNormalized = 0f;
    }

    private void ProcessLandingState(float dt)
    {
        SnapFootToGround(true, out Vector3 targetLeft, out Quaternion rotLeft);
        SnapFootToGround(false, out Vector3 targetRight, out Quaternion rotRight);

        _leftPlantedPos = Vector3.MoveTowards(_leftPlantedPos, targetLeft, _landingDampSpeed * dt);
        _rightPlantedPos = Vector3.MoveTowards(_rightPlantedPos, targetRight, _landingDampSpeed * dt);

        _leftPlantedRot = Quaternion.Slerp(_leftPlantedRot, rotLeft, dt * 20f);
        _rightPlantedRot = Quaternion.Slerp(_rightPlantedRot, rotRight, dt * 20f);
    }

    private void StickNonSwingFeet(float dt)
    {
        if (_leftFootState != FootState.Swing) UpdatePlantedFoot(true, dt);
        if (_rightFootState != FootState.Swing) UpdatePlantedFoot(false, dt);
    }

    private void UpdatePlantedFoot(bool isLeft, float dt)
    {
        FootState state = isLeft ? _leftFootState : _rightFootState;
        if (state == FootState.Swing) return;

        Vector3 pos = isLeft ? _leftPlantedPos : _rightPlantedPos;
        Quaternion rot = isLeft ? _leftPlantedRot : _rightPlantedRot;
        Transform home = isLeft ? _leftHome : _rightHome;
        Transform hip = isLeft ? _leftHip : _rightHip;
        FootGroundSample homeSample = isLeft ? _leftSample : _rightSample;

        if (state == FootState.Planted)
        {
            float originY = Mathf.Max(transform.position.y, pos.y);
            FootGroundSample stickSample = SampleGroundAtX(pos.x, originY, pos.z);

            bool release = !stickSample.valid;
            if (!release && Mathf.Abs(stickSample.point.y - pos.y) > _maxPlantedSnapY)
                release = true;

            // Overextension release — hanya berlaku jika kaki benar-benar tertinggal dari home
            // (bukan saat kaki di posisi stance normal). Margin di-floor ke 1.0 untuk mencegah
            // release-before-trigger ketika margin Inspector terlalu rendah.
            if (!release && hip != null)
            {
                float homeLag = home != null ? Mathf.Abs(pos.x - home.position.x) : 0f;
                if (homeLag > _stanceWidth * 0.5f)
                {
                    float effectiveMargin = Mathf.Max(_plantedReleaseReachMargin, 1.0f);
                    float threshold = _effectiveMaxLegReach * effectiveMargin;
                    if (Vector3.Distance(stickSample.point, hip.position) > threshold)
                        release = true;
                }
            }

            if (!release)
            {
                pos = new Vector3(pos.x, stickSample.point.y, pos.z);
                rot = Quaternion.Slerp(rot, stickSample.rotation, Mathf.Clamp01(_footAlignSpeed * dt));

                if (isLeft) { _leftPlantedPos = pos; _leftPlantedRot = rot; }
                else { _rightPlantedPos = pos; _rightPlantedRot = rot; }
                return;
            }

            state = FootState.NeedsReplant;
        }

        // NeedsReplant: blend ke home sample terdekat, fallback ke home transform.
        Vector3 targetPos;
        Quaternion targetRot;
        bool hasGroundTarget;

        if (homeSample.valid)
        {
            targetPos = ClampHyperextensionSmart(homeSample.point, hip);
            targetRot = homeSample.rotation;
            hasGroundTarget = true;
        }
        else
        {
            targetPos = home != null ? home.position : transform.position;
            targetRot = Quaternion.identity;
            hasGroundTarget = false;
        }

        pos = Vector3.MoveTowards(pos, targetPos, Mathf.Max(0f, _replantBlendSpeed) * dt);
        rot = Quaternion.Slerp(rot, targetRot, Mathf.Clamp01(_footAlignSpeed * dt));

        if (hasGroundTarget && (pos - targetPos).sqrMagnitude <= 0.0004f)
        {
            pos = targetPos;
            rot = targetRot;
            state = FootState.Planted;
        }

        if (isLeft) { _leftPlantedPos = pos; _leftPlantedRot = rot; _leftFootState = state; }
        else { _rightPlantedPos = pos; _rightPlantedRot = rot; _rightFootState = state; }
    }

    private bool SnapFootToGround(bool isLeft, out Vector3 groundPos, out Quaternion groundRot)
    {
        FootGroundSample sample = isLeft ? _leftSample : _rightSample;
        Transform hip = isLeft ? _leftHip : _rightHip;
        Transform home = isLeft ? _leftHome : _rightHome;

        if (sample.valid)
        {
            groundPos = ClampHyperextensionSmart(sample.point, hip);
            groundRot = sample.rotation;
            return true;
        }

        if (_isInitialized)
        {
            groundPos = isLeft ? _leftPlantedPos : _rightPlantedPos;
            groundRot = isLeft ? _leftPlantedRot : _rightPlantedRot;
        }
        else
        {
            groundPos = home != null ? home.position : transform.position;
            groundRot = Quaternion.identity;
        }
        return false;
    }

    /// <summary>
    /// Overload: clamp dengan Transform hip (current position).
    /// </summary>
    private Vector3 ClampHyperextensionSmart(Vector3 targetPos, Transform hip)
    {
        if (hip == null) return targetPos;
        return ClampHyperextensionSmart(targetPos, hip.position);
    }

    /// <summary>
    /// Clamp target agar tidak melampaui effective reach. Fallback selalu mengembalikan
    /// posisi ground Y yang valid (tidak mengembalikan hip.y yang membuat kaki melayang).
    /// </summary>
    private Vector3 ClampHyperextensionSmart(Vector3 targetPos, Vector3 hipPos)
    {
        Vector3 hipToTarget = targetPos - hipPos;
        float dist = hipToTarget.magnitude;
        float allowedReach = _effectiveMaxLegReach;

        if (dist <= allowedReach || dist <= 0.001f)
            return targetPos;

        Vector3 clampedDir = hipToTarget / dist;
        float clampedX = hipPos.x + (clampedDir.x * allowedReach);

        // Re-raycast 1: dari hip.y + 1.0 (aman saat climb)
        Vector2 reRayOrigin = new Vector2(clampedX, hipPos.y + 1.0f);
        if (_groundSolver.TryRaycastClosest(reRayOrigin, Vector2.down, _raycastDistance + 1.5f, out RaycastHit2D reHit) &&
            Vector2.Angle(reHit.normal, Vector2.up) <= _maxSlopeAngle)
        {
            Vector3 rePoint = (Vector3)reHit.point + (Vector3)(reHit.normal * _footYOffset);
            Vector3 reValidatedPos = new Vector3(clampedX, rePoint.y, targetPos.z);
            if ((reValidatedPos - hipPos).magnitude <= allowedReach * 1.02f)
                return reValidatedPos;
        }

        // Fallback: proyeksi dari hip.y ke bawah
        Vector2 fbOrigin = new Vector2(clampedX, hipPos.y);
        if (_groundSolver.TryRaycastClosest(fbOrigin, Vector2.down, _effectiveMaxLegReach * 2f, out RaycastHit2D fbHit) &&
            Vector2.Angle(fbHit.normal, Vector2.up) <= _maxSlopeAngle)
        {
            Vector3 fbPoint = (Vector3)fbHit.point + (Vector3)(fbHit.normal * _footYOffset);
            return new Vector3(clampedX, fbPoint.y, targetPos.z);
        }

        // Last-resort fallback: X di-clamp, Y dipertahankan dari target (ground Y asli).
        return new Vector3(clampedX, targetPos.y, targetPos.z);
    }

    private void ApplyTargetTransforms()
    {
        if (_leftTarget != null)
        {
            _leftTarget.position = _leftPlantedPos;
            _leftTarget.rotation = _leftPlantedRot;
        }
        if (_rightTarget != null)
        {
            _rightTarget.position = _rightPlantedPos;
            _rightTarget.rotation = _rightPlantedRot;
        }
    }

    private void OnDrawGizmos()
    {
        if (!Application.isPlaying || !_drawDebugGizmos) return;

        Gizmos.color = (_leftFootState == FootState.Swing) ? Color.magenta : Color.cyan;
        Gizmos.DrawWireSphere(_leftPlantedPos, 0.06f);
        Gizmos.color = (_rightFootState == FootState.Swing) ? Color.magenta : Color.yellow;
        Gizmos.DrawWireSphere(_rightPlantedPos, 0.06f);

        Gizmos.color = _leftSample.valid ? Color.green : Color.red;
        Gizmos.DrawWireSphere(_leftSample.point, 0.035f);
        Gizmos.color = _rightSample.valid ? Color.green : Color.red;
        Gizmos.DrawWireSphere(_rightSample.point, 0.035f);
    }
}