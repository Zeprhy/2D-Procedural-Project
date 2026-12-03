using UnityEngine;
using _Scripts.Interface;

[RequireComponent(typeof(Rigidbody2D))]
[RequireComponent(typeof(Collider2D))]
public class EnergyProjectile2D : MonoBehaviour
{
    [Header("Pengaturan Proyektil (Default / Fallback)")]
    [SerializeField] private float _speed = 22f;
    [SerializeField] private float _damage = 18f;
    [SerializeField] private float _lifetime = 2.5f;
    [SerializeField] private float _knockbackForce = 3.5f;

    [Header("Layer Penyaringan Tabrakan")]
    [Tooltip("Layer musuh yang menerima damage (IDamageable)")]
    [SerializeField] private LayerMask _targetLayer;
    [Tooltip("Layer rintangan lingkungan (Ground & Wall) yang menghancurkan peluru")]
    [SerializeField] private LayerMask _obstacleLayer;

    [Header("Juicy Effect References (Gun Impact Feedback)")]
    [SerializeField] private CombatVFXController _vfxController;
    [SerializeField] private DamagePopUp2D _damageTextPrefab;

    [Header("Environment Impact Debris")]
    [Tooltip("Spawner for physical debris when hitting Wall or Ground.")]
    [SerializeField] private ImpactDebrisSpawner2D _debrisSpawner;

    private Rigidbody2D _rb;
    private Collider2D _col;
    private GameObject _owner;
    private bool _hasHit = false;
    private float _lifeTimer;

    private void Awake()
    {
        _rb = GetComponent<Rigidbody2D>();
        _col = GetComponent<Collider2D>();

        _col.isTrigger = true;

        _rb.gravityScale = 0f;
        _rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
        _rb.interpolation = RigidbodyInterpolation2D.Interpolate;

        if (_vfxController == null)
        {
#if UNITY_2023_1_OR_NEWER
            _vfxController = FindFirstObjectByType<CombatVFXController>();
#else
            _vfxController = FindObjectOfType<CombatVFXController>();
#endif
        }

        if (_debrisSpawner == null)
        {
#if UNITY_2023_1_OR_NEWER
            _debrisSpawner = FindFirstObjectByType<ImpactDebrisSpawner2D>();
#else
            _debrisSpawner = FindObjectOfType<ImpactDebrisSpawner2D>();
#endif
        }
    }

    private void Update()
    {
        _lifeTimer += Time.deltaTime;
        if (_lifeTimer >= _lifetime)
        {
            Despawn();
        }
    }

    /// <summary>
    /// Diinisialisasi oleh GunLogic dengan data tembakan dan referensi visual feedback
    /// </summary>
    public void Initialize(
        Vector2 direction, 
        float damage, 
        float speed, 
        float lifetime, 
        LayerMask targetLayer, 
        LayerMask obstacleLayer, 
        GameObject owner,
        CombatVFXController vfxController = null,
        DamagePopUp2D damageTextPrefab = null,
        GunWeaponSO gunData = null)
    {
        _damage = damage;
        _speed = speed;
        _lifetime = lifetime;
        _targetLayer = targetLayer;
        _obstacleLayer = obstacleLayer;
        _owner = owner;
        _hasHit = false;
        _lifeTimer = 0f;

        if (vfxController != null) _vfxController = vfxController;
        if (damageTextPrefab != null) _damageTextPrefab = damageTextPrefab;

        // Abaikan tabrakan fisik dengan tubuh pemain
        if (_owner != null)
        {
            Collider2D[] ownerColliders = _owner.GetComponentsInChildren<Collider2D>();
            for (int i = 0; i < ownerColliders.Length; i++)
            {
                if (ownerColliders[i] != null && !ownerColliders[i].isTrigger)
                {
                    Physics2D.IgnoreCollision(_col, ownerColliders[i], true);
                }
            }
        }

        float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
        transform.rotation = Quaternion.Euler(0f, 0f, angle);

        _rb.linearVelocity = direction.normalized * _speed;
    }

    private void OnTriggerEnter2D(Collider2D collision)
    {
        if (_hasHit) return;

        if (_owner != null && (collision.gameObject == _owner || collision.transform.IsChildOf(_owner.transform)))
            return;

        if (collision.GetComponent<EnergyProjectile2D>() != null)
            return;

        // 1. CEK TARGET MUSUH (IDamageable)
        bool isTargetLayer = (_targetLayer.value == 0) || (((1 << collision.gameObject.layer) & _targetLayer.value) != 0);

        if (isTargetLayer)
        {
            IDamageable damageable = collision.GetComponentInParent<IDamageable>();
            if (damageable != null)
            {
                _hasHit = true;

                // A. Hitung Vektor Knockback
                Vector2 knockbackDir = _rb.linearVelocity.sqrMagnitude > 0.001f ? _rb.linearVelocity.normalized : (Vector2)transform.right;
                Vector2 finalKnockback = knockbackDir * _knockbackForce;

                // B. Titik Benturan Presisi
                Vector3 contactPoint = collision.bounds.ClosestPoint(transform.position);

                // C. Damage Popup (Floating Text)
                if (_damageTextPrefab != null)
                {
                    Vector3 spawnPos = contactPoint + new Vector3(Random.Range(-0.2f, 0.2f), 0.5f, 0f);
                    DamagePopUp2D popUp = Instantiate(_damageTextPrefab, spawnPos, Quaternion.identity);
                    popUp.Setup(_damage, false);
                }

                // D. Directional Hit VFX
                if (_vfxController != null)
                {
                    _vfxController.PlayEnergyImpact(contactPoint, knockbackDir);
                }

                // E. Terapkan Damage ke Musuh (Memicu White Flash & Squash)
                damageable.TakeDamage(_damage, finalKnockback);

                Despawn();
                return;
            }
        }

        // 2. CEK RINTANGAN LINGKUNGAN (Ground & Wall)
        if (((1 << collision.gameObject.layer) & _obstacleLayer.value) != 0)
        {
            _hasHit = true;

            // Spawn debris particles away from the obstacle surface
            SpawnObstacleImpactDebris(collision);

            Despawn();
            return;
        }
    }

    private void SpawnObstacleImpactDebris(Collider2D obstacleCollider)
    {
        if (_debrisSpawner == null) return;

        // Determine projectile incoming direction
        Vector2 flightDir = (_rb != null && _rb.linearVelocity.sqrMagnitude > 0.001f)
            ? _rb.linearVelocity.normalized
            : (Vector2)transform.right;

        Vector2 fallbackNormal = -flightDir;

        // Probe slightly behind the projectile position to ensure the probe is outside the obstacle
        Vector2 probePoint = (Vector2)transform.position - (flightDir * 0.15f);
        Vector2 impactPoint = obstacleCollider.ClosestPoint(probePoint);

        // Calculate surface normal pointing from the obstacle surface towards the incoming probe point
        Vector2 diff = probePoint - impactPoint;
        Vector2 estimatedNormal;

        if (diff.sqrMagnitude > 0.0001f)
        {
            estimatedNormal = diff.normalized;

            // Classify by dominant axis so the normal always points into open space.
            if (Mathf.Abs(estimatedNormal.y) > Mathf.Abs(estimatedNormal.x))
            {
                // Ground / floor: the normal must face up.
                estimatedNormal.y = Mathf.Abs(estimatedNormal.y);
            }
            else
            {
                // Wall: the normal must face away from the wall (both sides).
                if (Vector2.Dot(estimatedNormal, fallbackNormal) <= 0.1f)
                {
                    estimatedNormal = fallbackNormal;
                }
            }
        }
        else
        {
            estimatedNormal = fallbackNormal;
        }

        // Final safety: never pass a zero vector to the spawner.
        if (estimatedNormal.sqrMagnitude < 0.0001f)
        {
            estimatedNormal = fallbackNormal;
        }

        estimatedNormal.Normalize();

        _debrisSpawner.SpawnDebris(impactPoint, estimatedNormal);
    }

    private void Despawn()
    {
        _hasHit = true;
        _rb.linearVelocity = Vector2.zero;
        Destroy(gameObject);
    }
}