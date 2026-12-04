namespace CombatSolver.HotKernel;

internal sealed partial class HotTeamBranch
{
    internal SeatScope EnterSeat(HotExecScratch scratch, int seat) => new(this, scratch, seat);

    internal readonly ref struct SeatScope
    {
        private readonly HotTeamBranch _branch;
        private readonly HotExecScratch _scratch;
        private readonly HotTeamBranch? _parent;
        private readonly HotRules? _previousRules;
        private readonly int _previousSeat;
        private readonly int _seat;

        internal SeatScope(HotTeamBranch branch, HotExecScratch scratch, int seat)
        {
            _branch = branch;
            _scratch = scratch;
            _parent = scratch.Team;
            _previousSeat = scratch.TeamSeat;
            _seat = seat;
            if (_parent != null && _parent != branch)
                throw new InvalidOperationException("A combat action cannot switch to another branch.");
            if (_parent != null && _previousSeat != seat)
                branch.CopyBoard(_previousSeat, seat);
            _previousRules = HotPiles.PushActiveRules(branch.Root.Members[seat].Combat.Rules);
            scratch.Team = branch;
            scratch.TeamSeat = seat;
        }

        public void Dispose()
        {
            if (_scratch.NeedsChoice) _branch.ChoiceOwner ??= _seat;
            HotPiles.PopActiveRules(_previousRules);
            _scratch.Team = _parent;
            _scratch.TeamSeat = _previousSeat;
            if (_parent != null && _previousSeat != _seat)
                _branch.CopyBoard(_seat, _previousSeat);
        }
    }

    internal void RecordDamage(int seat, byte dealer, byte target, int hpLost)
    {
        if (!IsEnemy(target) || hpLost <= 0) return;
        TotalDamage = checked(TotalDamage + hpLost);
        if (dealer == byte.MaxValue)
            UnattributedDamage = checked(UnattributedDamage + hpLost);
        else if (seat == Root.LocalIndex && (dealer < 3 || dealer >= 19 && dealer < 128))
            LocalDamage = checked(LocalDamage + hpLost);
    }

    // A native AttackCommand hit has one target per living player. HP/block application,
    // post-damage listeners and death processing are three separate loops in CreatureCmd.Damage.
    internal bool DealMonsterHit(HotExecScratch scratch, byte dealer, int damage, Span<int> unblockedHits,
        ref bool fullyBlockedAnyHit, ref int suckHits)
    {
        int actor = scratch.Team == null ? Root.LocalIndex : scratch.TeamSeat;
        using var action = EnterSeat(scratch, actor);
        if (!IsEnemy(dealer) || !HotCombatEngine.IsValidEnemyTarget(in State(actor), dealer - 3))
            return false;
        int count = Root.Members.Count;
        var source = new HotCombatEngine.HotDamageSource(dealer, -1, 0, 0, true, false, false);
        // Each original target can also produce results for its block owner and its two pets.
        const int receiversPerSeat = 4;
        Span<HotCombatEngine.HotDamageResult> hits = stackalloc HotCombatEngine.HotDamageResult[count * receiversPerSeat];
        Span<int> lengths = stackalloc int[count];
        Span<uint> kills = stackalloc uint[count];
        bool damagedAny = false;
        for (int seat = 0; seat < count; seat++)
        {
            using var focus = EnterSeat(scratch, seat);
            lengths[seat] = HotCombatEngine.SettleDamageTarget(ref State(seat), ref Cold(seat),
                Root.Members[seat].Combat.Rules, scratch, in source, 0, damage,
                hits.Slice(seat * receiversPerSeat, receiversPerSeat));
            if (scratch.NeedsChoice) return false;
        }
        for (int seat = 0; seat < count; seat++)
        {
            var results = hits.Slice(seat * receiversPerSeat, lengths[seat]);
            if (results.IsEmpty) continue;
            using var focus = EnterSeat(scratch, seat);
            kills[seat] = HotCombatEngine.DispatchDamageResults(ref State(seat), ref Cold(seat),
                Root.Members[seat].Combat.Rules, scratch, in source, results);
            if (scratch.NeedsChoice) return false;
            fullyBlockedAnyHit |= results[0].FullyBlocked;
            if (results[0].Unblocked > 0) unblockedHits[seat]++;
            foreach (var result in results)
                damagedAny |= result.Unblocked > 0;
        }
        for (int seat = 0; seat < count; seat++)
        {
            if (lengths[seat] == 0 || kills[seat] == 0) continue;
            using var focus = EnterSeat(scratch, seat);
            HotCombatEngine.KillDamageReceivers(ref State(seat), ref Cold(seat), Root.Members[seat].Combat.Rules,
                scratch, in source, hits.Slice(seat * receiversPerSeat, lengths[seat]), kills[seat]);
            if (scratch.NeedsChoice) return false;
        }
        if (damagedAny) suckHits++;
        ShareBoard(actor);
        return HasLivingPlayer() && HotCombatEngine.IsValidEnemyTarget(in State(actor), dealer - 3);
    }

    internal bool HasLivingPlayer()
    {
        for (int seat = 0; seat < _states.Length; seat++)
            if (_states[seat].Player.CurrentHp > 0) return true;
        return false;
    }

    internal void AddPainfulStabsWounds(HotExecScratch scratch, ReadOnlySpan<int> unblockedHits, int stacks)
    {
        for (int seat = 0; seat < unblockedHits.Length; seat++)
        {
            if (unblockedHits[seat] == 0 || State(seat).Player.CurrentHp <= 0) continue;
            using var focus = EnterSeat(scratch, seat);
            HotMonsters.AddMonsterStatusCards(ref State(seat), ref Cold(seat), Root.Members[seat].Combat.Rules,
                scratch, HotCustomCardId.Wound, HotPileKind.Discard, stacks * unblockedHits[seat], randomPos: false);
            if (scratch.NeedsChoice) return;
        }
    }
}
