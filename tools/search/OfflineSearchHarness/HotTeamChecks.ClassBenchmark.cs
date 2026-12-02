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
    public static int RunClassBenchmark(string character, string scenarioName, bool wide = false)
    {
        string[] ordinaryRewards = character switch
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
            "mixed-mercenary" => ("GREMLIN_MERC_NORMAL", "MIXM1202"),
            "mixed-group" => ("EXOSKELETONS_NORMAL", "MIXG1202"),
            "mixed-nibbits" => ("NIBBITS_NORMAL", "MIXN1202"),
            "mixed-rats" => ("TWO_TAILED_RATS_NORMAL", "MIXR1202"),
            "mixed-berserker" => ("SLIMED_BERSERKER_NORMAL", "MIXB1202"),
            "starter" => ("FUZZY_WURM_CRAWLER_WEAK", "TEAMA1202"),
            "group" => ("EXOSKELETONS_WEAK", "TEAMC1202"),
            "hopper" => ("THIEVING_HOPPER_WEAK", "TEAMD1202"),
            "mercenary" => ("GREMLIN_MERC_NORMAL", "TEAME1202"),
            _ => throw new ArgumentException($"Unknown benchmark scenario: {scenarioName}"),
        };
        bool starter = scenarioName == "starter";
        bool mixed = scenarioName.StartsWith("mixed-", StringComparison.Ordinal);
        bool holdout = scenarioName is "mixed-rats" or "mixed-nibbits" or "mixed-berserker";
        bool peerActsLast = scenarioName is "mixed-group" or "mixed-nibbits" or "mixed-berserker";
        string[] rewards = mixed ? MixedDeckRewards(character, holdout) : starter ? [] : ordinaryRewards;
        string[] peerRewards = mixed ? ["IRON_WAVE+", "SHRUG_IT_OFF+", "TWIN_STRIKE", "POMMEL_STRIKE", "INFLAME", "UPPERCUT"] : [];
        var loop = new MainLoopContext();
        string workspace = Path.Combine(Directory.GetCurrentDirectory(), ".local", "offline-harness", "team-ordinary");
        GameBootstrap.EnsureBootstrapped(loop, new HarnessOptions { WorkspaceDirectory = workspace, OutputDirectory = workspace });
        try
        {
            var scenario = new HarnessScenario(character, encounter, seed, 0, 0);
            loop.RunUntilCompleted(OfflineCombat.EnterCombatRoomAsync(scenario, ModelDb.Character<Ironclad>(), rewards, peerRewards),
                TimeSpan.FromSeconds(20), "enter two-player benchmark");
            var combat = OfflineCombat.WaitForPlayableCombat(loop);
            var local = LocalContext.GetMe(combat)!;
            var peer = combat.Players.Single(player => player != local);
            var session = new MultiplayerContributionSession();
            var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
            var budget = settings with
            {
                Diagnostics = new SearchDiagnosticsSink(Console.WriteLine, Console.WriteLine),
                FixedBudget = true, BudgetOverrideMilliseconds = 12_000,
                Profile = settings.Profile with { BeamWidth = wide ? 96 : 12, MaxExpandedNodes = wide ? 6_000 : 1_200 },
            };
            EnableNativeTeamTurns();
            Console.WriteLine($"MOD {typeof(MultiplayerHotSearch).Assembly.Location} beam={budget.Profile.BeamWidth} nodes={budget.Profile.MaxExpandedNodes}");
            Console.WriteLine($"BEGIN {character} {encounter} {seed} players={local.Creature.CurrentHp}/{peer.Creature.CurrentHp} " +
                $"enemy={string.Join(",", combat.Enemies.Select(e => e.CurrentHp))} deck={string.Join(",", local.Deck.Cards.Select(c => c.Id.Entry + (c.IsUpgraded ? "+" : "")))}");

            bool Cleared() => combat.Enemies.All(enemy => !enemy.IsAlive);
            // End the measurement at the first casualty. A downed player need not mean a team defeat.
            bool Finished() => Cleared() || !local.Creature.IsAlive || !peer.Creature.IsAlive;
            int turns = 0;
            while (!Finished() && turns < 18)
            {
                turns++;
                if (!peerActsLast) PlayBenchmarkPeer(loop, combat, peer, !starter, mixed, Finished);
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
                    Console.WriteLine($"LOCAL {turns} {string.Join(",", actions.Select(a => $"{a.CardId}:{a.Kind}"))} expanded={plan.ExpandedNodes} ms={plan.Elapsed.TotalMilliseconds:F0} boundary={plan.BoundaryReason}");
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
                if (peerActsLast) PlayBenchmarkPeer(loop, combat, peer, true, mixed, Finished);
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

    private static string[] MixedDeckRewards(string character, bool holdout)
    {
        (string[] Core, string[] Variation) deck = character switch
        {
            "IRONCLAD" => (["IRON_WAVE+", "POMMEL_STRIKE+", "INFLAME", "SHRUG_IT_OFF", "TWIN_STRIKE"],
                holdout ? ["RAMPAGE", "THUNDERCLAP", "BATTLE_TRANCE"] : ["ANGER", "FLAME_BARRIER", "UPPERCUT"]),
            "SILENT" => (["BACKFLIP+", "POISONED_STAB+", "FOOTWORK", "DEADLY_POISON", "DAGGER_SPRAY"],
                holdout ? ["DASH", "SUCKER_PUNCH", "DEFLECT"] : ["SLICE", "DODGE_AND_ROLL", "PREDATOR"]),
            "DEFECT" => (["BALL_LIGHTNING+", "COOLHEADED+", "COLD_SNAP", "CHARGE_BATTERY", "SWEEPING_BEAM"],
                holdout ? ["COMPILE_DRIVER", "CAPACITOR", "GLACIER"] : ["LOOP", "BEAM_CELL", "LEAP"]),
            "REGENT" => (["WROUGHT_IN_WAR+", "GATHER_LIGHT+", "CRESCENT_SPEAR", "PARTICLE_WALL", "SOLAR_STRIKE"],
                holdout ? ["GLOW", "FURNACE", "RADIATE"] : ["REFINE_BLADE", "ORBIT", "GUIDING_STAR"]),
            "NECROBINDER" => (["BLIGHT_STRIKE+", "DEFY+", "COUNTDOWN", "GRAVE_WARDEN", "RATTLE"],
                holdout ? ["SPUR", "SCULPTING_STRIKE", "SOW"] : ["REAP", "DELAY", "POKE"]),
            "FOOL" => (["BLOSSOM_SHOT+", "BRACE+", "ARROW_STAB", "QUICK_SHOT", "KI_CHANT"],
                holdout ? ["TUNE", "HEAVY_SHOT", "HARMONIC_SHIELD"] : ["TWIN_SHOT", "QUIVER", "HOBBLING_SHOT"]),
            _ => throw new ArgumentException($"Unknown benchmark character: {character}"),
        };
        return [.. deck.Core, .. deck.Variation];
    }

    private static void PlayBenchmarkPeer(MainLoopContext loop, CombatState combat, Player peer, bool defend, bool mixed, Func<bool> finished)
    {
        var hand = peer.PlayerCombatState!.Hand;
        var played = new List<string>();
        if (defend)
        {
            int incoming = combat.Enemies.Where(e => e.IsAlive).Sum(e => e.Monster!.NextMove.Intents.OfType<AttackIntent>()
                .Sum(intent => Math.Max(0, intent.GetSingleDamage([peer.Creature], e)) * intent.Repeats));
            while (peer.Creature.Block < incoming && hand.Cards.FirstOrDefault(c => (c.Id.Entry == "DEFEND_IRONCLAD" || mixed && c.Id.Entry == "SHRUG_IT_OFF") && c.CanPlay()) is { } block)
            {
                loop.RunUntilCompleted(PlayNative(block, null), TimeSpan.FromSeconds(5), "independent teammate block");
                played.Add(block.Id.Entry);
            }
        }
        if (mixed && hand.Cards.FirstOrDefault(c => c.Id.Entry == "INFLAME" && c.CanPlay()) is { } power)
        {
            loop.RunUntilCompleted(PlayNative(power, null), TimeSpan.FromSeconds(5), "independent teammate power");
            played.Add(power.Id.Entry);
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
