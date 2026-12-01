using CombatSolver;
using CombatSolver.HotSearch;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;

namespace OfflineSearchHarness;

internal static partial class HotTeamChecks
{
    private static void VerifyLongTerm(CombatState combat, Player local, MainLoopContext loop)
    {
        var cards = local.PlayerCombatState!;
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(6), "prepare investment comparison");
        void Add(CardModel definition, PileType pile)
            => Native(CardPileCmd.AddGeneratedCardToCombat(combat.CreateCard(definition, local), pile, local));

        Native(CardPileCmd.RemoveFromCombat(cards.AllCards.ToArray(), true));
        Add(ModelDb.Card<DemonForm>(), PileType.Hand);
        for (int i = 0; i < 3; i++) Add(ModelDb.Card<StrikeIronclad>(), PileType.Hand);
        // Keep discarded opening cards out of the next seven draws of five cards.
        for (int i = 0; i < 37; i++) Add(ModelDb.Card<StrikeIronclad>(), PileType.Draw);
        var burst = combat.CreateCard(ModelDb.Card<Bludgeon>(), local);
        burst.UpgradeInternal();
        Native(CardPileCmd.AddGeneratedCardToCombat(burst, PileType.Hand, local));
        cards.Energy = 3;

        var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
        var enemy = combat.Enemies.Single();
        foreach (var (hp, opening) in new[] { (42, "BLUDGEON"), (190, "DEMON_FORM"), (106, "DEMON_FORM") })
        {
            enemy.SetMaxHpInternal(hp);
            enemy.SetCurrentHpInternal(hp);
            var root = CombatRootSnapshot.Capture(combat);
            var objective = new MultiplayerContributionSession().Observe(root.MultiplayerObservation!);
            var advisor = new MultiplayerSearchPolicy { Objective = objective };
            var policy = advisor.Apply(settings with
            {
                FixedBudget = true, BudgetOverrideMilliseconds = 12_000,
                Profile = settings.Profile with { BeamWidth = 12, MaxExpandedNodes = 1_200 },
            });
            var search = new MultiplayerHotSearch(root, policy, 0);
            var route = search.Solve(CancellationToken.None);
            var first = route.Advice;
            while (first?.Previous != null) first = first.Previous;
            string? played = first?.Move.Action.Kind == HotActionKind.PlayCard
                ? cards.Hand.Cards[first.Move.Action.SlotOrHandIdx].Id.Entry : null;
            Console.WriteLine($"enemy={hp} first={played} expected={opening} won={route.Best.Current.Won} "
                + $"hp={route.Best.Current.Hp} cycles={route.Best.Current.Cycle} "
                + $"stage={route.ComparisonCycle} deepest={route.DeepestCycle} expanded={route.Expanded}");
            Check(played == opening && route.ComparisonCycle == 3 && route.Expanded <= 1_200, $"opening at {hp} HP");
            if (hp == 106)
            {
                Check(route.Best.Current is { SurvivingVictory: true, Cycle: 3, Hp: 65 }
                    && route.Best.Cycles is { Value: { Won: false, Cycle: 3, EnemyHp: > 0 } }
                    && ReferenceEquals(route.Advice, route.Best.Cycles.Path), "late victory preserves the stage cutoff");
                VerifyConditionalRanking(search, route.Best);
                ReplayWinningLine(combat, local, loop, route.Best);
            }
        }
        Console.WriteLine("PASS --verify-hot-team-long-term");
    }

    private static void VerifyConditionalRanking(MultiplayerHotSearch search, MultiplayerHotCandidate winner)
    {
        var mark = winner.Cycles!;
        var stage = mark.Value;
        var open = winner with { Current = stage, Path = mark.Path };
        var deadPeer = winner with { Current = winner.Current with { TeamSurvivors = 1 } };
        var costlyPotion = winner with { Current = winner.Current with { Potions = 1, PotionCost = 30 } };
        var savedFromDeath = winner with { Current = winner.Current with { DeathSaves = 1 } };
        var slower = winner with { Current = winner.Current with { Cycle = 4 } };
        foreach (var costly in new[] { deadPeer, costlyPotion, savedFromDeath })
            Check(ReferenceEquals(search.RetainFinal([costly, open], out _)[0], open), "costly win versus safe unfinished route");
        Check(ReferenceEquals(search.RetainFinal([slower, winner], out _)[0], winner), "earlier victory at equal cost");

        // Many unresolved prefixes can be cheaper than a victory. Keep that proof in the bounded pool.
        var crowded = Enumerable.Repeat(open, 60).Append(costlyPotion).ToList();
        var kept = search.RetainFinal(crowded, out _);
        Check(kept.Count == 48 && ReferenceEquals(kept[0], open) && kept.Contains(costlyPotion),
            "bounded frontier retains a costly victory without recommending it");

        // Model different opening histories at the same cut. A setup must survive intervening non-Power plays.
        var first = open with { FirstSetupPower = "DEMON_FORM", Actions = 2 };
        var second = open with { FirstSetupPower = "INFLAME", Actions = 3 };
        var alternatives = Enumerable.Range(0, 20).Select(_ => open with { Actions = 1, FirstSetupPower = null }).Append(first).Append(second).ToList();
        var expanded = search.RetainForExpansion(alternatives);
        Check(expanded.Count == 12 && expanded.Contains(first) && expanded.Contains(second),
            "distinct Power setups share the fixed beam with direct lines");
    }

    private static void ReplayWinningLine(CombatState combat, Player local, MainLoopContext loop, MultiplayerHotCandidate winner)
    {
        EnableNativeTeamTurns();
        var enemy = combat.Enemies.Single();
        var stack = new Stack<MultiplayerHotStep>();
        for (var step = winner.Path; step != null; step = step.Previous) stack.Push(step);
        int cycles = 0;
        foreach (var step in stack)
        {
            var action = step.Move.Action;
            var cards = local.PlayerCombatState!;
            if (action.Kind == HotActionKind.EndTurn)
            {
                int turn = cards.TurnNumber;
                foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, false);
                WaitForPlay(local, turn, loop);
                cycles++;
                continue;
            }
            Check(action.Kind == HotActionKind.PlayCard && step.Choices.Length == 0, "expected native card or end turn");
            var card = cards.Hand.Cards[action.SlotOrHandIdx];
            Check(card.CanPlay(), "selected card playable in native replay");
            loop.RunUntilCompleted(PlayNative(card, action.TargetEnemySlot >= 0 ? enemy : null),
                TimeSpan.FromSeconds(6), "native long-term advice replay");
        }
        Check(enemy.CurrentHp == 0 && local.Creature.CurrentHp == winner.Current.Hp && cycles == winner.Current.Cycle
            && combat.Players.Count(p => p.Creature.IsAlive) == winner.Current.TeamSurvivors, "native victory and party outcome");
        Console.WriteLine($"native replay: cycles={cycles}, localHp={local.Creature.CurrentHp}, enemyHp={enemy.CurrentHp}");
    }
}
