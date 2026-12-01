using System;
using System.Collections;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// 테두리부터 원으로 어두워지고, 작업·로드가 끝나고 잠시 뒤 중앙부터 원으로 밝아지는 화면 전환.
// 전환 중 Gameplay·UI 입력을 막고, 열리는 도중 inputUnlockProgress에서 먼저 푼다. 게임은 멈추지 않는다. 시간은 모두 unscaled.
public class ScreenTransition : Singleton<ScreenTransition>
{
    private static readonly int ProgressId = Shader.PropertyToID("_Progress");
    private static readonly int SoftnessId = Shader.PropertyToID("_Softness");

    [SerializeField] private Image image;
    [SerializeField] private float closeDuration = 0.5f;
    [SerializeField] private float holdDuration = 1f;
    [SerializeField] private float openDuration = 1f;
    // 원 경계가 흐려지는 폭(화면 높이 기준).
    [SerializeField] private float softness = 0.15f;
    // 열림 중 progress가 이 값 이상이 되면 Gameplay 입력을 푼다.
    [SerializeField, Range(0f, 1f)] private float inputUnlockProgress = 0.8f;

    private Material material;

    public bool IsPlaying { get; private set; }
    // 전환 중 적이 플레이어를 못 보게 하는 신호(Gameplay 입력이 막혀 있는 동안 true).
    public static bool HidesPlayer { get; private set; }

    private struct InputState
    {
        public bool gameplay;
        public bool ui;
    }

    protected override void OnAwake()
    {
        // 프리팹 머티리얼을 직접 건드리면 에셋이 바뀌므로 인스턴스를 쓴다.
        material = new Material(image.material);
        image.material = material;
        material.SetFloat(SoftnessId, softness);
        image.raycastTarget = true;
        SetProgress(1f);
    }

    private void OnDestroy()
    {
        // 중복이라 지워지는 인스턴스는 OnAwake를 거치지 않아 material이 없다.
        if (material != null)
            Destroy(material);
    }

    // 같은 씬 안에서의 전환. 검은 화면에서 midAction을 실행한다.
    public void Play(Action midAction)
    {
        if (IsPlaying) return;
        StartCoroutine(PlayRoutine(midAction));
    }

    // 씬을 비동기로 불러오는 전환. 로드가 끝난 뒤 새 씬에서 hold·열림을 진행한다.
    public void PlayScene(string sceneName)
    {
        if (IsPlaying) return;
        StartCoroutine(PlaySceneRoutine(sceneName));
    }

    private IEnumerator PlayRoutine(Action midAction)
    {
        IsPlaying = true;
        var before = BlockInput();

        yield return Close();

        RestoreInput(before);
        midAction?.Invoke();
        // 작업이 입력 상태를 바꾸므로(다시 시작이 Gameplay를 켬) 작업 뒤 상태를 기억한다.
        var after = BlockInput();

        // Rigidbody2D로 옮긴 플레이어 위치가 transform에 반영된 다음 프레임에 카메라를 붙인다(같은 프레임의 LateUpdate에서 갱신된다).
        yield return null;
        SnapCameras();

        yield return Reveal(after);
    }

    private IEnumerator PlaySceneRoutine(string sceneName)
    {
        IsPlaying = true;
        // 시작 화면에서는 멈출 게임이 없으므로 닫기만 한다.
        yield return Close();

        var load = SceneManager.LoadSceneAsync(sceneName);
        while (!load.isDone)
            yield return null;
        // 새 씬의 Start까지 돈 뒤에 입력 상태를 읽는다.
        yield return null;

        var state = BlockInput();

        yield return Reveal(state);
    }

    private IEnumerator Reveal(InputState state)
    {
        yield return new WaitForSecondsRealtime(holdDuration);

        bool unlocked = false;
        yield return Animate(openDuration, t => 1f - (1f - t) * (1f - t) * (1f - t), progress =>
        {
            if (unlocked || progress < inputUnlockProgress) return;
            unlocked = true;
            RestoreInput(state);
            HidesPlayer = false;
        });

        // inputUnlockProgress가 1이면 마지막 프레임에서도 못 풀 수 있어 보장한다.
        if (!unlocked)
        {
            RestoreInput(state);
            HidesPlayer = false;
        }
        IsPlaying = false;
    }

    private IEnumerator Close()
    {
        yield return Animate(closeDuration, t => 1f - t * t);
    }

    // 0→1로 흐르는 t를 progress로 바꿔 적용한다. 적용한 progress를 onProgress로도 알린다.
    private IEnumerator Animate(float duration, Func<float, float> toProgress, Action<float> onProgress = null)
    {
        for (float elapsed = 0f; elapsed < duration; elapsed += Time.unscaledDeltaTime)
        {
            float progress = toProgress(elapsed / duration);
            SetProgress(progress);
            onProgress?.Invoke(progress);
            yield return null;
        }
        float last = toProgress(1f);
        SetProgress(last);
        onProgress?.Invoke(last);
    }

    // 검은 화면에서 옮겨진 플레이어에게 시네머신 카메라가 damping 없이 바로 붙게 한다.
    private static void SnapCameras()
    {
        foreach (var cam in FindObjectsByType<CinemachineCamera>(FindObjectsSortMode.None))
            cam.PreviousStateIsValid = false;
    }

    private void SetProgress(float progress)
    {
        material.SetFloat(ProgressId, progress);
        image.enabled = progress < 1f;
    }

    // InputHandler가 씬에 있을 때만 입력 맵을 끈다(없는 시작 화면에서 새로 만들지 않는다).
    private static InputState BlockInput()
    {
        HidesPlayer = true;
        var handler = FindAnyObjectByType<InputHandler>();
        if (handler == null || handler.InputAction == null) return default;

        var map = handler.InputAction;
        var state = new InputState { gameplay = map.Gameplay.enabled, ui = map.UI.enabled };
        map.Gameplay.Disable();
        map.UI.Disable();
        return state;
    }

    private static void RestoreInput(InputState state)
    {
        var handler = FindAnyObjectByType<InputHandler>();
        if (handler == null || handler.InputAction == null) return;

        var map = handler.InputAction;
        if (state.gameplay) map.Gameplay.Enable();
        if (state.ui) map.UI.Enable();
    }
}
