using System.Diagnostics;
using CombatSolver;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Runs;

namespace OfflineSearchHarness;

internal static partial class HotTeamChecks
{
    public static int RunClassBenchmark(string character, string scenarioName)
    {
        string[] rewards = character switch
        {
            "IRONCLAD" => ["INFLAME", "IRON_WAVE"],
            "SILENT" => ["DEADLY_POISON", "DAGGER_THROW"],
            "DEFECT" => ["BALL_LIGHTNING", "COOLHEADED"],
            "REGENT" => ["WROUGHT_IN_WAR", "BEAT_INTO_SHAPE"],
            "NECROBINDER" => ["BLIGHT_STRIKE", "COUNTDOWN"],
            "FOOL" => ["BLOSSOM_SHOT", "ARROW_STAB"],
            _ => throw new ArgumentException($"Unknown benchmark character: {character}"),
        };
        var (encounter, seed) = scenarioName switch
        {
            "starter" => ("FUZZY_WURM_CRAWLER_WEAK", "TEAMA1202"),
            "group" => ("EXOSKELETONS_WEAK", "TEAMC1202"),
            "hopper" => ("THIEVING_HOPPER_WEAK", "TEAMD1202"),
            "mercenary" => ("GREMLIN_MERC_NORMAL", "TEAME1202"),
            _ => throw new ArgumentException($"Unknown benchmark scenario: {scenarioName}"),
        };
        bool starter = scenarioName == "starter";
        var loop = new MainLoopContext();
        string workspace = Path.Combine(Directory.GetCurrentDirectory(), ".local", "offline-harness", "team-ordinary");
        GameBootstrap.EnsureBootstrapped(loop, new HarnessOptions { WorkspaceDirectory = workspace, OutputDirectory = workspace });
        try
        {
            var scenario = new HarnessScenario(character, encounter, seed, 0, 0);
            loop.RunUntilCompleted(OfflineCombat.EnterCombatRoomAsync(scenario, ModelDb.Character<Ironclad>(), starter ? [] : rewards),
                TimeSpan.FromSeconds(20), "enter two-player benchmark");
            var combat = OfflineCombat.WaitForPlayableCombat(loop);
            var local = LocalContext.GetMe(combat)!;
            var peer = combat.Players.Single(player => player != local);
            var session = new MultiplayerContributionSession();
            var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
            var budget = settings with
            {
                FixedBudget = true, BudgetOverrideMilliseconds = 12_000,
                Profile = settings.Profile with { BeamWidth = 12, MaxExpandedNodes = 1_200 },
            };
            EnableNativeTeamTurns();
            Console.WriteLine($"BEGIN {character} {encounter} {seed} players={local.Creature.CurrentHp}/{peer.Creature.CurrentHp} " +
                $"enemy={string.Join(",", combat.Enemies.Select(e => e.CurrentHp))} deck={string.Join(",", local.Deck.Cards.Select(c => c.Id.Entry))}");

            bool Cleared() => combat.Enemies.All(enemy => !enemy.IsAlive);
            // End the measurement at the first casualty. A downed player need not mean a team defeat.
            bool Finished() => Cleared() || !local.Creature.IsAlive || !peer.Creature.IsAlive;
            int turns = 0;
            while (!Finished() && turns < 18)
            {
                turns++;
                PlayBenchmarkPeer(loop, combat, peer, defend: !starter, Finished);
                if (Finished()) break;
                var turn = local.PlayerCombatState!.TurnNumber;
                for (int request = 1; !Finished(); request++)
                {
                    Check(request <= 12, "local benchmark request limit");
                    var root = CombatRootSnapshot.Capture(combat);
                    var advisor = new MultiplayerSearchPolicy { Objective = session.Observe(root.MultiplayerObservation!) };
                    var damage = BattleDamageTracker.Observe(combat);
                    var plan = new MultiplayerHotSearch(root, advisor.Apply(budget), damage.PotionsUsedSoFar)
                        .Search(SolverDisplayNames.Capture(combat), damage, CancellationToken.None);
                    var actions = plan.BestNode.Actions.Where(a => a.Turn == turn && (a.IsExecutable || a.Kind == PlanActionKind.EndTurn)).ToArray();
                    Check(actions.Length > 0, "no locally executable benchmark advice");
                    Console.WriteLine($"LOCAL {turns} {string.Join(",", actions.Select(a => $"{a.CardId}:{a.Kind}"))} expanded={plan.ExpandedNodes}");
                    foreach (var action in actions)
                    {
                        if (action.Kind == PlanActionKind.EndTurn || Finished()) break;
                        Check(action.Kind == PlanActionKind.PlayCard, "potion-free benchmark");
                        var card = SolverController.FindCardForDeployment(local.PlayerCombatState.Hand.Cards.ToList(), action);
                        var target = combat.GetCreature(action.TargetCombatId);
                        Check(card.CanPlayTargeting(target), "native benchmark card and target");
                        var selector = new PlanDrivenCardSelector(action.GetActionChoicesInExecutionOrder());
                        using (RunManager.Instance.CardSelectorStack.PushSelector(local, selector))
                            loop.RunUntilCompleted(PlayNative(card, target), TimeSpan.FromSeconds(5), "local benchmark play");
                        if (selector.LastError is { } error) throw error;
                    }
                    if (actions.Any(a => a.Kind == PlanActionKind.EndTurn || a.EndsPlayerTurn)) break;
                    // A bounded prefix can end mid-turn. Request again from the resulting native state.
                }
                if (Finished()) break;
                foreach (var member in combat.Players) CombatManager.Instance.SetReadyToEndTurn(member, false);
                var timer = Stopwatch.StartNew();
                while (!Finished() && (local.PlayerCombatState!.TurnNumber == turn || local.PlayerCombatState.Phase != PlayerTurnPhase.Play))
                {
                    if (timer.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Native benchmark turn did not finish.");
                    loop.Pump(TimeSpan.FromMilliseconds(5));
                }
            }
            string outcome = Cleared() ? "cleared" : Finished() ? "casualty" : "turn-limit";
            Console.WriteLine($"RESULT {character} {encounter} {seed} turns={turns} outcome={outcome} " +
                $"hp={local.Creature.CurrentHp}/{peer.Creature.CurrentHp} enemy={combat.Enemies.Sum(e => e.CurrentHp)}");
            return 0;
        }
        finally
        {
            RealCombatDriver.CleanupActiveRun();
            ModRuntime.Session?.Dispose();
            ModRuntime.FlushDiagnostics();
        }
    }

    private static void PlayBenchmarkPeer(MainLoopContext loop, CombatState combat, Player peer, bool defend, Func<bool> finished)
    {
        var hand = peer.PlayerCombatState!.Hand;
        var played = new List<string>();
        if (defend)
        {
            int incoming = combat.Enemies.Where(e => e.IsAlive).Sum(e => e.Monster!.NextMove.Intents.OfType<AttackIntent>()
                .Sum(intent => Math.Max(0, intent.GetSingleDamage([peer.Creature], e)) * intent.Repeats));
            while (peer.Creature.Block < incoming && hand.Cards.FirstOrDefault(c => c.Id.Entry == "DEFEND_IRONCLAD" && c.CanPlay()) is { } block)
            {
                loop.RunUntilCompleted(PlayNative(block, null), TimeSpan.FromSeconds(5), "independent teammate block");
                played.Add(block.Id.Entry);
            }
        }
        while (!finished() && hand.Cards.FirstOrDefault(c => c.Type == CardType.Attack && c.CanPlay()) is { } attack)
        {
            var target = combat.Enemies.Where(e => e.IsAlive).MinBy(e => e.CurrentHp)!;
            Check(attack.CanPlayTargeting(target), "native teammate card and target");
            loop.RunUntilCompleted(PlayNative(attack, target), TimeSpan.FromSeconds(5), "independent teammate attack");
            played.Add(attack.Id.Entry);
        }
        Console.WriteLine($"PEER {peer.PlayerCombatState.TurnNumber} {string.Join(",", played)}");
    }
}
