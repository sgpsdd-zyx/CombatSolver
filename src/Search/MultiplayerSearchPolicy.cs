using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Potions;

namespace CombatSolver;

internal sealed record MultiplayerSearchPolicy(
    int? Horizon = null,
    IReadOnlyList<IReadOnlyList<PlanAction>>? PreviousRoutes = null)
{
    internal const int LongHorizonBudgetMultiplier = 2;

    public MultiplayerContributionObjective? Objective { get; init; }
    public bool CreditSharedDamage { get; init; } = true;
    public MultiplayerTurnSetup? TurnSetup { get; init; }

    internal static short DefaultPotionCost(HotCustomPotionId id, PotionRarity rarity, bool renewableRock,
        int maxHp, int healPercent, short customCost = 0)
    {
        if (rarity == PotionRarity.Token || id == HotCustomPotionId.PotionShapedRock && renewableRock)
            return 0;
        int cost = id switch
        {
            HotCustomPotionId.Ambergris => Math.Max(18, (int)Math.Ceiling(maxHp * 0.4m)),
            HotCustomPotionId.BloodPotion => Math.Max(9, (int)(maxHp * ((healPercent > 0 ? healPercent : 20) / 100m)) + 1),
            HotCustomPotionId.RegenPotion or HotCustomPotionId.EntropicBrew or HotCustomPotionId.FruitJuice
                or HotCustomPotionId.PotionShapedRock => 9,
            HotCustomPotionId.None => customCost > 0 ? customCost : PotionHpThresholds.DefaultStandard,
            _ => HotPotionCatalog.Get(id).BaseStrategicHpCost,
        };
        return (short)Math.Clamp(cost, 0, short.MaxValue);
    }

    public SolverSearchProfile ResolveSearchProfile(SearchPolicySnapshot policy)
    {
        SolverSearchProfile profile = policy.Profile;
        if (policy.BudgetOverrideMilliseconds is { } budget)
            return profile with { SoftTimeBudgetMilliseconds = budget };
        if (policy.FixedBudget) return profile;
        // Spend the extra work once per manual request; explicit test budgets stay exact.
        return profile with
        {
            MaxExpandedNodes = (int)Math.Min(int.MaxValue, (long)profile.MaxExpandedNodes * LongHorizonBudgetMultiplier),
            SoftTimeBudgetMilliseconds = (int)Math.Min(int.MaxValue,
                (long)profile.SoftTimeBudgetMilliseconds * LongHorizonBudgetMultiplier),
        };
    }

    internal int ResolveHorizon(bool lastSurvivor, bool boss) =>
        Horizon ?? (lastSurvivor ? (boss ? 40 : 28) : 14);

    public SearchPolicySnapshot Apply(SearchPolicySnapshot policy)
    {
        if (Horizon is < 1 or > 14)
            throw new ArgumentOutOfRangeException(nameof(Horizon), "An explicit cooperative window must be 1–14 cycles.");
        return policy with
        {
            Multiplayer = this,
            AdaptiveEscalationEnabled = false,
            IncludeTurnSetup = TurnSetup != null,
            IgnoreLongTermRewards = true,
            RelicTargets = [],
            TheftPolicy = null,
            Act3BossStrategy = false,
            StopAtAcceptableBattleHpLoss = false,
            PredictPotionReward = false,
            EnableTurnBoundaryRollouts = false,
        };
    }
}
