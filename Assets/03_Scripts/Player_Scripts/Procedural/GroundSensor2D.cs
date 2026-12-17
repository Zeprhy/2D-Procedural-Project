using UnityEngine;

/// <summary>
/// Sensor kontak tanah & kemiringan untuk karakter 2D.
/// Menyimpan state hasil pembacaan fisika terakhir; konfigurasi dan referensi
/// diberikan per pemanggilan oleh orchestrator (tidak ada serialized tuning field).
/// </summary>
public class GroundSensor2D : MonoBehaviour
{
    public readonly struct Settings
    {
        public readonly float CheckRadius;
        public readonly float GraceTime;
        public readonly float GraceFallSpeed;
        public readonly float MaxSlopeAngle;
        public readonly LayerMask GroundLayer;

        public Settings(float checkRadius, float graceTime, float graceFallSpeed, float maxSlopeAngle, LayerMask groundLayer)
        {
            CheckRadius = checkRadius;
            GraceTime = graceTime;
            GraceFallSpeed = graceFallSpeed;
            MaxSlopeAngle = maxSlopeAngle;
            GroundLayer = groundLayer;
        }
    }

    private bool _isGrounded;
    private bool _hasGroundContact;
    private Vector2 _groundNormal = Vector2.up;
    private float _groundSlopeAngle;
    private bool _isOnWalkableSlope;
    private float _groundGraceTimer;
    private int _overlapCount;
    private float _physicalBottomY;
    private Vector2 _groundCheckWorldPos;

    // Pre-allocated physics query buffers (NonAlloc / konsistensi).
    private ContactFilter2D _groundContactFilter;
    private int _filterLayerMaskValue = int.MinValue;
    private readonly Collider2D[] _groundOverlapHits = new Collider2D[6];
    private readonly RaycastHit2D[] _groundRayHits = new RaycastHit2D[6];

    public bool IsGrounded => _isGrounded;
    public bool HasGroundContact => _hasGroundContact;
    public Vector2 GroundNormal => _groundNormal;
    public float SlopeAngle => _groundSlopeAngle;
    public bool IsOnWalkableSlope => _isOnWalkableSlope;
    public float GroundGraceTimer => _groundGraceTimer;
    public int OverlapCount => _overlapCount;
    public float PhysicalBottomY => _physicalBottomY;
    public Vector2 GroundCheckWorldPos => _groundCheckWorldPos;

    /// <summary>
    /// Evaluasi kontak tanah, normal, slope, dan grace time untuk tick fisika ini.
    /// </summary>
    public void Evaluate(
        Rigidbody2D body,
        Transform bodyTransform,
        Transform groundCheckPoint,
        Collider2D bodyCollider,
        in Settings settings,
        float fixedDeltaTime,
        bool treatAsGrounded)
    {
        EnsureContactFilter(settings.GroundLayer);

        Vector2 checkPoint = Vector2.zero;
        bool hasCheckPoint = groundCheckPoint != null;
        if (hasCheckPoint)
        {
            Vector2 bodyPos = body != null
                ? body.position
                : (Vector2)bodyTransform.position;
            checkPoint = bodyPos + (Vector2)(groundCheckPoint.position - bodyTransform.position);
        }
        _groundCheckWorldPos = checkPoint;

        // Batas bawah fisik collider (dipakai untuk clearance climb, bukan groundCheckPos).
        if (bodyCollider != null)
            _physicalBottomY = bodyCollider.bounds.min.y;
        else if (body != null)
            _physicalBottomY = body.position.y;
        else
            _physicalBottomY = bodyTransform.position.y;

        bool detected = false;
        bool hasGroundNormal = false;
        Vector2 groundNormal = Vector2.up;

        if (hasCheckPoint)
        {
            int overlapCount = Physics2D.OverlapCircle(checkPoint, settings.CheckRadius, _groundContactFilter, _groundOverlapHits);
            _overlapCount = overlapCount;
            detected = overlapCount > 0;

            Vector2 rayOrigin = checkPoint + Vector2.up * 0.15f;
            float rayDistance = settings.CheckRadius + 0.35f;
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
        else
        {
            _overlapCount = 0;
        }

        _hasGroundContact = detected;
        if (hasGroundNormal)
            _groundNormal = groundNormal;
        else if (!detected)
            _groundNormal = Vector2.up;

        _groundSlopeAngle = hasGroundNormal ? Vector2.Angle(_groundNormal, Vector2.up) : 0f;
        _isOnWalkableSlope = hasGroundNormal && _groundSlopeAngle <= settings.MaxSlopeAngle && _groundSlopeAngle > 0.01f;

        if (detected || treatAsGrounded)
        {
            _isGrounded = true;
            _groundGraceTimer = 0f;
            return;
        }

        // Jatuh nyata membatalkan grace time agar lompat tidak terasa "lengket".
        if (body != null && body.linearVelocity.y < -settings.GraceFallSpeed)
        {
            _isGrounded = false;
            _groundGraceTimer = 0f;
            return;
        }

        _groundGraceTimer += fixedDeltaTime;
        if (_groundGraceTimer >= settings.GraceTime)
        {
            _isGrounded = false;
            _isOnWalkableSlope = false;
        }
    }

    /// <summary>
    /// Reset state saat lompat: lepas semua flag kontak dan grace time.
    /// </summary>
    public void ForceAirborne()
    {
        _isGrounded = false;
        _hasGroundContact = false;
        _isOnWalkableSlope = false;
        _groundGraceTimer = 0f;
    }

    private void EnsureContactFilter(LayerMask groundLayer)
    {
        int maskValue = groundLayer.value;
        if (_filterLayerMaskValue == maskValue)
            return;

        _filterLayerMaskValue = maskValue;
        _groundContactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        _groundContactFilter.SetLayerMask(groundLayer);
    }
}
