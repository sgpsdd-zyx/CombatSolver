using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;

namespace CombatSolver;

internal sealed partial class UnattendedTestRunner
{
    private async Task AssertMultiplayerRelicExtraTurnSourceAsync(CombatState combat)
    {
        Player local = LocalContext.GetMe(combat) ?? throw new InvalidOperationException("Missing local player.");
        Player peer = combat.Players.Single(player => player != local);
        foreach (Player player in combat.Players)
        {
            foreach (RelicModel relic in player.Relics.ToArray()) await RelicCmd.Remove(relic);
            foreach (PowerModel power in player.Creature.Powers.ToArray()) await PowerCmd.Remove(power);
            await ClearPlayerPilesAsync(player);
            await RelicCmd.Obtain(ModelDb.Relic<PaelsEye>().ToMutable(), player);
        }
        await PowerCmd.Apply<ExtraTurnPower>(new ThrowingPlayerChoiceContext(), local.Creature, 1, local.Creature, null);
        await InjectCardAsync(combat, local, new() { CardId = "DEFEND_IRONCLAD", Pile = "Hand" });
        CardModel card = local.PlayerCombatState!.Hand.Cards.Single();
        (int energy, int stars) = await card.SpendResources();
        await card.OnPlayWrapper(new ThrowingPlayerChoiceContext(), null, isAutoPlay: false,
            new ResourceInfo { EnergySpent = energy, EnergyValue = energy, StarsSpent = stars, StarValue = stars },
            skipCardPileVisuals: true);
        PaelsEye localEye = local.GetRelic<PaelsEye>()!;
        if (localEye.ShouldTakeExtraTurnEarly(local) || !Hook.ShouldTakeExtraTurn(combat, local, out var actualSource)
            || actualSource is not ExtraTurnPower)
            throw new InvalidOperationException("Extra-turn fixture did not isolate the alternate turn source.");
        CombatRootSnapshot root = CombatRootSnapshot.Capture(combat);
        var team = root.Team!;
        var branch = team.Fork();
        int seat = team.LocalIndex;
        int other = 1 - seat;
        var rules = team.Members[seat].Combat.Rules;
        if (!HotCombatEngine.TryConsumeExtraTurnSource(ref branch.State(seat), rules))
            throw new InvalidOperationException("Expected the local extra-turn power.");
        var expected = ContinuationStamp.CaptureTeam(team, branch);
        await Hook.AfterTakingExtraTurn(combat, local, actualSource);
        var actual = ContinuationStamp.CaptureLive(combat);
        bool rootFrozen = ContinuationStamp.CaptureTeam(team, team.Fork()) == root.ContinuationStamp;
        bool sourceConsumed = HotCombatEngine.GetPowerAmountById(in branch.State(seat), rules, 0, HotPowerId.ExtraTurnPower) == 0;
        bool ownUntouched = !IsEyeUsed(branch, seat) && !localEye._usedThisCombat;
        bool peerUntouched = !IsEyeUsed(branch, other) && !peer.GetRelic<PaelsEye>()!._usedThisCombat;
        bool equal = expected.StateText == actual.StateText;
        _writer.WriteGeneratedArtifact("multiplayer-relic-extra-turn-source.json", new
        {
            equal, rootFrozen, sourceConsumed, ownUntouched, peerUntouched, localEye._usedThisCombat,
            differences = expected.DescribeDifferences(actual, maximumDifferences: 12),
            expected = expected.StateText, actual = actual.StateText,
        });
        if (!equal || !rootFrozen || !sourceConsumed || !ownUntouched || !peerUntouched)
            throw new InvalidOperationException("Alternate extra-turn source did not preserve both players' Pael's Eyes: "
                + string.Join("; ", expected.DescribeDifferences(actual, maximumDifferences: 12)));
        _completedChecks.Add("MultiplayerRelicExtraTurnSource:NativeFullState:SourceConsumed:BothEyesUntouched:FrozenRoot");
    }

    private async Task AssertMultiplayerRelicOwnershipAsync(CombatState combat)
    {
        if (combat.Players.Count != 2)
            throw new InvalidOperationException("Relic ownership fixture requires two native players.");
        // The isolated test has no network transport; preserve the multiplayer ready quorum.
        var ready = AccessTools.Method(typeof(CombatManager), "AllPlayersReadyToEndTurn", [typeof(CombatTurnState)]);
        var prefix = AccessTools.Method(typeof(UnattendedTestRunner), nameof(MultiplayerRelicReadyPrefix));
        var harmony = new Harmony("CombatSolver.Tests.MultiplayerRelicOwnership");
        harmony.Patch(ready, prefix: new HarmonyMethod(prefix));
        ulong? originalLocal = LocalContext.NetId;
        List<object> evidence = [];
        List<string> failures = [];
        void SaveEvidence(string stage)
        {
            if (!string.IsNullOrWhiteSpace(_request.EvidenceDirectory))
                _writer.WriteGeneratedArtifact("multiplayer-relic-ownership.json", new
                {
                    stage, evidence, failures, combat.RoundNumber, combat.CurrentSide,
                    players = combat.Players.Select(player => new { player.NetId,
                        player.PlayerCombatState!.TurnNumber, player.PlayerCombatState.Phase }),
                });
        }
        void Check(string name, bool passed, object facts)
        {
            evidence.Add(new { name, passed, facts });
            if (!passed) failures.Add(name);
            SaveEvidence(name);
        }
        try
        {
            foreach (var (name, localIndex, localOwns, peerOwns, peerPlays) in new[]
            {
                ("peer_only", 1, false, true, false),
                ("both_local_extra", 1, true, true, true),
                ("both_extra", 1, true, true, false),
            })
            {
                Player local = combat.Players[localIndex];
                Player peer = combat.Players[1 - localIndex];
                SaveEvidence(name + ":prepare");
                LocalContext.NetId = local.NetId;
                foreach (Player player in combat.Players)
                {
                    foreach (RelicModel relic in player.Relics.ToArray()) await RelicCmd.Remove(relic);
                    foreach (PowerModel power in player.Creature.Powers.ToArray()) await PowerCmd.Remove(power);
                    foreach (PotionModel? potion in player.PotionSlots.ToArray()) potion?.Discard();
                    await ClearPlayerPilesAsync(player);
                    player.Creature.SetMaxHpInternal(500);
                    player.Creature.SetCurrentHpInternal(500);
                    await PowerCmd.Apply<BufferPower>(new ThrowingPlayerChoiceContext(), player.Creature,
                        32, player.Creature, null);
                    await InjectCardAsync(combat, player, new()
                    { CardId = player == peer && peerPlays ? "CHO_READY" : "STRIKE_IRONCLAD", Pile = "Hand" });
                    // Avoid the first-shuffle tutorial; this fixture only needs the extra-turn boundary.
                    for (int cardIndex = 0; cardIndex < 12; cardIndex++)
                        await InjectCardAsync(combat, player, new() { CardId = "DEFEND_IRONCLAD", Pile = "Draw" });
                    if ((player == local && localOwns) || (player == peer && peerOwns))
                        await RelicCmd.Obtain(ModelDb.Relic<PaelsEye>().ToMutable(), player);
                }
                if (peerPlays)
                {
                    SaveEvidence(name + ":peer_play");
                    CardModel attack = peer.PlayerCombatState!.Hand.Cards.Single();
                    if (!attack.CanPlayTargeting(null))
                        throw new InvalidOperationException("Peer fixture attack was not legal.");
                    // Exercise native manual-play hooks without the singleplayer queue's peer-card visuals.
                    (int energy, int stars) = await attack.SpendResources();
                    Task played = attack.OnPlayWrapper(new ThrowingPlayerChoiceContext(), null,
                        isAutoPlay: false, new ResourceInfo
                        { EnergySpent = energy, EnergyValue = energy, StarsSpent = stars, StarValue = stars },
                        skipCardPileVisuals: true);
                    while (!played.IsCompleted) { EnsureWithinDeadline(); await NextFrameAsync(); }
                    await played;
                }
                CombatRootSnapshot root = CombatRootSnapshot.Capture(combat);
                int originalPeerTurn = peer.PlayerCombatState!.TurnNumber;
                SolverDisplayNames names = SolverDisplayNames.Capture(combat);
                SearchPolicySnapshot policy = new MultiplayerSearchPolicy(Horizon: 2,
                    PreviousRoutes: [[new(PlanActionKind.EndTurn, root.StartTurnNumber)]]).Apply(
                    SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null)) with
                {
                    Profile = new SolverSearchProfile(4, 100, 12, 4, 4, 1000),
                    FixedBudget = true,
                    MaxDegreeOfParallelism = 1,
                };
                var team = root.Team!;
                var predicted = team.Fork();
                ulong[] expectedOwners = combat.Players.Where(player => player == local ? localOwns : peerOwns && !peerPlays)
                    .Select(player => player.NetId).ToArray();
                var next = AdvanceOneTeamSide(predicted);
                if (!next.Executed || next.NeedsChoice)
                    throw new InvalidOperationException("Relic extra-turn phase did not settle.");
                var owners = Enumerable.Range(0, team.Members.Count).Where(i => predicted.Extra(i))
                    .Select(i => team.Members[i].NetId).ToArray();
                Check(name + ":extra_owners", owners.SequenceEqual(expectedOwners), new { expectedOwners, owners });
                var expected = ContinuationStamp.CaptureTeam(team, predicted);
                Check(name + ":fork", ContinuationStamp.CaptureTeam(team, predicted.Fork()) == expected, new { localIndex });
                if (name == "peer_only")
                {
                    policy = policy with { Multiplayer = policy.Multiplayer! with
                        { Objective = new MultiplayerContributionSession().Observe(root.MultiplayerObservation!) } };
                    var damage = BattleDamageTracker.Observe(combat);
                    var driver = new MultiplayerHotSearch(root, policy, damage.PotionsUsedSoFar);
                    var search = Task.Run(() => driver.Search(names, damage, CancellationToken.None));
                    while (!search.IsCompleted) { EnsureWithinDeadline(); await NextFrameAsync(); }
                    var result = await search;
                    var labels = result.BestNode.Actions.SelectMany(action =>
                        SolverOverlaySnapshot.CaptureAction(action, []).RelicLabels).ToArray();
                    string ownerLabel = SolverText.Format($"队友 {1}：{ModelDb.Relic<PaelsEye>().Title.GetFormattedText()}");
                    Check(name + ":display_owner", labels.Any(l => l.Contains(ownerLabel)), new { labels, ownerLabel });
                    var route = team.Fork();
                    route.StepLocalAction(new HotExecScratch(), HotAction.EndTurn());
                    Check(name + ":no_borrowed_turn", route.EnemyCycles == 1 &&
                        route.State(localIndex).PlayerTurnNumber == root.StartTurnNumber + 1 &&
                        route.State(1 - localIndex).PlayerTurnNumber == originalPeerTurn + 2, new { route.EnemyCycles });
                }
                foreach (Player player in combat.Players) CombatManager.Instance.SetReadyToEndTurn(player, false);
                SaveEvidence(name + ":wait_native_extra");
                await WaitForRelicExtraTurnAsync(combat, expectedOwners, root, local, peer, originalPeerTurn);
                var actual = ContinuationStamp.CaptureLive(combat);
                Check(name + ":native_state", expected == actual, new { differences = expected.DescribeDifferences(actual, 12) });
                for (int seat = 0; seat < team.Members.Count; seat++)
                    if (combat.Players[seat].GetRelic<PaelsEye>() is { } eye)
                        Check(name + ":relic_owner:" + seat, IsEyeUsed(predicted, seat) == eye._usedThisCombat,
                            new { seat, eye._usedThisCombat });
                Check(name + ":frozen_root", ContinuationStamp.CaptureTeam(team, team.Fork()) == root.ContinuationStamp, new { localIndex });
                if (name == "both_extra") break;
                int round = combat.RoundNumber;
                foreach (Player player in CombatManager.Instance.PlayersTakingExtraTurn)
                    CombatManager.Instance.SetReadyToEndTurn(player, false);
                SaveEvidence(name + ":wait_normal_turn");
                while (combat.RoundNumber == round || combat.CurrentSide != CombatSide.Player
                    || combat.Players.Any(player => player.PlayerCombatState!.Phase != PlayerTurnPhase.Play))
                {
                    EnsureWithinDeadline();
                    await NextFrameAsync();
                }
                SaveEvidence(name + ":normal_turn");
            }
            if (failures.Count > 0)
                throw new InvalidOperationException("Multiplayer relic ownership failures: " + string.Join(", ", failures));
            _completedChecks.Add("MultiplayerRelicOwnership:PeerOnly:LocalExtra:BothExtra:NativeFullState:Fork:DisplayOwner");
        }
        finally
        {
            LocalContext.NetId = originalLocal;
            harmony.Unpatch(ready, prefix);
            SaveEvidence("finished");
        }
    }

    private async Task WaitForRelicExtraTurnAsync(CombatState combat, ulong[] owners,
        CombatRootSnapshot root, Player local, Player peer, int originalPeerTurn)
    {
        int expectedLocalTurn = root.StartTurnNumber + (owners.Contains(local.NetId) ? 1 : 0);
        int expectedPeerTurn = originalPeerTurn + (owners.Contains(peer.NetId) ? 1 : 0);
        while (!CombatManager.Instance.PlayersTakingExtraTurn.Select(player => player.NetId).SequenceEqual(owners)
            || local.PlayerCombatState!.TurnNumber != expectedLocalTurn
            || peer.PlayerCombatState!.TurnNumber != expectedPeerTurn
            || combat.Players.Where(player => owners.Contains(player.NetId))
                .Any(player => player.PlayerCombatState!.Phase != PlayerTurnPhase.Play))
        {
            EnsureWithinDeadline();
            await NextFrameAsync();
        }
        await RunManager.Instance.ActionExecutor.FinishedExecutingActions();
    }

    private static bool MultiplayerRelicReadyPrefix(CombatTurnState __0, ref bool __result)
    {
        __result = __0.PlayersReadyToEndTurn.Count == __0.State.Players.Count
            && __0.State.CurrentSide == CombatSide.Player;
        return false;
    }
    private static bool IsEyeUsed(HotTeamBranch branch, int seat) =>
        branch.State(seat).RelicStates[branch.Root.Members[seat].Combat.Rules.GetRelicStateSlot(HotRelicId.PaelsEye)].Current != 0;

    private static HotStepResult AdvanceOneTeamSide(HotTeamBranch branch)
    {
        var scratch = new HotExecScratch();
        using var focus = branch.EnterSeat(scratch, branch.Root.LocalIndex);
        scratch.BeginAction([]);
        return branch.AdvanceUntilLocalTurn(scratch, stopAtPeerTurn: true);
    }

}
