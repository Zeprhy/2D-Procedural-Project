using System;
using UnityEngine;

[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class ProceduralBipedLeg2DRebuild : MonoBehaviour
{
    public enum LocomotionState
    {
        Idle,
        Walking,
        Airborne,
        Landing
    }

    public enum FootSide
    {
        Left,
        Right
    }

    private enum FootState
    {
        Planted,
        Swing,
        NeedsReplant
    }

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
    [SerializeField] private float _landingContactTolerance = 0.06f; // Diperlonggar agar stabil di lereng
    [SerializeField] private float _landingDampSpeed = 18f;

    [Header("Stability & Anti-Jitter")]
    [SerializeField] private float _groundGraceDuration = 0.10f;
    [SerializeField] private float _airborneVelocityThreshold = 3.8f; // Dinaikkan agar kecepatan lereng tidak memicu airborne
    [SerializeField] private float _walkEnterSpeed = 0.18f;
    [SerializeField] private float _walkExitSpeed = 0.08f;
    [SerializeField] private float _walkEnterDelay = 0.05f;
    [SerializeField] private float _walkExitDelay = 0.10f;
    [SerializeField] private float _stepRetryCooldown = 0.04f;

    [Header("Step Trigger")]
    [Tooltip("Kecepatan minimum agar arah langkah mengikuti momentum")]
    [SerializeField] private float _momentumStepSpeed = 0.4f;
    [Tooltip("Rasio jarak terhadap stride untuk memicu langkah")]
    [SerializeField] private float _stepTriggerRatio = 0.70f;
    [Tooltip("Rasio jarak untuk re-arm langkah berikutnya (legacy - dipertahankan untuk kompatibilitas Inspector)")]
    [SerializeField] private float _stepRearmRatio = 0.40f;
    [Tooltip("Jeda minimum setelah langkah selesai sebelum langkah berikutnya")]
    [SerializeField] private float _stepCooldown = 0.05f;
    [Tooltip("Lead time prediksi pijakan berdasarkan kecepatan")]
    [SerializeField] private float _stepPredictionLead = 0.04f;
    [Tooltip("Pengurangan stride di lereng")]
    [SerializeField][Range(0f, 1f)] private float _slopeStrideScale = 0.15f;
    [Tooltip("Rotasi tambahan telapak saat ayunan")]
    [SerializeField] private float _stepSwingRoll = 0f;

    [Header("Footstep Events")]
    [SerializeField] private bool _enableFootstepEvents = true;

    [Header("Debug")]
    [SerializeField] private bool _drawDebugGizmos = true;

    [Header("Planted Foot Release")]
    [Tooltip("Selisih Y maksimum antara foot planted dan ground sample sebelum foot dilepas (step/ledge)")]
    [SerializeField] private float _maxPlantedSnapY = 0.25f;
    [Tooltip("Rasio batas reach aman terhadap _maxLegReach sebelum planted foot dilepas")]
    [SerializeField][Range(0.5f, 1.2f)] private float _plantedReleaseReachMargin = 1.0f;
    [Tooltip("Kecepatan blend saat replant foot ke ground/home valid")]
    [SerializeField] private float _replantBlendSpeed = 16f;

    public event Action<FootSide, Vector3> OnFootstep;

    public LocomotionState CurrentState { get; private set; } = LocomotionState.Idle;
    public float WalkCycleNormalized { get; private set; }

    /// <summary>
    /// Foot sample masih valid dan karakter tidak sedang jatuh cepat.
    /// Dipakai pelvis agar tidak bereaksi terhadap flicker IsGrounded saat slide di lereng.
    /// </summary>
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
    private float _stepCooldownTimer;

    private float _groundGraceTimer;
    private float _walkEnterTimer;
    private float _walkExitTimer;

    private bool _isInitialized;

    private ContactFilter2D _groundContactFilter;
    private readonly RaycastHit2D[] _groundHitBuffer = new RaycastHit2D[4];

    // Snapshot movement yang dibaca sekali di awal Update (Plan 8.1).
    private Vector2 _tickVelocity;
    private bool _tickIsGrounded;
    private bool _tickIsMoving;
    private float _tickMoveInputDir;

    private struct FootGroundSample
    {
        public bool valid;
        public Vector3 point;
        public Vector2 normal;
        public Quaternion rotation;
        public float slopeAngle;
    }

    private FootGroundSample _leftSample;
    private FootGroundSample _rightSample;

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
        ConfigureGroundFilter();
        InitializeStance();
    }

    private void Update()
    {
        if (!_isInitialized) return;

        CaptureMovementSnapshot();

        float dt = Time.deltaTime;
        if (_stepRetryTimer > 0f) _stepRetryTimer -= dt;
        if (_stepCooldownTimer > 0f) _stepCooldownTimer -= dt;

        RefreshGroundSamples();
        UpdateLocomotionState();
        ProcessCurrentState(dt);
    }

    private void LateUpdate()
    {
        if (!_isInitialized) return;
        ApplyTargetTransforms();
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

    private void ConfigureGroundFilter()
    {
        _groundContactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        _groundContactFilter.SetLayerMask(_groundLayer);
    }

    private void InitializeStance()
    {
        if (_leftTarget == null || _rightTarget == null || _leftHome == null || _rightHome == null)
        {
            Debug.LogError("<color=red>[ProceduralBipedLeg2DRebuild]</color> Referensi Target atau Home belum lengkap!", this);
            return;
        }

        RefreshGroundSamples();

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
    }

    private bool TryRaycastClosest(Vector2 origin, Vector2 direction, float distance, out RaycastHit2D closestHit)
    {
        int hitCount = Physics2D.Raycast(origin, direction, _groundContactFilter, _groundHitBuffer, distance);
        float bestDistance = float.PositiveInfinity;
        closestHit = default;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit2D hit = _groundHitBuffer[i];
            if (hit.collider == null) continue;
            if (hit.distance < bestDistance)
            {
                bestDistance = hit.distance;
                closestHit = hit;
                found = true;
            }
        }

        return found;
    }

    private FootGroundSample BuildFootSample(RaycastHit2D hit, float z)
    {
        FootGroundSample sample = default;
        if (hit.collider == null) return sample;

        float slope = Vector2.Angle(hit.normal, Vector2.up);
        if (slope > _maxSlopeAngle) return sample;

        Vector3 point = (Vector3)hit.point + (Vector3)(hit.normal * _footYOffset);
        point.z = z;

        sample.valid = true;
        sample.point = point;
        sample.normal = hit.normal;
        sample.rotation = CalculateFootRotation(hit.normal);
        sample.slopeAngle = slope;
        return sample;
    }

    private FootGroundSample SampleFootGround(bool isLeft)
    {
        Transform home = isLeft ? _leftHome : _rightHome;
        if (home == null) return default;

        Vector2 origin = (Vector2)home.position + Vector2.up * 0.5f;
        if (!TryRaycastClosest(origin, Vector2.down, _raycastDistance, out RaycastHit2D hit))
            return default;

        return BuildFootSample(hit, home.position.z);
    }

    private FootGroundSample SampleGroundAtX(float worldX, float originY, float z)
    {
        Vector2 origin = new Vector2(worldX, originY + 0.5f);
        if (!TryRaycastClosest(origin, Vector2.down, _raycastDistance, out RaycastHit2D hit))
            return default;

        return BuildFootSample(hit, z);
    }

    private float GetAverageSlope()
    {
        float sum = 0f;
        int count = 0;
        if (_leftSample.valid) { sum += _leftSample.slopeAngle; count++; }
        if (_rightSample.valid) { sum += _rightSample.slopeAngle; count++; }
        return count > 0 ? sum / count : 0f;
    }

    public bool TryGetAverageGroundNormal(out Vector2 normal)
    {
        Vector2 sum = Vector2.zero;
        int count = 0;
        if (_leftSample.valid) { sum += _leftSample.normal; count++; }
        if (_rightSample.valid) { sum += _rightSample.normal; count++; }

        if (count == 0)
        {
            normal = Vector2.up;
            return false;
        }

        normal = (sum / count).normalized;
        return true;
    }

    #endregion

    private void UpdateLocomotionState()
    {
        bool grounded = GetIsGrounded();
        Vector2 vel = GetVelocity();
        float dt = Time.deltaTime;

        bool hasGroundSample = _leftSample.valid || _rightSample.valid;
        bool fallingFast = vel.y < -_airborneVelocityThreshold;
        bool supportedByFeet = hasGroundSample && !fallingFast;

        if (grounded || supportedByFeet)
            _groundGraceTimer = 0f;
        else if (CurrentState != LocomotionState.Airborne)
            _groundGraceTimer += dt;

        bool isTrulyAirborne = !grounded &&
            (CurrentState == LocomotionState.Airborne ||
             (_groundGraceTimer >= _groundGraceDuration && !supportedByFeet) ||
             (fallingFast && !hasGroundSample));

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

            // Begitu landing selesai/timeout, snap kaki ke tanah valid agar tidak menggantung di udara
            if (feetGrounded || _landingTimeoutTimer <= 0f)
            {
                if (validL)
                {
                    _leftPlantedPos = _leftSample.point;
                    _leftPlantedRot = _leftSample.rotation;
                }
                if (validR)
                {
                    _rightPlantedPos = _rightSample.point;
                    _rightPlantedRot = _rightSample.rotation;
                }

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
            if (wantsIdle) _walkExitTimer += dt;
            else _walkExitTimer = 0f;

            if (_walkExitTimer >= _walkExitDelay)
            {
                targetState = LocomotionState.Idle;
                _walkExitTimer = 0f;
            }
        }
        else
        {
            if (wantsWalk) _walkEnterTimer += dt;
            else _walkEnterTimer = 0f;

            if (_walkEnterTimer >= _walkEnterDelay)
            {
                targetState = LocomotionState.Walking;
                _walkEnterTimer = 0f;
            }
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
            case LocomotionState.Idle:
                ProcessIdleState(dt);
                break;
            case LocomotionState.Walking:
                ProcessWalkingState(dt);
                break;
            case LocomotionState.Airborne:
                ProcessAirborneState(dt);
                break;
            case LocomotionState.Landing:
                ProcessLandingState(dt);
                break;
        }
    }

    private void ProcessIdleState(float dt)
    {
        StickNonSwingFeet(dt);

        if (HasActiveSwing)
        {
            ProgressSwingStep(dt);
            return;
        }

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

        if (_stepCooldownTimer > 0f || _stepRetryTimer > 0f) return;

        Vector2 vel = GetVelocity();
        float vx = vel.x;
        float facingDir = _facingReference != null ? Mathf.Sign(_facingReference.lossyScale.x) : 1f;

        // Arah langkah: intent input utama, fallback velocity, lalu facing.
        float moveDir = _tickMoveInputDir;
        if (Mathf.Abs(moveDir) < 0.01f)
        {
            if (Mathf.Abs(vx) > _momentumStepSpeed) moveDir = Mathf.Sign(vx);
            else if (Mathf.Abs(vx) > 0.02f) moveDir = Mathf.Sign(vx);
            else moveDir = facingDir;
        }

        float slopeFactor = Mathf.Lerp(1f, 1f - _slopeStrideScale, GetAverageSlope() / Mathf.Max(1f, _maxSlopeAngle));
        float dynamicStride = (_baseStepDistance + (Mathf.Abs(vx) * _speedStrideMultiplier)) * slopeFactor;

        // Sedikit perpendek langkah jika berjalan mundur
        if (moveDir != facingDir) dynamicStride *= 0.80f;

        float leadSpeed = Mathf.Clamp(Mathf.Abs(vx) * _stepPredictionLead, 0f, 0.12f);
        float bodyX = transform.position.x;
        float triggerDistance = dynamicStride * _stepTriggerRatio;

        bool leftCandidate = false;
        bool rightCandidate = false;
        float leftLag = 0f;
        float rightLag = 0f;

        if (_leftFootState == FootState.Planted)
        {
            float sideOffset = _leftHome != null
                ? _leftHome.position.x - bodyX
                : -_stanceWidth * 0.5f;
            float targetX = bodyX + sideOffset + moveDir * (dynamicStride + leadSpeed);
            leftLag = (targetX - _leftPlantedPos.x) * moveDir;
            leftCandidate = leftLag > triggerDistance;
        }

        if (_rightFootState == FootState.Planted)
        {
            float sideOffset = _rightHome != null
                ? _rightHome.position.x - bodyX
                : _stanceWidth * 0.5f;
            float targetX = bodyX + sideOffset + moveDir * (dynamicStride + leadSpeed);
            rightLag = (targetX - _rightPlantedPos.x) * moveDir;
            rightCandidate = rightLag > triggerDistance;
        }

        if (!leftCandidate && !rightCandidate) return;

        bool chooseLeft;
        if (leftCandidate && rightCandidate)
        {
            // Tie-breaker: alternasi kaki, selain itu pilih lag terbesar (paling tertinggal).
            if (Mathf.Abs(leftLag - rightLag) < 0.01f)
                chooseLeft = !_lastSteppedLeft;
            else
                chooseLeft = leftLag > rightLag;
        }
        else
        {
            chooseLeft = leftCandidate;
        }

        TriggerStep(chooseLeft, moveDir, dynamicStride);
    }

    private bool TriggerStep(bool isLeft, float moveDir, float stride)
    {
        if (_stepRetryTimer > 0f) return false;

        Vector3 bodyPos = transform.position;
        float vx = GetVelocity().x;

        Transform home = isLeft ? _leftHome : _rightHome;
        float sideOffset = home != null
            ? home.position.x - bodyPos.x
            : (isLeft ? -1f : 1f) * (_stanceWidth * 0.5f);

        // Batasi lead prediksi agar tidak melempar kaki terlalu jauh keluar jangkauan paha saat mundur
        float leadSpeed = Mathf.Clamp(Mathf.Abs(vx) * _stepPredictionLead, 0f, 0.12f);
        float predictedX = bodyPos.x + sideOffset + (moveDir * (stride + leadSpeed));

        Vector2 rayOrigin = new Vector2(predictedX, bodyPos.y + 1.2f);
        bool validTreadFound = false;
        Vector3 landingPos = Vector3.zero;
        Quaternion landingRot = Quaternion.identity;

        if (TryRaycastClosest(rayOrigin, Vector2.down, _raycastDistance + 1.2f, out RaycastHit2D hit))
        {
            float slopeAngle = Vector2.Angle(hit.normal, Vector2.up);

            if (slopeAngle <= _maxSlopeAngle)
            {
                landingPos = (Vector3)hit.point + (Vector3)(hit.normal * _footYOffset);
                landingPos.z = bodyPos.z;
                landingRot = CalculateFootRotation(hit.normal);
                validTreadFound = true;
            }
            else
            {
                // Stair handling: probe tread di balik riser.
                Vector2 probeOrigin = new Vector2(predictedX + (moveDir * _stairTreadProbeDistance), bodyPos.y + 1.5f);
                if (TryRaycastClosest(probeOrigin, Vector2.down, _raycastDistance + 1.5f, out RaycastHit2D hitTread) &&
                    Vector2.Angle(hitTread.normal, Vector2.up) <= _maxSlopeAngle)
                {
                    landingPos = (Vector3)hitTread.point + (Vector3)(hitTread.normal * _footYOffset);
                    landingPos.z = bodyPos.z;
                    landingRot = CalculateFootRotation(hitTread.normal);
                    validTreadFound = true;
                }
            }
        }

        if (!validTreadFound)
        {
            _stepRetryTimer = _stepRetryCooldown;
            return false;
        }

        Transform hip = isLeft ? _leftHip : _rightHip;
        landingPos = ClampHyperextensionSmart(landingPos, hip);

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

        _stepProgress = 0f;
        return true;
    }

    private void ProgressSwingStep(float dt)
    {
        if (!HasActiveSwing) return;

        _stepProgress += dt * _stepSpeed;
        float t = Mathf.Clamp01(_stepProgress);

        bool isLeft = _leftFootState == FootState.Swing;
        Vector3 start = isLeft ? _leftSwingStart : _rightSwingStart;
        Vector3 target = isLeft ? _leftSwingTarget : _rightSwingTarget;
        Quaternion startRot = isLeft ? _leftSwingStartRot : _rightSwingStartRot;
        Quaternion targetRot = isLeft ? _leftTargetRot : _rightTargetRot;

        float elevationDelta = target.y - start.y;
        float currentStepHeight = _stepHeight;
        if (elevationDelta > 0.06f)
            currentStepHeight += Mathf.Clamp(elevationDelta * 0.5f, 0f, 0.22f);

        // Quadratic Bezier: kontrol di tengah + 2*tinggi agar apex diagonal berada setinggi stepHeight.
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
            }
            else
            {
                _rightPlantedPos = _rightSwingTarget;
                _rightPlantedRot = _rightTargetRot;
                _lastSteppedLeft = false;
                _rightFootState = FootState.Planted;
            }

            Vector3 landedPos = isLeft ? _leftPlantedPos : _rightPlantedPos;
            if (_enableFootstepEvents)
                OnFootstep?.Invoke(isLeft ? FootSide.Left : FootSide.Right, landedPos);

            _stepCooldownTimer = _stepCooldown;
            _stepProgress = 0f;
        }
    }

    private static float EaseOutCubic(float t)
    {
        float oneMinusT = 1f - t;
        return 1f - (oneMinusT * oneMinusT * oneMinusT);
    }

    private static Vector3 EvaluateQuadraticBezier(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        float oneMinusT = 1f - t;
        return (oneMinusT * oneMinusT) * a
             + (2f * oneMinusT * t) * b
             + (t * t) * c;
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

    // Planted foot sticking: kunci X world, proyeksi Y/rotasi ke ground di X tersebut (Plan 8.3).
    private void StickNonSwingFeet(float dt)
    {
        if (_leftFootState != FootState.Swing)
            UpdatePlantedFoot(true, dt);
        if (_rightFootState != FootState.Swing)
            UpdatePlantedFoot(false, dt);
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
            if (!release && hip != null &&
                Vector3.Distance(stickSample.point, hip.position) > _maxLegReach * _plantedReleaseReachMargin)
                release = true;

            if (!release)
            {
                // Stick: X terkunci, Y/rotasi mengikuti kontur ground.
                pos = new Vector3(pos.x, stickSample.point.y, pos.z);
                rot = Quaternion.Slerp(rot, stickSample.rotation, Mathf.Clamp01(_footAlignSpeed * dt));

                if (isLeft)
                {
                    _leftPlantedPos = pos;
                    _leftPlantedRot = rot;
                }
                else
                {
                    _rightPlantedPos = pos;
                    _rightPlantedRot = rot;
                }
                return;
            }

            state = FootState.NeedsReplant;
        }

        // NeedsReplant: replant ke ground valid terdekat (home sample) atau fallback ke home,
        // dan jangan dihitung sebagai support valid sampai ground valid ditemukan.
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

        if (isLeft)
        {
            _leftPlantedPos = pos;
            _leftPlantedRot = rot;
            _leftFootState = state;
        }
        else
        {
            _rightPlantedPos = pos;
            _rightPlantedRot = rot;
            _rightFootState = state;
        }
    }

    private Vector3 CalculateIdealStancePos(bool isLeft)
    {
        FootGroundSample sample = isLeft ? _leftSample : _rightSample;
        if (sample.valid) return sample.point;

        Transform home = isLeft ? _leftHome : _rightHome;
        return home != null ? home.position : transform.position;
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

    private Quaternion CalculateFootRotation(Vector2 normal)
    {
        if (normal.y > 0.3f)
        {
            float angle = Mathf.Atan2(normal.y, normal.x) * Mathf.Rad2Deg - 90f;
            return Quaternion.Euler(0f, 0f, Mathf.Clamp(angle, -_maxSlopeAngle, _maxSlopeAngle));
        }
        return Quaternion.identity;
    }

    private Vector3 ClampHyperextensionSmart(Vector3 targetPos, Transform hip)
    {
        if (hip == null) return targetPos;

        Vector3 hipToTarget = targetPos - hip.position;
        float dist = hipToTarget.magnitude;
        float allowedReach = _maxLegReach * 1.15f;

        if (dist <= allowedReach || dist <= 0.001f)
            return targetPos;

        Vector3 clampedDir = hipToTarget / dist;
        float clampedX = hip.position.x + (clampedDir.x * allowedReach);

        Vector2 reRayOrigin = new Vector2(clampedX, hip.position.y + 0.5f);
        if (TryRaycastClosest(reRayOrigin, Vector2.down, _raycastDistance + 1f, out RaycastHit2D reHit) &&
            Vector2.Angle(reHit.normal, Vector2.up) <= _maxSlopeAngle)
        {
            Vector3 rePoint = (Vector3)reHit.point + (Vector3)(reHit.normal * _footYOffset);
            Vector3 reValidatedPos = new Vector3(clampedX, rePoint.y, targetPos.z);

            if ((reValidatedPos - hip.position).magnitude <= allowedReach * 1.08f)
                return reValidatedPos;
        }

        return targetPos;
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
