using System.Collections;
using UnityEngine;

/// <summary>
/// Hybrid arm animation controller. Drives the existing Animator and blends
/// ArmPoseBlendController weights between procedural and animated proxies.
/// ArmPoseBlendController remains the sole writer of final IK targets.
/// </summary>
public class ArmAnimationController : MonoBehaviour
{
    public enum State
    {
        Procedural,
        BlendingIn,
        Attacking,
        BlendingOut
    }

    [Header("References")]
    [SerializeField] private Animator _animator;
    [SerializeField] private ArmPoseBlendController _poseBlendController;

    [Header("Animator Parameters")]
    [SerializeField] private string _attackTrigger = "Attack";
    [SerializeField] private string _attackStateName = "Attack";

    [Header("Blend Timing")]
    [SerializeField, Min(0.01f)] private float _blendInDuration = 0.12f;
    [SerializeField, Min(0.01f)] private float _blendOutDuration = 0.18f;
    [SerializeField, Range(0f, 1f)] private float _attackWeight = 1f;

    [Header("Attack Clip")]
    [SerializeField, Min(0.01f)] private float _attackDurationFallback = 0.4f;

    private State _state = State.Procedural;
    private Coroutine _routine;
    private bool _attackActive;

    public State CurrentState => _state;

    private void Reset()
    {
        _animator = GetComponent<Animator>();
        _poseBlendController = GetComponent<ArmPoseBlendController>();
    }

    private void Awake()
    {
        if (_animator == null) _animator = GetComponent<Animator>();
        if (_poseBlendController == null) _poseBlendController = GetComponent<ArmPoseBlendController>();
    }

    /// <summary>
    /// Mulai Attack. Aman dipanggil berulang; pemicu ganda diabaikan jika attack aktif.
    /// </summary>
    public void StartAttack(bool rightHand = true, bool leftHand = false)
    {
        if (_attackActive) return;
        _attackActive = true;

        if (_animator != null && !string.IsNullOrEmpty(_attackTrigger))
            _animator.SetTrigger(_attackTrigger);

        if (_routine != null) StopCoroutine(_routine);
        _routine = StartCoroutine(AttackRoutine(rightHand, leftHand));
    }

    /// <summary>
    /// Batalkan Attack yang sedang berjalan dan kembalikan ke procedural-only.
    /// </summary>
    public void CancelAttack()
    {
        if (!_attackActive) return;
        _attackActive = false;
        if (_routine != null)
        {
            StopCoroutine(_routine);
            _routine = null;
        }
        if (_animator != null)
            _animator.ResetTrigger(_attackTrigger);

        StartCoroutine(BlendOutRoutine());
    }

    /// <summary>
    /// Panggil saat senjata berubah/lepas untuk memastikan tidak ada state attack tersisa.
    /// </summary>
    public void OnWeaponChanged()
    {
        CancelAttack();
        SetWeights(0f, 0f);
        _state = State.Procedural;
    }

    private IEnumerator AttackRoutine(bool rightHand, bool leftHand)
    {
        _state = State.BlendingIn;
        float t = 0f;
        while (t < _blendInDuration)
        {
            t += Time.deltaTime;
            float w = Mathf.SmoothStep(0f, _attackWeight, t / _blendInDuration);
            SetWeights(rightHand ? w : 0f, leftHand ? w : 0f);
            yield return null;
        }
        SetWeights(rightHand ? _attackWeight : 0f, leftHand ? _attackWeight : 0f);

        _state = State.Attacking;

        // Tunggu durasi attack. Tidak mengandalkan Animation Event sebagai satu-satunya mekanisme.
        float duration = _attackDurationFallback;
        if (_animator != null)
        {
            var info = _animator.GetCurrentAnimatorStateInfo(0);
            if (info.length > 0f) duration = info.length;
        }
        yield return new WaitForSeconds(duration);

        _state = State.BlendingOut;
        yield return BlendOutRoutine();

        _attackActive = false;
        _state = State.Procedural;
        _routine = null;
    }

    private IEnumerator BlendOutRoutine()
    {
        float startR = _poseBlendController != null ? _poseBlendController.RightAnimationWeight : 0f;
        float startL = _poseBlendController != null ? _poseBlendController.LeftAnimationWeight : 0f;
        float t = 0f;
        while (t < _blendOutDuration)
        {
            t += Time.deltaTime;
            float k = 1f - Mathf.SmoothStep(0f, 1f, t / _blendOutDuration);
            SetWeights(startR * k, startL * k);
            yield return null;
        }
        SetWeights(0f, 0f);
        yield break;
    }

    private void SetWeights(float right, float left)
    {
        if (_poseBlendController == null) return;
        _poseBlendController.RightAnimationWeight = right;
        _poseBlendController.LeftAnimationWeight = left;
    }

    private void OnDisable()
    {
        if (_routine != null)
        {
            StopCoroutine(_routine);
            _routine = null;
        }
        _attackActive = false;
        SetWeights(0f, 0f);
        _state = State.Procedural;
    }
}
