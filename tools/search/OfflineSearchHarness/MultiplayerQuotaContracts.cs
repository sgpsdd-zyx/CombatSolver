using CombatSolver;

namespace OfflineSearchHarness;

internal static class MultiplayerQuotaContracts
{
    public static int Run()
    {
        int passed = 0;
        VerifyLedger((success, name) =>
        {
            if (!success) throw new InvalidOperationException("Multiplayer quota contract failed: " + name);
            passed++;
        });
        Console.WriteLine($"PASS multiplayer quota: {passed} ledger and ranking checks");
        return 0;
    }

    private static void VerifyLedger(Action<bool, string> check)
    {
        MultiplayerRootObservation Root(int round, int hp, long local = 0, long total = 0, params ulong[] players)
            => new(round, hp, 80, 80, players.Length == 0 ? new ulong[] { 1, 2 } : players, local, total);
        var session = new MultiplayerContributionSession();
        var start = session.Observe(Root(4, 100));
        check(start.TargetDamage == 50 && start.DeadlineRound == 6, "stage_share_and_absolute_deadline");
        var paid = session.Observe(Root(4, 82, 6, 18));
        check(paid.PaidDamage == 6 && paid.RemainingCycles == 3 && paid.Stage == start.Stage,
            "same_round_recalculation_does_not_renew");
        var healing = session.Observe(Root(5, 94, 6, 18));
        check(healing.PaidDamage == -6 && healing.RemainingCycles == 2 && healing.Progress(88, 6, 6) == 0,
            "healing_and_continued_progress_share_stage_origin");
        var roster = session.Observe(Root(5, 94, 6, 18, 1));
        check(roster.Stage == 2 && roster.DeadlineRound == 6 && roster.TargetDamage == 94
            && roster.PreviousTarget == 50 && roster.PreviousProgress == -6,
            "roster_change_preserves_deadline_and_previous_result");
        var renewed = session.Observe(Root(7, 70, 30, 42, 1));
        check(renewed.Stage == 3 && renewed.DeadlineRound == 9 && renewed.PreviousProgress == 24,
            "elapsed_stage_renews_explicitly");
        var capped = new MultiplayerContributionSession();
        capped.Observe(Root(1, 100));
        var unknownDamage = capped.Observe(Root(1, 50));
        check(unknownDamage.PaidDamage == 0 && unknownDamage.Progress(60, 6, 6) == 6,
            "recalculation_does_not_add_nonadditive_capped_progress");
        var quota = start with { TargetDamage = 20 };
        MultiplayerPlanValue Value(int hp, int progress) => new(true, false, false, hp, 80, 80 - hp,
            0, 100 - progress, 1, 2, 0, 0, progress, 3);
        check(MultiplayerQuotaSelection.Cost(Value(80, 19), quota, 80, 80)
            < MultiplayerQuotaSelection.Cost(Value(70, 20), quota, 80, 80), "no_last_damage_point_health_cliff");
    }
}
