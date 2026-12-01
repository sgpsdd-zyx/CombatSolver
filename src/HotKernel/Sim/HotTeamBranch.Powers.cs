namespace CombatSolver.HotKernel;

internal sealed partial class HotTeamBranch
{
    internal void GainGold(HotExecScratch scratch, int amount)
    {
        int seat = scratch.TeamSeat;
        var rules = Rules(seat);
        ref var state = ref State(seat);
        decimal modified = amount;
        bool listens = (state.CombatFlags & HotCombatFlags.PlayerHooksActive) != 0;
        if (listens)
        {
            foreach (var item in rules.ActiveRelics)
            {
                var relic = rules.Relics[item.RelicDefId];
                if (relic.RelicId == HotRelicId.Ectoplasm) return;
                modified *= relic.GoldMultiplier;
            }
        }
        if (modified <= 0) return;
        state.Gold += (int)modified;
        if (listens)
            foreach (var item in rules.ActiveRelics)
            {
                var relic = rules.Relics[item.RelicDefId];
                if (relic.RelicId == HotRelicId.DragonFruit)
                    HotCombatEngine.GainMaxHp(ref state, ref Cold(seat), rules, scratch, 0, relic.PrimaryValue);
            }
    }

    internal byte CreatorSlot(HotExecScratch scratch, int? creator) =>
        TranslateSlot(creator ?? scratch.TeamSeat, scratch.TeamSeat, 0);

    internal void DispatchSoulGeneration(HotExecScratch scratch, int creator, ref HotHookArgs args)
    {
        int owner = scratch.TeamSeat;
        for (int seat = 0; seat < Root.Members.Count && !scratch.NeedsChoice; seat++)
        {
            using var focus = EnterSeat(scratch, seat);
            var rules = Rules(seat);
            if (seat == owner)
            {
                HotCombatEngine.DispatchHooks(ref State(seat), ref Cold(seat), rules, scratch, HotHookMask.AfterCardGenerated, ref args);
                continue;
            }
            if (State(seat).Player.CurrentHp <= 0) continue;
            var peer = args;
            peer.ActorSlot = TranslateSlot(creator, seat, 0);
            peer.CardIdx = -1;
            peer.CardUid = 0;
            for (int i = 0; i < State(seat).PowerCount; i++)
                if (State(seat).Powers[i].OwnerSlot == 0 && rules.Powers[State(seat).Powers[i].PowerDefId].PowerId == HotPowerId.SoulboundPower)
                    HotRegentNecro.TryDispatchPowerHook(ref State(seat), ref Cold(seat), rules, scratch,
                        HotHookMask.AfterCardGenerated, i, ref peer);
        }
    }

    internal int CountCovered(int donor)
    {
        int count = 0;
        for (int seat = 0; seat < Root.Members.Count; seat++)
        {
            byte source = TranslateSlot(donor, seat, 0);
            for (int i = 0; i < State(seat).PowerCount; i++)
            {
                ref var p = ref State(seat).Powers[i];
                if (p.OwnerSlot == 0 && p.ApplierSlot == source && Rules(seat).Powers[p.PowerDefId].PowerId == HotPowerId.CoveredPower)
                {
                    count++;
                    break;
                }
            }
        }
        return count;
    }

    private void RemoveCoverFromDeadSeat(int dead)
    {
        for (int seat = 0; seat < Root.Members.Count; seat++)
        {
            ref var state = ref State(seat);
            for (int i = state.PowerCount - 1; i >= 0; i--)
            {
                ref var p = ref state.Powers[i];
                if (p.OwnerSlot == 0 && Rules(seat).Powers[p.PowerDefId].PowerId == HotPowerId.CoveredPower &&
                    (seat == dead || p.ApplierSlot == TranslateSlot(dead, seat, 0)))
                {
                    HotCombatEngine.RemovePowerAt(ref state, i);
                    state.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in state, Rules(seat));
                }
            }
        }
        for (int seat = 0; seat < Root.Members.Count; seat++)
            if (CountCovered(seat) == 0)
                HotCombatEngine.SetPowerAmount(ref State(seat), Rules(seat), 0, Rules(seat).GetPowerDefId(HotPowerId.InterceptPower), 0);
    }

    private int FindLearning(int observer, byte target)
    {
        ref var state = ref State(observer);
        for (int i = 0; i < state.PowerCount; i++)
        {
            ref var p = ref state.Powers[i];
            if (p.OwnerSlot == 0 && p.Aux0 == target && Rules(observer).Powers[p.PowerDefId].PowerId == HotPowerId.ImitationLearningPower)
                return i;
        }
        return -1;
    }

    internal sealed record Imitation(int Seat, byte Target, HotCard Copy, decimal DecimalDelta, HotCardCostOverflow? Overflow);

    internal List<Imitation>? CaptureImitations(HotExecScratch scratch, in HotCard card, HotColdSidecar? cold)
    {
        int source = scratch.TeamSeat;
        List<Imitation>? result = null;
        for (int i = 0; i < Root.Members.Count; i++)
        {
            byte target = TranslateSlot(source, i, 0);
            if (i == source || State(i).Player.CurrentHp <= 0 || FindLearning(i, target) < 0) continue;
            var copy = card;
            var uid = card.CardUid;
            var overflow = cold?.CostOverflow?.FirstOrDefault(entry => entry.CardUid == uid);
            copy.Flags &= ~(HotCardFlags.HasDeckVersion | HotCardFlags.RemovedFromState | HotCardFlags.ExhaustOnNextPlay | HotCardFlags.IsDupe | HotCardFlags.FetchPlayedThisTurn);
            copy.Flags |= HotCardFlags.IsClone;
            copy.DampenOrigUpg = 0;
            HotCombatEngine.ClearPerInstanceHistoryOnClone(ref copy, Rules(i));
            (result ??= []).Add(new(i, target, copy, HotColdSidecar.GetDecimalVarDelta(cold, uid), overflow));
        }
        return result;
    }

    internal void PlayImitations(HotExecScratch scratch, List<Imitation> copies)
    {
        foreach (var item in copies)
        {
            using var focus = EnterSeat(scratch, item.Seat);
            ref var state = ref State(item.Seat);
            ref var cold = ref Cold(item.Seat);
            var rules = Rules(item.Seat);
            int power = FindLearning(item.Seat, item.Target);
            if (power < 0 || state.Player.CurrentHp <= 0) continue;
            var copy = item.Copy;
            copy.CardUid = state.NextCardUid++;
            if (item.Overflow is { } cost)
                cold = (cold ?? new()) with { CostOverflow = [.. cold?.CostOverflow ?? [], cost with { CardUid = copy.CardUid }] };
            HotColdSidecar.SetDecimalVarDelta(ref cold, copy.CardUid, item.DecimalDelta);
            if (HotCombatEngine.CheckShouldPlayRestrictions(in state, in copy, rules.Cards[copy.CardDefId], rules, true))
                HotCombatEngine.DecrementPowerAt(ref state, rules, power);
            int index = HotPiles.AddCard(ref state, in copy, HotPileKind.Play, state.PlayCount);
            HotCombatEngine.AutoPlayCard(ref state, ref cold, rules, scratch, index);
            if (scratch.NeedsChoice) return;
        }
    }
}
