namespace CombatSolver;

internal readonly record struct MultiplayerPlanValue(bool Comparable, bool Won, bool Dead,
    int Hp, int MaxHp, int HpLost, int DeathSaves, int EnemyHp, int AliveEnemies,
    int TeamSurvivors, int Potions, int PotionCost, int Progress, int Cycle)
{
    public int PeerHpLoss { get; init; }
    public int PeerHp { get; init; }
    public long LocalDamage { get; init; }
    public long TotalDamage { get; init; }
    public long UnattributedDamage { get; init; }

    public bool SurvivingVictory => Won && !Dead;

    public bool MeetsStageObjective(MultiplayerContributionObjective objective, int comparisonCycle)
        => Comparable && !Dead && (Won || comparisonCycle == objective.RemainingCycles && Progress >= objective.TargetDamage);

    public int HealthCost(int rootHp, int rootMaxHp)
        => Math.Max(0, rootHp - Hp) + Math.Max(0, rootMaxHp - MaxHp);
}

internal static class MultiplayerQuotaSelection
{
    public static double ResourceCost(MultiplayerPlanValue value, MultiplayerContributionObjective objective,
        int rootHp, int rootMaxHp)
        => value.HealthCost(rootHp, rootMaxHp) + value.PeerHpLoss + value.PotionCost
            + value.DeathSaves * Math.Max(1, rootHp)
            + Math.Max(0, objective.ParticipantCount - value.TeamSurvivors) * Math.Max(1, rootHp);

    public static double Cost(MultiplayerPlanValue value, MultiplayerContributionObjective objective,
        int rootHp, int rootMaxHp, double? scoredProgress = null)
        => ResourceCost(value, objective, rootHp, rootMaxHp)
            + (value.Won ? 0 : objective.DeficitCost(scoredProgress ?? value.Progress, rootHp));

    public static bool Dominates(MultiplayerPlanValue left, MultiplayerPlanValue right,
        int rootHp, int rootMaxHp)
        => left.Comparable && right.Comparable && left.Cycle == right.Cycle
            && left.Won == right.Won && left.Dead == right.Dead
            && left.Progress >= right.Progress && left.EnemyHp <= right.EnemyHp
            && left.AliveEnemies <= right.AliveEnemies && left.Hp >= right.Hp
            && left.PeerHpLoss <= right.PeerHpLoss && left.PeerHp >= right.PeerHp
            && left.MaxHp >= right.MaxHp && left.HpLost <= right.HpLost
            && left.DeathSaves <= right.DeathSaves && left.TeamSurvivors >= right.TeamSurvivors
            && left.Potions <= right.Potions && left.PotionCost <= right.PotionCost
            && (left.Progress > right.Progress || left.EnemyHp < right.EnemyHp
                || left.HealthCost(rootHp, rootMaxHp) < right.HealthCost(rootHp, rootMaxHp)
                || left.PeerHpLoss < right.PeerHpLoss || left.PeerHp > right.PeerHp
                || left.PotionCost < right.PotionCost || left.TeamSurvivors > right.TeamSurvivors);
}
