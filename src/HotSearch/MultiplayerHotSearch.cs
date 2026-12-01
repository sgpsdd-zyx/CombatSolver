using System.Diagnostics;
using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Entities.Cards;

namespace CombatSolver.HotSearch;

internal sealed record MultiplayerHotStep(MultiplayerHotAction Move, HotChoiceSelection[] Choices, MultiplayerHotStep? Previous);
internal sealed record MultiplayerHotHistory(MultiplayerPlanValue Value, MultiplayerHotHistory? Previous);
internal sealed record MultiplayerHotObservation(MultiplayerPlanValue Value, MultiplayerHotStep? Path, MultiplayerHotObservation? Previous)
{
    public MultiplayerHotHistory History { get; } = new(Value, Previous?.History);
}
internal sealed record MultiplayerHotCandidate(HotTeamBranch Branch, MultiplayerHotStep? Path, MultiplayerHotObservation? Cycles,
    MultiplayerPlanValue Current, uint ForcedSlots, int Actions, CardType LastCardType, bool WaitingForPeer = false);
internal sealed record MultiplayerHotResult(MultiplayerHotCandidate Best, MultiplayerHotStep? Advice,
    int ComparisonCycle, int DeepestCycle, int Expanded, int Transitions, int FrontierSize, TimeSpan Elapsed);

internal sealed class MultiplayerHotSearch(CombatRootSnapshot root, SearchPolicySnapshot policy, int previouslyUsedPotions)
{
    private readonly MultiplayerSearchPolicy _advisor = policy.Multiplayer ?? throw new ArgumentException("Missing multiplayer policy.");
    private readonly MultiplayerContributionObjective _objective = policy.Multiplayer?.Objective ?? throw new ArgumentException("Missing stage objective.");
    private readonly HotTeamRoot _team = root.Team ?? throw new ArgumentException("Missing frozen team root.");
    private readonly SolverSearchProfile _profile = policy.Multiplayer!.ResolveSearchProfile(policy);
    private readonly Stopwatch _clock = new();
    private int _transitions;
    private int _expanded;
    private int _deepest;
    private int _replayed;

    private bool Stopped => _expanded >= _profile.MaxExpandedNodes ||
        _clock.ElapsedMilliseconds >= _profile.SoftTimeBudgetMilliseconds || policy.Interaction?.StopRequested == true;

    public SolverResult Search(SolverDisplayNames names, BattleDamageSnapshot damage, CancellationToken token)
    {
        var route = Solve(token);
        Stack<MultiplayerHotStep> path = new();
        for (var step = route.Advice; step != null; step = step.Previous)
            path.Push(step);
        var trace = path.ToArray();
        var rootBundle = root.HotRoot;
        var rootState = rootBundle.RootState;
        var costs = HotPotionPolicy.BuildRootSlotCosts(root, in rootState, rootBundle.Rules, policy.PotionStrategy.Thresholds);
        var materialization = new HotSearchPolicy(root, damage, policy, rootBundle.Rules, in rootState, costs);
        var metrics = new HotMaterializeMetrics
        {
            ExpandedNodes = route.Expanded, TotalExpandedNodes = route.Expanded,
            TransitionCount = route.Transitions, TotalTransitionCount = route.Transitions,
            SearchedTurns = route.DeepestCycle, Elapsed = route.Elapsed, TotalSearchElapsed = route.Elapsed,
            BoundaryReason = route.Best.WaitingForPeer && route.Advice == route.Best.Path ? SearchBoundaryReason.ExternalPlayerChoice
                : route.DeepestCycle >= _advisor.Horizon ? SearchBoundaryReason.AdvisoryHorizon
                : route.Expanded >= _profile.MaxExpandedNodes ? SearchBoundaryReason.NodeLimit
                : route.Elapsed.TotalMilliseconds >= _profile.SoftTimeBudgetMilliseconds ? SearchBoundaryReason.TimeLimit
                : SearchBoundaryReason.None,
        };
        var result = HotPlanMaterializer.MaterializeFromSteps(root, names, damage, policy, rootBundle,
            in materialization, costs, trace.Select(step => step.Move.Action).ToArray(),
            trace.Select(step => step.Choices).ToArray(), default, in metrics,
            trace.Select(step => step.Move.Recipient).ToArray());
        var value = AtDepth(route.Best, route.ComparisonCycle)?.Value ?? route.Best.Current;
        result.IsMultiplayerAdvice = true;
        result.AdvisoryHorizon = _advisor.Horizon;
        result.AdvisoryTimeBudgetMilliseconds = _profile.SoftTimeBudgetMilliseconds;
        result.AdvisoryNodeBudget = _profile.MaxExpandedNodes;
        result.AdvisoryComparisonCycles = route.ComparisonCycle;
        result.AdvisoryObjective = _objective;
        result.AdvisoryPlannedContribution = value.Progress;
        result.AdvisorySharedDamageCredit = _advisor.CreditSharedDamage
            ? (_objective.ObservedUnattributedDamage + (double)value.UnattributedDamage) / _objective.ParticipantCount : 0;
        result.AdvisoryObjectiveWitness = value.MeetsStageObjective(_objective, route.ComparisonCycle);
        result.AdvisoryQuotaFrontierCount = route.FrontierSize;
        result.AdvisorySearchedEnemyCycles = route.DeepestCycle;
        result.ReplayedAdviceActions = _replayed;
        return result;
    }

    public MultiplayerHotResult Solve(CancellationToken token)
    {
        _clock.Start();
        var initial = _team.Fork(_advisor.TurnSetup);
        var first = new MultiplayerHotCandidate(initial, null, null, Facts(initial, 0, 0), 0, 0, default);
        List<MultiplayerHotCandidate> starts = [first], finals = [];
        var scratch = new HotExecScratch();
        uint required = 0;
        foreach (var directive in policy.PotionStrategy.Directives)
            if (directive.Directive == SolverPotionDirective.Force) required |= 1u << directive.Slot;
        if (_advisor.PreviousRoutes is { Count: > 0 } previous && _advisor.TurnSetup == null)
        {
            foreach (var trace in previous.Take(4))
            {
                var parent = first;
                foreach (var planned in trace.Take(32))
                {
                    if (Stopped || planned.Turn != root.StartTurnNumber ||
                        MultiplayerHotActions.Match(parent.Branch, planned, policy.PotionStrategy) is not { } move) break;
                    _expanded++;
                    var candidates = Expand(parent, move, [], scratch, token, prefixReplay: true);
                    if (candidates.Count == 0) break;
                    parent = candidates.Single();
                    _replayed++;
                    if (Eligible(parent, required)) finals.Add(parent);
                    if (parent.Current.Won || parent.Current.Dead || parent.Current.Cycle > 0) break;
                    starts.Add(parent);
                }
            }
            starts = RetainForExpansion(starts);
            if (!starts.Contains(first)) starts.Insert(0, first);
        }
        for (int cycle = 0; cycle < _advisor.Horizon && starts.Count > 0 && !Stopped; cycle++)
        {
            int layers = _advisor.RemainingCycleLayers(cycle);
            int allowance = Math.Max(starts.Count, (_profile.MaxExpandedNodes - _expanded) / layers);
            int endOfLayer = Math.Min(_profile.MaxExpandedNodes, _expanded + allowance);
            List<MultiplayerHotCandidate> frontier = starts, nextCycle = [];
            var visited = new HashSet<(HotHash128 State, long Local, long Total, long Shared, MultiplayerHotHistory? History, uint Forced, int Potions, int Cost)>();
            while (frontier.Count > 0 && _expanded < endOfLayer && !Stopped)
            {
                List<MultiplayerHotCandidate> children = [];
                foreach (var parent in frontier)
                {
                    token.ThrowIfCancellationRequested();
                    if (Stopped || _expanded >= endOfLayer) break;
                    _expanded++;
                    foreach (var move in MultiplayerHotActions.Enumerate(parent.Branch, policy.PotionStrategy))
                    {
                        foreach (var candidate in Expand(parent, move, [], scratch, token))
                        {
                            var facts = candidate.Current;
                            if (Eligible(candidate, required)) finals.Add(candidate);
                            if (candidate.WaitingForPeer || facts.Won || facts.Dead || facts.Cycle >= _advisor.Horizon) continue;
                            if (facts.Cycle > parent.Current.Cycle) nextCycle.Add(candidate);
                            else if (visited.Add((candidate.Branch.ComputeHash(), facts.LocalDamage, facts.TotalDamage,
                                facts.UnattributedDamage, candidate.Cycles?.History, candidate.ForcedSlots, facts.Potions, facts.PotionCost)))
                                children.Add(candidate);
                        }
                        if (_clock.ElapsedMilliseconds >= _profile.SoftTimeBudgetMilliseconds) break;
                    }
                }
                frontier = RetainForExpansion(children);
                nextCycle = RetainForExpansion(nextCycle);
                finals = RetainFinal(finals, out _);
            }
            starts = nextCycle;
        }
        token.ThrowIfCancellationRequested();
        finals = RetainFinal(finals, out int depth);
        if (finals.Count == 0)
            throw new InvalidOperationException("本次预算内没有找到符合用药要求的多人建议。");
        var best = finals[0];
        var observed = AtDepth(best, depth);
        // Later conditional actions inform ranking. Only the selected stage is presented as advice.
        var advice = SelectAdvice(best.Path, observed?.Path, required,
            policy.PotionPolicy == SolverPotionPolicy.RequireAtLeastOne && previouslyUsedPotions == 0);
        return new(best, advice, depth, _deepest, _expanded, _transitions, finals.Count, _clock.Elapsed);
    }

    internal static MultiplayerHotStep? SelectAdvice(MultiplayerHotStep? final, MultiplayerHotStep? stage,
        uint requiredSlots, bool requirePotion)
    {
        if (stage == null || (requiredSlots == 0 && !requirePotion)) return stage ?? final;
        var missingSlots = requiredSlots;
        for (var step = stage; step != null; step = step.Previous)
        {
            if (step.Move.Action.Kind != HotActionKind.UsePotion) continue;
            missingSlots &= ~(1u << step.Move.Action.SlotOrHandIdx);
            requirePotion = false;
        }
        if (missingSlots == 0 && !requirePotion) return stage;

        // Include only the necessary suffix when the selected route fulfils a directive after the stage.
        var suffix = new Stack<MultiplayerHotStep>();
        for (var step = final; step != null && !ReferenceEquals(step, stage); step = step.Previous)
            suffix.Push(step);
        foreach (var step in suffix)
        {
            if (step.Move.Action.Kind != HotActionKind.UsePotion) continue;
            missingSlots &= ~(1u << step.Move.Action.SlotOrHandIdx);
            if (missingSlots == 0) return step;
        }
        throw new InvalidOperationException("Selected multiplayer route did not fulfil its potion directives.");
    }

    private bool Eligible(MultiplayerHotCandidate node, uint required) =>
        (node.ForcedSlots & required) == required &&
        (policy.PotionPolicy != SolverPotionPolicy.RequireAtLeastOne || previouslyUsedPotions > 0 || node.Current.Potions > 0);

    private List<MultiplayerHotCandidate> Expand(MultiplayerHotCandidate parent, MultiplayerHotAction move,
        HotChoiceSelection[] prefix, HotExecScratch scratch, CancellationToken token, bool prefixReplay = false)
    {
        token.ThrowIfCancellationRequested();
        var branch = parent.Branch.Fork();
        var step = move.Execute(branch, scratch, prefix);
        _transitions++;
        if (!step.Executed)
            throw new InvalidOperationException($"Enumerated illegal multiplayer action {move}.");
        if (prefixReplay && step.NeedsChoice) return [];
        bool waitingForPeer = step.NeedsChoice && branch.ChoiceOwner != _team.LocalIndex;
        if (step.NeedsChoice && !waitingForPeer)
        {
            if (prefix.Length >= HotLimits.MaxChoicesPerAction)
                throw new HotCapacityExceededException("Multiplayer choice prefix exceeds the hot state limit.");
            var options = new HotChoiceSelection[HotLimits.MaxCards + 1];
            int local = _team.LocalIndex;
            int count = HotCombatEngine.EnumerateChoiceOptions(in branch.State(local), branch.Cold(local), _team.Members[local].Combat.Rules, scratch, options);
            int maximum = scratch.PendingChoiceKind == HotChoiceKind.HandCard
                ? _profile.MaxHandChoiceBranchesPerAction : _profile.MaxPileChoiceBranchesPerAction;
            var result = new List<MultiplayerHotCandidate>();
            for (int i = 0; i < Math.Min(count, maximum); i++)
            {
                if (_clock.ElapsedMilliseconds >= _profile.SoftTimeBudgetMilliseconds) break;
                result.AddRange(Expand(parent, move, [.. prefix, options[i]], scratch, token));
            }
            return result;
        }
        int cost = parent.Current.PotionCost, potions = parent.Current.Potions;
        uint forced = parent.ForcedSlots;
        CardType type = parent.LastCardType;
        int actor = _team.LocalIndex;
        var rules = _team.Members[actor].Combat.Rules;
        ref var before = ref parent.Branch.State(actor);
        if (move.Action.Kind == HotActionKind.UsePotion)
        {
            int slot = move.Action.SlotOrHandIdx;
            var def = rules.Potions[before.Potions[slot]];
            if (policy.PotionStrategy.Resolve(slot, def.Entry) == SolverPotionDirective.Force) forced |= 1u << slot;
            if ((before.CombatGeneratedPotionMask & (1 << slot)) == 0)
                cost += HotPotionPolicy.ComputePotionDefCost(def, rules.HasRenewablePotionShapedRock, root.InitialPlayerMaxHp, policy.PotionStrategy.Thresholds);
            potions++;
        }
        if (move.Action.Kind == HotActionKind.PlayCard)
            type = rules.Cards[before.Cards[move.Action.SlotOrHandIdx].CardDefId].Type;
        var path = new MultiplayerHotStep(move, prefix, parent.Path);
        var facts = Facts(branch, potions, cost);
        _deepest = Math.Max(_deepest, facts.Cycle);
        var observations = branch.EnemyCycles == parent.Branch.EnemyCycles ? parent.Cycles
            : new MultiplayerHotObservation(facts with { Comparable = true }, path, parent.Cycles);
        return [new(branch, path, observations, facts, forced, parent.Actions + 1, type, waitingForPeer)];
    }

    private MultiplayerPlanValue Facts(HotTeamBranch branch, int potions, int cost)
    {
        ref var state = ref branch.State(_team.LocalIndex);
        var rules = _team.Members[_team.LocalIndex].Combat.Rules;
        int enemyHp = HotTeamBranch.EffectiveEnemyHp(in state, rules), enemies = 0, survivors = 0;
        for (int i = 0; i < state.EnemyCount; i++)
            if (state.Enemies[i].Vital.CurrentHp > 0 || state.Enemies[i].DeathPhase == HotDeathPhase.Reviving) enemies++;
        for (int i = 0; i < _team.Members.Count; i++)
            if (branch.State(i).Player.CurrentHp > 0) survivors++;
        bool won = state.TerminalOutcome == HotCombatOutcome.Victory;
        bool dead = state.Player.CurrentHp <= 0 || state.TerminalOutcome is HotCombatOutcome.Defeat or HotCombatOutcome.EventDefeat;
        return new(won || dead, won, dead, state.Player.CurrentHp, state.Player.MaxHp,
            state.Counters[(int)HotCounterSlot.PlayerCumulativeHpLost], state.DeathSaveUseCount, enemyHp, enemies,
            survivors, potions, cost, _objective.Progress(enemyHp, branch.LocalDamage, branch.TotalDamage), branch.EnemyCycles)
        { LocalDamage = branch.LocalDamage, TotalDamage = branch.TotalDamage, UnattributedDamage = branch.UnattributedDamage };
    }

    private static MultiplayerHotObservation? AtDepth(MultiplayerHotCandidate node, int depth)
    {
        if ((node.Current.Won || node.Current.Dead) && node.Current.Cycle < depth) return null;
        var mark = node.Cycles;
        while (mark != null && mark.Value.Cycle > depth) mark = mark.Previous;
        return mark?.Value.Cycle == depth ? mark : null;
    }

    private double Scored(MultiplayerPlanValue value) => _advisor.CreditSharedDamage
        ? _objective.SharedProgress(value.EnemyHp, value.LocalDamage, value.TotalDamage, value.UnattributedDamage) : value.Progress;

    private double Cost(MultiplayerHotCandidate node, MultiplayerPlanValue stage)
    {
        int hp = root.InitialPlayerHp;
        double v = MultiplayerQuotaSelection.Cost(stage, _objective, hp, root.InitialPlayerMaxHp);
        if (!stage.Won) v += _objective.DeficitCost(Scored(stage), hp) - _objective.DeficitCost(stage.Progress, hp);
        if (node.Cycles is { Value: var tail } && tail.Cycle > stage.Cycle)
        {
            double gain = hp * Math.Clamp((Scored(tail) - Scored(stage)) / Math.Max(1, _objective.TargetDamage), 0, 1);
            int loss = Math.Max(0, stage.Hp - tail.Hp) + Math.Max(0, stage.MaxHp - tail.MaxHp)
                + Math.Max(0, tail.PotionCost - stage.PotionCost)
                + (Math.Max(0, tail.DeathSaves - stage.DeathSaves) + Math.Max(0, stage.TeamSurvivors - tail.TeamSurvivors)
                + (node.Current.Dead ? 1 : 0)) * hp;
            v -= 0.5 * (gain - loss) * Math.Pow(0.95, tail.Cycle - stage.Cycle - 1);
        }
        return v + 0.25 * hp * stage.EnemyHp / Math.Max(1d, root.MultiplayerObservation!.EnemyHp);
    }

    private List<MultiplayerHotCandidate> RetainFinal(List<MultiplayerHotCandidate> input, out int cycle)
    {
        int depth = cycle = input.Select(n => n.Current.Won ? _objective.RemainingCycles
            : Math.Min(_objective.RemainingCycles, n.Current.Cycle)).DefaultIfEmpty().Max();
        var ranked = input.Select(n => (Node: n, Value: AtDepth(n, depth)?.Value ?? n.Current))
            .OrderBy(n => n.Value.Dead).ThenByDescending(n => n.Value.Comparable).ThenByDescending(n => n.Value.Won)
            .ThenBy(n => Cost(n.Node, n.Value)).ThenBy(n => n.Value.AliveEnemies).ThenBy(n => n.Value.EnemyHp)
            .ThenByDescending(n => n.Value.Hp).ThenBy(n => n.Node.Actions);
        var kept = new List<(MultiplayerHotCandidate Node, MultiplayerPlanValue Value)>();
        foreach (var item in ranked)
        {
            if (kept.Any(k => Cost(k.Node, k.Value) <= Cost(item.Node, item.Value) &&
                MultiplayerQuotaSelection.Dominates(k.Value, item.Value, root.InitialPlayerHp, root.InitialPlayerMaxHp))) continue;
            kept.Add(item);
            if (kept.Count == _profile.BeamWidth * 4) break;
        }
        return kept.Select(k => k.Node).ToList();
    }

    private List<MultiplayerHotCandidate> RetainForExpansion(List<MultiplayerHotCandidate> input)
    {
        if (input.Count <= _profile.BeamWidth) return input;
        var ranked = input.OrderBy(n => n.Current.Dead).ThenBy(n => Cost(n, n.Current)).ThenBy(n => n.Actions).ToArray();
        var representatives = new List<MultiplayerHotCandidate>();
        var selected = new HashSet<MultiplayerHotCandidate>(ReferenceEqualityComparer.Instance);
        void Take(MultiplayerHotCandidate? n)
        {
            if (n != null && selected.Add(n) && representatives.Count < _profile.BeamWidth) representatives.Add(n);
        }
        Take(ranked.MinBy(n => (n.Current.HpLost, -n.Current.Hp, -n.Branch.State(_team.LocalIndex).Player.Block)));
        Take(ranked.MinBy(n => n.Current.EnemyHp));
        Take(ranked.FirstOrDefault(n => n.LastCardType == CardType.Power));
        foreach (var n in ranked) Take(n);
        return representatives;
    }
}
