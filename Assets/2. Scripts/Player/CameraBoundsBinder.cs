using Unity.Cinemachine;
using UnityEngine;

// 방이 바뀔 때 그 방의 CameraBounds를 카메라 Confiner에 연결한다.
public class CameraBoundsBinder : MonoBehaviour, IObserver<StageNodeChangedEvent>
{
    [SerializeField] private RoomContentSpawner spawner;
    [SerializeField] private CinemachineConfiner2D confiner;

    private bool dirty = true;

    private void Awake()
    {
        EventBus.Subscribe<StageNodeChangedEvent>(this);
    }

    private void OnDestroy()
    {
        EventBus.UnsubscribeAll(this);
    }

    // 같은 이벤트를 받는 RoomContentSpawner보다 먼저 불려 방이 아직 없을 수 있어 다음 LateUpdate에서 적용한다.
    public void OnNotify(StageNodeChangedEvent e) => dirty = true;

    private void LateUpdate()
    {
        if (!dirty)
            return;
        dirty = false;

        var room = spawner.CurrentRoom;
        if (room == null)
            return;

        var bounds = room.GetComponentInChildren<CameraBounds>();
        if (bounds == null)
        {
            confiner.enabled = false;
            Debug.LogWarning($"[CameraBoundsBinder] '{room.name}' 방에 CameraBounds가 없어 카메라 범위를 제한하지 않습니다.", room);
            return;
        }

        confiner.BoundingShape2D = bounds.Shape;
        confiner.InvalidateBoundingShapeCache();
        confiner.enabled = true;
    }
}
