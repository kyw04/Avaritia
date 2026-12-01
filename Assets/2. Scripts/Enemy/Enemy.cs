using System.Collections;
using UnityEngine;

public enum EnemySize
{
    Normal,
    Large,
}

public class Enemy : Entity, IStateOwner<Enemy>, IObserver<EntityDamagedEvent>
{
    public Enemy Owner { get; private set; }
    public IStateMachine Machine { get; private set; }
    public Transform Target { get; private set; }
    public bool HasTarget => Target != null;
    private StateManager stateManager;

    private const float ChangeFaceDelay = 0.5f;
    private float changeFaceTime;
    // 순찰 범위는 스폰 포인트(EntitySpawnPoint)가 정해 준다. 정해 주지 않으면 0이라 제자리에 선다.
    private Vector2 patrolSize;
    // 순찰 폭이 0이어도 중심에 도착했다고 판정할 여유 거리
    private const float PatrolArriveDistance = 0.1f;
    // 추격 대상과 x 차이가 이 안이면 방향을 바꾸지 않고 멈춘다.
    private const float ChaseStopDistance = 0.1f;
    // 이 속도보다 느리면 걷기 대신 대기 애니메이션을 튼다.
    private const float MoveAnimationSpeed = 0.05f;
    // 낭떠러지 검사 레이를 몸 앞쪽 끝/발바닥에서 이만큼 떨어뜨려 쏜다.
    private const float LedgeProbeOffset = 0.1f;
    // 뒷걸음질할 때의 이동 속도 배율
    private const float RetreatSpeedMultiplier = 0.5f;
    // 뒷걸음질할 때는 이 높이보다 깊은 단차를 낭떠러지로 보고 내려가지 않는다.
    private const float RetreatMaxDropHeight = 0.1f;
    // 앞쪽 발밑으로 이 높이 안에 바닥/발판이 있을 때만 내려간다. 더 깊으면 낭떠러지로 보고 돌아서거나 멈춘다.
    [SerializeField] private float maxDropHeight = 1f;
    // 추격 중 낭떠러지나 벽에 막혀 이 시간 동안 못 가면 추격을 포기하고 순찰 구역으로 돌아간다.
    [SerializeField] private float chaseGiveUpTime = 2f;
    // 추격을 포기한 뒤 이 시간 동안은 대상을 찾지 않는다(근접 감지 포함). 포기 직후 다시 쫓는 반복을 막는다.
    [SerializeField] private float giveUpSearchCooldown = 1f;
    // 벽 감지 위치. 몸 중심 기준이며 x는 바라보는 방향 쪽(왼쪽을 보면 뒤집힌다). 몸 앞쪽 끝보다 조금 앞에 둔다.
    [SerializeField] private Vector2 wallCheckOffset = new(1.1f, 0.1f);
    private const float WallCheckRadius = 0.15f;
    [SerializeField] private LayerMask viewLayerMask;
    [SerializeField, Range(0, 360)] private int viewAngle;
    [SerializeField] private float viewRadius;
    [SerializeField] private float alertRadius;
    [SerializeField] private EnemySize size;
    // 켜면 걷지 않고 제자리에서 대상만 바라본다(포탑 등). 아군이 돼도 플레이어를 따라가지 않는다.
    [SerializeField] private bool stationary;
    // 아군이 되면 적과 구분되도록 스프라이트에 입히는 색
    [SerializeField] private Color allyColor = new(0.5f, 1f, 0.5f, 1f);

    // 아군 전환 시 바꾼 값을 풀 재사용(OnSpawn) 때 되돌리기 위한 원래 값
    private int hostileLayer;
    private LayerMask hostileViewLayerMask;
    private Transform leader;
    private SpriteRenderer[] spriteRenderers;
    private Color[] hostileColors;
    private Collider2D bodyCollider;
    private int groundMask;
    private int wallMask;
    private readonly System.Collections.Generic.List<Collider2D> viewCandidates = new();
    private float blockedTime;
    private float searchBlockedUntil;
    private bool canChangeFace;

    // 순찰 폭이 0이면 순찰하지 않고 순찰 중심에 서 있는다(테스트용 허수아비 등).
    public bool ShouldHoldPosition => patrolSize.x <= 0f && IsInPatrolArea(transform.position);
    public EnemySize Size => size;
    public bool IsAlly { get; private set; }
    public Vector2 PatrolCenter { get; private set; }
    
    public override int LookDirection => transform.right.x >= 0 ? 1 : -1;

    // Machine is built here too (not just OnSpawn) so a directly scene-placed
    // (non-pooled) instance still gets a working state machine — OnSpawn only
    // fires for pool-spawned instances. OnSpawn unregisters it and restarts the
    // same instance on every pool (re)spawn instead of rebuilding it.
    protected override void Awake()
    {
        base.Awake();
        hostileLayer = gameObject.layer;
        hostileViewLayerMask = viewLayerMask;
        bodyCollider = GetComponent<Collider2D>();
        groundMask = LayerMask.GetMask("Floor", "Platform");
        wallMask = LayerMask.GetMask("Wall", "Floor");
        spriteRenderers = GetComponentsInChildren<SpriteRenderer>(true);
        hostileColors = new Color[spriteRenderers.Length];
        for (int i = 0; i < spriteRenderers.Length; i++)
            hostileColors[i] = spriteRenderers[i].color;
        Owner = this;
        stateManager = StateManager.Instance;
        PatrolCenter = transform.position;
        Machine = new EnemyStateMachine(Owner);
        Machine.Init();
    }

    public override void OnSpawn()
    {
        base.OnSpawn();
        if (Machine != null) stateManager.Unregister(Machine);
        PatrolCenter = transform.position;
        patrolSize = Vector2.zero;
        Target = null;
        blockedTime = 0f;
        searchBlockedUntil = 0f;
        IsAlly = false;
        leader = null;
        gameObject.layer = hostileLayer;
        viewLayerMask = hostileViewLayerMask;
        Rb.simulated = true;
        canChangeFace = true;
        for (int i = 0; i < spriteRenderers.Length; i++)
            spriteRenderers[i].color = hostileColors[i];
        ((EnemyStateMachine)Machine).Restart();
    }

    protected override void Update()
    {
        base.Update();
        // 아군은 순찰 범위가 플레이어를 따라다녀 플레이어 곁을 맴돌다 적이 보이면 싸운다.
        if (IsAlly && leader != null && !stationary)
            PatrolCenter = leader.position;

        if (changeFaceTime <= Time.time)
            canChangeFace = true;
        
        PublishLocomotionAnimation();
    }

    // 넉백으로 순찰 구역 가로 경계에 닿으면 벽에 부딪힌 것처럼 바깥쪽 가로 속도를 없앤다(띄우는 힘은 그대로).
    // 순찰 폭이 0인 적(제자리)은 구역이 점이라 넉백 자체가 막히므로 제외한다.
    private void FixedUpdate()
    {
        if (!IsKnockedBack || patrolSize.x <= 0f)
            return;

        float offset = Rb.position.x - PatrolCenter.x;
        float velocityX = Rb.linearVelocityX;
        if (Mathf.Abs(offset) >= patrolSize.x / 2f && velocityX * offset > 0f)
            Rb.linearVelocity = new Vector2(0f, Rb.linearVelocityY);
    }

    // 걷기/대기 애니메이션. 공격 중이나 사망 후에는 그쪽 모션을 덮지 않는다.
    // 피격 경직 중에는 EntityAnimator가 행동 제한을 보고 무시한다.
    private void PublishLocomotionAnimation()
    {
        if (IsDead || IsAttacking)
            return;

        float speed = Mathf.Abs(Rb.linearVelocityX);
        if (speed > MoveAnimationSpeed)
            EntityEventRouter.Raise(new EntityMovedEvent(this, speed));
        else
            EntityEventRouter.Raise(new EntityIdleEvent(this));
    }

    private void OnEnable() => Events.Subscribe<EntityDamagedEvent>(this);
    private void OnDisable() => Events.Unsubscribe<EntityDamagedEvent>(this);

    // 맞으면(지속 피해 등 NoInterrupt 제외) 피격 경직. 죽는 피해면 사망 처리에 맡기고, 피격 모션이 없거나
    // 경직 무시 버프(NoHitStunEffect)가 걸린 적은 경직하지 않는다.
    public void OnNotify(EntityDamagedEvent e)
    {
        if (e.Source == this && !e.Info.Has(DamageFlags.NoInterrupt) && CurrentHealth > 0
            && Feedbacks.Hit.animClip != null && !IgnoresHitStun)
            Machine.ChangeState<EnemyHitState>();
    }

    // 플레이어와 같은 레이어로 옮겨 적들이 플레이어처럼 노리게 하고, 원래 자기 레이어(적)를 노리게 한다.
    // 스탯은 퍼센트 버프로 깎아 OnSpawn(ResetEntityState)에서 버프가 비워지면 원래대로 돌아간다.
    public void ConvertToAlly(Transform newLeader, float statMultiplier)
    {
        IsAlly = true;
        leader = newLeader;
        gameObject.layer = newLeader.gameObject.layer;
        viewLayerMask = 1 << hostileLayer;
        foreach (var r in spriteRenderers)
            r.color = allyColor;

        float percent = (statMultiplier - 1f) * 100f;
        foreach (var stat in statDataAsset.stats)
            if (stat.statType != StatType.CurrentHealth)
                ApplyBuff(this, stat.statType, BuffValueType.Percent, percent, 0f);

        // 적일 때 걸린 기절 등은 아군이 되면서 풀어 준다.
        Debuffs.ClearAll();
        Target = null;
        Machine.ChangeState<EnemyPatrolState>();
        EventBus.Publish(new EnemyConvertedEvent(this));
    }

    public override LayerMask ResolveTargetLayer(LayerMask mask) =>
        IsAlly ? (mask & ~hostileViewLayerMask) | (1 << hostileLayer) : mask;

    public void Move()
    {
        if (stationary)
        {
            FaceTarget();
            if (!IsKnockedBack)
                Rb.linearVelocity = new Vector2(0, Rb.linearVelocityY);
            return;
        }

        if (HasTarget)
        {
            // 대상과 x가 거의 같으면(겹치거나 머리 위) 지나쳤다 돌아서기를 반복하지 않도록 멈춘다.
            float dx = Target.position.x - transform.position.x;
            if (Mathf.Abs(dx) <= ChaseStopDistance)
            {
                Rb.linearVelocity = new Vector2(0, Rb.linearVelocityY);
                return;
            }

            Face(dx > 0 ? 1 : -1);
        }

        // 앞이 낭떠러지나 벽이면 걷지 않는다. 추격 중이면 그 자리에서 대상을 바라보며 기다린다.
        // 추격 중에는 순찰 구역 경계도 벽처럼 보고 밖으로 나가지 않는다.
        if (IsLedgeAhead() || IsWallAhead() || (HasTarget && IsPatrolEdgeAhead()))
        {
            if (!IsKnockedBack)
                Rb.linearVelocity = new Vector2(0, Rb.linearVelocityY);
            if (HasTarget)
                WaitWhileBlocked();
            return;
        }

        blockedTime = 0f;
        Move((Vector2)transform.right);
    }

    // 바라보는 쪽 wallCheckOffset 위치에 벽/바닥 타일이 있으면 벽이다. 일방향 발판은 벽으로 보지 않는다.
    public bool IsWallAhead() => IsWallAt(LookDirection);

    private bool IsWallAt(int direction) => Physics2D.OverlapCircle(WallCheckPointAt(direction), WallCheckRadius, wallMask);

    private Vector2 WallCheckPoint => WallCheckPointAt(LookDirection);

    private Vector2 WallCheckPointAt(int direction) =>
        (Vector2)transform.position + new Vector2(wallCheckOffset.x * direction, wallCheckOffset.y);

    // 바라보는 쪽 발 앞에서 아래로 쏴서 maxDropHeight 안에 바닥/발판이 없으면 낭떠러지다.
    public bool IsLedgeAhead() => IsLedgeAt(LookDirection, maxDropHeight);

    private bool IsLedgeAt(int direction, float dropHeight)
    {
        var bounds = bodyCollider.bounds;
        var origin = new Vector2(
            bounds.center.x + direction * (bounds.extents.x + LedgeProbeOffset),
            bounds.min.y + LedgeProbeOffset);
        return !Physics2D.Raycast(origin, Vector2.down, dropHeight + LedgeProbeOffset, groundMask);
    }

    // 낭떠러지나 벽에 막힌 채 chaseGiveUpTime이 지나면 추격을 포기하고 순찰 구역으로 돌아간다.
    private void WaitWhileBlocked()
    {
        blockedTime += Time.fixedDeltaTime;
        if (blockedTime < chaseGiveUpTime)
            return;

        blockedTime = 0f;
        searchBlockedUntil = Time.time + giveUpSearchCooldown;
        Machine.ChangeState<EnemyReturnToPatrolState>();
    }
    
    public void Patrol()
    {
        if (ShouldHoldPosition)
        {
            FindTarget();
            return;
        }

        if (IsWallAhead() || IsLedgeAhead())
        {
            Machine.ChangeState<EnemyTurnState>();
            return;
        }
        
        if (!IsInPatrolArea(transform.position))
        {
            FaceTowardPatrolCenter();
        }

        FindTarget();
    }

    public bool IsInPatrolArea(Vector2 targetPosition)
    {
        Vector2 half = Vector2.Max(patrolSize / 2f, Vector2.one * PatrolArriveDistance);
        return Mathf.Abs(targetPosition.x - PatrolCenter.x) <= half.x && 
               Mathf.Abs(targetPosition.y - PatrolCenter.y) <= half.y;
    }

    // 순찰 구역 가로 경계에 닿았고(또는 넘었고) 바깥쪽을 보고 있으면 true.
    private bool IsPatrolEdgeAhead() => IsPatrolEdgeAt(LookDirection);

    private bool IsPatrolEdgeAt(int direction)
    {
        float halfWidth = Mathf.Max(patrolSize.x / 2f, PatrolArriveDistance);
        float offset = transform.position.x - PatrolCenter.x;
        return Mathf.Abs(offset) >= halfWidth && (offset > 0 ? 1 : -1) == direction;
    }

    // 스폰 포인트가 스폰 직후 순찰 범위를 정해 준다. 풀 재사용(OnSpawn) 때 크기 0, 중심은 제자리로 초기화된다.
    public void SetPatrolArea(Vector2 center, Vector2 size)
    {
        PatrolCenter = center;
        patrolSize = size;
    }

    public void TurnAround() => Face(-LookDirection);

    public void FaceTowardPatrolCenter() => Face(PatrolCenter.x > transform.position.x ? 1 : -1);

    // 바라보는 방향을 바꾸는 곳은 모두 여기를 거친다. 방향 전환이 막혀 있으면(기절 등) 그대로 둔다.
    // 콜라이더가 한쪽으로 치우쳐 있으면 뒤집을 때 몸이 옮겨져 벽에 박히므로, 콜라이더 중심을 축으로 돌도록 위치를 보정한다.
    private void Face(int direction)
    {
        int look = direction > 0 ? 1 : -1;
        if (!canChangeFace || look == LookDirection || !Restrictions.Can(ActionBlock.Turn))
            return;
        canChangeFace = false;
        changeFaceTime = Time.time + ChangeFaceDelay;
        
        float shift = 2f * bodyCollider.offset.x * transform.lossyScale.x * LookDirection;
        transform.SetPositionAndRotation(
            transform.position + new Vector3(shift, 0f, 0f),
            Quaternion.Euler(0, look > 0 ? 0 : 180, 0));
    }

    // minRange보다 가까우면 물러나서 거리가 벌어진 뒤에 공격한다.
    // 더 물러날 수 없으면(벽·낭떠러지·순찰 구역 경계) 그 자리에서 공격한다. 순찰 폭이 0인 적은 순찰 구역에 묶이지 않는다.
    public bool IsInAttackRange()
    {
        var first = Abilities?.AbilityAt(0);
        if (!HasTarget || first == null) return false;
        float distance = Vector2.Distance(transform.position, Target.position);
        return distance <= first.maxRange && (distance >= first.minRange || !CanRetreat());
    }

    public bool IsTooClose()
    {
        var first = Abilities?.AbilityAt(0);
        return HasTarget && first != null && Vector2.Distance(transform.position, Target.position) < first.minRange;
    }

    // 대상을 바라본 채 대상 반대쪽으로 이동 속도의 RetreatSpeedMultiplier만큼 뒷걸음질한다.
    public void Retreat()
    {
        FaceTarget();
        if (!CanRetreat())
        {
            Rb.linearVelocity = new Vector2(0, Rb.linearVelocityY);
            return;
        }
        Move(new Vector2(RetreatDirection * RetreatSpeedMultiplier, 0f));
    }

    private int RetreatDirection => Target.position.x > transform.position.x ? -1 : 1;

    // 뒷걸음질은 떨어지지 않도록 maxDropHeight 대신 RetreatMaxDropHeight로 낭떠러지를 본다.
    // 순찰 폭이 0인 적은 순찰 구역 경계를 보지 않는다.
    private bool CanRetreat()
    {
        if (stationary || !HasTarget) return false;
        int direction = RetreatDirection;
        return !IsLedgeAt(direction, RetreatMaxDropHeight) && !IsWallAt(direction)
            && (patrolSize.x <= 0f || !IsPatrolEdgeAt(direction));
    }

    public bool CanAttack()
    {
        var first = Abilities.AbilityAt(0);
        return first != null && Restrictions.Can(ActionBlock.Attack) && !Abilities.IsOnCooldown(first) && CanReachTarget(first);
    }

    // 좌우로만 쏘는 공격(RangedAttackStrategy.horizontalOnly)이면 대상이 총구 높이에 있을 때만 공격한다.
    private bool CanReachTarget(AbilityData ability)
    {
        foreach (var effect in ability.effects)
            if (effect is AttackEffect attack && attack.attackData != null && !attack.attackData.CanReach(this, Target))
                return false;
        return true;
    }

    // 첫 번째 스킬이 쓰는 공격 데이터(AttackEffect). 없으면 null.
    public AttackData FirstAttackData
    {
        get
        {
            var first = Abilities?.AbilityAt(0);
            if (first == null) return null;
            foreach (var effect in first.effects)
                if (effect is AttackEffect attack && attack.attackData != null)
                    return attack.attackData;
            return null;
        }
    }

    // 공격 중 이동(AttackData.canMove). 바라보는 쪽으로 speed만큼 밀고, 앞이 낭떠러지·벽·순찰 구역 경계면 멈춘다.
    public void MoveForward(float speed)
    {
        if (stationary || IsKnockedBack)
            return;

        bool blocked = IsLedgeAhead() || IsWallAhead() || (patrolSize.x > 0f && IsPatrolEdgeAhead());
        if (blocked || !Restrictions.Can(ActionBlock.Move))
            speed = 0f;
        Rb.linearVelocity = new Vector2(LookDirection * speed, Rb.linearVelocityY);
    }

    public void Attack() => Abilities.TryActivate(Abilities.AbilityAt(0), new AbilityContext { Caster = this, Target = Target });

    public void FaceTarget()
    {
        if (!HasTarget) return;
        Face(Target.position.x > transform.position.x ? 1 : -1);
    }

    public void ClearTarget() => Target = null;

    public void FindTarget()
    {
        // 화면 전환 중에는 플레이어가 안 보이는 것처럼 굴어 전투에 들어가지 않는다.
        if (Time.time < searchBlockedUntil || ScreenTransition.HidesPlayer)
        {
            Target = null;
            return;
        }

        var currentPos = transform.position;

        // 경계 반경 안에 들어오면 방향과 시야에 상관없이 바로 알아챈다.
        var alerted = Physics2D.OverlapCircle(currentPos, alertRadius, viewLayerMask);
        if (alerted != null)
        {
            Target = alerted.transform;
            Machine.ChangeState<EnemyCombatState>();
            return;
        }

        // 시야: viewRadius 안의 후보 중 바라보는 방향과의 내적이 cos(viewAngle/2) 이상이고(시야각 안),
        // 대상까지 벽/바닥 타일에 가리지 않은 첫 대상을 찾는다. 발 높이 차이에 흔들리지 않도록 콜라이더 중심끼리 잰다.
        float minDot = Mathf.Cos(viewAngle * 0.5f * Mathf.Deg2Rad);
        Vector2 eye = bodyCollider.bounds.center;
        var filter = new ContactFilter2D { useLayerMask = true, layerMask = viewLayerMask };
        Physics2D.OverlapCircle(currentPos, viewRadius, filter, viewCandidates);
        foreach (var candidate in viewCandidates)
        {
            Vector2 targetPoint = candidate.bounds.center;
            if (Vector2.Dot(transform.right, (targetPoint - eye).normalized) < minDot)
                continue;

            bool blocked = Physics2D.Linecast(eye, targetPoint, wallMask);
#if UNITY_EDITOR
            Debug.DrawLine(eye, targetPoint, blocked ? Color.red : Color.green);
#endif
            if (blocked)
                continue;

            Target = candidate.transform;
            Machine.ChangeState<EnemyCombatState>();
            return;
        }

        Target = null;
    }

    private void OnDrawGizmosSelected()
    {
        var currentPos = transform.position;
        Gizmos.color = Color.gray2;
        Gizmos.DrawWireSphere(currentPos, alertRadius);
        // 시야 부채꼴은 양 끝 선만 그린다.
        var halfAngle = viewAngle / 2f;
        Gizmos.DrawRay(currentPos, Quaternion.Euler(0, 0, -halfAngle) * transform.right * viewRadius);
        Gizmos.DrawRay(currentPos, Quaternion.Euler(0, 0, halfAngle) * transform.right * viewRadius);

        Gizmos.color = Color.forestGreen;
        Gizmos.DrawWireSphere(WallCheckPoint, WallCheckRadius);
        
        Gizmos.color = IsInAttackRange() ? Color.red : Color.blue;
        var first = abilities[0];
        if (first != null)
        {
            Gizmos.DrawWireSphere(transform.position, first.maxRange);
            if (first.minRange > 0f)
                Gizmos.DrawWireSphere(transform.position, first.minRange);
        }
    }

    public override void Die()
    {
        if (!TryMarkDead()) return;
        Machine.ChangeState<EnemyDeadState>();
        stateManager.Unregister(Machine);

        var clip = Feedbacks.Death.animClip;
        if (clip != null)
            StartCoroutine(DespawnAfter(clip.length));
        else
            ObjectPoolManager.Instance.Despawn(gameObject);
    }

    // 사망 모션이 끝난 뒤 풀에 돌려보낸다. 그 전에 풀에 먼저 돌아가면(방 이동 등) 비활성화로 코루틴도 멈춘다.
    private IEnumerator DespawnAfter(float delay)
    {
        yield return new WaitForSeconds(delay);
        ObjectPoolManager.Instance.Despawn(gameObject);
    }

    private void OnDestroy()
    {
        stateManager.Unregister(Machine);
    }
}
