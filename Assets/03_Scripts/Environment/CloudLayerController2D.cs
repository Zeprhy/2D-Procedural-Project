using UnityEngine;

/// <summary>
/// Lightweight 2D cloud layer mover. Moves child SpriteRenderers horizontally and
/// repositions them seamlessly when they exit configured bounds.
/// No Rigidbody2D required.
/// </summary>
[DisallowMultipleComponent]
public class CloudLayerController2D : MonoBehaviour
{
    [Header("Clouds")]
    [Tooltip("Cloud sprites to move. If empty, all child SpriteRenderers are collected on enable.")]
    [SerializeField] private SpriteRenderer[] _clouds;

    [Header("Movement")]
    [Tooltip("Horizontal movement speed in world units per second.")]
    [SerializeField] private float _speed = 0.5f;

    [Tooltip("Movement direction. X is used for horizontal drift; normalized on enable.")]
    [SerializeField] private Vector2 _direction = Vector2.right;

    [Header("Bounds / Wrapping")]
    [Tooltip("Use explicit local-space X bounds. If disabled, bounds are derived from the camera or cloud extents.")]
    [SerializeField] private bool _useManualBounds = false;

    [SerializeField] private float _leftBoundX = -12f;
    [SerializeField] private float _rightBoundX = 12f;

    [Tooltip("Extra distance outside bounds before a cloud wraps.")]
    [SerializeField] private float _buffer = 2f;

    [Tooltip("When deriving bounds from camera, add this padding to the camera extents.")]
    [SerializeField] private float _cameraPadding = 2f;

    [Header("Randomization")]
    [Tooltip("Randomize starting X position inside bounds on enable.")]
    [SerializeField] private bool _randomizeStartPosition = true;

    [Tooltip("Apply a small random speed multiplier per cloud for natural variation.")]
    [SerializeField] private bool _randomizeSpeed = false;

    [SerializeField, Min(0f)] private float _speedVariance = 0.2f;

    [Tooltip("Randomize Y within +/- this range around each cloud's initial local Y.")]
    [SerializeField, Min(0f)] private float _verticalJitter = 0f;

    private float[] _speedMultipliers;
    private float[] _baseLocalY;
    private Vector3 _moveDirection;

    private void OnEnable()
    {
        CacheClouds();
        CacheDirection();
        CachePerCloudData();
        ApplyInitialRandomization();
    }

    private void OnValidate()
    {
        if (_rightBoundX < _leftBoundX)
            _rightBoundX = _leftBoundX;

        _buffer = Mathf.Max(0f, _buffer);
        _cameraPadding = Mathf.Max(0f, _cameraPadding);
        _speedVariance = Mathf.Max(0f, _speedVariance);
        _verticalJitter = Mathf.Max(0f, _verticalJitter);
        CacheDirection();
    }

    private void Update()
    {
        if (_clouds == null || _clouds.Length == 0)
        {
            CacheClouds();
            CachePerCloudData();
            if (_clouds == null || _clouds.Length == 0)
                return;
        }

        float leftBound;
        float rightBound;
        GetBounds(out leftBound, out rightBound);

        float minX = leftBound - _buffer;
        float maxX = rightBound + _buffer;
        float wrapWidth = maxX - minX;
        if (wrapWidth <= 0.0001f)
            return;

        float deltaTime = Time.deltaTime;
        if (deltaTime <= 0f)
            return;

        Vector3 baseStep = _moveDirection * (_speed * deltaTime);

        for (int i = 0; i < _clouds.Length; i++)
        {
            SpriteRenderer cloud = _clouds[i];
            if (cloud == null)
                continue;

            float multiplier = 1f;
            if (_speedMultipliers != null && i < _speedMultipliers.Length)
                multiplier = _speedMultipliers[i];

            Vector3 pos = cloud.transform.localPosition;
            pos += baseStep * multiplier;

            if (pos.x > maxX)
                pos.x -= wrapWidth;
            else if (pos.x < minX)
                pos.x += wrapWidth;

            cloud.transform.localPosition = pos;
        }
    }

    /// <summary>
    /// Recollects child SpriteRenderers into the cloud array.
    /// </summary>
    [ContextMenu("Collect Child Clouds")]
    public void CollectChildClouds()
    {
        _clouds = GetComponentsInChildren<SpriteRenderer>(true);
        CachePerCloudData();
    }

    private void CacheClouds()
    {
        if (_clouds != null && _clouds.Length > 0)
            return;

        _clouds = GetComponentsInChildren<SpriteRenderer>(true);
    }

    private void CacheDirection()
    {
        Vector2 dir = _direction;
        if (dir.sqrMagnitude <= 0.0001f)
            dir = Vector2.right;

        _moveDirection = new Vector3(dir.normalized.x, 0f, 0f);
    }

    private void CachePerCloudData()
    {
        int count = _clouds != null ? _clouds.Length : 0;
        _speedMultipliers = new float[count];
        _baseLocalY = new float[count];

        for (int i = 0; i < count; i++)
        {
            _speedMultipliers[i] = 1f;
            SpriteRenderer cloud = _clouds[i];
            _baseLocalY[i] = cloud != null ? cloud.transform.localPosition.y : 0f;
        }
    }

    private void ApplyInitialRandomization()
    {
        if (_clouds == null || _clouds.Length == 0)
            return;

        float leftBound;
        float rightBound;
        GetBounds(out leftBound, out rightBound);

        if (rightBound < leftBound)
        {
            float tmp = leftBound;
            leftBound = rightBound;
            rightBound = tmp;
        }

        for (int i = 0; i < _clouds.Length; i++)
        {
            SpriteRenderer cloud = _clouds[i];
            if (cloud == null)
                continue;

            if (_randomizeSpeed)
            {
                float variance = _speedVariance;
                _speedMultipliers[i] = Mathf.Clamp(1f + Random.Range(-variance, variance), 0.05f, 10f);
            }
            else
            {
                _speedMultipliers[i] = 1f;
            }

            Vector3 pos = cloud.transform.localPosition;

            if (_randomizeStartPosition)
                pos.x = Random.Range(leftBound, rightBound);

            if (_verticalJitter > 0f)
            {
                float baseY = (_baseLocalY != null && i < _baseLocalY.Length) ? _baseLocalY[i] : pos.y;
                pos.y = baseY + Random.Range(-_verticalJitter, _verticalJitter);
            }

            cloud.transform.localPosition = pos;
        }
    }

    private void GetBounds(out float leftBound, out float rightBound)
    {
        if (_useManualBounds)
        {
            leftBound = _leftBoundX;
            rightBound = _rightBoundX;
            if (rightBound < leftBound)
            {
                float tmp = leftBound;
                leftBound = rightBound;
                rightBound = tmp;
            }
            return;
        }

        Camera cam = Camera.main;
        if (cam != null)
        {
            float halfHeight = cam.orthographic ? cam.orthographicSize : Mathf.Abs(cam.transform.position.z - transform.position.z) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float halfWidth = halfHeight * cam.aspect;
            Vector3 camLocal = transform.InverseTransformPoint(cam.transform.position);
            float pad = _cameraPadding;
            leftBound = camLocal.x - halfWidth - pad;
            rightBound = camLocal.x + halfWidth + pad;
            return;
        }

        if (TryGetCloudBounds(out leftBound, out rightBound))
        {
            float pad = _buffer;
            leftBound -= pad;
            rightBound += pad;
            return;
        }

        leftBound = -10f;
        rightBound = 10f;
    }

    private bool TryGetCloudBounds(out float leftBound, out float rightBound)
    {
        leftBound = 0f;
        rightBound = 0f;
        bool hasAny = false;

        if (_clouds == null)
            return false;

        for (int i = 0; i < _clouds.Length; i++)
        {
            SpriteRenderer cloud = _clouds[i];
            if (cloud == null)
                continue;

            float x = cloud.transform.localPosition.x;
            float ext = cloud.bounds.extents.x;
            float min = x - ext;
            float max = x + ext;

            if (!hasAny)
            {
                leftBound = min;
                rightBound = max;
                hasAny = true;
            }
            else
            {
                if (min < leftBound) leftBound = min;
                if (max > rightBound) rightBound = max;
            }
        }

        return hasAny;
    }
#if UNITY_EDITOR
    private void OnDrawGizmosSelected()
    {
        float leftBound;
        float rightBound;
        GetBounds(out leftBound, out rightBound);

        Vector3 leftTop = transform.TransformPoint(new Vector3(leftBound, 2f, 0f));
        Vector3 leftBottom = transform.TransformPoint(new Vector3(leftBound, -2f, 0f));
        Vector3 rightTop = transform.TransformPoint(new Vector3(rightBound, 2f, 0f));
        Vector3 rightBottom = transform.TransformPoint(new Vector3(rightBound, -2f, 0f));

        Gizmos.color = new Color(0.6f, 0.9f, 1f, 0.9f);
        Gizmos.DrawLine(leftTop, leftBottom);
        Gizmos.DrawLine(rightTop, rightBottom);
    }
#endif
}