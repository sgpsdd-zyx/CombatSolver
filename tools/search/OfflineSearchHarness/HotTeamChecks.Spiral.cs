using CombatSolver;
using CombatSolver.HotKernel;
using CombatSolver.HotSearch;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;

namespace OfflineSearchHarness;

internal static partial class HotTeamChecks
{
    private static void VerifySpiralDefend(CombatState combat, Player local, MainLoopContext loop)
    {
        void Native(Task task) => loop.RunUntilCompleted(task, TimeSpan.FromSeconds(5), "Spiral Defend");
        var cards = local.PlayerCombatState!;
        Native(CardPileCmd.RemoveFromCombat(cards.AllCards.ToArray(), true));
        var plain = combat.CreateCard(ModelDb.Card<DefendIronclad>(), local);
        var enchanted = combat.CreateCard(ModelDb.Card<DefendIronclad>(), local);
        CardCmd.Enchant<Spiral>(enchanted, 1);
        Native(CardPileCmd.AddGeneratedCardToCombat(plain, PileType.Hand, local));
        Native(CardPileCmd.AddGeneratedCardToCombat(enchanted, PileType.Hand, local));

        var enemy = combat.Enemies.Single();
        Native(PowerCmd.Apply<StrengthPower>(new ThrowingPlayerChoiceContext(), enemy, 5, enemy, null));
        cards.Energy = 1;
        var choiceRoot = CombatRootSnapshot.Capture(combat);
        var damage = BattleDamageTracker.Observe(combat);
        var settings = SolverController.CaptureSearchPolicy(SolverSettings.Capture(), combat, false, null);
        var advisor = new MultiplayerSearchPolicy(Horizon: 1) { Objective = new MultiplayerContributionSession().Observe(choiceRoot.MultiplayerObservation!) };
        var policy = advisor.Apply(settings with
        {
            FixedBudget = true, BudgetOverrideMilliseconds = 1_000,
            Profile = settings.Profile with { BeamWidth = 12, MaxExpandedNodes = 200 },
        });
        var names = SolverDisplayNames.Capture(combat);
        var advice = new MultiplayerHotSearch(choiceRoot, policy, 0).Search(names, damage, CancellationToken.None);
        var chosen = advice.BestNode.Actions.First(a => a.IsExecutable);
        Check(ReferenceEquals(enchanted, SolverController.FindCardForDeployment(cards.Hand.Cards.ToList(), chosen)),
            "one energy with nine incoming selects Spiral Defend over plain Defend");

        cards.Energy = 2;
        var root = CombatRootSnapshot.Capture(combat);
        var bundle = root.HotRoot;
        var state = bundle.RootState;
        var costs = HotPotionPolicy.BuildRootSlotCosts(root, in state, bundle.Rules, policy.PotionStrategy.Thresholds);
        var materialization = new HotSearchPolicy(root, damage, policy, bundle.Rules, in state, costs);
        var moves = new[] { HotAction.PlayCard(cards.Hand.Cards.ToList().IndexOf(enchanted), -1), HotAction.PlayCard(0, -1) };
        var result = HotPlanMaterializer.MaterializeFromSteps(root, names, damage, policy, bundle,
            in materialization, costs, moves, [[], []], default, default, [null, null]);
        result.IsMultiplayerAdvice = true;
        var branch = root.Team!.Fork();
        foreach (var (move, index) in moves.Select((move, index) => (move, index)))
        {
            var expected = index == 0 ? enchanted : plain;
            var action = result.BestNode.Actions[index];
            Check(action.CardEnchantmentId == (index == 0 ? "SPIRAL" : ""), "planned enchantment identity");
            Check(ReferenceEquals(expected, SolverController.FindCardForDeployment(cards.Hand.Cards.ToList(), action)), "live card identity");
            int before = local.Creature.Block;
            var step = branch.StepLocalAction(new HotExecScratch(), move);
            Check(step.Executed && !step.NeedsChoice, "legal branch action");
            Native(PlayNative(expected, null));
            Check(local.Creature.Block == before + (index == 0 ? 10 : 5)
                && branch.State(root.Team.LocalIndex).Player.Block == local.Creature.Block, "native and predicted block");
        }

        var pills = SolverOverlaySnapshot.Capture(result, false).Turns.Single().Actions;
        var title = ModelDb.Enchantment<Spiral>().Title.GetFormattedText();
        Console.WriteLine($"Spiral=[{pills[0].Title}], replay={pills[0].ReplayCount}; plain=[{pills[1].Title}], replay={pills[1].ReplayCount}");
        Check(pills[0].ReplayCount == 1 && pills[1].ReplayCount == 0, "Spiral replay badge");
        Check(pills[0].Title != pills[1].Title && pills[0].Title.Contains(title) && pills[0].Tooltip.Contains(title),
            "localized enchantment in pill and tooltip");
        Console.WriteLine("PASS --verify-hot-team-spiral");
    }
}
