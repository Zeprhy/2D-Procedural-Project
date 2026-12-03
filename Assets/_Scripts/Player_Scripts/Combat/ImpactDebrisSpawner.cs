using UnityEngine;

/// <summary>
/// Spawns physical debris chunks upon impact, directing them away from surfaces using collision normals.
/// </summary>
[DisallowMultipleComponent]
public class ImpactDebrisSpawner2D : MonoBehaviour
{
    [Header("Prefab")]
    [Tooltip("The debris chunk prefab to spawn (must have Rigidbody2D and SpriteRenderer).")]
    [SerializeField] private GameObject _debrisPrefab;

    [Header("Spawn Settings")]
    [Tooltip("Number of debris chunks spawned per impact.")]
    [SerializeField] private int _debrisCount = 5;

    [Tooltip("Base speed applied to each debris chunk.")]
    [SerializeField] private float _impulseStrength = 2.5f;

    [Tooltip("Total cone angle (in degrees) centered on the surface normal where debris can fly.")]
    [Range(0f, 180f)]
    [SerializeField] private float _spreadAngle = 65f;

    [Tooltip("Maximum random rotational torque applied to chunks.")]
    [SerializeField] private float _randomTorque = 3f;

    [Header("Physics & Visual Overrides")]
    [Tooltip("Gravity scale applied to spawned debris chunks.")]
    [SerializeField] private float _gravityScale = 1.5f;

    [Tooltip("Lifetime of spawned chunks before they disappear.")]
    [SerializeField] private float _lifetime = 1.2f;

    [Tooltip("Fade-out duration for spawned chunks.")]
    [SerializeField] private float _fadeDuration = 0.3f;

    [Header("Editor Debugging")]
    [SerializeField] private bool _enableDebugKey = false;
    [SerializeField] private KeyCode _debugKey = KeyCode.T;

    private void Update()
    {
        if (_enableDebugKey && Input.GetKeyDown(_debugKey))
            SpawnDebris(transform.position, Vector2.up);
    }

    public void SpawnDebris(Vector2 impactPosition, Vector2 surfaceNormal)
    {
        if (_debrisPrefab == null)
        {
            Debug.LogWarning("[ImpactDebrisSpawner2D] Debris Prefab reference is missing. No debris will be spawned.", this);
            return ;
        }

        if (surfaceNormal.sqrMagnitude < 0.001f)
            surfaceNormal = Vector2.up;
        else
            surfaceNormal.Normalize();

        float baseAngle = Mathf.Atan2(surfaceNormal.y, surfaceNormal.x) * Mathf.Rad2Deg;
        for (int i = 0; i < _debrisCount; i++)
        {
            float angleOffset = Random.Range(-_randomTorque, _randomTorque);
            float finalAngleRad = (baseAngle + angleOffset) * Mathf.Deg2Rad;

            Vector2 launchDirection = new Vector2(Mathf.Cos(finalAngleRad), Mathf.Sin(finalAngleRad));
            float randomizedImpulse = _impulseStrength * Random.Range(0.8f, 1.2f);

            GameObject chunkObj = Instantiate(_debrisPrefab, impactPosition, Quaternion.identity);

            Rigidbody2D rb = chunkObj.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.gravityScale = _gravityScale;
                rb.AddForce(launchDirection * randomizedImpulse, ForceMode2D.Impulse);

                float torque = Random.Range(-_randomTorque, _randomTorque);
                rb.AddTorque(torque, ForceMode2D.Impulse);

                DebrisChunk2D chunk = chunkObj.GetComponent<DebrisChunk2D>();
                if (chunk != null)
                    chunk.Initialize(_lifetime, _fadeDuration);
            }
        }
    }

    [ContextMenu("Test Spawn (Upward)")]
    private void TestSpawnUpward() => SpawnDebris(transform.position, Vector2.up);
    [ContextMenu("Test Spawn (Upward)")]
    private void TestSpawnRightHand() => SpawnDebris(transform.position, Vector2.right);
}

