using UnityEngine;

[DefaultExecutionOrder(100)] // Berjalan SETELAH Kaki Mendarat
[DisallowMultipleComponent]
public class PelvisController2DRebuild : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private PlatformerMovement _movement;
    [SerializeField] private ProceduralBipedLeg2DRebuild _legs;
    [SerializeField] private Transform _hipBone;

    [Header("Hip Geometry")]
    [SerializeField] private float _hipHeight = 0.72f;
    [SerializeField] private float _verticalSmoothSpeed = 14f;

    [Header("Locomotion Bobbing")]
    [SerializeField] private float _walkBobAmount = 0.045f;
    [SerializeField] private float _bobFrequency = 11f;

    [Header("Landing Impact Dip")]
    [SerializeField] private float _landingDipAmount = 0.12f;
    [SerializeField] private float _landingRecoverySpeed = 6f;

    [Header("Inertia Lean & Slope Tilt")]
    [SerializeField] private float _maxLeanAngle = 10f;
    [SerializeField] private float _leanSpeed = 8f;
    [SerializeField] private float _slopeTiltWeight = 0.6f;

    private float _bobTimer;
    private float _currentLandingDip;
    private float _currentLeanAngle;
    private Quaternion _initialLocalRot;
    private bool _wasGrounded;

    private void Awake()
    {
        if (_movement == null) _movement = GetComponentInParent<PlatformerMovement>();
        if (_legs == null) _legs = GetComponentInParent<ProceduralBipedLeg2DRebuild>();
        if (_hipBone == null) _hipBone = transform;

        _initialLocalRot = _hipBone.localRotation;
    }

    private void LateUpdate()
    {
        if (_hipBone == null || _movement == null || _legs == null) return;

        UpdateLandingImpact();
        UpdateHipHeight();
        UpdateHipRotation();
    }

    private void UpdateLandingImpact()
    {
        bool grounded = _movement.IsGrounded;
        if (!_wasGrounded && grounded)
        {
            // Baru saja mendarat -> Picu hentakan lutut menekuk
            _currentLandingDip = _landingDipAmount;
        }

        _wasGrounded = grounded;
        _currentLandingDip = Mathf.MoveTowards(_currentLandingDip, 0f, _landingRecoverySpeed * Time.deltaTime);
    }

    private void UpdateHipHeight()
    {
        if (!_movement.IsGrounded) return; // Biarkan rigid hierarki saat di udara

        // BOTTOM-UP LOGIC: Cari kaki penumpu yang valid
        float leftY = _legs.LeftPlantedY;
        float rightY = _legs.RightPlantedY;

        float stableFootY;
        if (_legs.IsLeftStepping && !_legs.IsRightStepping) stableFootY = rightY;
        else if (_legs.IsRightStepping && !_legs.IsLeftStepping) stableFootY = leftY;
        else stableFootY = (leftY + rightY) * 0.5f;

        // Bobbing halus saat bergerak
        float speed = Mathf.Abs(_movement.CurrentSpeedX);
        float bob = 0f;
        if (speed > 0.1f)
        {
            _bobTimer += Time.deltaTime * _bobFrequency * Mathf.Clamp(speed / 3f, 0.5f, 1.5f);
            bob = Mathf.Sin(_bobTimer) * _walkBobAmount;
        }
        else
        {
            _bobTimer = 0f;
        }

        float targetWorldY = stableFootY + _hipHeight + bob - _currentLandingDip;

        Vector3 hipPos = _hipBone.position;
        hipPos.y = Mathf.Lerp(hipPos.y, targetWorldY, _verticalSmoothSpeed * Time.deltaTime);
        _hipBone.position = hipPos;
    }

    private void UpdateHipRotation()
    {
        float vx = _movement.CurrentSpeedX;
        float facing = _movement.FacingSign;

        // 1. Lean (Condong ke depan saat lari)
        float targetLean = 0f;
        if (Mathf.Abs(vx) > 0.15f)
        {
            targetLean = (vx * facing > 0f ? 1f : -0.7f) * _maxLeanAngle;
        }
        _currentLeanAngle = Mathf.Lerp(_currentLeanAngle, targetLean, _leanSpeed * Time.deltaTime);

        // 2. Slope Tilt
        float slopeAngle = 0f;
        if (_movement.IsGrounded)
        {
            Vector2 norm = _movement.GroundNormal;
            slopeAngle = Mathf.Atan2(norm.x, norm.y) * Mathf.Rad2Deg * facing * _slopeTiltWeight;
        }

        Quaternion targetRot = _initialLocalRot * Quaternion.Euler(0f, 0f, -(_currentLeanAngle + slopeAngle));
        _hipBone.localRotation = Quaternion.Slerp(_hipBone.localRotation, targetRot, 10f * Time.deltaTime);
    }
}