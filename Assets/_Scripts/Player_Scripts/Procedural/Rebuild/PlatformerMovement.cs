using UnityEngine;

[RequireComponent(typeof(Rigidbody2D), typeof(CapsuleCollider2D))]
public class PlatformerMovement : MonoBehaviour
{
    [Header("Movement Settings")]
    [SerializeField] private float _moveSpeed = 4.5f;
    [SerializeField] private float _acceleration = 35f;
    [SerializeField] private float _deceleration = 25f;

    [Header("Jump & Gravity")]
    [SerializeField] private float _jumpForce = 12f;
    [SerializeField] private float _fallMultiplier = 3.2f;
    [SerializeField] private float _lowJumpMultiplier = 2.2f;

    [Header("Ground & Slope Detection")]
    [SerializeField] private LayerMask _groundLayer;
    [SerializeField] private float _groundProbeDistance = 0.15f;
    [SerializeField] private float _groundGraceTime = 0.08f;
    [SerializeField] private float _minWalkableSlopeNormalY = 0.5f;

    [Header("Step Assist (Stairs)")]
    [SerializeField] private float _maxStepHeight = 0.4f;
    [SerializeField] private float _stepProbeForward = 0.12f;
    [SerializeField] private float _stepClimbSpeed = 15f;

    [Header("Recoil Knockback")]
    [SerializeField] private float _recoilDecayRate = 22f;

    private Rigidbody2D _rb;
    private CapsuleCollider2D _capsule;
    private ContactFilter2D _groundFilter;
    private readonly RaycastHit2D[] _hitBuffer = new RaycastHit2D[6];

    private float _inputX;
    private float _recoilVelocityX;
    private float _groundGraceTimer;
    private bool _isGrounded;
    private bool _jumpRequested;
    private Vector2 _groundNormal = Vector2.up;

    // Public Properties untuk Prosedural
    public Rigidbody2D PlayerRigidbody => _rb;
    public float CurrentSpeedX => _rb != null ? _rb.linearVelocity.x : 0f;
    public float MoveInputX => _inputX;
    public bool IsGrounded => _isGrounded;
    public Vector2 GroundNormal => _groundNormal;
    public float FacingSign => transform.localScale.x >= 0f ? 1f : -1f;

    private void Awake()
    {
        _rb = GetComponent<Rigidbody2D>();
        _capsule = GetComponent<CapsuleCollider2D>();

        _rb.freezeRotation = true;
        _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
        _rb.interpolation = RigidbodyInterpolation2D.Interpolate;

        _groundFilter.useTriggers = false;
        _groundFilter.SetLayerMask(_groundLayer);
    }

    private void Update()
    {
        _inputX = Input.GetAxisRaw("Horizontal");

        if (Input.GetButtonDown("Jump") && _isGrounded)
        {
            _jumpRequested = true;
        }
    }

    private void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        _recoilVelocityX = Mathf.MoveTowards(_recoilVelocityX, 0f, _recoilDecayRate * dt);

        CheckGround();
        ApplyMovement(dt);
        ApplyJumpAndGravity(dt);
    }

    private void CheckGround()
    {
        Bounds bounds = _capsule.bounds;
        Vector2 origin = new Vector2(bounds.center.x, bounds.min.y + 0.05f);
        float distance = 0.05f + _groundProbeDistance;

        int count = Physics2D.Raycast(origin, Vector2.down, _groundFilter, _hitBuffer, distance);
        bool hitValid = false;

        for (int i = 0; i < count; i++)
        {
            RaycastHit2D hit = _hitBuffer[i];
            if (hit.collider == null || hit.collider == _capsule) continue;

            if (hit.normal.y >= _minWalkableSlopeNormalY)
            {
                hitValid = true;
                _groundNormal = hit.normal;
                break;
            }
        }

        if (hitValid)
        {
            _isGrounded = true;
            _groundGraceTimer = _groundGraceTime;
        }
        else
        {
            _groundGraceTimer -= Time.fixedDeltaTime;
            if (_groundGraceTimer <= 0f)
            {
                _isGrounded = false;
                _groundNormal = Vector2.up;
            }
        }
    }

    private void ApplyMovement(float dt)
    {
        float targetSpeed = _inputX * _moveSpeed;
        float currentSpeed = _rb.linearVelocity.x;
        float rate = (Mathf.Abs(targetSpeed) > 0.01f) ? _acceleration : _deceleration;

        float vx = Mathf.MoveTowards(currentSpeed, targetSpeed, rate * dt) + _recoilVelocityX;

        // Smart Step / Stairs climb
        if (_isGrounded && Mathf.Abs(_inputX) > 0.05f)
        {
            TryStepClimb(ref vx);
        }

        // SLOPE TANGENT PROJECTION (Menghilangkan getaran lereng)
        bool onSlope = _isGrounded && _groundNormal.y < 0.99f && _groundNormal.y >= _minWalkableSlopeNormalY;
        if (onSlope && !_jumpRequested)
        {
            Vector2 tangent = new Vector2(_groundNormal.y, -_groundNormal.x);
            _rb.linearVelocity = tangent * vx;
            return;
        }

        _rb.linearVelocity = new Vector2(vx, _rb.linearVelocity.y);
    }

    private void TryStepClimb(ref float vx)
    {
        Bounds bounds = _capsule.bounds;
        float dir = Mathf.Sign(vx);
        Vector2 footPos = new Vector2(dir > 0f ? bounds.max.x : bounds.min.x, bounds.min.y + 0.02f);

        // Raycast kaki bawah
        if (Physics2D.Raycast(footPos, Vector2.right * dir, _groundFilter, _hitBuffer, _stepProbeForward) > 0)
        {
            RaycastHit2D lowerHit = _hitBuffer[0];
            if (lowerHit.normal.y < 0.3f) // Menabrak dinding vertikal / anak tangga
            {
                // Cek clearance atas
                Vector2 topProbe = new Vector2(footPos.x + (dir * _stepProbeForward), bounds.min.y + _maxStepHeight + 0.05f);
                if (Physics2D.Raycast(topProbe, Vector2.down, _groundFilter, _hitBuffer, _maxStepHeight + 0.1f) > 0)
                {
                    float stepY = _hitBuffer[0].point.y;
                    float stepRise = stepY - bounds.min.y;
                    if (stepRise > 0.03f && stepRise <= _maxStepHeight)
                    {
                        _rb.position += Vector2.up * (stepRise * _stepClimbSpeed * Time.fixedDeltaTime);
                    }
                }
            }
        }
    }

    private void ApplyJumpAndGravity(float dt)
    {
        if (_jumpRequested)
        {
            _rb.linearVelocity = new Vector2(_rb.linearVelocity.x, _jumpForce);
            _jumpRequested = false;
            _isGrounded = false;
            _groundGraceTimer = 0f;
            return;
        }

        if (_rb.linearVelocity.y < 0)
        {
            _rb.linearVelocity += Vector2.up * (Physics2D.gravity.y * (_fallMultiplier - 1) * dt);
        }
        else if (_rb.linearVelocity.y > 0 && !Input.GetButton("Jump"))
        {
            _rb.linearVelocity += Vector2.up * (Physics2D.gravity.y * (_lowJumpMultiplier - 1) * dt);
        }
    }

    public void ApplyMicroRecoil(float recoilForce, float directionX)
    {
        _recoilVelocityX = -Mathf.Sign(directionX) * recoilForce;
    }
}