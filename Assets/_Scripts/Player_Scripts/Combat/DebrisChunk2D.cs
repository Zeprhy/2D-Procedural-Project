using UnityEngine;

/// <summary>
/// Controls an individual debris chunk's lifetime and visual fade-out.
/// Relies on Rigidbody2D for movement and rotation.
/// </summary>
[DisallowMultipleComponent]
public class DebrisChunk2D : MonoBehaviour
{
    [Header("Lifetime Settings")]
    [Tooltip("Total time before this chunk is destroyed.")]
    [SerializeField] private float _lifetime = 1.2f;

    [Tooltip("Duration of the fade-out effect at the end of its life.")]
    [SerializeField] private float _fadeDuration = 0.3f;

    private SpriteRenderer _spriteRenderer;
    private Rigidbody2D _rb;
    private Color _initialColor = Color.white;
    private float _timer;
    private bool _hasSpriteRenderer;

    private void Awake()
    {
        _spriteRenderer = GetComponent<SpriteRenderer>();
        _rb = GetComponent<Rigidbody2D>();

        if (_spriteRenderer != null)
        {
            _hasSpriteRenderer = true;
            _initialColor = _spriteRenderer.color;
        }
    }

    private void Update()
    {
        _timer += Time.deltaTime;

        // Start fading out when approaching the end of lifetime
        if (_hasSpriteRenderer && _timer >= (_lifetime - _fadeDuration))
        {
            float fadeProgress = (_lifetime - _timer) / Mathf.Max(_fadeDuration, 0.0001f);
            float currentAlpha = Mathf.Clamp01(fadeProgress) * _initialColor.a;

            Color fadeColor = _initialColor;
            fadeColor.a = currentAlpha;
            _spriteRenderer.color = fadeColor;
        }

        // Destroy when lifetime has elapsed
        if (_timer >= _lifetime)
        {
            Destroy(gameObject);
        }
    }

    /// <summary>
    /// Optional initialization to override inspector defaults from a spawner.
    /// </summary>
    public void Initialize(float lifetime, float fadeDuration)
    {
        _lifetime = Mathf.Max(0.05f, lifetime);
        _fadeDuration = Mathf.Clamp(fadeDuration, 0f, _lifetime);
        _timer = 0f;
    }
}