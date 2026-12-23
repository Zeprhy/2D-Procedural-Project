using UnityEngine;

[RequireComponent(typeof(Rigidbody2D))]
[RequireComponent(typeof(GroundSensor2D))]
[RequireComponent(typeof(StepClimbController2D))]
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
    public bool IsGrounded => _groundSensor != null && _groundSensor.IsGrounded;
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

    // Komponen pendukung (tanpa serialized tuning field; konfigurasi di-pass per panggilan).
    private GroundSensor2D _groundSensor;
    private StepClimbController2D _stepClimb;
    private GroundSensor2D.Settings _groundSettings;
    private StepClimbController2D.Settings _climbSettings;

    // Input cache (Update -> FixedUpdate) agar tidak frame-drop / inkonsisten.
    private bool _jumpHeld;
    private bool _jumpPressed;

    // Referensi collider fisik (di-lookup sekali, dipakai untuk physical bottom clearance via sensor).
    private Collider2D _bodyCollider;

    private void Awake()
    {
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
        _bodyCollider = GetComponent<CapsuleCollider2D>();
        if (_bodyCollider == null) _bodyCollider = GetComponent<Collider2D>();
        EnsureSensorComponents();
    }

    private void Start()
    {
        if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody2D>();
        _rigidbody.freezeRotation = true;
        EnsureSensorComponents();
        FillSettings();
        _groundSensor.Evaluate(_rigidbody, transform, _groundCheckPoint, _bodyCollider,
            in _groundSettings, Time.fixedDeltaTime, _stepClimb.IsClimbing);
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

        FillSettings();

        float dt = Time.fixedDeltaTime;
        Vector2 velocity = _rigidbody.linearVelocity;

        // 1) Input cache (jump press/hold) dikonsumsi di FixedUpdate.
        bool jumpHeld = _jumpHeld;
        bool jumpPressed = _jumpPressed;
        _jumpPressed = false;

        // 2) Horizontal movement (accel/decel/reversal + recoil).
        _recoilVelocityX = Mathf.MoveTowards(_recoilVelocityX, 0f, _recoilDecayRate * dt);

        float speedMultiplier = _stepClimb.IsClimbing ? 0.6f : 1.0f;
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
        _groundSensor.Evaluate(_rigidbody, transform, _groundCheckPoint, _bodyCollider,
            in _groundSettings, dt, _stepClimb.IsClimbing);
        bool groundedForControl = _groundSensor.IsGrounded;
        float physicalBottomY = _groundSensor.PhysicalBottomY;

        // 4) Stair climb punya prioritas: resolve sebelum slope projection.
        if (IsMoving && groundedForControl)
            _stepClimb.TryStart(_rigidbody, transform, _groundCheckPoint, in _climbSettings,
                _playerInput != null ? _playerInput.InputX : 0f, velocity,
                physicalBottomY, _groundSensor.HasGroundContact);
        else
            _stepClimb.Cancel();

        _stepClimb.Apply(in _climbSettings, ref velocity, dt, physicalBottomY);

        // 5) Jump (tidak boleh dioverride slope projection). Hanya konsumsi press yang valid.
        bool didJump = false;
        if (jumpPressed && groundedForControl && !_stepClimb.IsClimbing)
        {
            velocity = new Vector2(velocity.x, _jumpForce);
            didJump = true;
            _groundSensor.ForceAirborne();
        }

        // 6) Slope tangent projection (hanya walkable slope, bukan climb, bukan jump tick, bukan airborne).
        bool canProjectOnSlope = !didJump
                                 && !_stepClimb.IsClimbing
                                 && groundedForControl
                                 && _groundSensor.IsOnWalkableSlope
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
        _groundSensor.Evaluate(_rigidbody, transform, _groundCheckPoint, _bodyCollider,
            in _groundSettings, dt, _stepClimb.IsClimbing);
    }

    public void ApplyMicroRecoil(float recoilForce, float hitDirectionX) => _recoilVelocityX = -hitDirectionX * recoilForce;

    private void FillSettings()
    {
        _groundSettings = new GroundSensor2D.Settings(
            _groundCheckRadius, _groundGraceTime, _groundGraceFallSpeed, _maxSlopeAngle, _groundLayer);
        _climbSettings = new StepClimbController2D.Settings(
            _stepHeight, _stepSearchDist, _stairFaceMinAngle, _stepClimbSpeed, _treadProbeForward, _groundLayer);
    }

    private void EnsureSensorComponents()
    {
        if (_groundSensor == null)
        {
            _groundSensor = GetComponent<GroundSensor2D>();
            if (_groundSensor == null) _groundSensor = gameObject.AddComponent<GroundSensor2D>();
        }
        if (_stepClimb == null)
        {
            _stepClimb = GetComponent<StepClimbController2D>();
            if (_stepClimb == null) _stepClimb = gameObject.AddComponent<StepClimbController2D>();
        }
    }

    private Vector2 GetOrientedSlopeTangent(float targetSpeed, float currentVelX)
    {
        Vector2 tangent = new Vector2(_groundSensor.GroundNormal.y, -_groundSensor.GroundNormal.x);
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
        if (!_groundSensor.HasGroundContact && !_groundSensor.IsGrounded) return true;
        if (velocity.y > 0.1f && !_groundSensor.HasGroundContact) return true;
        return false;
    }

    private void OnDrawGizmosSelected()
    {
        if (_groundCheckPoint != null)
        {
            bool grounded = _groundSensor != null && _groundSensor.IsGrounded;
            Gizmos.color = grounded ? Color.green : Color.red;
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
