using UnityEngine;

/// <summary>
/// Serializable helper: semua query raycast ground untuk procedural leg.
/// Tidak butuh lifecycle Unity; ContactFilter2D + buffer NonAlloc dimiliki di sini.
/// </summary>
[System.Serializable]
public class FootGroundSolver
{
    private ContactFilter2D _contactFilter;
    private readonly RaycastHit2D[] _hitBuffer = new RaycastHit2D[4];

    public void Configure(LayerMask groundLayer)
    {
        _contactFilter = new ContactFilter2D
        {
            useLayerMask = true,
            useTriggers = false
        };
        _contactFilter.SetLayerMask(groundLayer);
    }

    public bool TryRaycastClosest(Vector2 origin, Vector2 direction, float distance, out RaycastHit2D closestHit)
    {
        int hitCount = Physics2D.Raycast(origin, direction, _contactFilter, _hitBuffer, distance);
        float bestDistance = float.PositiveInfinity;
        closestHit = default;
        bool found = false;
        for (int i = 0; i < hitCount; i++)
        {
            RaycastHit2D hit = _hitBuffer[i];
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

    public FootGroundSample SampleGround(Vector2 origin, float maxDistance, float maxSlopeAngle, float footYOffset, float z)
    {
        if (!TryRaycastClosest(origin, Vector2.down, maxDistance, out RaycastHit2D hit))
            return default;
        return BuildSample(hit, maxSlopeAngle, footYOffset, z);
    }

    /// <summary>
    /// Cari tread tangga: ray utama straight-down di predictedX; jika invalid (riser/steep/miss),
    /// probe maju untuk menemukan tread di balik riser.
    /// </summary>
    public FootGroundSample SampleStairTread(
        float predictedX, float bodyY, float moveDir, float probeDistance,
        float maxDistance, float maxSlopeAngle, float footYOffset, float z)
    {
        // Primary: straight down at predicted X
        Vector2 primaryOrigin = new Vector2(predictedX, bodyY + 1.2f);
        FootGroundSample sample = SampleGround(primaryOrigin, maxDistance + 1.2f, maxSlopeAngle, footYOffset, z);
        if (sample.valid) return sample;

        // Fallback: probe melewati riser untuk cari tread di atasnya
        float probeX = predictedX + moveDir * probeDistance;
        Vector2 probeOrigin = new Vector2(probeX, bodyY + 1.5f);
        return SampleGround(probeOrigin, maxDistance + 1.5f, maxSlopeAngle, footYOffset, z);
    }

    private static FootGroundSample BuildSample(RaycastHit2D hit, float maxSlopeAngle, float footYOffset, float z)
    {
        float slope = Vector2.Angle(hit.normal, Vector2.up);
        if (slope > maxSlopeAngle) return default;

        Vector3 point = (Vector3)hit.point + (Vector3)(hit.normal * footYOffset);
        point.z = z;

        return new FootGroundSample
        {
            valid = true,
            point = point,
            normal = hit.normal,
            rotation = CalculateFootRotation(hit.normal, maxSlopeAngle),
            slopeAngle = slope
        };
    }

    private static Quaternion CalculateFootRotation(Vector2 normal, float maxSlopeAngle)
    {
        if (normal.y > 0.3f)
        {
            float angle = Mathf.Atan2(normal.y, normal.x) * Mathf.Rad2Deg - 90f;
            return Quaternion.Euler(0f, 0f, Mathf.Clamp(angle, -maxSlopeAngle, maxSlopeAngle));
        }
        return Quaternion.identity;
    }
}

/// <summary>Hasil sampling ground untuk satu kaki. Dipakai internal antara solver dan main controller.</summary>
public struct FootGroundSample
{
    public bool valid;
    public Vector3 point;
    public Vector2 normal;
    public Quaternion rotation;
    public float slopeAngle;
}