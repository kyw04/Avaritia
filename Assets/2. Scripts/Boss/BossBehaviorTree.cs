using System.Collections.Generic;
using UnityEngine;

public class BossBehaviorTree : BT.BehaviorTree
{
    public BossBehaviorTree(Boss boss) : this(boss, new BT.Blackboard()) { }

    private BossBehaviorTree(Boss boss, BT.Blackboard board) : base(BuildTree(boss, board), board) { }

    private static BT.Node BuildTree(Boss boss, BT.Blackboard board)
    {
        return new BT.Selector(

            new BT.Sequence(
                new BT.Condition(() => boss.CurrentHealth <= 0),
                new BT.Action(() =>
                {
                    boss.Die();
                    return BT.NodeStatus.Success;
                })
            ),

            new BT.Sequence(

                new BT.Action(() =>
                {
                    float dist = boss.Target != null
                        ? Vector2.Distance(boss.transform.position, boss.Target.position)
                        : float.MaxValue;
                    board.Set(BBKey.TargetDistance, dist);
                    board.Set(BBKey.AvailableAttacks, boss.Abilities.GetAvailableAbilities(dist));

                    return BT.NodeStatus.Success;
                }),

                new BT.Selector(

                    new BT.Sequence(
                        new BT.Condition(() => boss.IsAttacking),
                        new BT.Action(() => BT.NodeStatus.Running)
                    ),

                    // 화면 전환 중에는 플레이어가 안 보이는 것처럼 제자리에 선다(진행 중인 공격은 위에서 끝까지 둔다).
                    new BT.Sequence(
                        new BT.Condition(() => ScreenTransition.HidesPlayer),
                        new BT.Action(() =>
                        {
                            boss.StopMoving();
                            boss.PublishLocomotionAnimation();
                            return BT.NodeStatus.Running;
                        })
                    ),

                    new BT.Sequence(
                        new BT.Condition(() =>
                            board.Get<List<AbilityData>>(BBKey.AvailableAttacks).Count > 0),
                        new BT.Action(() =>
                        {
                            var available = board.Get<List<AbilityData>>(BBKey.AvailableAttacks);
                            var randomIndex = Random.Range(0, available.Count);
                            boss.FlipToTarget();
                            boss.StopMoving();
                            boss.Abilities.TryActivate(available[randomIndex], new AbilityContext { Caster = boss, Target = boss.Target });

                            return BT.NodeStatus.Running;
                        })
                    ),

                    new BT.Action(() =>
                    {
                        boss.MoveToTarget();
                        boss.PublishLocomotionAnimation();

                        return BT.NodeStatus.Running;
                    })
                )
            )
        );
    }
}
