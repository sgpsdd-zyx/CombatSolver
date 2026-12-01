using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CombatSolver;

internal sealed partial class UnattendedTestRunner
{
    private async Task AssertMultiplayerModeMovesAsync(CombatState combat)
    {
        Player local = LocalContext.GetMe(combat) ?? throw new InvalidOperationException("Missing local player.");
        if (combat.Players.Count != 2) throw new InvalidOperationException("Expected two players.");
        List<object> results = [];
        foreach (var (monsterId, moveId) in new[]
        {
            ("SoulFysh", "BECKON_MOVE"),
            ("Aeonglass", "INCREASING_INTENSITY_MOVE"),
            ("LagavulinMatriarch", "SOUL_SIPHON_MOVE"),
        })
        {
            await EnsureMonsterExistsAsync(combat, monsterId, null);
            foreach (Player player in combat.Players)
            {
                foreach (RelicModel relic in player.Relics.ToArray()) await RelicCmd.Remove(relic);
                await ClearPlayerPilesAsync(player);
                await InjectCardAsync(combat, player, new() { CardId = "DEFEND_IRONCLAD", Pile = "Hand" });
                await InjectCardAsync(combat, player, new() { CardId = "STRIKE_IRONCLAD", Pile = "Draw", Count = 2 });
                await InjectCardAsync(combat, player, new() { CardId = "WITHER", Pile = "Discard" });
            }
            foreach (PowerModel power in combat.Creatures.SelectMany(creature => creature.Powers).ToArray())
                await PowerCmd.Remove(power);
            var enemy = combat.Enemies.Single(creature => creature.Monster?.GetType().Name == monsterId);
            var monster = enemy.Monster!;
            var machine = monster.MoveStateMachine ?? throw new InvalidOperationException("Missing monster machine.");
            monster.SetMoveImmediate((MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine.MoveState)machine.States[moveId], true);
            CombatRootSnapshot root = CombatRootSnapshot.Capture(combat);
            var team = root.Team!;
            var predicted = team.Fork();
            int localSeat = team.LocalIndex;
            int targetSlot = Enumerable.Range(0, predicted.State(localSeat).EnemyCount)
                .Single(i => predicted.State(localSeat).Enemies[i].Vital.CombatId == enemy.CombatId);
            var scratch = new HotExecScratch();
            SimulateMove(predicted, targetSlot, scratch);
            var expected = ContinuationStamp.CaptureTeam(team, predicted);
            await monster.PerformMove();
            await RunManager.Instance.ActionExecutor.FinishedExecutingActions();
            var actual = ContinuationStamp.CaptureLive(combat, multiplayerAdvisor: true);
            bool equal = expected.StateText == actual.StateText;
            bool rootFrozen = ContinuationStamp.CaptureTeam(team, team.Fork()) == root.ContinuationStamp;
            bool forkEqual = ContinuationStamp.CaptureTeam(team, predicted.Fork()) == expected;
            results.Add(new { monsterId, moveId, equal, rootFrozen, forkEqual,
                differences = expected.DescribeDifferences(actual, maximumDifferences: 16) });
            _writer.WriteGeneratedArtifact("multiplayer-mode-moves.json", new { mode = _request.GameMode, results });
            if (!equal || !rootFrozen || !forkEqual)
                throw new InvalidOperationException($"Multiplayer {monsterId}.{moveId}: "
                    + string.Join("; ", expected.DescribeDifferences(actual, maximumDifferences: 16)));
            _completedChecks.Add($"MultiplayerModeMove:{_request.GameMode}:{monsterId}:FullParty:Fork:Root");
        }
    }
    private static void SimulateMove(HotTeamBranch branch, int target, HotExecScratch scratch)
    {
        int seat = branch.Root.LocalIndex;
        using var focus = branch.EnterSeat(scratch, seat);
        HotMonsters.ExecuteMonsterMove(ref branch.State(seat), ref branch.Cold(seat), branch.Root.Members[seat].Combat.Rules, scratch, target);
        if (scratch.NeedsChoice) throw new InvalidOperationException("Mode move paused for a choice.");
        branch.ShareBoard(seat);
    }

}
