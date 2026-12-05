using CombatSolver;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.ValueProps;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;

namespace OfflineSearchHarness;

internal static partial class HotTeamChecks
{
    public static int Run(bool supportOnly = false, bool powersOnly = false, bool resourcesOnly = false, bool longTermOnly = false, string? tactic = null, bool spiralOnly = false, bool potionCostsOnly = false, bool lastSurvivor = false, bool boss = false)
    {
        var loop = new MainLoopContext();
        var workspace = Path.Combine(Directory.GetCurrentDirectory(), ".local", "offline-harness", "hot-team");
        GameBootstrap.EnsureBootstrapped(loop, new HarnessOptions { WorkspaceDirectory = workspace, OutputDirectory = workspace });
        try
        {
            bool ironclads = lastSurvivor || longTermOnly || tactic != null || spiralOnly;
            var scenario = ironclads
                ? new HarnessScenario("IRONCLAD", boss ? "CEREMONIAL_BEAST_BOSS" : "FUZZY_WURM_CRAWLER_WEAK", "LONGVIEW106", 0, 0)
                : new HarnessScenario("FOOL", "FUZZY_WURM_CRAWLER_WEAK", "TEAMHOT106", 0, 0);
            CharacterModel teammate = ironclads ? ModelDb.Character<Ironclad>() : ModelDb.Character<Fool>();
            loop.RunUntilCompleted(OfflineCombat.EnterCombatRoomAsync(scenario, teammate),
                TimeSpan.FromSeconds(30), "enter two-player combat");
            var combat = OfflineCombat.WaitForPlayableCombat(loop);
            Player local = LocalContext.GetMe(combat)!;
            if (lastSurvivor)
            {
                VerifyLastSurvivor(combat, local, loop, boss);
                return 0;
            }
            if (potionCostsOnly)
            {
                VerifyTeamPotionCosts(combat, local, loop);
                return 0;
            }
            if (spiralOnly)
            {
                VerifySpiralDefend(combat, local, loop);
                return 0;
            }
            if (tactic != null)
            {
                VerifyTactic(tactic, combat, local, loop);
                return 0;
            }
            if (longTermOnly)
            {
                VerifyLongTerm(combat, local, loop);
                return 0;
            }
            if (resourcesOnly)
            {
                VerifyMemberResources(combat, local, loop);
                VerifyPetDamage(combat, local, loop);
                Console.WriteLine("PASS --verify-hot-team-resources native gold, max HP and healing across teammate death and revival");
                return 0;
            }
            if (powersOnly)
            {
                VerifyAlliedPowers(combat, local, loop);
                Console.WriteLine("PASS --verify-hot-team-powers Intercept, Soulbound and Imitation Learning with native follow-up effects");
                return 0;
            }
            if (supportOnly)
            {
                VerifySharedBlock(combat, local, loop);
                Console.WriteLine("PASS --verify-hot-team-block donor Dexterity, recipient Frail, block history and full team state");
                return 0;
            }
            var enemy = combat.Enemies.Single();
            foreach (var player in combat.Players)
            {
                loop.RunUntilCompleted(ArrowCmd.ShootArrowAtTarget(enemy, player,
                    new ThrowingPlayerChoiceContext(), null), TimeSpan.FromSeconds(5), "native shoot");
            }

            var strike = combat.CreateCard(ModelDb.Card<StrikeFool>(), local);
            loop.RunUntilCompleted(CardPileCmd.AddGeneratedCardToCombat(strike, PileType.Hand, local),
                TimeSpan.FromSeconds(5), "add manual strike");

            var root = HotRootBuilder.BuildTeamFromLive(combat, local);
            Check(root.LocalIndex == combat.Players.ToList().IndexOf(local), "decision owner");
            var branch = root.Fork();
            for (int i = 0; i < 2; i++)
            {
                var player = combat.Players[i];
                var pcs = player.PlayerCombatState!;
                ref var state = ref branch.State(i);
                Check(root.Members[i].NetId == player.NetId && state.Player.CombatId == player.Creature.CombatId,
                    "participant identity");
                Check(state.HandCount == pcs.Hand.Cards.Count && state.Energy == pcs.Energy
                    && state.ArrowCount == pcs.Arrows.Count, "native resources");
                var rules = root.Members[i].Combat.Rules;
                var arrows = Enumerable.Range(0, state.PowerCount).Select(n => branch.State(i).Powers[n])
                    .Where(power => rules.Powers[power.PowerDefId].PowerId == HotPowerId.ImpaledPower).ToArray();
                Check(arrows.Length == 2 && arrows.Count(power => power.ApplierSlot == 0) == 1
                    && arrows.Count(power => power.ApplierSlot >= 128 && power.ApplierSlot != byte.MaxValue) == 1
                    && arrows.All(power => (power.Aux1 >> 25) == 1), "both shooters and their arrow slots");
            }
            var first = branch.ComputeHash();
            var child = branch.Fork();
            child.State(1).Gold++;
            Check(child.ComputeHash() != first && branch.ComputeHash() == first && root.Fork().ComputeHash() == first,
                "peer state participates in the branch key and mutations are isolated");
            int card = local.PlayerCombatState!.Hand.Cards.ToList().IndexOf(strike);
            var advanced = branch.Fork();
            var step = advanced.StepLocalAction(new HotExecScratch(), HotAction.PlayCard(card, 0));
            Check(step.Executed && !step.NeedsChoice, "hot strike");
            loop.RunUntilCompleted(PlayNative(strike, enemy), TimeSpan.FromSeconds(5), "native strike");
            var actual = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            CompareSeats(advanced, actual, "local strike");
            int nativeHpLost = root.Members[root.LocalIndex].Combat.RootState.Enemies[0].Vital.CurrentHp - enemy.CurrentHp;
            Check(nativeHpLost > 0 && advanced.LocalDamage == nativeHpLost && advanced.TotalDamage == nativeHpLost
                && advanced.UnattributedDamage == 0 && branch.TotalDamage == 0, "capped damage and fork ownership");

            var peer = combat.Players.Single(member => member != local);
            var choice = new ThrowingPlayerChoiceContext();
            loop.RunUntilCompleted(CreatureCmd.GainBlock(local.Creature, 12, ValueProp.Unpowered, null, fast: true),
                TimeSpan.FromSeconds(5), "local block");
            loop.RunUntilCompleted(PowerCmd.Apply<FlameBarrierPower>(choice, peer.Creature, 2, peer.Creature, null),
                TimeSpan.FromSeconds(5), "teammate retaliation");
            var defending = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            int beforeRetaliation = enemy.CurrentHp;
            int beforeLocal = local.Creature.CurrentHp, beforePeer = peer.Creature.CurrentHp;
            int[] hits = new int[combat.Players.Count];
            bool blocked = false;
            int damagedHits = 0;
            Check(defending.DealMonsterHit(new HotExecScratch(), dealer: 3, damage: 8, hits, ref blocked, ref damagedHits),
                "multi-target hit continues");
            loop.RunUntilCompleted(CreatureCmd.Damage(choice, combat.Players.Select(member => member.Creature),
                8, ValueProp.Move, enemy), TimeSpan.FromSeconds(5), "native enemy attack against both players");
            CompareSeats(defending, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "team hit and retaliation");
            Check(local.Creature.CurrentHp == beforeLocal && peer.Creature.CurrentHp == beforePeer - 8 &&
                enemy.CurrentHp == beforeRetaliation - 2 && blocked && damagedHits == 1 &&
                hits[root.LocalIndex] == 0 && hits[1 - root.LocalIndex] == 1 &&
                defending.TotalDamage == 2 && defending.LocalDamage == 0 && defending.UnattributedDamage == 0,
                "separate recipient block and teammate-owned damage");
            EnableNativeTeamTurns();
            var next = defending.Fork();
            int currentTurn = local.PlayerCombatState.TurnNumber;
            var end = next.StepLocalAction(new HotExecScratch(), HotAction.EndTurn());
            Check(end.Executed && !end.NeedsChoice && next.EnemyCycles == 1, "one idle team cycle");
            foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, canBackOut: false);
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (combat.Players.Any(member => member.PlayerCombatState!.TurnNumber == currentTurn
                || member.PlayerCombatState.Phase != PlayerTurnPhase.Play))
            {
                if (limit.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Native team turn did not finish.");
                loop.Pump(TimeSpan.FromMilliseconds(10));
            }
            CompareSeats(next, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "next player turn");
            var request = CombatRootSnapshot.Capture(combat);
            var observation = request.MultiplayerObservation ?? throw new InvalidOperationException("Missing team observation.");
            var stages = new MultiplayerContributionSession();
            var stage = stages.Observe(observation);
            Check(request.IsMultiplayerAdvisor && request.Team!.LocalIndex == root.LocalIndex
                && request.ContinuationStamp == ContinuationStamp.CaptureTeam(request.Team)
                && observation.EnemyHp == enemy.CurrentHp && observation.Participants.Count == 2 &&
                stage.TargetDamage == (enemy.CurrentHp + 1) / 2 && stage.RemainingCycles == 3,
                "runtime team capture and first contribution quota");
            // First, only the teammate gets an extra turn. A single local end-turn
            // recommendation must advance to the following locally playable turn.
            loop.RunUntilCompleted(PowerCmd.Apply<ExtraTurnPower>(choice, peer.Creature, 1, peer.Creature, null),
                TimeSpan.FromSeconds(5), "extra turn for teammate");
            int peerTurn = peer.PlayerCombatState!.TurnNumber;
            currentTurn = local.PlayerCombatState.TurnNumber;
            var extra = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            var extraStep = extra.StepLocalAction(new HotExecScratch(), HotAction.EndTurn());
            Check(extraStep.Executed && !extraStep.NeedsChoice && extra.EnemyCycles == 1 &&
                extra.State(root.LocalIndex).PlayerTurnNumber == currentTurn + 1 &&
                extra.State(1 - root.LocalIndex).PlayerTurnNumber == peerTurn + 2, "only extra-turn holder acts");
            foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, false);
            WaitForPlay(peer, peerTurn, loop);
            Check(local.PlayerCombatState.TurnNumber == currentTurn && CombatManager.Instance.IsPlayerReadyToEndTurn(local),
                "native nonparticipant stays ready");
            CombatManager.Instance.SetReadyToEndTurn(peer, false);
            WaitForPlay(local, currentTurn, loop);
            CompareSeats(extra, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "teammate-only extra turn and next cycle");
            var recompute = CombatRootSnapshot.Capture(combat);
            var revised = stages.Observe(recompute.MultiplayerObservation!);
            Check(recompute.LiveStamp != request.LiveStamp && revised.DeadlineRound == stage.DeadlineRound &&
                revised.RemainingCycles == 2, "extra turn and manual recapture preserve the stage deadline");
            foreach (var item in local.PotionSlots.ToArray()) item?.Discard();
            PotionModel strength = ModelDb.Potion<StrengthPotion>().ToMutable();
            loop.RunUntilCompleted(PotionCmd.TryToProcure(strength, local), TimeSpan.FromSeconds(5), "local strength potion");
            int slot = local.PotionSlots.ToList().IndexOf(strength);
            int recipient = 1 - root.LocalIndex;
            var support = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            var thrown = support.StepLocalAction(new HotExecScratch(), HotAction.UsePotion(slot), potionRecipient: recipient);
            Check(thrown.Executed && !thrown.NeedsChoice, "throw potion at teammate");
            loop.RunUntilCompleted(strength.OnUseWrapper(choice, peer.Creature), TimeSpan.FromSeconds(5), "native teammate potion");
            var nativeSupport = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            CompareSeats(support, nativeSupport, "teammate potion");
            int Applier(HotTeamBranch b)
            {
                for (int n = 0; n < b.State(recipient).PowerCount; n++)
                {
                    var power = b.State(recipient).Powers[n];
                    if (power.OwnerSlot == 0 && b.Root.Members[recipient].Combat.Rules.Powers[power.PowerDefId].PowerId == HotPowerId.StrengthPower)
                        return power.ApplierSlot;
                }
                throw new InvalidOperationException("No Strength on recipient.");
            }
            Check(Applier(support) == Applier(nativeSupport) && support.State(root.LocalIndex).Potions[slot] == 0,
                "native potion applier and sender inventory");
            PotionModel attack = ModelDb.Potion<AttackPotion>().ToMutable();
            loop.RunUntilCompleted(PotionCmd.TryToProcure(attack, local), TimeSpan.FromSeconds(5), "local attack potion");
            var generation = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            var scratch = new HotExecScratch();
            slot = local.PotionSlots.ToList().IndexOf(attack);
            var pending = generation.StepLocalAction(scratch, HotAction.UsePotion(slot), [default(HotChoiceSelection)], recipient);
            Check(pending.NeedsChoice && generation.ChoiceOwner == recipient && scratch.ChoiceCursor == 0,
                "local choices cannot answer the recipient's potion choice");
            var supportCard = combat.CreateCard(ModelDb.Card<BelieveInYou>(), local);
            loop.RunUntilCompleted(CardPileCmd.AddGeneratedCardToCombat(supportCard, PileType.Hand, local),
                TimeSpan.FromSeconds(5), "add targeted ally card");
            var assist = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            var playAssist = HotAction.PlayCard(local.PlayerCombatState.Hand.Cards.ToList().IndexOf(supportCard));
            Check(!assist.StepLocalAction(new HotExecScratch(), playAssist, cardRecipient: root.LocalIndex).Executed,
                "AnyAlly excludes the source player");
            int energyBeforeAssist = peer.PlayerCombatState!.Energy;
            Check(assist.StepLocalAction(new HotExecScratch(), playAssist, cardRecipient: recipient).Executed,
                "AnyAlly play");
            loop.RunUntilCompleted(PlayNative(supportCard, peer.Creature), TimeSpan.FromSeconds(5), "native ally energy");
            Check(peer.PlayerCombatState.Energy == energyBeforeAssist + 2, "energy belongs to ally");
            CompareSeats(assist, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "native ally energy");
            var solveRoot = CombatRootSnapshot.Capture(combat);
            var objective = stages.Observe(solveRoot.MultiplayerObservation!);
            var advisor = new MultiplayerSearchPolicy { Objective = objective };
            var basePolicy = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
            var fixedPolicy = advisor.Apply(basePolicy with
            {
                FixedBudget = true, BudgetOverrideMilliseconds = 5000,
                Profile = basePolicy.Profile with { BeamWidth = 4, MaxExpandedNodes = 42 },
            });
            var normal = advisor.ResolveSearchProfile(basePolicy with { FixedBudget = false, BudgetOverrideMilliseconds = null });
            Check(normal.MaxExpandedNodes == basePolicy.Profile.MaxExpandedNodes * 2 &&
                normal.SoftTimeBudgetMilliseconds == basePolicy.Profile.SoftTimeBudgetMilliseconds * 2 &&
                advisor.ResolveSearchProfile(fixedPolicy).MaxExpandedNodes == 42, "separate multiplayer budgets");
            var names = SolverDisplayNames.Capture(combat);
            var damage = BattleDamageTracker.Observe(combat);
            var search = Task.Run(() => new MultiplayerHotSearch(solveRoot, fixedPolicy, damage.PotionsUsedSoFar)
                .Search(names, damage, CancellationToken.None));
            loop.RunUntilCompleted(search, TimeSpan.FromSeconds(15), "fixed multiplayer search and materialization");
            var route = search.GetAwaiter().GetResult();
            Check(route.IsMultiplayerAdvice && route.ExpandedNodes <= 42 && route.AdvisoryComparisonCycles > 0 &&
                route.AdvisoryComparisonCycles <= objective.RemainingCycles && route.AdvisorySearchedEnemyCycles <= route.AdvisoryHorizon &&
                route.AdvisoryQuotaFrontierCount <= 16 && route.BestNode.Actions.Count > 0 && route.Continuations.Count == 0 &&
                solveRoot.LiveStamp == LiveCombatStamp.Capture(combat), "bounded manual advice replay from a frozen root");
            Console.WriteLine($"team search expanded={route.ExpandedNodes}, transitions={route.TransitionCount}, comparison={route.AdvisoryComparisonCycles}, deepest={route.AdvisorySearchedEnemyCycles}");
            var replayPolicy = fixedPolicy with { Multiplayer = advisor with { PreviousRoutes = [route.BestNode.Actions] } };
            var prefix = route.BestNode.Actions.TakeWhile(a => a.IsExecutable && a.Choice == null && !a.EndsPlayerTurn).Take(32).Count();
            var recheck = Task.Run(() => new MultiplayerHotSearch(solveRoot, replayPolicy, damage.PotionsUsedSoFar)
                .Search(names, damage, CancellationToken.None));
            loop.RunUntilCompleted(recheck, TimeSpan.FromSeconds(15), "fresh manual root with previous route");
            Check(prefix > 0 && recheck.Result.ReplayedAdviceActions > 0 && recheck.Result.ExpandedNodes <= 42 &&
                solveRoot.LiveStamp == LiveCombatStamp.Capture(combat), "legal previous prefix charged to current budget");
            VerifyPausedToasty(combat, local, peer, loop);
            for (int i = 0; i < 7; i++)
            {
                ArrowCmd.GainArrowSlot(peer);
                loop.RunUntilCompleted(ArrowCmd.ShootArrowAtTarget(enemy, peer, choice, null),
                    TimeSpan.FromSeconds(5), "append a native impaled arrow");
            }
            var arrowsRoot = HotRootBuilder.BuildTeamFromLive(combat, local);
            var many = arrowsRoot.Fork();
            var peerArrows = enemy.Powers.OfType<ImpaledPower>().Single(power => power.Applier == peer.Creature);
            Check(peerArrows.Arrows.Count > 5 && many.ImpaledTails[(recipient, enemy.CombatId!.Value)].Length == peerArrows.Arrows.Count - 5,
                "ordered impaled overflow belongs to its native shooter");
            var oldHash = many.ComputeHash();
            var dislodged = many.Fork();
            int localSeat = arrowsRoot.LocalIndex;
            var ordered = combat.Allies.ToList().IndexOf(peer.Creature);
            var hookScratch = new HotExecScratch { Team = dislodged, TeamSeat = localSeat };
            dislodged.DislodgeArrowsOnOwnerDeath(hookScratch, arrowsRoot.Members[localSeat].AllySlots[ordered], 0, 0, 0);
            loop.RunUntilCompleted(peerArrows.AfterDeath(choice, enemy, null, false, 0), TimeSpan.FromSeconds(5), "native impaled death hook");
            var nativeArrows = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            Check(oldHash == many.ComputeHash() && dislodged.ImpaledTails.Count == 0 &&
                ContinuationStamp.CaptureTeam(arrowsRoot, dislodged) == ContinuationStamp.CaptureTeam(nativeArrows.Root),
                "all peer arrows return on enemy death and the parent keeps its original arrows");
            var lethal = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
            var deathScratch = new HotExecScratch { Team = lethal, TeamSeat = recipient };
            HotCombatEngine.KillCreature(ref lethal.State(recipient), ref lethal.Cold(recipient),
                lethal.Root.Members[recipient].Combat.Rules, deathScratch, 0, force: true);
            loop.RunUntilCompleted(CreatureCmd.Kill(peer.Creature, force: true), TimeSpan.FromSeconds(5), "native teammate death");
            CompareSeats(lethal, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "individual teammate death");
            Check(lethal.State(recipient).TotalCardCount == 0 && lethal.State(recipient).Energy == 0 &&
                lethal.State(recipient).TerminalOutcome == HotCombatOutcome.Ongoing, "individual death with surviving local player");
            Console.WriteLine("PASS --verify-hot-team native two-Fool roots, branch identity, local strike, shared hit, teammate retaliation, turns, potions, peer choices and ally card");
            return 0;
        }
        finally
        {
            RealCombatDriver.CleanupActiveRun();
            ModRuntime.Session?.Dispose();
            ModRuntime.FlushDiagnostics();
        }
    }

    private static void VerifyMemberResources(CombatState combat, Player local, MainLoopContext loop)
    {
        GameBootstrap.Harmony.Patch(AccessTools.Method(typeof(CombatManager), "AllPlayersReadyToEndTurn",
            [typeof(CombatTurnState)]), prefix: new HarmonyMethod(typeof(HotTeamChecks), nameof(Ready)));
        var peer = combat.Players.Single(p => p != local);
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(10), "resource listener");
        foreach (var member in combat.Players)
        {
            Native(RelicCmd.Obtain<DragonFruit>(member));
            member.Creature.SetMaxHpInternal(120);
            member.Creature.SetCurrentHpInternal(80);
        }
        Native(RelicCmd.Obtain<BowlerHat>(local));
        var team = HotRootBuilder.BuildTeamFromLive(combat, local);
        var branch = team.Fork();
        var scratch = new HotExecScratch();
        int peerSeat = combat.Players.ToList().IndexOf(peer);
        void Compare(string label)
        {
            var actual = HotRootBuilder.BuildTeamFromLive(combat, local);
            var expected = ContinuationStamp.CaptureTeam(branch.Root, branch);
            var fresh = ContinuationStamp.CaptureTeam(actual, actual.Fork());
            Check(expected == fresh, label + ": " + string.Join("; ", expected.DescribeDifferences(fresh, 10)));
            for (int i = 0; i < combat.Players.Count; i++)
                Check(branch.State(i).Gold == combat.Players[i].Gold, label + " wallet " + i);
        }
        void Gain(Player owner)
        {
            using (branch.EnterSeat(scratch, combat.Players.ToList().IndexOf(owner)))
                branch.GainGold(scratch, 20);
            Native(PlayerCmd.GainGold(20, owner));
            Compare("gold " + owner.NetId);
        }
        Gain(local);
        using (branch.EnterSeat(scratch, peerSeat))
            HotCombatEngine.KillCreature(ref branch.State(peerSeat), ref branch.Cold(peerSeat),
                team.Members[peerSeat].Combat.Rules, scratch, 0);
        branch.ShareBoard(peerSeat);
        Native(CreatureCmd.Kill(peer.Creature, force: true));
        Compare("peer death");
        Gain(local);
        team = HotRootBuilder.BuildTeamFromLive(combat, local);
        branch = team.Fork();
        using (branch.EnterSeat(scratch, peerSeat))
            HotCombatEngine.HealCreature(ref branch.State(peerSeat), ref branch.Cold(peerSeat),
                team.Members[peerSeat].Combat.Rules, scratch, 0, 20);
        Native(CreatureCmd.Heal(peer.Creature, 20));
        Compare("revived from newly captured team");
        Gain(peer);
    }

    private static void VerifyAlliedPowers(CombatState combat, Player local, MainLoopContext loop)
    {
        var peer = combat.Players.Single(p => p != local);
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(10), "native allied powers");
        void Compare(HotTeamBranch predicted, Player actor, string label)
        {
            var native = HotRootBuilder.BuildTeamFromLive(combat, actor);
            var expected = ContinuationStamp.CaptureTeam(predicted.Root, predicted);
            var actual = ContinuationStamp.CaptureTeam(native, native.Fork());
            Check(expected == actual, label + ": " + string.Join("; ", expected.DescribeDifferences(actual, 10)));
        }
        void Play(CardModel definition, Player actor, Player? target)
        {
            Native(PlayerCmd.GainEnergy(3, actor));
            var card = combat.CreateCard(definition, actor);
            Native(CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, actor));
            var team = HotRootBuilder.BuildTeamFromLive(combat, actor);
            var branch = team.Fork();
            int index = actor.PlayerCombatState!.Hand.Cards.ToList().IndexOf(card);
            var step = branch.StepLocalAction(new HotExecScratch(), HotAction.PlayCard(index),
                cardRecipient: target == null ? null : combat.Players.ToList().IndexOf(target));
            Check(step.Executed && !step.NeedsChoice, definition.Id.Entry + " executed");
            Native(PlayNative(card, target?.Creature));
            Compare(branch, actor, definition.Id.Entry);
        }
        Play(ModelDb.Card<Intercept>(), local, peer);
        var covered = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
        int[] hits = new int[combat.Players.Count];
        bool blocked = false;
        int damaged = 0;
        covered.DealMonsterHit(new HotExecScratch(), 3, 7, hits, ref blocked, ref damaged);
        Native(CreatureCmd.Damage(new ThrowingPlayerChoiceContext(), combat.Players.Select(p => p.Creature),
            7, ValueProp.Move, combat.Enemies.Single()));
        Compare(covered, local, "covered party hit");
        Play(ModelDb.Card<Soulbound>(), local, peer);
        Play(ModelDb.Card<GlimpseBeyond>(), local, null);
        Play(ModelDb.Card<ImitationLearning>(), local, peer);
        Play(ModelDb.Card<Inflame>(), peer, null);
        Check(local.Creature.GetPower<StrengthPower>()?.Amount > 0, "observer played the copied power");
    }

    private static void VerifySharedBlock(CombatState combat, Player local, MainLoopContext loop)
    {
        var peer = combat.Players.Single(p => p != local);
        var choice = new ThrowingPlayerChoiceContext();
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(5), "native ally block");
        Native(PowerCmd.Apply<DexterityPower>(choice, local.Creature, 4, local.Creature, null));
        Native(PowerCmd.Apply<DexterityPower>(choice, peer.Creature, 9, peer.Creature, null));
        Native(PowerCmd.Apply<FrailPower>(choice, peer.Creature, 1, local.Creature, null));
        foreach (var definition in new CardModel[] { ModelDb.Card<Lift>(), ModelDb.Card<Rally>(), ModelDb.Card<Mimic>() })
        {
            Native(PlayerCmd.GainEnergy(3, local));
            var card = combat.CreateCard(definition, local);
            Native(CardPileCmd.AddGeneratedCardToCombat(card, PileType.Hand, local));
            var root = HotRootBuilder.BuildTeamFromLive(combat, local);
            int recipient = combat.Players.ToList().IndexOf(peer);
            var child = root.Fork();
            int hand = local.PlayerCombatState!.Hand.Cards.ToList().IndexOf(card);
            bool targeted = card.TargetType == TargetType.AnyAlly;
            var step = child.StepLocalAction(new HotExecScratch(), HotAction.PlayCard(hand),
                cardRecipient: targeted ? recipient : null);
            Check(step.Executed && !step.NeedsChoice, definition.Id.Entry + " executable");
            Native(PlayNative(card, targeted ? peer.Creature : null));
            CompareSeats(child, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), definition.Id.Entry);
        }
    }

    private sealed class PausedSelection : ICardSelector
    {
        internal readonly TaskCompletionSource<IEnumerable<CardModel>> Selection = new();
        internal CardModel[]? Options;
        public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
        {
            Options = options.ToArray();
            return Selection.Task;
        }

        public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options,
            IReadOnlyList<CardRewardAlternative> alternatives) => throw new InvalidOperationException("Unexpected reward prompt.");
    }

    private static void VerifyPausedToasty(CombatState combat, Player local, Player peer, MainLoopContext loop)
    {
        loop.RunUntilCompleted(RelicCmd.Obtain<ToastyMittens>(local), TimeSpan.FromSeconds(5), "obtain Toasty Mittens");
        int turn = local.PlayerCombatState!.TurnNumber;
        var input = new PausedSelection();
        using var selected = RunManager.Instance.CardSelectorStack.UseLocalSelector(input);
        foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, false);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (input.Options == null || peer.PlayerCombatState!.Phase != PlayerTurnPhase.Play ||
            peer.PlayerCombatState.TurnNumber <= turn)
        {
            if (watch.Elapsed.TotalSeconds > 8)
                throw new TimeoutException($"Native Toasty pause: options={input.Options?.Length}, local={local.PlayerCombatState.Phase}, peer={peer.PlayerCombatState!.Phase}");
            loop.Pump(TimeSpan.FromMilliseconds(10));
        }
        var team = HotRootBuilder.BuildTeamFromLive(combat, local);
        int index = local.Relics.Where(relic => !relic.IsMelted).ToList().FindIndex(relic => relic is ToastyMittens);
        var initial = team.Fork(new(index));
        var prompt = initial.Fork();
        var scratch = new HotExecScratch();
        var outcome = prompt.StepLocalAction(scratch, HotAction.TurnSetup());
        Check(outcome.NeedsChoice && prompt.ChoiceOwner == team.LocalIndex, "local Toasty input owner");
        var options = new HotChoiceSelection[HotLimits.MaxCards + 1];
        var multiplicities = new byte[options.Length];
        int count = HotCombatEngine.EnumerateChoiceOptionsWithClasses(in prompt.State(team.LocalIndex), prompt.Cold(team.LocalIndex),
            team.Members[team.LocalIndex].Combat.Rules, scratch, options, multiplicities);
        Check(count > 0 && multiplicities.Take(count).Sum(m => (int)m) == input.Options.Length,
            $"local Toasty eligible hand, {count} classes for {input.Options.Length} native options");
        var resumed = initial.StepLocalAction(scratch, HotAction.TurnSetup(), [options[0]]);
        Check(resumed.Executed && !resumed.NeedsChoice && !input.Selection.Task.IsCompleted, "hypothetical choice leaves native input open");
        input.Selection.SetResult([input.Options[0]]);
        WaitForPlay(local, turn, loop);
        var observed = HotRootBuilder.BuildTeamFromLive(combat, local);
        var projected = ContinuationStamp.CaptureTeam(team, initial);
        var actual = ContinuationStamp.CaptureTeam(observed);
        Check(projected == actual, "paused Toasty full party: " + projected.DescribeFirstDifference(actual));
        Console.WriteLine("Native Toasty pause and both members after the manual selection matched.");
    }

    private static void EnableNativeTeamTurns()
    {
        // OfflineCombat uses a singleplayer transport. Use the native multiplayer readiness
        // condition while the game executes its own side transitions for both players.
        GameBootstrap.Harmony.Patch(AccessTools.Method(typeof(CombatManager), "AllPlayersReadyToEndTurn",
            [typeof(CombatTurnState)]), prefix: new HarmonyMethod(typeof(HotTeamChecks), nameof(Ready)));
        GameBootstrap.Harmony.Patch(AccessTools.Method(typeof(Godot.Time), nameof(Godot.Time.GetTicksMsec)),
            prefix: new HarmonyMethod(typeof(HotTeamChecks), nameof(Clock)));
    }

    private static void WaitForPlay(Player player, int previousTurn, MainLoopContext loop)
    {
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (player.PlayerCombatState!.TurnNumber == previousTurn || player.PlayerCombatState.Phase != PlayerTurnPhase.Play)
        {
            if (limit.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("Native player turn did not finish.");
            loop.Pump(TimeSpan.FromMilliseconds(10));
        }
    }

    private static bool Clock(ref ulong __result)
    {
        __result = (ulong)Environment.TickCount64;
        return false;
    }

    private static bool Ready(CombatTurnState __0, ref bool __result)
    {
        __result = __0.PlayersReadyToEndTurn.Count == __0.State.Players.Count && __0.State.CurrentSide == CombatSide.Player;
        return false;
    }

    private static void CompareSeats(HotTeamBranch predicted, HotTeamBranch native, string action)
    {
        for (int i = 0; i < predicted.Root.Members.Count; i++)
        {
            var expected = ContinuationStamp.CaptureFromHot(in predicted.State(i), predicted.Cold(i), predicted.Root.Members[i].Combat.Rules);
            var observed = ContinuationStamp.CaptureFromHot(in native.State(i), native.Cold(i), native.Root.Members[i].Combat.Rules);
            Check(expected == observed, $"seat {i} after {action}: {string.Join("; ", expected.DescribeDifferences(observed, 8))}");
        }
    }

    private static async Task PlayNative(CardModel card, Creature? target)
    {
        (int energy, int stars) = await card.SpendResources();
        await card.OnPlayWrapper(new ThrowingPlayerChoiceContext(), target, false,
            new ResourceInfo { EnergySpent = energy, EnergyValue = energy, StarsSpent = stars, StarValue = stars },
            skipCardPileVisuals: true);
    }

    private static void VerifyPetDamage(CombatState combat, Player local, MainLoopContext loop)
    {
        Player peer = combat.Players.Single(player => player != local);
        var choice = new ThrowingPlayerChoiceContext();
        loop.RunUntilCompleted(OstyCmd.Summon(choice, peer, 3, null), TimeSpan.FromSeconds(5), "summon teammate pet");
        var team = HotRootBuilder.BuildTeamFromLive(combat, local).Fork();
        var enemy = combat.Enemies.Single();
        int damage = peer.Osty!.CurrentHp + peer.Creature.Block + 1;
        int peerHp = peer.Creature.CurrentHp;
        var hits = new int[combat.Players.Count];
        bool blocked = false;
        int damagedHits = 0;
        team.DealMonsterHit(new HotExecScratch(), 3, damage, hits, ref blocked, ref damagedHits);
        loop.RunUntilCompleted(CreatureCmd.Damage(choice, combat.Players.Select(player => player.Creature),
            damage, ValueProp.Move, enemy), TimeSpan.FromSeconds(5), "native party hit through teammate pet");
        Check(!peer.IsOstyAlive && peer.Creature.CurrentHp == peerHp - 1, "pet dies, excess damage reaches its owner");
        CompareSeats(team, HotRootBuilder.BuildTeamFromLive(combat, local).Fork(), "teammate pet death after party damage");
        Console.WriteLine("PASS multiplayer party damage, redirected pet death and owner HP");
    }

    private static void VerifyTeamPotionCosts(CombatState combat, Player local, MainLoopContext loop)
    {
        foreach (var item in local.PotionSlots.ToArray()) item?.Discard();
        var ambergris = ModelDb.Potion<Ambergris>().ToMutable();
        var brew = ModelDb.Potion<EntropicBrew>().ToMutable();
        foreach (var bottle in new[] { ambergris, brew })
            loop.RunUntilCompleted(PotionCmd.TryToProcure(bottle, local), TimeSpan.FromSeconds(5), "add root potion");
        var root = HotRootBuilder.BuildTeamFromLive(combat, local);
        var member = root.Members[root.LocalIndex].Combat;
        var state = member.RootState;
        int amberSlot = local.PotionSlots.ToList().IndexOf(ambergris);
        int brewSlot = local.PotionSlots.ToList().IndexOf(brew);
        Check(amberSlot >= 0 && brewSlot >= 0, "both test bottles in inventory");
        var thresholds = PotionHpThresholds.Default;
        Check(MultiplayerHotSearch.PotionSpend(in state, amberSlot, member.Rules, 80, thresholds) == 32
            && MultiplayerHotSearch.PotionSpend(in state, brewSlot, member.Rules, 80, thresholds) == 9,
            "multiplayer root bottle costs");
        thresholds = thresholds.WithOverride(brew.Id.Entry, 17);
        Check(MultiplayerHotSearch.PotionSpend(in state, brewSlot, member.Rules, 80, thresholds) == 17, "root override");
        state.CombatGeneratedPotionMask |= (ushort)(1 << brewSlot);
        Check(MultiplayerHotSearch.PotionSpend(in state, brewSlot, member.Rules, 80, thresholds) == 0, "generated in combat");
        Console.WriteLine("PASS --verify-hot-team-potion-costs Ambergris 32, Entropic Brew 9, override 17, generated 0");
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("Hot team check failed: " + label);
    }
}
