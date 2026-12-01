using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;

namespace CombatSolver;

internal sealed partial class UnattendedTestRunner
{
    private async Task AssertMultiplayerArrowOwnershipAsync(CombatState combat)
    {
        Player local = LocalContext.GetMe(combat) ?? throw new InvalidOperationException("Missing local player.");
        Player peer = combat.Players.Single(player => player != local);
        Creature enemy = combat.Enemies.Single();
        foreach (Player player in combat.Players)
        {
            foreach (var relic in player.Relics.ToArray()) await RelicCmd.Remove(relic);
            foreach (var power in player.Creature.Powers.ToArray()) await PowerCmd.Remove(power);
            foreach (var potion in player.PotionSlots.ToArray()) potion?.Discard();
            await ClearPlayerPilesAsync(player);
            SetEnergy(player, 99);
            await InjectCardAsync(combat, player, new() { CardId = "QUICK_SHOT", Pile = "Hand", Count = 3 });
            await InjectCardAsync(combat, player, new() { CardId = "STRIKE_FOOL", Pile = "Hand", Count = 3 });
        }
        foreach (var power in enemy.Powers.ToArray()) await PowerCmd.Remove(power);
        enemy.SetMaxHpInternal(999);
        enemy.SetCurrentHpInternal(999);
        await InjectCardAsync(combat, local, new() { CardId = "QUIVER", Pile = "Hand" });

        async Task NativePlay(CardModel card, Creature? target)
        {
            (int energy, int stars) = await card.SpendResources();
            await card.OnPlayWrapper(new ThrowingPlayerChoiceContext(), target, isAutoPlay: false,
                new ResourceInfo { EnergySpent = energy, EnergyValue = energy, StarsSpent = stars, StarValue = stars },
                skipCardPileVisuals: true);
        }

        SetStage("multiplayer_arrow_peer_setup");
        await NativePlay(FindActualHandCard(peer, "QUICK_SHOT", 0), enemy);
        var root = CombatRootSnapshot.Capture(combat);
        var team = root.Team!;
        var parent = team.Fork();
        var sibling = parent.Fork();
        var child = parent.Fork();
        List<string> checks = [];

        void Check(bool passed, string name)
        {
            if (!passed) throw new InvalidOperationException("Multiplayer arrow contract: " + name);
            checks.Add(name);
        }
        ContinuationStamp Predicted(HotTeamBranch branch) => ContinuationStamp.CaptureTeam(branch.Root, branch);
        int PowerIndex(HotTeamBranch branch, int seat)
        {
            var rules = branch.Root.Members[seat].Combat.Rules;
            for (int i = 0; i < branch.State(seat).PowerCount; i++)
            {
                var power = branch.State(seat).Powers[i];
                if (power.OwnerSlot == 3 && power.ApplierSlot == 0 && rules.Powers[power.PowerDefId].PowerId == HotPowerId.ImpaledPower)
                    return i;
            }
            return -1;
        }
        (int Amount, int HitCounter, int ArrowCount)? Impaled(HotTeamBranch branch, Player owner)
        {
            int seat = combat.Players.ToList().IndexOf(owner);
            int i = PowerIndex(branch, seat);
            if (i < 0) return null;
            var power = branch.State(seat).Powers[i];
            int extra = branch.ImpaledTails.TryGetValue((seat, enemy.CombatId!.Value), out var tail) ? tail.Length : 0;
            return (power.Amount, power.Aux0, (power.Aux1 >> 25) + extra);
        }
        void Equal(string stage)
        {
            var expected = Predicted(child);
            var actual = ContinuationStamp.CaptureLive(combat, multiplayerAdvisor: true);
            if (expected.StateText != actual.StateText)
            {
                _writer.WriteGeneratedArtifact("multiplayer-arrow-difference.json", new
                {
                    stage, expected = expected.StateText, actual = actual.StateText,
                    differences = expected.DescribeDifferences(actual, maximumDifferences: 12),
                });
                throw new InvalidOperationException(stage + ": "
                    + string.Join("; ", expected.DescribeDifferences(actual, maximumDifferences: 12)));
            }
            checks.Add(stage + ":FullNativeState");
        }
        void ArrowReferences(HotTeamBranch branch)
        {
            for (int seat = 0; seat < combat.Players.Count; seat++)
            {
                var native = enemy.Powers.OfType<ImpaledPower>().SingleOrDefault(power => power.Applier == combat.Players[seat].Creature);
                if (native == null) { Check(PowerIndex(branch, seat) < 0, "absent_owner_power"); continue; }
                int i = PowerIndex(branch, seat);
                Check(i >= 0 && Impaled(branch, combat.Players[seat])?.ArrowCount == native.Arrows.Count, "owned_arrow_count");
                for (int n = 0; n < Math.Min(5, native.Arrows.Count); n++)
                    Check(((branch.State(seat).Powers[i].Aux1 >> (5 * n)) & 31) ==
                        HotImportSupport.ArrowSlotIndex(combat.Players[seat].PlayerCombatState!.Arrows, native.Arrows[n]), "ordered_owned_arrow");
            }
        }
        async Task Play(Player owner, string id, Creature? target)
        {
            SetStage("multiplayer_arrow_" + owner.NetId + "_" + id);
            CardModel card = FindActualHandCard(owner, id, 0);
            int seat = combat.Players.ToList().IndexOf(owner);
            int hand = owner.PlayerCombatState!.Hand.Cards.ToList().IndexOf(card);
            var move = HotAction.PlayCard(hand, target == null ? -1 : 0);
            ApplyArrowFixtureAction(child, seat, move);
            await NativePlay(card, target);
            Equal(owner.NetId + ":" + id);
            ArrowReferences(child);
        }

        Equal("peer_only_root");
        await Play(local, "QUICK_SHOT", enemy);
        Check(Impaled(child, local) is { Amount: 1 } && Impaled(child, peer) is { Amount: 1 },
            "distinct_applier_instances");
        var bothRoot = CombatRootSnapshot.Capture(combat);
        var both = bothRoot.Team!.Fork();
        string bothInitial = Predicted(both).StateText;
        Check(bothInitial == ContinuationStamp.CaptureLive(combat, multiplayerAdvisor: true).StateText,
            "two_instance_root_native_state");
        ArrowReferences(both.Fork());

        await Play(local, "QUIVER", null);
        await Play(local, "QUICK_SHOT", enemy);
        Check(Impaled(child, local) is { Amount: 1, ArrowCount: 2 }
            && Impaled(child, peer) is { HitCounter: 3, ArrowCount: 1 }, "same_applier_arrows_share_instance");

        int actor = team.LocalIndex;
        var scratch = new HotExecScratch { Team = child, TeamSeat = actor };
        HotCombatEngine.ApplyPowerById(ref child.State(actor), ref child.Cold(actor), team.Members[actor].Combat.Rules,
            scratch, 3, 0, HotPowerId.ImpaledPower, 2);
        child.ShareBoard(actor);
        await PowerCmd.Apply<ImpaledPower>(new ThrowingPlayerChoiceContext(), enemy, 2, local.Creature, null);
        Equal("same_applier_power_stacking");
        Check(Impaled(child, local) is { Amount: 3 } && Impaled(child, peer) is { Amount: 1 },
            "stacking_preserves_peer_amount");
        await Play(local, "STRIKE_FOOL", enemy);
        await Play(local, "STRIKE_FOOL", enemy);
        Check(Impaled(child, local) is { ArrowCount: 1 }
            && Impaled(child, peer) is { HitCounter: 3, ArrowCount: 1 }, "automatic_retrieval_is_per_applier");
        child.DislodgeArrowsOnOwnerDeath(scratch, 0, 0, 0, 0);
        child.ShareBoard(actor);
        await ArrowCmd.DislodgeArrow(enemy, local, new ThrowingPlayerChoiceContext(), null);
        Equal("local_removed_peer_retained");
        Check(Impaled(child, local) == null && Impaled(child, peer) != null,
            "removal_preserves_other_applier");
        await Play(local, "QUICK_SHOT", enemy);
        Check(Impaled(child, local) is { Amount: 1, HitCounter: 3 }, "reapplication_is_fresh_instance");
        for (int index = 0; index < 3; index++) await Play(peer, "STRIKE_FOOL", enemy);
        Check(Impaled(child, peer) == null && Impaled(child, local) is { HitCounter: 3 },
            "peer_retrieval_preserves_local_counter");

        var descendant = child.Fork();
        ArrowReferences(descendant);
        int powerIndex = PowerIndex(descendant, actor);
        descendant.State(actor).Powers[powerIndex].Aux0--;
        Check(Impaled(child, local)?.HitCounter == 3 && Impaled(descendant, local)?.HitCounter == 2,
            "descendant_power_and_arrow_isolation");
        Check(Predicted(parent).StateText == root.ContinuationStamp.StateText
            && Predicted(sibling).StateText == root.ContinuationStamp.StateText
            && Predicted(both).StateText == bothInitial, "parent_sibling_and_recaptured_root_frozen");
        _writer.WriteGeneratedArtifact("multiplayer-arrow-ownership.json", new
        { passed = true, checks, nativeFullStateCompared = true, networkValidated = false });
        _completedChecks.Add("MultiplayerArrowOwnership:" + checks.Count + ":NativeState:PerApplier:Stack:Retrieve:Reapply:Fork");
    }
    private static CardModel FindActualHandCard(Player owner, string id, int occurrence)
        => owner.PlayerCombatState!.Hand.Cards.Where(card => card.Id.Entry == id).ElementAt(occurrence);

    private static void ApplyArrowFixtureAction(HotTeamBranch branch, int seat, HotAction move)
    {
        var scratch = new HotExecScratch();
        using var focus = branch.EnterSeat(scratch, seat);
        var result = HotCombatEngine.Step(ref branch.State(seat), ref branch.Cold(seat),
            branch.Root.Members[seat].Combat.Rules, scratch, move);
        if (!result.Executed || result.NeedsChoice) throw new InvalidOperationException("Observed native card was not replayable.");
        branch.ShareBoard(seat);
    }

}
