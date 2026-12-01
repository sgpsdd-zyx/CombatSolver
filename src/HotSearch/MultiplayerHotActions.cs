using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace CombatSolver.HotSearch;

internal readonly record struct MultiplayerHotAction(HotAction Action, int? Recipient = null)
{
    public HotStepResult Execute(HotTeamBranch branch, HotExecScratch scratch, ReadOnlySpan<HotChoiceSelection> choices)
        => branch.StepLocalAction(scratch, Action, choices,
            potionRecipient: Action.Kind == HotActionKind.UsePotion ? Recipient : null,
            cardRecipient: Action.Kind == HotActionKind.PlayCard ? Recipient : null);
}

internal static class MultiplayerHotActions
{
    public static MultiplayerHotAction? Match(HotTeamBranch branch, PlanAction planned, PotionStrategySnapshot potions)
    {
        if (!planned.IsExecutable || planned.GetActionChoicesInExecutionOrder().Count != 0 ||
            planned.TurnStartChoices is { Count: > 0 } || planned.EndsPlayerTurn) return null;
        int local = branch.Root.LocalIndex;
        ref var state = ref branch.State(local);
        var rules = branch.Root.Members[local].Combat.Rules;
        foreach (var move in Enumerate(branch, potions))
        {
            var hot = move.Action;
            uint? target = move.Recipient is int ally ? branch.State(ally).Player.CombatId :
                hot.TargetEnemySlot >= 0 ? state.Enemies[hot.TargetEnemySlot].Vital.CombatId : null;
            if (target != planned.TargetCombatId) continue;
            int slot = hot.SlotOrHandIdx;
            if (hot.Kind == HotActionKind.UsePotion && planned.Kind == PlanActionKind.UsePotion &&
                planned.PotionSlot == slot && rules.Potions[state.Potions[slot]].Entry == planned.PotionId)
                return move;
            if (hot.Kind != HotActionKind.PlayCard || planned.Kind != PlanActionKind.PlayCard) continue;
            ref readonly var card = ref state.Cards[slot];
            if (rules.Cards[card.CardDefId].Entry != planned.CardId ||
                HotContinuationStamp.FormatChoiceCardKey(in card, branch.Cold(local), rules) != planned.CardStateKey) continue;
            int occurrence = 0;
            for (int i = 0; i < slot; i++)
                if (HotContinuationStamp.FormatChoiceCardKey(in state.Cards[i], branch.Cold(local), rules) == planned.CardStateKey)
                    occurrence++;
            if (occurrence == planned.CardStateOccurrence) return move;
        }
        return null;
    }

    public static List<MultiplayerHotAction> Enumerate(HotTeamBranch branch, PotionStrategySnapshot potions)
    {
        int local = branch.Root.LocalIndex;
        var rules = branch.Root.Members[local].Combat.Rules;
        ref var state = ref branch.State(local);
        int targets = Math.Max(1, (int)state.RosterCount);
        var buffer = new HotAction[(state.HandCount + state.PotionSlotCount) * targets + 1];
        int count = HotCombatEngine.EnumerateLegalActions(in state, branch.Cold(local), rules, buffer, includePotions: true);
        var legal = new List<MultiplayerHotAction>(count);
        foreach (var action in buffer.AsSpan(0, count))
        {
            TargetType type;
            if (action.Kind == HotActionKind.PlayCard)
            {
                ref var card = ref state.Cards[action.SlotOrHandIdx];
                type = HotCombatEngine.GetEffectiveCardTargetType(in state, in card, rules.Cards[card.CardDefId], rules);
            }
            else if (action.Kind == HotActionKind.UsePotion)
            {
                var potion = rules.Potions[state.Potions[action.SlotOrHandIdx]];
                if (potions.Resolve(action.SlotOrHandIdx, potion.Entry) == SolverPotionDirective.Disabled) continue;
                type = potion.Target;
            }
            else
            {
                legal.Add(new(action));
                continue;
            }
            if (type is TargetType.AnyAlly or TargetType.AnyPlayer)
            {
                for (int i = 0; i < branch.Root.Members.Count; i++)
                    if (branch.IsLegalCardRecipient(local, type, i)) legal.Add(new(action, i));
            }
            else legal.Add(new(action));
        }
        return legal;
    }
}
