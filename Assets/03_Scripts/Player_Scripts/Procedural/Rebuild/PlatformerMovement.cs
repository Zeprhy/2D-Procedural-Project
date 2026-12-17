using UnityEngine;

[RequireComponent(typeof(Rigidbody2D))]
public class PlatformerMovement : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Player_Input _playerInput;
    [SerializeField] private Rigidbody2D _rigidbody;

    [Header("Pergerakan Horizontal")]
    [SerializeField] private float _speed = 6f;
    [SerializeField] private float _acceleration = 40f;
    [SerializeField] private float _deceleration = 30f;

    [Header("Juicy Effect: Micro-Recoil")]
    [Tooltip("Kecepatan meluruh recoil (semakin tinggi, recoil semakin cepat berhenti)")]
    [SerializeField] private float _recoilDecayRate = 25f;
    private float _recoilVelocityX;

    [Header("Lompatan & Gravitasi")]
    [SerializeField] private float _jumpForce = 12f;
    [SerializeField] private float _fallMultiplier = 3f;
    [SerializeField] private float _lowJumpMultiplier = 2f;

    [Header("Deteksi Lantai (Ground Check)")]
    [SerializeField] private Transform _groundCheckPoint;
    [SerializeField] private float _groundCheckRadius = 0.2f;
    [SerializeField] private LayerMask _groundLayer;
    [Tooltip("Grace time sebelum dianggap lepas tanah (anti-flicker di tepi anak tangga)")]
    [SerializeField] private float _groundGraceTime = 0.08f;
    [Tooltip("Kecepatan jatuh yang langsung membatalkan grace time")]
    [SerializeField] private float _groundGraceFallSpeed = 2.5f;

    [Header("Sistem Panjat Tangga 2D")]
    [SerializeField] private float _stepHeight = 0.5f;
    [SerializeField] private float _stepSearchDist = 0.45f;
    [SerializeField] private float _maxSlopeAngle = 45f;
    [Tooltip("Sudut minimum normal permukaan untuk dianggap RISER tangga (normal riser ~90, lereng <45)")]
    [SerializeField] private float _stairFaceMinAngle = 80f;
    [Tooltip("Kecepatan naik halus saat menapaki anak tangga (m/s)")]
    [SerializeField] private float _stepClimbSpeed = 4.5f;
    [Tooltip("Jarak probe ke depan dari riser untuk mencari tinggi tread")]
    [SerializeField] private float _treadProbeForward = 0.12f;

    [Header("Sinkronisasi Animasi Prosedural")]
    [Tooltip("Ambang kecepatan untuk menganggap karakter masih bergerak walau input lepas")]
    [SerializeField] private float _stopVelocityThreshold = 0.15f;
    [Tooltip("Akselerasi saat berbalik arah (velocity & input berlawanan)")]
    [SerializeField] private float _reversalAcceleration = 15f;

    public Rigidbody2D PlayerRigidbody { get => _rigidbody; set => _rigidbody = value; }
    public float Speed { get => _speed; set => _speed = value; }
    public bool Freeze { get; set; }
    public bool IsGrounded => _isGrounded;
    public bool IsMoving => Mathf.Abs(_playerInput.InputX) > 0.1f;
    public bool IsMovingOrSliding => IsMoving || Mathf.Abs(_rigidbody.linearVelocity.x) > _stopVelocityThreshold;

    /// <summary>Arah input horizontal: -1, 0, atau 1. Dipakai agar langkah mundur tidak memakai sign velocity yang masih tertinggal.</summary>
    public float MoveInputDirection
    {
        get
        {
            if (_playerInput == null) return 0f;
            float x = _playerInput.InputX;
            return Mathf.Abs(x) > 0.1f ? Mathf.Sign(x) : 0f;
        }
    }

    private bool _isGrounded;
    private bool _isClimbing;
    private float _groundGraceTimer;
    private float _climbRemaining;

    // Input cache (Update -> FixedUpdate) agar tidak frame-drop / inkonsisten.
    private bool _jumpHeld;
    private bool _jumpPressed;

    // Ground contact snapshot (fisika). Dibaca consumer sebagai state tick fisika terakhir.
    private Vector2 _groundNormal = Vector2.up;
    private float _groundSlopeAngle;
    private bool _isOnWalkableSlope;
    private bool _hasGroundContact;

    // Pre-allocated physics query buffers (NonAlloc / konsistensi).
    private ContactFilter2D _groundContactFilter;
    private readonly Collider2D[] _groundOverlapHits = new Collider2D[6];
    private readonly RaycastHit2D[] _groundRayHits = new RaycastHit2D[6];
    private readonly RaycastHit2D[] _stairRayHits = new RaycastHit2D[4];

    // ===== TEMP DIAGNOSTIC FASE 4 — HAPUS SETELAH DIAGNOSIS =====
    private bool _diagSnapshotInit;
    private bool _diagPrevGrounded;
    private bool _diagPrevHasGroundContact;
    private bool _diagPrevIsClimbing;
    private bool _diagPrevGraceActive;
    private bool _diagPrevOnWalkableSlope;

    private int _diagOverlapCount;
    private string _diagOverlapColliderName = "none";
    private int _diagOverlapColliderLayer = -1;

    private float _diagLastFailTime = -999f;
    private int _diagLastFailReason = -1;
    // ===========================================================

    // ===== TEMP DIAGNOSTIC FASE 4 STAGE 1B — TRANSITION LOGS (HAPUS SETELAH DIAGNOSIS) =====
    private bool _diagClimbTracking;
    private bool _diagAwaitingFirstContact;
    private bool _diagSkipNextContactCheck;
    private int _diagClimbAppliedTicks;
    private Vector2 _diagClimbStartBodyPos;
    private Vector2 _diagClimbStartTransformPos;
    private Vector2 _diagClimbStartVelocity;
    private Vector2 _diagClimbStartRbVelocity;
    private float _diagClimbStartRemaining;
    private float _diagClimbStartRise;
    private bool _diagClimbStartTreadFound;
    private Vector2 _diagClimbStartTreadPoint;
    private bool _diagClimbStartLowerHit;
    private Vector2 _diagClimbStartLowerPoint;
    private Vector2 _diagClimbStartLowerNormal;
    private bool _diagClimbStartUpperHit;
    private Vector2 _diagClimbStartUpperPoint;
    private float _diagLastTreadY = float.NaN;
    private float _diagLastRise;
    private float _diagLastRiserX = float.NaN;
    private float _diagLastRiserY = float.NaN;

    private int _diagBlockedConsecutiveTicks;
    private float _diagLastBlockedLogFixedTime = -999f;
    // =======================================================================================

    private void Start()
    {
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
        _rigidbody.freezeRotation = true;
        ConfigureGroundFilter();
        UpdateGroundedState();
    }

    private void Update()
    {
        // Cache input di Update (Plan 8.1/8.2): eksekusi di FixedUpdate.
        _jumpHeld = Input.GetButton("Jump");
        if (Freeze)
        {
            _jumpPressed = false;
            return;
        }

        if (Input.GetButtonDown("Jump"))
            _jumpPressed = true;
    }

    private void FixedUpdate()
    {
        if (Freeze)
        {
            _jumpPressed = false;
            return;
        }

        float dt = Time.fixedDeltaTime;
        Vector2 velocity = _rigidbody.linearVelocity;

        bool jumpHeld = _jumpHeld;
        bool jumpPressed = _jumpPressed;
        _jumpPressed = false;

        _recoilVelocityX = Mathf.MoveTowards(_recoilVelocityX, 0f, _recoilDecayRate * dt);

        float speedMultiplier = _isClimbing ? 0.6f : 1.0f;
        float targetSpeed = _playerInput != null ? _playerInput.InputX * (_speed * speedMultiplier) : 0f;
        float speedDiff = targetSpeed - velocity.x;

        bool reversing = Mathf.Abs(targetSpeed) > 0.01f
            && Mathf.Abs(velocity.x) > 0.01f
            && Mathf.Sign(targetSpeed) != Mathf.Sign(velocity.x);

        float accelRate;
        if (Mathf.Abs(targetSpeed) <= 0.01f) accelRate = _deceleration;
        else if (reversing) accelRate = _reversalAcceleration;
        else accelRate = _acceleration;

        float movement = speedDiff * accelRate * dt;
        float finalVelX = velocity.x + movement + _recoilVelocityX;
        velocity = new Vector2(finalVelX, velocity.y);

        UpdateGroundedState();
        // DiagLogGroundSnapshot("pre"); //Temp
        bool groundedForControl = _isGrounded;

        if (IsMoving && groundedForControl)
            HandleStepClimb(velocity);
        else
        {
            // // TEMP DIAGNOSTIC
            // if (_isClimbing)
            // {
            //     Debug.Log($"[StairDiagnostic] CLIMB_CANCEL reason={(IsMoving ? "not_grounded" : "no_move_input")} " +
            //             $"frame={Time.frameCount} fixedT={Time.fixedTime:F3} isMoving={IsMoving} isGrounded={_isGrounded} " +
            //             $"hasContact={_hasGroundContact} graceTimer={_groundGraceTimer:F3} " +
            //             $"climbRemaining={_climbRemaining:F3} bodyPos={_rigidbody.position} rbVel={_rigidbody.linearVelocity}");
            // }
            // TEMP DIAGNOSTIC STAGE 1B: cancellation of an ACTIVE climb by control gate
            if (_isClimbing)
                DiagLogClimbCancel(IsMoving ? "not_grounded" : "no_move_input", velocity);
            CancelStepClimb();
        }

        ApplyStepClimb(ref velocity);

        bool didJump = false;
        if (jumpPressed && groundedForControl && !_isClimbing)
        {
            velocity = new Vector2(velocity.x, _jumpForce);
            didJump = true;
            _isGrounded = false;
            _hasGroundContact = false;
            _isOnWalkableSlope = false;
            _groundGraceTimer = 0f;
        }

        bool canProjectOnSlope = !didJump
                                 && !_isClimbing
                                 && groundedForControl
                                 && _isOnWalkableSlope
                                 && !IsEffectivelyAirborneForProjection(velocity);

        if (canProjectOnSlope)
        {
            Vector2 tangent = GetOrientedSlopeTangent(targetSpeed, velocity.x);
            float signedSpeed = Vector2.Dot(velocity, tangent);
            velocity = tangent * signedSpeed;

            if (velocity.y < 0f && Mathf.Abs(targetSpeed) <= 0.01f)
                velocity.y = 0f;
        }
        else
        {
            if (velocity.y < 0f)
            {
                velocity += Vector2.up * (Physics2D.gravity.y * (_fallMultiplier - 1) * dt);
            }
            else if (velocity.y > 0f && !jumpHeld)
            {
                velocity += Vector2.up * (Physics2D.gravity.y * (_lowJumpMultiplier - 1) * dt);
            }
        }

        _rigidbody.linearVelocity = velocity;

        UpdateGroundedState();
        // DiagLogGroundSnapshot("post");
    }

    public void ApplyMicroRecoil(float recoilForce, float hitDirectionX) => _recoilVelocityX = -hitDirectionX * recoilForce;

    private void ConfigureGroundFilter()
    {
        _groundContactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        _groundContactFilter.SetLayerMask(_groundLayer);
    }

    private void UpdateGroundedState()
    {
        // TEMP DIAGNOSTIC STAGE 1B: consume skip flag for the same-tick post-assign call after climb completion
        bool diagSkipContactThisCall = _diagSkipNextContactCheck;
        _diagSkipNextContactCheck = false;

        _diagOverlapCount = 0;
        _diagOverlapColliderName = "none";
        _diagOverlapColliderLayer = -1;

        Vector2 checkPoint = Vector2.zero;
        bool hasCheckPoint = _groundCheckPoint != null;
        if (hasCheckPoint)
        {
            // Dasar query memakai posisi physics Rigidbody2D. Jika Interpolate aktif,
            // Transform bisa berada di posisi antar-step dan membuat overlap flicker.
            Vector2 bodyPos = _rigidbody != null
                ? _rigidbody.position
                : (Vector2)transform.position;
            checkPoint = bodyPos + (Vector2)(_groundCheckPoint.position - transform.position);
        }

        bool detected = false;
        bool hasGroundNormal = false;
        Vector2 groundNormal = Vector2.up;

        if (hasCheckPoint)
        {
            int overlapCount = Physics2D.OverlapCircle(checkPoint, _groundCheckRadius, _groundContactFilter, _groundOverlapHits);
            detected = overlapCount > 0;

            // TEMP DIAGNOSTIC
            _diagOverlapCount = overlapCount;
            if (overlapCount > 0 && _groundOverlapHits[0] != null)
            {
                _diagOverlapColliderName = _groundOverlapHits[0].name;
                _diagOverlapColliderLayer = _groundOverlapHits[0].gameObject.layer;
            }

            // Probe normal (raycast pendek ke bawah) untuk slope projection / snapshot kontak.
            Vector2 rayOrigin = checkPoint + Vector2.up * 0.15f;
            float rayDistance = _groundCheckRadius + 0.35f;
            int hitCount = Physics2D.Raycast(rayOrigin, Vector2.down, _groundContactFilter, _groundRayHits, rayDistance);
            float bestDistance = float.PositiveInfinity;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit2D hit = _groundRayHits[i];
                if (hit.collider == null) continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    groundNormal = hit.normal;
                    hasGroundNormal = true;
                }
            }

            // Fallback: overlap mendeteksi kontak tapi raycast miss (tepi/geometry aneh).
            if (!hasGroundNormal && detected)
            {
                groundNormal = Vector2.up;
                hasGroundNormal = true;
            }
        }

        _hasGroundContact = detected;

        // TEMP DIAGNOSTIC STAGE 1B: first physical contact after a climb completion (transition-based)
        if (detected && _diagAwaitingFirstContact && !diagSkipContactThisCall)
        {
            _diagAwaitingFirstContact = false;
            Vector2 diagBodyPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
            Vector2 diagRbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
            float diagLastTread = float.IsNaN(_diagLastTreadY) ? -999f : _diagLastTreadY;
            int diagOverlapLayer = _diagOverlapColliderLayer;
            Debug.Log($"[StairDiag] FIRST_CONTACT frame={Time.frameCount} fixedT={Time.fixedTime:F3} " +
                      $"rootPos={diagBodyPos} transformPos={(Vector2)transform.position} rbVel={diagRbVel} " +
                      $"groundCheckPos={checkPoint} overlapCount={_diagOverlapCount} overlapCollider={_diagOverlapColliderName} overlapLayer={diagOverlapLayer} " +
                      $"_hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} graceTimer={_groundGraceTimer:F3} " +
                      $"lastTreadY={diagLastTread:F4} lastRise={_diagLastRise:F4} lastRiser=({_diagLastRiserX:F4},{_diagLastRiserY:F4}) " +
                      $"riserGapX={(_diagLastRiserX - diagBodyPos.x):F4} " +
                      $"climbTicks={_diagClimbAppliedTicks} climbStartPos={_diagClimbStartBodyPos} climbLift={diagBodyPos.y - _diagClimbStartBodyPos.y:F4} " +
                      $"{DiagCapsuleInfo()} {DiagCapsuleVsTread()}");
        }

        if (hasGroundNormal)
            _groundNormal = groundNormal;
        else if (!detected)
            _groundNormal = Vector2.up;

        _groundSlopeAngle = hasGroundNormal ? Vector2.Angle(_groundNormal, Vector2.up) : 0f;
        _isOnWalkableSlope = hasGroundNormal && _groundSlopeAngle <= _maxSlopeAngle && _groundSlopeAngle > 0.01f;

        if (detected || _isClimbing)
        {
            _isGrounded = true;
            _groundGraceTimer = 0f;
            return;
        }

        // Jatuh nyata membatalkan grace time agar lompat tidak terasa "lengket".
        if (_rigidbody != null && _rigidbody.linearVelocity.y < -_groundGraceFallSpeed)
        {
            _isGrounded = false;
            _groundGraceTimer = 0f;
            return;
        }

        _groundGraceTimer += Time.fixedDeltaTime;
        if (_groundGraceTimer >= _groundGraceTime)
        {
            _isGrounded = false;
            _isOnWalkableSlope = false;
        }
    }

    private void HandleStepClimb(Vector2 currentVelocity)
    {
        // Climb yang sedang berjalan diselesaikan oleh ApplyStepClimb.
        if (_isClimbing) return;

        if (_groundCheckPoint == null || _rigidbody == null) return;

        float direction = _playerInput != null ? _playerInput.InputX : 0f;
        if (Mathf.Abs(direction) < 0.01f)
        {
            CancelStepClimb();
            return;
        }
        direction = Mathf.Sign(direction);

        Vector2 bodyPos = _rigidbody.position;
        Vector2 groundCheckOffset = (Vector2)(_groundCheckPoint.position - transform.position);
        Vector2 groundCheckPos = bodyPos + groundCheckOffset;

        Vector2 originLower = new Vector2(bodyPos.x + (direction * 0.15f), groundCheckPos.y + 0.08f);
        Vector2 originUpper = new Vector2(bodyPos.x + (direction * 0.15f), groundCheckPos.y + _stepHeight);
        Vector2 dir = Vector2.right * direction;

        bool hitLowerFound = TryGetClosestRayHit(originLower, dir, _stepSearchDist, out RaycastHit2D hitLower);
        bool hitUpperFound = TryGetClosestRayHit(originUpper, dir, _stepSearchDist, out RaycastHit2D hitUpper);

        if (!hitLowerFound || hitUpperFound)
        {
            RaycastHit2D allHit = Physics2D.Raycast(originLower, dir, _stepSearchDist);
            bool allFound = allHit.collider != null;

            // TEMP DIAGNOSTIC STAGE 1B: blocked detection (consecutive-tick threshold + rate-limited)
            float diagActualVx = _rigidbody != null ? _rigidbody.linearVelocity.x : 0f;
            float diagDesiredVx = currentVelocity.x;
            bool diagBlockedNow = _hasGroundContact && Mathf.Abs(diagActualVx) < 0.2f && Mathf.Abs(diagDesiredVx) > 0.5f;
            _diagBlockedConsecutiveTicks = diagBlockedNow ? _diagBlockedConsecutiveTicks + 1 : 0;
            bool diagAllHitIsNonGround = allFound && ((_groundLayer.value & (1 << allHit.collider.gameObject.layer)) == 0);
            if (_diagBlockedConsecutiveTicks >= 3 && !diagAllHitIsNonGround &&
                (Time.fixedTime - _diagLastBlockedLogFixedTime) >= 0.25f)
            {
                _diagLastBlockedLogFixedTime = Time.fixedTime;
                string diagBlockedReason = !hitLowerFound ? "lower_miss" : "upper_hit";
                string diagLowerPoint = hitLowerFound ? hitLower.point.ToString() : "none";
                string diagLowerNormal = hitLowerFound ? hitLower.normal.ToString() : "none";
                string diagLowerCollider = (hitLowerFound && hitLower.collider != null) ? hitLower.collider.name : "none";
                string diagUpperPoint = hitUpperFound ? hitUpper.point.ToString() : "none";
                string diagUpperCollider = (hitUpperFound && hitUpper.collider != null) ? hitUpper.collider.name : "none";
                string diagAllCollider = allFound ? allHit.collider.name : "none";
                string diagAllPoint = allFound ? allHit.point.ToString() : "none";
                string diagAllNormal = allFound ? allHit.normal.ToString() : "none";
                int diagAllLayer = allFound ? allHit.collider.gameObject.layer : -1;
                Vector2 diagRbPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
                Vector2 diagRbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
                float diagLastTread = float.IsNaN(_diagLastTreadY) ? -999f : _diagLastTreadY;
                Debug.Log($"[StairDiag] CLIMB_BLOCKED frame={Time.frameCount} fixedT={Time.fixedTime:F3} reason={diagBlockedReason} " +
                          $"consecutiveBlockedTicks={_diagBlockedConsecutiveTicks} dir={direction} rootPos={diagRbPos} transformPos={(Vector2)transform.position} " +
                          $"groundCheckPos={groundCheckPos} originLower={originLower} originUpper={originUpper} lowerOriginRelGroundCheckY={(originLower.y - groundCheckPos.y):F3} " +
                          $"hitLower={hitLowerFound} lowerPoint={diagLowerPoint} lowerNormal={diagLowerNormal} lowerCollider={diagLowerCollider} " +
                          $"hitUpper={hitUpperFound} upperPoint={diagUpperPoint} upperCollider={diagUpperCollider} " +
                          $"allHit={allFound} allCollider={diagAllCollider} allLayer={diagAllLayer} allPoint={diagAllPoint} allNormal={diagAllNormal} " +
                          $"actualVx={diagActualVx:F3} desiredVx={diagDesiredVx:F3} currentVel={currentVelocity} rbVel={diagRbVel} " +
                          $"_hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} graceTimer={_groundGraceTimer:F3} " +
                          $"overlapCollider={_diagOverlapColliderName} lastTreadY={diagLastTread:F4} lastRise={_diagLastRise:F4} " +
                          $"{DiagCapsuleInfo()} {DiagCapsuleVsTread()}");
            }

            CancelStepClimb();
            return;
        }

        float faceAngle = Vector2.Angle(hitLower.normal, Vector2.up);
        if (faceAngle < _stairFaceMinAngle)
        {
            // TEMP DIAGNOSTIC STAGE 1B: blocked detection for non-riser face (threshold + rate-limited)
            float diagActualVx = _rigidbody != null ? _rigidbody.linearVelocity.x : 0f;
            float diagDesiredVx = currentVelocity.x;
            bool diagBlockedNow = _hasGroundContact && Mathf.Abs(diagActualVx) < 0.2f && Mathf.Abs(diagDesiredVx) > 0.5f;
            _diagBlockedConsecutiveTicks = diagBlockedNow ? _diagBlockedConsecutiveTicks + 1 : 0;
            if (_diagBlockedConsecutiveTicks >= 3 &&
                (Time.fixedTime - _diagLastBlockedLogFixedTime) >= 0.25f)
            {
                _diagLastBlockedLogFixedTime = Time.fixedTime;
                string diagLowerPoint = hitLower.point.ToString();
                string diagLowerNormal = hitLower.normal.ToString();
                string diagLowerCollider = hitLower.collider != null ? hitLower.collider.name : "none";
                Vector2 diagRbPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
                Vector2 diagRbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
                float diagLastTread = float.IsNaN(_diagLastTreadY) ? -999f : _diagLastTreadY;
                Debug.Log($"[StairDiag] CLIMB_BLOCKED frame={Time.frameCount} fixedT={Time.fixedTime:F3} reason=face_angle " +
                          $"faceAngle={faceAngle:F1} consecutiveBlockedTicks={_diagBlockedConsecutiveTicks} dir={direction} " +
                          $"rootPos={diagRbPos} transformPos={(Vector2)transform.position} " +
                          $"groundCheckPos={groundCheckPos} originLower={originLower} originUpper={originUpper} " +
                          $"hitLower=True lowerPoint={diagLowerPoint} lowerNormal={diagLowerNormal} lowerCollider={diagLowerCollider} " +
                          $"hitUpper=False upperPoint=none upperCollider=none " +
                          $"actualVx={diagActualVx:F3} desiredVx={diagDesiredVx:F3} currentVel={currentVelocity} rbVel={diagRbVel} " +
                          $"_hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} graceTimer={_groundGraceTimer:F3} " +
                          $"overlapCollider={_diagOverlapColliderName} lastTreadY={diagLastTread:F4} lastRise={_diagLastRise:F4} " +
                          $"{DiagCapsuleInfo()} {DiagCapsuleVsTread()}");
            }

            CancelStepClimb();
            return;
        }

        // Cari tinggi tread di balik riser agar badan naik tepat setinggi anak tangga.
        float probeX = hitLower.point.x + direction * _treadProbeForward;
        Vector2 treadOrigin = new Vector2(probeX, hitLower.point.y + _stepHeight + 0.1f);
        bool treadFound = TryGetClosestRayHit(treadOrigin, Vector2.down, _stepHeight + 0.4f, out RaycastHit2D treadHit);

        float treadY = treadFound && treadHit.normal.y > 0.5f
            ? treadHit.point.y
            : groundCheckPos.y + 0.1f;

        float rise = treadY - groundCheckPos.y;
        _climbRemaining = Mathf.Max(0f, rise + 0.02f);
        _isClimbing = _climbRemaining > 0.01f;

        // TEMP DIAGNOSTIC STAGE 1B: climb start (transition-based, once per climb)
        if (_isClimbing)
        {
            _diagClimbTracking = true;
            _diagAwaitingFirstContact = false;
            _diagSkipNextContactCheck = false;
            _diagClimbAppliedTicks = 0;
            _diagBlockedConsecutiveTicks = 0;
            _diagClimbStartBodyPos = bodyPos;
            _diagClimbStartTransformPos = transform.position;
            _diagClimbStartVelocity = currentVelocity;
            _diagClimbStartRbVelocity = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
            _diagClimbStartRemaining = _climbRemaining;
            _diagClimbStartRise = rise;
            _diagClimbStartTreadFound = treadFound;
            _diagClimbStartTreadPoint = treadFound ? treadHit.point : new Vector2(0f, treadY);
            _diagClimbStartLowerHit = hitLowerFound;
            _diagClimbStartLowerPoint = hitLowerFound ? hitLower.point : Vector2.zero;
            _diagClimbStartLowerNormal = hitLowerFound ? hitLower.normal : Vector2.zero;
            _diagClimbStartUpperHit = hitUpperFound;
            _diagClimbStartUpperPoint = hitUpperFound ? hitUpper.point : Vector2.zero;
            _diagLastTreadY = treadY;
            _diagLastRise = rise;
            _diagLastRiserX = hitLowerFound ? hitLower.point.x : float.NaN;
            _diagLastRiserY = hitLowerFound ? hitLower.point.y : float.NaN;

            string diagLowerPoint = hitLowerFound ? hitLower.point.ToString() : "none";
            string diagLowerNormal = hitLowerFound ? hitLower.normal.ToString() : "none";
            string diagLowerCollider = (hitLowerFound && hitLower.collider != null) ? hitLower.collider.name : "none";
            string diagUpperPoint = hitUpperFound ? hitUpper.point.ToString() : "none";
            string diagUpperCollider = (hitUpperFound && hitUpper.collider != null) ? hitUpper.collider.name : "none";
            string diagTreadPoint = treadFound ? treadHit.point.ToString() : "none";
            string diagTreadNormal = treadFound ? treadHit.normal.ToString() : "none";
            float diagTreadNormalY = treadFound ? treadHit.normal.y : float.NaN;
            float diagRiserGap = hitLowerFound ? (hitLower.point.x - bodyPos.x) : float.NaN;
            Debug.Log($"[StairDiag] CLIMB_START frame={Time.frameCount} fixedT={Time.fixedTime:F3} " +
                      $"rootPos={bodyPos} transformPos={(Vector2)transform.position} groundCheckPos={groundCheckPos} " +
                      $"originLower={originLower} originUpper={originUpper} dir={direction} " +
                      $"hitLower={hitLowerFound} lowerPoint={diagLowerPoint} lowerNormal={diagLowerNormal} lowerCollider={diagLowerCollider} " +
                      $"hitUpper={hitUpperFound} upperPoint={diagUpperPoint} upperCollider={diagUpperCollider} " +
                      $"treadFound={treadFound} treadPoint={diagTreadPoint} treadNormal={diagTreadNormal} treadNormalY={diagTreadNormalY:F3} treadY={treadY:F4} " +
                      $"rise={rise:F4} climbRemaining={_climbRemaining:F4} faceAngle={faceAngle:F1} riserGap={diagRiserGap:F4} " +
                      $"_hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} graceTimer={_groundGraceTimer:F3} " +
                      $"currentVel={currentVelocity} rbVel={_diagClimbStartRbVelocity} {DiagCapsuleInfo()}");
        }

        // Hindari memicu climb saat sedang airborne naik cepat (jump context).
        if (_isClimbing && currentVelocity.y > 0.1f && !_hasGroundContact)
        {
            Debug.Log("[StairDiagnostic] CLIMB_CANCEL reason=rising_no_contact ..."); // TEMP
            DiagLogClimbCancel("rising_no_contact", currentVelocity); // TEMP DIAGNOSTIC STAGE 1B
            CancelStepClimb();
        }
    }

    private void ApplyStepClimb(ref Vector2 velocity)
    {
        if (!_isClimbing) return;

        float climbStep = _stepClimbSpeed * Time.fixedDeltaTime;
        _climbRemaining -= climbStep;
        _diagClimbAppliedTicks++; // TEMP DIAGNOSTIC STAGE 1B

        float climbVel = Mathf.Max(velocity.y, _stepClimbSpeed);
        velocity = new Vector2(velocity.x, climbVel);

        if (_climbRemaining <= 0f)
        {
            _isClimbing = false;
            _climbRemaining = 0f;

            float diagVelocityYBeforeClamp = velocity.y; // TEMP DIAGNOSTIC STAGE 1B
            if (_hasGroundContact)
                velocity.y = Mathf.Min(velocity.y, 0f);
            float diagVelocityYAfterClamp = velocity.y; // TEMP DIAGNOSTIC STAGE 1B

            // TEMP DIAGNOSTIC STAGE 1B: climb completion (transition-based, once per climb)
            Vector2 diagRbPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
            Vector2 diagRbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
            Vector2 diagGroundCheckPos = _groundCheckPoint != null
                ? diagRbPos + (Vector2)(_groundCheckPoint.position - transform.position)
                : diagRbPos;
            float diagLastTread = float.IsNaN(_diagLastTreadY) ? -999f : _diagLastTreadY;
            bool diagClampBranchEntered = _hasGroundContact;
            bool diagClampChangedValue = diagVelocityYAfterClamp != diagVelocityYBeforeClamp;
            Debug.Log($"[StairDiag] CLIMB_COMPLETE frame={Time.frameCount} fixedT={Time.fixedTime:F3} " +
                      $"rootPos={diagRbPos} transformPos={(Vector2)transform.position} groundCheckPos={diagGroundCheckPos} rbVel={diagRbVel} " +
                      $"_hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} graceTimer={_groundGraceTimer:F3} " +
                      $"overlapCollider={_diagOverlapColliderName} overlapLayer={_diagOverlapColliderLayer} overlapCount={_diagOverlapCount} " +
                      $"clampBranchEntered={diagClampBranchEntered} clampChangedValue={diagClampChangedValue} " +
                      $"velYBeforeClamp={diagVelocityYBeforeClamp:F4} velYAfterClamp={diagVelocityYAfterClamp:F4} finalVel={velocity} " +
                      $"climbTicks={_diagClimbAppliedTicks} climbStartPos={_diagClimbStartBodyPos} " +
                      $"climbLiftRootY={diagRbPos.y - _diagClimbStartBodyPos.y:F4} climbLiftTransformY={transform.position.y - _diagClimbStartTransformPos.y:F4} " +
                      $"climbStartRemaining={_diagClimbStartRemaining:F4} climbStartRise={_diagClimbStartRise:F4} " +
                      $"lastTreadY={diagLastTread:F4} lastRise={_diagLastRise:F4} lastRiser=({_diagLastRiserX:F4},{_diagLastRiserY:F4}) " +
                      $"riserGapX={(_diagLastRiserX - diagRbPos.x):F4} " +
                      $"climbStartVel={_diagClimbStartVelocity} climbStartRbVel={_diagClimbStartRbVelocity} " +
                      $"{DiagCapsuleInfo()} {DiagCapsuleVsTread()}");

            _diagClimbTracking = false;          // TEMP DIAGNOSTIC STAGE 1B
            _diagAwaitingFirstContact = true;    // TEMP DIAGNOSTIC STAGE 1B
            _diagSkipNextContactCheck = true;    // TEMP DIAGNOSTIC STAGE 1B
        }
    }

    // ===== TEMP DIAGNOSTIC STAGE 1B HELPERS (HAPUS SETELAH DIAGNOSIS) =====
    private CapsuleCollider2D DiagGetCapsule()
    {
        return GetComponent<CapsuleCollider2D>();
    }

    private string DiagCapsuleInfo()
    {
        CapsuleCollider2D cap = DiagGetCapsule();
        if (cap == null) return "capsule=none";
        Bounds b = cap.bounds;
        return $"capBottom={b.min.y:F4} capFront={b.max.x:F4} capTop={b.max.y:F4} capBack={b.min.x:F4} capCenter=({b.center.x:F4},{b.center.y:F4})";
    }

    private string DiagCapsuleVsTread()
    {
        CapsuleCollider2D cap = DiagGetCapsule();
        if (cap == null || float.IsNaN(_diagLastTreadY)) return "capBottomVsTread=NaN";
        return $"capBottomVsTread={(cap.bounds.min.y - _diagLastTreadY):F4}";
    }

    private void DiagLogClimbCancel(string reason, Vector2 currentVelocity)
    {
        bool diagWasTracking = _diagClimbTracking;
        _diagClimbTracking = false;
        _diagAwaitingFirstContact = false;
        _diagSkipNextContactCheck = false;
        Vector2 diagRbPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
        Vector2 diagRbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
        string diagLowerPoint = _diagClimbStartLowerHit ? _diagClimbStartLowerPoint.ToString() : "none";
        string diagLowerNormal = _diagClimbStartLowerHit ? _diagClimbStartLowerNormal.ToString() : "none";
        string diagUpperPoint = _diagClimbStartUpperHit ? _diagClimbStartUpperPoint.ToString() : "none";
        string diagTreadPoint = _diagClimbStartTreadFound ? _diagClimbStartTreadPoint.ToString() : "none";
        float diagLastTread = float.IsNaN(_diagLastTreadY) ? -999f : _diagLastTreadY;
        Debug.Log($"[StairDiag] CLIMB_CANCEL frame={Time.frameCount} fixedT={Time.fixedTime:F3} reason={reason} " +
                  $"wasTracking={diagWasTracking} rootPos={diagRbPos} transformPos={(Vector2)transform.position} " +
                  $"currentVel={currentVelocity} rbVel={diagRbVel} _hasGroundContact={_hasGroundContact} _isGrounded={_isGrounded} " +
                  $"graceTimer={_groundGraceTimer:F3} climbRemaining={_climbRemaining:F4} climbStartRemaining={_diagClimbStartRemaining:F4} " +
                  $"climbTicks={_diagClimbAppliedTicks} climbLiftRootY={diagRbPos.y - _diagClimbStartBodyPos.y:F4} " +
                  $"startLowerHit={_diagClimbStartLowerHit} startLowerPoint={diagLowerPoint} startLowerNormal={diagLowerNormal} " +
                  $"startUpperHit={_diagClimbStartUpperHit} startUpperPoint={diagUpperPoint} " +
                  $"startTreadFound={_diagClimbStartTreadFound} startTreadPoint={diagTreadPoint} " +
                  $"lastTreadY={diagLastTread:F4} lastRise={_diagLastRise:F4} overlapCollider={_diagOverlapColliderName} " +
                  $"{DiagCapsuleInfo()} {DiagCapsuleVsTread()}");
    }
    // =======================================================================

    private void CancelStepClimb()
    {
        _isClimbing = false;
        _climbRemaining = 0f;
    }

    private bool TryGetClosestRayHit(Vector2 origin, Vector2 direction, float distance, out RaycastHit2D closestHit)
    {
        int hitCount = Physics2D.Raycast(origin, direction, _groundContactFilter, _stairRayHits, distance);
        float bestDistance = float.PositiveInfinity;
        closestHit = default;
        bool found = false;

        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit2D hit = _stairRayHits[i];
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

    private Vector2 GetOrientedSlopeTangent(float targetSpeed, float currentVelX)
    {
        Vector2 tangent = new Vector2(_groundNormal.y, -_groundNormal.x);
        if (tangent.sqrMagnitude < 0.0001f)
            return Vector2.right;

        tangent.Normalize();

        float desiredDir = 0f;
        if (Mathf.Abs(targetSpeed) > 0.01f) desiredDir = Mathf.Sign(targetSpeed);
        else if (Mathf.Abs(currentVelX) > 0.01f) desiredDir = Mathf.Sign(currentVelX);

        if (Mathf.Abs(desiredDir) > 0.01f && Vector2.Dot(tangent, new Vector2(desiredDir, 0f)) < 0f)
            tangent = -tangent;

        return tangent;
    }

    private bool IsEffectivelyAirborneForProjection(Vector2 velocity)
    {
        if (!_hasGroundContact && !_isGrounded) return true;
        if (velocity.y > 0.1f && !_hasGroundContact) return true;
        return false;
    }

    private void OnDrawGizmosSelected()
    {
        if (_groundCheckPoint != null)
        {
            Gizmos.color = _isGrounded ? Color.green : Color.red;
            Gizmos.DrawWireSphere(_groundCheckPoint.position, _groundCheckRadius);
            Gizmos.color = Color.cyan;
            float dir = transform.localScale.x >= 0 ? 1f : -1f;
            Vector3 originLower = new Vector3(transform.position.x + (dir * 0.1f), _groundCheckPoint.position.y + 0.08f, 0f);
            Vector3 originUpper = new Vector3(transform.position.x + (dir * 0.1f), _groundCheckPoint.position.y + _stepHeight, 0f);
            Gizmos.DrawLine(originLower, originLower + Vector3.right * dir * _stepSearchDist);
            Gizmos.DrawLine(originUpper, originUpper + Vector3.right * dir * _stepSearchDist);
        }
    }

    // #region  Diagnose
    //     // ===== TEMP DIAGNOSTIC FASE 4 — HAPUS SETELAH DIAGNOSIS =====
    // private void DiagLogGroundSnapshot(string phase)
    // {
    //     bool graceActive = _groundGraceTimer > 0f;

    //     if (_diagSnapshotInit &&
    //         _diagPrevGrounded == _isGrounded &&
    //         _diagPrevHasGroundContact == _hasGroundContact &&
    //         _diagPrevIsClimbing == _isClimbing &&
    //         _diagPrevGraceActive == graceActive &&
    //         _diagPrevOnWalkableSlope == _isOnWalkableSlope)
    //     {
    //         return;
    //     }

    //     _diagSnapshotInit = true;
    //     _diagPrevGrounded = _isGrounded;
    //     _diagPrevHasGroundContact = _hasGroundContact;
    //     _diagPrevIsClimbing = _isClimbing;
    //     _diagPrevGraceActive = graceActive;
    //     _diagPrevOnWalkableSlope = _isOnWalkableSlope;

    //     Vector2 bodyPos = _rigidbody != null ? _rigidbody.position : (Vector2)transform.position;
    //     Vector2 groundCheckPos = bodyPos;
    //     if (_groundCheckPoint != null)
    //         groundCheckPos = bodyPos + (Vector2)(_groundCheckPoint.position - transform.position);

    //     Vector2 rbVel = _rigidbody != null ? _rigidbody.linearVelocity : Vector2.zero;
    //     float inputX = _playerInput != null ? _playerInput.InputX : 0f;
    //     string overlapLayerName = _diagOverlapColliderLayer >= 0
    //         ? LayerMask.LayerToName(_diagOverlapColliderLayer)
    //         : "none";

    //     Debug.Log(
    //         $"[StairDiagnostic] GROUND phase={phase} frame={Time.frameCount} fixedT={Time.fixedTime:F3} " +
    //         $"isGrounded={_isGrounded} hasContact={_hasGroundContact} isClimbing={_isClimbing} " +
    //         $"graceActive={graceActive} graceTimer={_groundGraceTimer:F3} " +
    //         $"onWalkableSlope={_isOnWalkableSlope} " +
    //         $"overlapCount={_diagOverlapCount} overlapCollider={_diagOverlapColliderName} " +
    //         $"overlapLayer={overlapLayerName}({_diagOverlapColliderLayer}) " +
    //         $"bodyPos={bodyPos} groundCheckPos={groundCheckPos} transformPos={(Vector2)transform.position} " +
    //         $"rbVel={rbVel} groundNormal={_groundNormal} slopeAngle={_groundSlopeAngle:F1} " +
    //         $"inputX={inputX:F2} isMoving={IsMoving} climbRemaining={_climbRemaining:F3}");
    // }

    // #endregion
}
