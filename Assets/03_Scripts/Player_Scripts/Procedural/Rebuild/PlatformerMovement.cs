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

            CancelStepClimb();
            return;
        }

        float faceAngle = Vector2.Angle(hitLower.normal, Vector2.up);
        if (faceAngle < _stairFaceMinAngle)
        {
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

        // Hindari memicu climb saat sedang airborne naik cepat (jump context).
        if (_isClimbing && currentVelocity.y > 0.1f && !_hasGroundContact)
        {
            Debug.Log("[StairDiagnostic] CLIMB_CANCEL reason=rising_no_contact ..."); // TEMP
            CancelStepClimb();
        }
    }

    private void ApplyStepClimb(ref Vector2 velocity)
    {
        if (!_isClimbing) return;

        float climbStep = _stepClimbSpeed * Time.fixedDeltaTime;
        _climbRemaining -= climbStep;

        float climbVel = Mathf.Max(velocity.y, _stepClimbSpeed);
        velocity = new Vector2(velocity.x, climbVel);

        if (_climbRemaining <= 0f)
        {
            _isClimbing = false;
            _climbRemaining = 0f;

            if (_hasGroundContact)
                velocity.y = Mathf.Min(velocity.y, 0f);
        }
    }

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
