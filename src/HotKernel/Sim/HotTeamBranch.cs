namespace CombatSolver.HotKernel;

internal sealed partial class HotTeamBranch
{
    internal void AppendImpaledTail(int seat, uint enemyId, byte arrow)
    {
        var key = (seat, enemyId);
        var updated = new Dictionary<(int, uint), byte[]>(_impaledTails);
        updated[key] = _impaledTails.TryGetValue(key, out var old) ? [..old, arrow] : [arrow];
        _impaledTails = updated;
    }

    internal int TakeImpaledTail(int seat, uint enemyId)
    {
        var key = (seat, enemyId);
        if (!_impaledTails.TryGetValue(key, out var old)) return -1;
        var updated = new Dictionary<(int, uint), byte[]>(_impaledTails);
        if (old.Length == 1) updated.Remove(key);
        else updated[key] = old[1..];
        _impaledTails = updated;
        return old[0];
    }

    internal void DislodgeArrowsOnOwnerDeath(HotExecScratch scratch, byte applier, int enemySlot,
        ushort sourceDefId, byte sourceUpgrade)
    {
        int actor = scratch.TeamSeat;
        for (int seat = 0; seat < _states.Length; seat++)
        {
            if (TranslateSlot(actor, seat, applier) != 0) continue;
            if (State(seat).Player.CurrentHp <= 0) return;
            using var focus = EnterSeat(scratch, seat);
            HotFoolTarot.DislodgeAllArrowsFromEnemy(ref State(seat), ref Cold(seat), Rules(seat), scratch,
                enemySlot, sourceDefId, sourceUpgrade);
            return;
        }
        throw new InvalidOperationException("Impaled has no matching shooter in the team branch.");
    }

    private int? _activeItemSeat;

    internal void HandleMemberDeath(int seat)
    {
        ref var state = ref State(seat);
        state.Energy = state.Stars = 0;
        if (state.CurrentSide == HotCombatSide.Player) _ready[seat] = true;
        RemoveCoverFromDeadSeat(seat);
        if (_activeItemSeat != seat && state.PlayCount == 0) RemoveDeadMemberCards(seat);
    }

    private void RemoveDeadMemberCards(int seat)
    {
        ref var state = ref State(seat);
        while (state.TotalCardCount > 0)
        {
            int index = state.TotalCardCount - 1;
            HotColdSidecar.RemoveDecimalVar(ref Cold(seat), state.Cards[index].CardUid);
            HotPiles.RemoveCard(ref state, index);
        }
    }

    public HotStepResult StepLocalAction(HotExecScratch scratch, HotAction action,
        ReadOnlySpan<HotChoiceSelection> choices = default, int? potionRecipient = null, int? cardRecipient = null)
    {
        int local = Root.LocalIndex;
        if (_ready[local])
            throw new InvalidOperationException("The local player has already ended their turn.");

        if (potionRecipient is { } seat && (action.Kind != HotActionKind.UsePotion ||
            (uint)seat >= (uint)Root.Members.Count || State(seat).Player.CurrentHp <= 0 ||
            !HotCombatEngine.CanUsePotion(in State(local), Rules(local), action.SlotOrHandIdx) ||
            Rules(local).Potions[State(local).Potions[action.SlotOrHandIdx]].Target != MegaCrit.Sts2.Core.Entities.Cards.TargetType.AnyPlayer))
            return new HotStepResult(false, false, State(local).TerminalOutcome);

        if (action.Kind == HotActionKind.PlayCard)
        {
            if (action.SlotOrHandIdx >= State(local).HandCount) return new(false, false, State(local).TerminalOutcome);
            var card = State(local).Cards[action.SlotOrHandIdx];
            var target = HotCombatEngine.GetEffectiveCardTargetType(in State(local), in card, Rules(local).Cards[card.CardDefId], Rules(local));
            if (!IsLegalCardRecipient(local, target, cardRecipient))
                return new(false, false, State(local).TerminalOutcome);
        }
        else if (cardRecipient.HasValue)
            return new(false, false, State(local).TerminalOutcome);

        using var owner = EnterSeat(scratch, local);
        ChoiceOwner = null;
        if (_pendingStart is { } pending)
        {
            if (action.Kind != HotActionKind.TurnSetup) return new(false, false, State(local).TerminalOutcome);
            scratch.BeginAction(choices);
            var rules = Rules(local);
            int index = pending.RelicIndex;
            if ((uint)index >= (uint)rules.ActiveRelics.Length ||
                rules.Relics[rules.ActiveRelics[index].RelicDefId].RelicId != HotRelicId.ToastyMittens)
                throw new InvalidOperationException("The pending local turn-start relic is absent from the frozen active list.");
            ref var state = ref State(local);
            HotCombatEngine.SnapshotAndClearHistoryCourse(ref state, out bool hadHistory, out var history, out ushort uid);
            HotHookArgs args = new() { Side = HotCombatSide.Player, ActorSlot = 0, BoolFlag = _extra[local] };
            HotCombatEngine.DispatchRemainingPlayerTurnStartRelics(ref state, ref Cold(local), rules,
                scratch, index, ref args);
            if (!scratch.NeedsChoice && !HotCombatEngine.CheckWinCondition(ref state, rules))
                HotCombatEngine.RunAutoPrePlayPhase(ref state, ref Cold(local), rules, scratch, hadHistory, in history, uid);
            if (scratch.NeedsChoice) ChoiceOwner ??= local;
            else _pendingStart = null;
            ShareBoard(local);
            return new(true, scratch.NeedsChoice, state.TerminalOutcome);
        }
        if (action.Kind == HotActionKind.EndTurn)
        {
            scratch.BeginAction(choices);
            return AdvanceUntilLocalTurn(scratch);
        }
        HotStepResult result;
        scratch.PotionRecipient = potionRecipient;
        scratch.CardRecipient = cardRecipient;
        scratch.TargetedCardUid = action.Kind == HotActionKind.PlayCard ? State(local).Cards[action.SlotOrHandIdx].CardUid : (ushort)0;
        try
        {
            _activeItemSeat = action.Kind is HotActionKind.PlayCard or HotActionKind.UsePotion ? local : null;
            result = HotCombatEngine.Step(ref State(local), ref Cold(local), Rules(local), scratch, action, choices);
        }
        finally
        {
            _activeItemSeat = null;
            scratch.PotionRecipient = null;
            scratch.CardRecipient = null;
            scratch.TargetedCardUid = 0;
        }
        if (result.NeedsChoice) ChoiceOwner ??= local;
        if (result.Executed && !result.NeedsChoice)
        {
            if (State(local).Player.CurrentHp <= 0 && HasLivingPlayer()) RemoveDeadMemberCards(local);
            ShareBoard(local);
        }
        return result;
    }

    internal void UsePotionOnPeer(int seat, ushort potionDefId, HotCustomPotionId id, HotExecScratch scratch)
    {
        byte applier = TranslateSlot(scratch.TeamSeat, seat, 0);
        using var focus = EnterSeat(scratch, seat);
        HotPotions.RunEffect(ref State(seat), ref Cold(seat), Rules(seat), scratch, potionDefId, id,
            targetEnemySlot: -1, applier);
    }

    // Only combat-wide values travel between actor views. Each seat keeps its own hand,
    // turn state, summons, relic counters and private NonCombatGeneration stream.
    internal void ShareBoard(int actor)
    {
        for (int seat = 0; seat < Root.Members.Count; seat++)
            if (seat != actor)
                CopyBoard(actor, seat);
    }

    private void CopyBoard(int from, int to)
    {
        ref var source = ref State(from);
        ref var target = ref State(to);
        // Each view captures the native possessed-stat dictionary entry for its own creature.
        Span<(int Strength, int Dexterity)> debts = stackalloc (int, int)[HotLimits.MaxEnemies];
        debts.Clear();
        var catalog = Rules(to).Powers;
        for (int i = 0; i < target.PowerCount; i++)
        {
            ref readonly var power = ref target.Powers[i];
            if (!IsEnemy(power.OwnerSlot)) continue;
            int index = power.OwnerSlot - 3;
            if (target.Enemies[index].Vital.CombatId != source.Enemies[index].Vital.CombatId) continue;
            if (catalog[power.PowerDefId].PowerId == HotPowerId.PossessStrengthPower) debts[index].Strength = power.Aux0;
            if (catalog[power.PowerDefId].PowerId == HotPowerId.PossessSpeedPower) debts[index].Dexterity = power.Aux0;
        }
        target.Enemies = source.Enemies;
        target.EnemyCount = source.EnemyCount;
        target.ActiveEnemyRoster = source.ActiveEnemyRoster;
        target.RosterCount = source.RosterCount;
        target.NextCreatureId = source.NextCreatureId;
        target.OutstandingStolenGold = source.OutstandingStolenGold;
        target.OutstandingStolenCards = source.OutstandingStolenCards;
        target.RoundNumber = source.RoundNumber;
        target.CurrentSide = source.CurrentSide;
        target.ShuffleEventCount = source.ShuffleEventCount;
        const HotCombatFlags boardFlags = HotCombatFlags.IsInProgress | HotCombatFlags.BattlewornDummyTimedOut
            | HotCombatFlags.EncounterGoldForfeited;
        target.CombatFlags = (target.CombatFlags & ~boardFlags) | (source.CombatFlags & boardFlags);
        for (int i = 0; i < HotLimits.MaxRngStreams; i++)
            if (i != (int)HotRngStream.NonCombatGeneration) target.Rng[i] = source.Rng[i];

        int count = 0;
        for (int i = 0; i < target.PowerCount; i++)
            if (!IsEnemy(target.Powers[i].OwnerSlot)) target.Powers[count++] = target.Powers[i];
        for (int i = 0; i < source.PowerCount; i++)
        {
            var power = source.Powers[i];
            if (!IsEnemy(power.OwnerSlot)) continue;
            if (count == HotLimits.MaxPowers)
                throw new HotCapacityExceededException("Cannot fit the shared enemy powers in the participant state.");
            if (catalog[power.PowerDefId].PowerId == HotPowerId.PossessStrengthPower) power.Aux0 = debts[power.OwnerSlot - 3].Strength;
            if (catalog[power.PowerDefId].PowerId == HotPowerId.PossessSpeedPower) power.Aux0 = debts[power.OwnerSlot - 3].Dexterity;
            power.ApplierSlot = TranslateSlot(from, to, power.ApplierSlot);
            power.TargetSlot = TranslateSlot(from, to, power.TargetSlot);
            target.Powers[count++] = power;
        }
        target.PowerCount = checked((byte)count);
        target.ActiveHookMask = HotCombatEngine.RecomputeActiveHookMask(in target, Root.Members[to].Combat.Rules);
        var logs = Cold(from)?.MonsterLogs;
        ref var cold = ref Cold(to);
        if (!ReferenceEquals(cold?.MonsterLogs, logs))
            cold = cold == null ? new HotColdSidecar(MonsterLogs: logs) : cold with { MonsterLogs = logs };
        if (source.TerminalOutcome != HotCombatOutcome.Ongoing)
        {
            target.TerminalOutcome = source.TerminalOutcome;
            target.TerminalTurn = source.TerminalTurn;
        }
    }

    private static bool IsEnemy(byte slot) => slot is >= 3 and < (3 + HotLimits.MaxEnemies);

    private byte TranslateSlot(int from, int to, byte slot)
    {
        if (IsEnemy(slot) || slot == byte.MaxValue) return slot;
        var allies = Root.Members[from].AllySlots;
        for (int i = 0; i < allies.Count; i++)
            if (allies[i] == slot) return Root.Members[to].AllySlots[i];
        throw new InvalidOperationException($"Unmapped multiplayer creature slot {slot} on seat {from}.");
    }
}
