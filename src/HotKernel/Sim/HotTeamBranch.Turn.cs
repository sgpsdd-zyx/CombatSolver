using MegaCrit.Sts2.Core.Combat;

namespace CombatSolver.HotKernel;

internal sealed class HotTeamTurnStart
{
    internal bool HasHistoryCard;
    internal HotCard HistoryCard;
    internal ushort HistoryUid;
    internal bool SideStartCompleted;
}

internal sealed partial class HotTeamBranch
{
    internal delegate void ParticipantPhase(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch);
    private delegate bool CheckedPhase(ref CombatHotState s, ref HotColdSidecar? cold, HotRules rules, HotExecScratch scratch);
    private int Local => Root.LocalIndex;
    private HotRules Rules(int seat) => Root.Members[seat].Combat.Rules;
    private bool TurnInterrupted(HotExecScratch scratch) =>
        scratch.NeedsChoice || State(Local).TerminalOutcome != HotCombatOutcome.Ongoing;

    internal void ForEachLiving(HotExecScratch scratch, ParticipantPhase effect)
    {
        for (int seat = 0; seat < Root.Members.Count; seat++)
        {
            if (State(seat).Player.CurrentHp <= 0) continue;
            using var focus = EnterSeat(scratch, seat);
            effect(ref State(seat), ref Cold(seat), Rules(seat), scratch);
            if (scratch.NeedsChoice) return;
        }
    }

    internal HotStepResult AdvanceUntilLocalTurn(HotExecScratch scratch, bool stopAtPeerTurn = false)
    {
        do
        {
            bool extra = _extra.Contains(true);
            bool[] participants = new bool[_states.Length];
            int[] exhausted = new int[_states.Length];
            for (int i = 0; i < participants.Length; i++)
                participants[i] = (!extra || _extra[i]) && State(i).Player.CurrentHp > 0;

            RunPhase(participants, scratch, HotCombatEngine.RunAutoPostPlay);
            RunPhase(participants, scratch, HotCombatEngine.RunBeforePlayerSideEnd);
            for (int i = 0; i < participants.Length && !TurnInterrupted(scratch); i++)
            {
                if (!participants[i]) continue;
                using var focus = EnterSeat(scratch, i);
                HotCombatEngine.RunTurnEndCardsAndOrbs(ref State(i), ref Cold(i), Rules(i), scratch, out exhausted[i]);
            }
            RunPhase(participants, scratch, HotCombatEngine.RunBeforeFlush);
            RunPhase(participants, scratch, HotCombatEngine.FlushPlayerHand);
            for (int i = 0; i < participants.Length && !TurnInterrupted(scratch); i++)
            {
                if (!participants[i]) continue;
                using var focus = EnterSeat(scratch, i);
                HotCombatEngine.RunAfterPlayerSideEnd(ref State(i), ref Cold(i), Rules(i), scratch, exhausted[i]);
            }
            RunPhase(participants, scratch, HotCombatEngine.RunPlayerSideEndLate);
            if (TurnInterrupted(scratch)) break;

            for (int i = 0; i < _states.Length; i++)
                _extra[i] = State(i).Player.CurrentHp > 0 && HotCombatEngine.TryConsumeExtraTurnSource(ref State(i), Rules(i));
            extra = _extra.Contains(true);
            if (!extra)
            {
                HotCombatEngine.RunEnemyTurn(ref State(Local), ref Cold(Local), Rules(Local), scratch);
                ShareBoard(Local);
                if (scratch.NeedsChoice) break;
                EnemyCycles++;
                if (TurnInterrupted(scratch)) break;
                State(Local).RoundNumber++;
            }
            State(Local).CurrentSide = HotCombatSide.Player;
            ShareBoard(Local);
            for (int i = 0; i < _states.Length; i++)
            {
                participants[i] = State(i).Player.CurrentHp > 0 && (!extra || _extra[i]);
                _ready[i] = !participants[i];
                State(i).PlayerPhase = (byte)PlayerTurnPhase.Start;
                if (!extra || _extra[i])
                    HotCombatEngine.IncrementPlayerTurn(ref State(i), Rules(i), takingExtraTurn: true);
                else
                {
                    HotCombatEngine.ResetSideHistory(ref State(i));
                    int eye = Rules(i).GetRelicStateSlot(HotRelicId.PaelsEye);
                    if (eye != byte.MaxValue && State(i).RelicStates[eye].Current == 0)
                        State(i).RelicStates[eye].PreviousOrAux = 0;
                }
            }
            RunPhase(participants, scratch, HotCombatEngine.BeforePlayerSideStart);
            RunPhase(participants, scratch, HotCombatEngine.ClearPlayerBlockForTurn);
            RunPhase(participants, scratch, HotCombatEngine.AfterPlayerBlockCleared);
            var starts = new HotTeamTurnStart[_states.Length];
            for (int i = 0; i < starts.Length && !TurnInterrupted(scratch); i++)
            {
                if (!participants[i]) continue;
                using var focus = EnterSeat(scratch, i);
                starts[i] = new HotTeamTurnStart();
                HotCombatEngine.RunPlayerTurnSetupBody(ref State(i), ref Cold(i), Rules(i), scratch, extra, starts[i]);
            }
            for (int i = 0; i < starts.Length && !TurnInterrupted(scratch); i++)
            {
                if (!participants[i] || starts[i].SideStartCompleted) continue;
                using var focus = EnterSeat(scratch, i);
                HotCombatEngine.RunPlayerSideTurnStartAndOrbs(ref State(i), ref Cold(i), Rules(i), scratch, extra);
            }
            for (int i = 0; i < starts.Length && !TurnInterrupted(scratch); i++)
            {
                if (!participants[i]) continue;
                using var focus = EnterSeat(scratch, i);
                var start = starts[i];
                HotCombatEngine.RunAutoPrePlayPhase(ref State(i), ref Cold(i), Rules(i), scratch,
                    start.HasHistoryCard, in start.HistoryCard, start.HistoryUid);
            }
            ShareBoard(Local);
            // Only a living local member can take actions. A teammate-only extra turn is
            // completed without inventing any active decision for that teammate.
        } while (!stopAtPeerTurn && !TurnInterrupted(scratch) && _ready[Local] && State(Local).Player.CurrentHp > 0);
        if (scratch.NeedsChoice) ChoiceOwner ??= Local;
        return new HotStepResult(true, scratch.NeedsChoice, State(Local).TerminalOutcome);
    }

    internal void DispatchEnemySideHook(HotExecScratch scratch, HotHookMask hook, ref HotHookArgs args)
    {
        int actor = scratch.TeamSeat;
        // CombatState enumerates every active player's listeners, followed by allied
        // creatures, enemies and the shared Dominion. Each board listener runs once.
        for (int phase = 0; phase < 2; phase++)
        {
            for (int i = 0; i < _states.Length; i++)
            {
                if (phase == 0 && (State(i).CombatFlags & HotCombatFlags.PlayerHooksActive) == 0) continue;
                using var focus = EnterSeat(scratch, i);
                HotCombatEngine.DispatchHooksCore(ref State(i), ref Cold(i), Rules(i), scratch, hook, ref args,
                    skipPlayerTurnStartListeners: false, phaseMask: phase == 0 ? (byte)1 : (byte)4);
                if (scratch.NeedsChoice) return;
            }
        }
        HotCombatEngine.DispatchHooksCore(ref State(actor), ref Cold(actor), Rules(actor), scratch, hook, ref args,
            skipPlayerTurnStartListeners: false, phaseMask: 8);
    }

    internal void CleanupPeerCards(int actor)
    {
        for (int i = 0; i < _states.Length; i++)
            if (i != actor) HotCombatEngine.RunPlayerCardsEndOfTurnCleanup(ref State(i), ref Cold(i));
    }

    internal void TickPeerDurations(int actor)
    {
        for (int i = 0; i < _states.Length; i++)
            if (i != actor) HotCombatEngine.TickAllDurationPowers(ref State(i), Rules(i), skipEnemies: true);
    }

    private void RunPhase(bool[] participants, HotExecScratch scratch, ParticipantPhase phase)
    {
        for (int i = 0; i < participants.Length && !TurnInterrupted(scratch); i++)
        {
            if (!participants[i]) continue;
            using var focus = EnterSeat(scratch, i);
            phase(ref State(i), ref Cold(i), Rules(i), scratch);
        }
    }

    private void RunPhase(bool[] participants, HotExecScratch scratch, CheckedPhase phase)
    {
        for (int i = 0; i < participants.Length && !TurnInterrupted(scratch); i++)
        {
            if (!participants[i]) continue;
            using var focus = EnterSeat(scratch, i);
            if (!phase(ref State(i), ref Cold(i), Rules(i), scratch)) return;
        }
    }
}
