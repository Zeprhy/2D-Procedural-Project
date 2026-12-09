using System;
using UnityEngine;

[DefaultExecutionOrder(50)] // Berjalan SEBELUM Pelvis & IK Solver
[DisallowMultipleComponent]
public class ProceduralBipedLeg2DRebuild : MonoBehaviour
{
    [Header("Rig IK Targets")]
    [SerializeField] private Transform _leftTarget;
    [SerializeField] private Transform _rightTarget;

    [Header("Reference Homes (Anatomi Hip)")]
    [SerializeField] private Transform _leftHip;
    [SerializeField] private Transform _rightHip;

    [Header("Coordinator")]
    [SerializeField] private PlatformerMovement _movement;
    [SerializeField] private LayerMask _groundLayer;

    [Header("Stride & Step Parameters")]
    [SerializeField] private float _stepDistance = 0.38f;
    [SerializeField] private float _stepHeight = 0.18f;
    [SerializeField] private float _stepSpeed = 12f;
    [SerializeField] private float _overshootFactor = 0.2f;
    [SerializeField] private float _footYOffset = 0.05f;

    [Header("Airborne Settings")]
    [SerializeField] private float _airFootHangY = -0.6f;
    [SerializeField] private float _airRecoverSpeed = 10f;

    private Vector3 _leftPlanted;
    private Vector3 _rightPlanted;
    private Quaternion _leftRot = Quaternion.identity;
    private Quaternion _rightRot = Quaternion.identity;

    // Bézier Step State
    private Vector3 _stepStart;
    private Vector3 _stepMid;
    private Vector3 _stepEnd;
    private float _stepProgress = 1f;
    private bool _isSteppingLeft;

    private readonly RaycastHit2D[] _rayBuffer = new RaycastHit2D[4];
    private ContactFilter2D _filter;

    public bool IsLeftStepping => _stepProgress < 1f && _isSteppingLeft;
    public bool IsRightStepping => _stepProgress < 1f && !_isSteppingLeft;
    public float LeftPlantedY => _leftPlanted.y;
    public float RightPlantedY => _rightPlanted.y;

    public event Action<Vector3> OnFootPlanted;

    private void Awake()
    {
        if (_movement == null) _movement = GetComponentInParent<PlatformerMovement>();

        _filter.useTriggers = false;
        _filter.SetLayerMask(_groundLayer);
    }

    private void Start()
    {
        SnapFootImmediate(true);
        SnapFootImmediate(false);
    }

    private void LateUpdate()
    {
        if (_movement == null) return;

        if (!_movement.IsGrounded)
        {
            UpdateAirborne();
            ApplyTransforms();
            return;
        }

        UpdateGait();
        ApplyTransforms();
    }

    private void UpdateGait()
    {
        // 1. Kaki yang sedang melangkah diproses interpolasi kurva Bézier
        if (_stepProgress < 1f)
        {
            _stepProgress += Time.deltaTime * _stepSpeed;
            float t = Mathf.Clamp01(_stepProgress);

            // Snappy Easing: Bergerak cepat di awal, menghujam mantap di akhir
            float easedT = 1f / (1f + Mathf.Exp(-10f * (t - 0.5f)));

            Vector3 currentPos = EvaluateBezier(_stepStart, _stepMid, _stepEnd, easedT);

            if (_isSteppingLeft) _leftPlanted = currentPos;
            else _rightPlanted = currentPos;

            if (t >= 1f)
            {
                OnFootPlanted?.Invoke(currentPos);
            }
        }
        else
        {
            // 2. Evaluasi apakah sudah saatnya melangkah
            EvaluateNextStep();
        }

        // 3. Kaki yang DIAM (planted) ditempelkan ke kontur tanah (Stick Planted Foot)
        if (!IsLeftStepping) StickFootToGround(ref _leftPlanted, ref _leftRot);
        if (!IsRightStepping) StickFootToGround(ref _rightPlanted, ref _rightRot);
    }

    private void EvaluateNextStep()
    {
        float vx = _movement.CurrentSpeedX;
        float inputX = _movement.MoveInputX;
        bool isMoving = Mathf.Abs(vx) > 0.08f || Mathf.Abs(inputX) > 0.02f;

        if (!isMoving) return;

        float moveDir = Mathf.Abs(vx) > 0.1f ? Mathf.Sign(vx) : _movement.FacingSign;

        // Ukur jarak keterbelakangan kaki terhadap hip
        float leftTrail = (_leftHip.position.x - _leftPlanted.x) * moveDir;
        float rightTrail = (_rightHip.position.x - _rightPlanted.x) * moveDir;

        // Pilih kaki yang tertinggal paling jauh di belakang
        if (leftTrail > _stepDistance && leftTrail > rightTrail)
        {
            StartStep(true, moveDir);
        }
        else if (rightTrail > _stepDistance)
        {
            StartStep(false, moveDir);
        }
    }

    private void StartStep(bool isLeft, float moveDir)
    {
        Transform hip = isLeft ? _leftHip : _rightHip;
        Vector3 startPos = isLeft ? _leftPlanted : _rightPlanted;

        float stride = _stepDistance * (1f + _overshootFactor);
        Vector2 targetSampleOrigin = new Vector2(hip.position.x + (moveDir * stride), hip.position.y + 0.5f);

        if (SampleGround(targetSampleOrigin, out Vector3 groundPoint, out Vector2 normal))
        {
            _stepStart = startPos;
            _stepEnd = groundPoint;

            // Apex/Puncak langkah di tengah
            Vector3 mid = (_stepStart + _stepEnd) * 0.5f;
            mid.y += _stepHeight;
            _stepMid = mid;

            _isSteppingLeft = isLeft;
            _stepProgress = 0f;

            Quaternion targetRot = CalculateFootAngle(normal);
            if (isLeft) _leftRot = targetRot; else _rightRot = targetRot;
        }
    }

    private void StickFootToGround(ref Vector3 footPos, ref Quaternion footRot)
    {
        Vector2 origin = new Vector2(footPos.x, footPos.y + 0.4f);
        if (SampleGround(origin, out Vector3 groundPoint, out Vector2 normal))
        {
            footPos.y = groundPoint.y;
            footRot = Quaternion.Slerp(footRot, CalculateFootAngle(normal), Time.deltaTime * 15f);
        }
    }

    private void UpdateAirborne()
    {
        _stepProgress = 1f;

        Vector3 desiredL = new Vector3(_leftHip.position.x, _leftHip.position.y + _airFootHangY, _leftHip.position.z);
        Vector3 desiredR = new Vector3(_rightHip.position.x, _rightHip.position.y + _airFootHangY, _rightHip.position.z);

        _leftPlanted = Vector3.Lerp(_leftPlanted, desiredL, _airRecoverSpeed * Time.deltaTime);
        _rightPlanted = Vector3.Lerp(_rightPlanted, desiredR, _airRecoverSpeed * Time.deltaTime);

        _leftRot = Quaternion.Slerp(_leftRot, Quaternion.identity, _airRecoverSpeed * Time.deltaTime);
        _rightRot = Quaternion.Slerp(_rightRot, Quaternion.identity, _airRecoverSpeed * Time.deltaTime);
    }

    private void SnapFootImmediate(bool isLeft)
    {
        Transform hip = isLeft ? _leftHip : _rightHip;
        Vector2 origin = new Vector2(hip.position.x, hip.position.y);
        if (SampleGround(origin, out Vector3 groundPoint, out Vector2 normal))
        {
            if (isLeft)
            {
                _leftPlanted = groundPoint;
                _leftRot = CalculateFootAngle(normal);
            }
            else
            {
                _rightPlanted = groundPoint;
                _rightRot = CalculateFootAngle(normal);
            }
        }
    }

    private bool SampleGround(Vector2 origin, out Vector3 point, out Vector2 normal)
    {
        point = origin;
        normal = Vector2.up;

        int count = Physics2D.Raycast(origin, Vector2.down, _filter, _rayBuffer, 2.5f);
        for (int i = 0; i < count; i++)
        {
            RaycastHit2D hit = _rayBuffer[i];
            if (hit.collider == null || hit.collider.transform.IsChildOf(transform.root)) continue;

            point = (Vector3)hit.point + (Vector3)(hit.normal * _footYOffset);
            normal = hit.normal;
            return true;
        }
        return false;
    }

    private Vector3 EvaluateBezier(Vector3 p0, Vector3 p1, Vector3 p2, float t)
    {
        float u = 1f - t;
        return (u * u * p0) + (2f * u * t * p1) + (t * t * p2);
    }

    private Quaternion CalculateFootAngle(Vector2 normal)
    {
        float angle = Mathf.Atan2(normal.y, normal.x) * Mathf.Rad2Deg - 90f;
        return Quaternion.Euler(0f, 0f, Mathf.Clamp(angle, -45f, 45f));
    }

    private void ApplyTransforms()
    {
        if (_leftTarget != null)
        {
            _leftTarget.position = _leftPlanted;
            _leftTarget.rotation = _leftRot;
        }
        if (_rightTarget != null)
        {
            _rightTarget.position = _rightPlanted;
            _rightTarget.rotation = _rightRot;
        }
    }
}