using UnityEngine;

/// <summary>
/// State machine deteksi & progres stair climb 2D.
/// Hanya menyimpan state climb; tidak menulis Rigidbody2D dan tidak menyimpan
/// salinan konfigurasi (Settings & data fisik diberikan per pemanggilan).
/// </summary>
public class StepClimbController2D : MonoBehaviour
{
    public readonly struct Settings
    {
        public readonly float StepHeight;
        public readonly float StepSearchDist;
        public readonly float StairFaceMinAngle;
        public readonly float StepClimbSpeed;
        public readonly float TreadProbeForward;
        public readonly LayerMask GroundLayer;

        public Settings(float stepHeight, float stepSearchDist, float stairFaceMinAngle,
                        float stepClimbSpeed, float treadProbeForward, LayerMask groundLayer)
        {
            StepHeight = stepHeight;
            StepSearchDist = stepSearchDist;
            StairFaceMinAngle = stairFaceMinAngle;
            StepClimbSpeed = stepClimbSpeed;
            TreadProbeForward = treadProbeForward;
            GroundLayer = groundLayer;
        }
    }

    private bool _isClimbing;
    private float _climbRemaining;
    private float _climbTargetBottomY;

    // Pre-allocated physics query buffer (NonAlloc / konsistensi).
    private ContactFilter2D _stairContactFilter;
    private int _filterLayerMaskValue = int.MinValue;
    private readonly RaycastHit2D[] _stairRayHits = new RaycastHit2D[4];

    public bool IsClimbing => _isClimbing;
    public float ClimbRemaining => _climbRemaining;
    public float ClimbTargetBottomY => _climbTargetBottomY;

    /// <summary>
    /// Coba mulai climb dari velocity & posisi tick ini.
    /// Climb yang sedang berjalan tidak di-restart (diselesaikan oleh Apply).
    /// </summary>
    public void TryStart(
        Rigidbody2D body,
        Transform bodyTransform,
        Transform groundCheckPoint,
        in Settings settings,
        float directionInput,
        Vector2 currentVelocity,
        float physicalBottomY,
        bool hasGroundContact)
    {
        // Climb yang sedang berjalan diselesaikan oleh Apply.
        if (_isClimbing) return;

        if (groundCheckPoint == null || body == null) return;

        float direction = directionInput;
        if (Mathf.Abs(direction) < 0.01f)
        {
            Cancel();
            return;
        }
        direction = Mathf.Sign(direction);

        EnsureContactFilter(settings.GroundLayer);

        Vector2 bodyPos = body.position;
        Vector2 groundCheckOffset = (Vector2)(groundCheckPoint.position - bodyTransform.position);
        Vector2 groundCheckPos = bodyPos + groundCheckOffset;

        Vector2 originLower = new Vector2(bodyPos.x + (direction * 0.15f), groundCheckPos.y + 0.08f);
        Vector2 originUpper = new Vector2(bodyPos.x + (direction * 0.15f), groundCheckPos.y + settings.StepHeight);
        Vector2 dir = Vector2.right * direction;

        bool hitLowerFound = TryGetClosestRayHit(originLower, dir, settings.StepSearchDist, out RaycastHit2D hitLower);
        bool hitUpperFound = TryGetClosestRayHit(originUpper, dir, settings.StepSearchDist, out RaycastHit2D hitUpper);

        if (!hitLowerFound || hitUpperFound)
        {
            Cancel();
            return;
        }

        float faceAngle = Vector2.Angle(hitLower.normal, Vector2.up);
        if (faceAngle < settings.StairFaceMinAngle)
        {
            Cancel();
            return;
        }

        // Cari tinggi tread di balik riser agar badan naik tepat setinggi anak tangga.
        float probeX = hitLower.point.x + direction * settings.TreadProbeForward;
        Vector2 treadOrigin = new Vector2(probeX, hitLower.point.y + settings.StepHeight + 0.1f);
        bool treadFound = TryGetClosestRayHit(treadOrigin, Vector2.down, settings.StepHeight + 0.4f, out RaycastHit2D treadHit);

        float treadY = treadFound && treadHit.normal.y > 0.5f
            ? treadHit.point.y
            : groundCheckPos.y + 0.1f;

        // Target clearance diukur terhadap batas bawah fisik collider, bukan groundCheckPos.
        // groundCheckPos punya offset berbeda dari bottom capsule; memakainya akan
        // underestimate lift yang dibutuhkan dan membuat bottom capsule tetap tertahan riser.
        _climbTargetBottomY = treadY + 0.02f;
        float requiredPhysicalLift = _climbTargetBottomY - physicalBottomY;
        _climbRemaining = Mathf.Max(0f, requiredPhysicalLift);
        _isClimbing = requiredPhysicalLift > 0.01f;

        // Hindari memicu climb saat sedang airborne naik cepat (jump context).
        if (_isClimbing && currentVelocity.y > 0.1f && !hasGroundContact)
        {
            Cancel();
        }
    }

    /// <summary>
    /// Terapkan progres climb ke velocity tick ini (clearance / timeout / kecepatan naik).
    /// </summary>
    public void Apply(
        in Settings settings,
        ref Vector2 velocity,
        float fixedDeltaTime,
        float physicalBottomY)
    {
        if (!_isClimbing) return;

        float climbStep = settings.StepClimbSpeed * fixedDeltaTime;
        bool cleared = physicalBottomY >= _climbTargetBottomY - 0.001f;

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
            Cancel();
            return;
        }

        float climbVel = Mathf.Max(velocity.y, settings.StepClimbSpeed);
        velocity = new Vector2(velocity.x, climbVel);
    }

    public void Cancel()
    {
        _isClimbing = false;
        _climbRemaining = 0f;
    }

    private bool TryGetClosestRayHit(Vector2 origin, Vector2 direction, float distance, out RaycastHit2D closestHit)
    {
        int hitCount = Physics2D.Raycast(origin, direction, _stairContactFilter, _stairRayHits, distance);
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

    private void EnsureContactFilter(LayerMask groundLayer)
    {
        int maskValue = groundLayer.value;
        if (_filterLayerMaskValue == maskValue)
            return;

        _filterLayerMaskValue = maskValue;
        _stairContactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        _stairContactFilter.SetLayerMask(groundLayer);
    }
}
