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
        Span<HotCombatEngine.HotHit> hits = stackalloc HotCombatEngine.HotHit[count];
        hits.Clear();
        bool damagedAny = false;
        for (int seat = 0; seat < count; seat++)
        {
            using var focus = EnterSeat(scratch, seat);
            hits[seat] = HotCombatEngine.ApplyHitPoints(ref State(seat), ref Cold(seat),
                Root.Members[seat].Combat.Rules, scratch, dealer, 0, damage, isPoweredAttack: true,
                isUnblockable: false, cardIdx: -1, cardDefId: 0, capOnlyModifiers: false, checkDealer: false);
            if (scratch.NeedsChoice) return false;
        }
        for (int seat = 0; seat < count; seat++)
        {
            ref readonly var hit = ref hits[seat];
            if (!hit.Applied) continue;
            using var focus = EnterSeat(scratch, seat);
            HotCombatEngine.FinishHit(ref State(seat), ref Cold(seat), Root.Members[seat].Combat.Rules,
                scratch, in hit, deferKill: true);
            if (scratch.NeedsChoice) return false;
            fullyBlockedAnyHit |= hit.FullyBlocked;
            if (hit.Unblocked > 0) unblockedHits[seat]++;
            damagedAny |= hit.WuppyLoss + hit.OstyLoss + hit.Unblocked > 0;
        }
        for (int seat = 0; seat < count; seat++)
        {
            if (!hits[seat].Killed || State(seat).Player.CurrentHp > 0) continue;
            using var focus = EnterSeat(scratch, seat);
            HotCombatEngine.KillCreature(ref State(seat), ref Cold(seat), Root.Members[seat].Combat.Rules,
                scratch, targetSlot: 0);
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
