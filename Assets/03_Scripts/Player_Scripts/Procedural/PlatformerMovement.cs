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
    private float _climbTargetBottomY;
    private Collider2D _bodyCollider;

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

    private void Start()
    {
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
        _rigidbody.freezeRotation = true;
        _bodyCollider = GetComponent<CapsuleCollider2D>();
        if (_bodyCollider == null) _bodyCollider = GetComponent<Collider2D>();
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

        // 1) Input cache (jump press/hold) dikonsumsi di FixedUpdate.
        bool jumpHeld = _jumpHeld;
        bool jumpPressed = _jumpPressed;
        _jumpPressed = false;

        // 2) Horizontal movement (accel/decel/reversal + recoil).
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

        // 3) Ground contact snapshot sebelum resolve climb/slope.
        UpdateGroundedState();
        bool groundedForControl = _isGrounded;

        // 4) Stair climb punya prioritas: resolve sebelum slope projection.
        if (IsMoving && groundedForControl)
            HandleStepClimb(velocity);
        else
            CancelStepClimb();

        ApplyStepClimb(ref velocity);

        // 5) Jump (tidak boleh dioverride slope projection). Hanya konsumsi press yang valid.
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

        // 6) Slope tangent projection (hanya walkable slope, bukan climb, bukan jump tick, bukan airborne).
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
            // 7) Gravity/fall-low-jump hanya saat airborne / tidak diproyeksikan ke slope.
            if (velocity.y < 0f)
            {
                velocity += Vector2.up * (Physics2D.gravity.y * (_fallMultiplier - 1) * dt);
            }
            else if (velocity.y > 0f && !jumpHeld)
            {
                velocity += Vector2.up * (Physics2D.gravity.y * (_lowJumpMultiplier - 1) * dt);
            }
        }

        // 8) Apply velocity final sekali per tick.
        _rigidbody.linearVelocity = velocity;

        // Refresh snapshot kontak setelah resolve (tetap koheren untuk consumer frame berikutnya).
        UpdateGroundedState();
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

    /// <summary>Batas bawah fisik collider (dipakai untuk clearance climb, bukan groundCheckPos).</summary>
    private float GetPhysicalBottomY()
    {
        if (_bodyCollider != null)
            return _bodyCollider.bounds.min.y;
        if (_rigidbody != null)
            return _rigidbody.position.y;
        return transform.position.y;
    }

    private void UpdateGroundedState()
    {
        Vector2 checkPoint = Vector2.zero;
        bool hasCheckPoint = _groundCheckPoint != null;
        if (hasCheckPoint)
        {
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

        // Target clearance diukur terhadap batas bawah fisik collider, bukan groundCheckPos.
        // groundCheckPos punya offset berbeda dari bottom capsule; memakainya akan
        // underestimate lift yang dibutuhkan dan membuat bottom capsule tetap tertahan riser.
        float currentBottomY = GetPhysicalBottomY();
        _climbTargetBottomY = treadY + 0.02f;
        float requiredPhysicalLift = _climbTargetBottomY - currentBottomY;
        _climbRemaining = Mathf.Max(0f, requiredPhysicalLift);
        _isClimbing = requiredPhysicalLift > 0.01f;

        // Hindari memicu climb saat sedang airborne naik cepat (jump context).
        if (_isClimbing && currentVelocity.y > 0.1f && !_hasGroundContact)
        {
            CancelStepClimb();
        }
    }

    private void ApplyStepClimb(ref Vector2 velocity)
    {
        if (!_isClimbing) return;

        float climbStep = _stepClimbSpeed * Time.fixedDeltaTime;
        float currentBottomY = GetPhysicalBottomY();
        bool cleared = currentBottomY >= _climbTargetBottomY - 0.001f;

        if (cleared)
        {
            _isClimbing = false;
            _climbRemaining = 0f;
            // Clearance tercapai: aman menghentikan velocity vertikal.
            // _hasGroundContact sengaja tidak dipakai sebagai syarat karena OverlapCircle
            // dapat melaporkan sisi/corner riser sebagai kontak.
            velocity.y = Mathf.Min(velocity.y, 0f);
            return;
        }

        _climbRemaining -= climbStep;
        float timeoutThreshold = -(climbStep * 3f);
        if (_climbRemaining <= timeoutThreshold)
        {
            // Safety timeout jika climb tidak mencapai clearance (mis. terblokir di atas).
            velocity.y = Mathf.Min(velocity.y, 0f);
            CancelStepClimb();
            return;
        }

        float climbVel = Mathf.Max(velocity.y, _stepClimbSpeed);
        velocity = new Vector2(velocity.x, climbVel);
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
}