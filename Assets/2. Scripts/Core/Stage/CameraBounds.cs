using UnityEngine;

// 방 프리팹에 붙여 카메라가 벗어나지 않을 범위를 정하는 콜라이더 표식.
[RequireComponent(typeof(Collider2D))]
public class CameraBounds : MonoBehaviour
{
    public Collider2D Shape { get; private set; }

    private void Awake()
    {
        Shape = GetComponent<Collider2D>();
        Shape.isTrigger = true;
    }
}
