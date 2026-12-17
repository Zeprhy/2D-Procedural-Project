using UnityEngine;

/// <summary>
/// Spawns the Rock Debris + Dust particle VFX on environmental impacts.
/// The VFX instance is oriented so the particles burst away from the surface normal.
/// API: SpawnDebris(Vector2 impactPosition, Vector2 surfaceNormal)
/// </summary>
[DisallowMultipleComponent]
public class ImpactDebrisSpawner2D : MonoBehaviour
{
    [Header("VFX Prefab")]
    [Tooltip("Particle System VFX prefab (Rock Fragments + Dust) spawned per impact.")]
    [SerializeField] private GameObject _vfxPrefab;

    [Header("Spawn Settings")]
    [Tooltip("Total lifetime (seconds) before the spawned VFX instance is destroyed. Should be >= the longest particle lifetime.")]
    [SerializeField] private float _vfxLifetime = 1.6f;

    [Header("Editor Debugging")]
    [SerializeField] private bool _enableDebugKey = false;
    [SerializeField] private KeyCode _debugKey = KeyCode.T;

    private void Update()
    {
        if (_enableDebugKey && Input.GetKeyDown(_debugKey))
            SpawnDebris(transform.position, Vector2.up);
    }

    /// <summary>
    /// Spawns the debris VFX at the impact position, oriented so it bursts away from the surface.
    /// </summary>
    /// <param name="impactPosition">World position of the impact.</param>
    /// <param name="surfaceNormal">World-space surface normal pointing away from the obstacle.</param>
    public void SpawnDebris(Vector2 impactPosition, Vector2 surfaceNormal)
    {
        if (_vfxPrefab == null)
        {
            Debug.LogWarning("[ImpactDebrisSpawner2D] VFX Prefab reference is missing. No debris will be spawned.", this);
            return;
        }

        // Never allow a zero normal: default to up.
        if (surfaceNormal.sqrMagnitude < 0.0001f)
            surfaceNormal = Vector2.up;
        surfaceNormal.Normalize();

        // The particle systems emit along their local +Y axis.
        // Rotate around Z so local +Y aligns with the surface normal.
        float angle = Mathf.Atan2(surfaceNormal.y, surfaceNormal.x) * Mathf.Rad2Deg - 90f;
        Quaternion rotation = Quaternion.Euler(0f, 0f, angle);

        GameObject instance = Instantiate(_vfxPrefab, new Vector3(impactPosition.x, impactPosition.y, 0f), rotation);

        ParticleSystem[] systems = instance.GetComponentsInChildren<ParticleSystem>(true);
        for (int i = 0; i < systems.Length; i++)
        {
            if (systems[i] != null)
                systems[i].Play(false);
        }

        Destroy(instance, Mathf.Max(0.1f, _vfxLifetime));
    }

    [ContextMenu("Test Spawn (Upward)")]
    private void TestSpawnUpward() => SpawnDebris(transform.position, Vector2.up);

    [ContextMenu("Test Spawn (Right)")]
    private void TestSpawnRight() => SpawnDebris(transform.position, Vector2.right);
}
