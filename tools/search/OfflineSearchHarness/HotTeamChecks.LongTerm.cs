using CombatSolver;
using CombatSolver.HotSearch;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.ValueProps;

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
                    && ReferenceEquals(route.Advice, route.Best.Path), "return the kill beyond the cooperative comparison stage");
                VerifyConditionalRanking(search, route.Best);
                ReplayWinningLine(combat, local, loop, route.Best);
            }
        }
        Console.WriteLine("PASS --verify-hot-team-long-term");
    }

    private static void VerifyLastSurvivor(CombatState combat, Player local, MainLoopContext loop, bool boss)
    {
        EnableNativeTeamTurns();
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(5), "last survivor setup");
        var peer = combat.Players.Single(p => p != local);
        var cards = local.PlayerCombatState!;
        Native(CardPileCmd.RemoveFromCombat(cards.AllCards.ToArray(), true));
        Native(CardPileCmd.AddGeneratedCardToCombat(combat.CreateCard(ModelDb.Card<StrikeIronclad>(), local), PileType.Hand, local));
        local.Creature.SetMaxHpInternal(500);
        local.Creature.SetCurrentHpInternal(500);
        var enemy = combat.Enemies.Single();
        enemy.SetMaxHpInternal(96);
        enemy.SetCurrentHpInternal(96);
        var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
        var session = new MultiplayerContributionSession();
        var names = SolverDisplayNames.Capture(combat);
        SolverResult Request(int nodes)
        {
            var root = CombatRootSnapshot.Capture(combat);
            var advisor = new MultiplayerSearchPolicy { Objective = session.Observe(root.MultiplayerObservation!) };
            var damage = BattleDamageTracker.Observe(combat);
            return new MultiplayerHotSearch(root, advisor.Apply(settings with
            {
                FixedBudget = true, BudgetOverrideMilliseconds = 8_000,
                Profile = settings.Profile with { BeamWidth = 4, MaxExpandedNodes = nodes },
            }), damage.PotionsUsedSoFar).Search(names, damage, CancellationToken.None);
        }

        Native(CreatureCmd.Kill(peer.Creature, force: true));
        var partial = Request(2);
        Check(partial.AdvisoryLastSurvivor && partial.AdvisoryHorizon == (boss ? 40 : 28) && !partial.CombatEndedTurn.HasValue && partial.ExpandedNodes <= 2
            && partial.BestNode.Actions.Count > 0, "insufficient budget returns a partial route");
        Native(CreatureCmd.Heal(peer.Creature, 20));
        var together = Request(2);
        Check(!together.AdvisoryLastSurvivor && together.AdvisoryHorizon == 14 && together.AdvisoryObjective?.ParticipantCount == 2,
            "revived teammate restores cooperative planning on recapture");
        if (boss)
        {
            Console.WriteLine($"PASS native boss: survivor horizon={partial.AdvisoryHorizon} revived={together.AdvisoryHorizon}");
            return;
        }
        Native(CreatureCmd.Kill(peer.Creature, force: true));
        var full = Request(2_000);
        Console.WriteLine($"survivor horizon={full.AdvisoryHorizon} returned={full.Snapshot.AdvisoryEnemyCycles} "
            + $"searched={full.AdvisorySearchedEnemyCycles} clear={full.CombatEndedTurn} expanded={full.ExpandedNodes}");
        Check(full.AdvisoryHorizon == 28 && full.CombatEndedTurn.HasValue
            && full.Snapshot.AdvisoryEnemyCycles > 14 && full.ExpandedNodes <= 2_000, "complete late kill from the normal advisor entry");
        int cycles = 0;
        foreach (var action in full.BestNode.Actions)
        {
            if (action.Kind == PlanActionKind.EndTurn)
            {
                int turn = cards.TurnNumber;
                foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, false);
                WaitForPlay(local, turn, loop);
                cycles++;
                continue;
            }
            Check(action.Kind == PlanActionKind.PlayCard && !peer.Creature.IsAlive, "only the surviving player acts");
            var card = SolverController.FindCardForDeployment(cards.Hand.Cards.ToList(), action);
            var target = combat.GetCreature(action.TargetCombatId);
            Check(card != null && card.CanPlayTargeting(target), "published action is legal in the native fight");
            Native(PlayNative(card!, target));
        }
        Check(!enemy.IsAlive && local.Creature.CurrentHp == full.Snapshot.ProjectedPlayerHp
            && cycles == full.Snapshot.AdvisoryEnemyCycles, "native clear, survivor HP and enemy cycles");
        Console.WriteLine($"Native last-survivor replay: enemyHp={enemy.CurrentHp} localHp={local.Creature.CurrentHp} cycles={cycles}");
        Console.WriteLine("PASS --verify-hot-team-last-survivor");
    }

    private static void VerifyTactic(string tactic, CombatState combat, Player local, MainLoopContext loop)
    {
        var cards = local.PlayerCombatState!;
        var peer = combat.Players.Single(player => player != local);
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(6), "prepare team tactic");
        void Add(CardModel definition, PileType pile, bool upgrade = false)
        {
            var card = combat.CreateCard(definition, local);
            if (upgrade) card.UpgradeInternal();
            Native(CardPileCmd.AddGeneratedCardToCombat(card, pile, local));
        }
        Native(CardPileCmd.RemoveFromCombat(cards.AllCards.ToArray(), true));
        if (tactic is "guard" or "covered")
        {
            Add(ModelDb.Card<Lift>(), PileType.Hand);
            cards.Energy = 1;
            if (tactic == "covered") Native(CreatureCmd.GainBlock(peer.Creature, 4, ValueProp.Unpowered, null));
        }
        else
        {
            Add(ModelDb.Card<StrikeIronclad>(), PileType.Hand);
            Add(ModelDb.Card<SwordBoomerang>(), PileType.Hand);
            Add(ModelDb.Card<IronWave>(), PileType.Hand);
            Add(ModelDb.Card<TwinStrike>(), PileType.Hand);
            Add(ModelDb.Card<Skim>(), PileType.Hand);
            cards.Energy = tactic == "draw" ? 4 : 3;
        }
        for (int i = 0; i < 5; i++) Add(ModelDb.Card<Bludgeon>(), PileType.Draw, upgrade: true);
        peer.Creature.SetCurrentHpInternal(20);
        var enemy = combat.Enemies.Single();
        enemy.SetMaxHpInternal(42);
        enemy.SetCurrentHpInternal(42);
        var root = CombatRootSnapshot.Capture(combat);
        var objective = new MultiplayerContributionSession().Observe(root.MultiplayerObservation!);
        var advisor = new MultiplayerSearchPolicy { Objective = objective };
        var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
        var policy = advisor.Apply(settings with
        {
            FixedBudget = true, BudgetOverrideMilliseconds = 12_000,
            Profile = settings.Profile with { BeamWidth = 4, MaxExpandedNodes = 1_200 },
        });
        var route = new MultiplayerHotSearch(root, policy, 0).Solve(CancellationToken.None);
        var first = route.Advice!;
        while (first.Previous != null) first = first.Previous;
        var action = first.Move.Action;
        string opening = action.Kind == HotActionKind.PlayCard ? cards.Hand.Cards[action.SlotOrHandIdx].Id.Entry : action.Kind.ToString();
        Check(route.Best.Current.SurvivingVictory && route.Expanded <= 1_200, "bounded winning line");
        ReplayWinningLine(combat, local, loop, route.Best);
        Console.WriteLine($"tactic={tactic} opening={opening} cycles={route.Best.Current.Cycle} "
            + $"localHp={local.Creature.CurrentHp} peerHp={peer.Creature.CurrentHp} expanded={route.Expanded}");
        var actual = (Opening: opening, Cycle: route.Best.Current.Cycle, LocalHp: local.Creature.CurrentHp, PeerHp: peer.Creature.CurrentHp);
        bool expected = tactic switch
        {
            "guard" => actual == ("LIFT", 1, 76, 20),
            "covered" => actual == ("EndTurn", 1, 76, 20),
            "draw" => actual == ("SKIM", 0, 80, 20),
            "unaffordable" => actual is { Opening: not "SKIM", Cycle: 1, LocalHp: 80, PeerHp: 16 },
            _ => throw new ArgumentOutOfRangeException(nameof(tactic))
        };
        Check(expected, "native outcome for " + tactic);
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
            var target = step.Move.Recipient is int seat ? combat.Players[seat].Creature : action.TargetEnemySlot >= 0 ? enemy : null;
            loop.RunUntilCompleted(PlayNative(card, target),
                TimeSpan.FromSeconds(6), "native long-term advice replay");
        }
        Check(enemy.CurrentHp == 0 && local.Creature.CurrentHp == winner.Current.Hp && cycles == winner.Current.Cycle
            && combat.Players.Count(p => p.Creature.IsAlive) == winner.Current.TeamSurvivors, "native victory and party outcome");
        for (int i = 0; i < combat.Players.Count; i++)
            Check(combat.Players[i].Creature.CurrentHp == winner.Branch.State(i).Player.CurrentHp, "native final HP for seat " + i);
        Console.WriteLine($"native replay: cycles={cycles}, localHp={local.Creature.CurrentHp}, enemyHp={enemy.CurrentHp}");
    }
}
