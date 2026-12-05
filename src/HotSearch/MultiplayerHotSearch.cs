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
    MultiplayerPlanValue Current, uint ForcedSlots, int Actions, string? FirstSetupPower, bool WaitingForPeer = false, bool OpensPlayableDraw = false);
internal sealed record MultiplayerHotResult(MultiplayerHotCandidate Best, MultiplayerHotStep? Advice,
    int ComparisonCycle, int DeepestCycle, int Expanded, int Transitions, int FrontierSize, TimeSpan Elapsed);

internal sealed class MultiplayerHotSearch(CombatRootSnapshot root, SearchPolicySnapshot policy, int previouslyUsedPotions)
{
    private readonly MultiplayerSearchPolicy _advisor = policy.Multiplayer ?? throw new ArgumentException("Missing multiplayer policy.");
    private readonly MultiplayerContributionObjective _objective = policy.Multiplayer?.Objective ?? throw new ArgumentException("Missing stage objective.");
    private readonly HotTeamRoot _team = root.Team ?? throw new ArgumentException("Missing frozen team root.");
    private readonly bool _lastSurvivor = root.MultiplayerObservation!.Participants is [var only]
        && only == root.Team!.Members[root.Team.LocalIndex].NetId;
    private int Horizon => _advisor.ResolveHorizon(_lastSurvivor, root.HotRoot.Rules.IsBossEncounter || root.IsActEndingBoss);
    private readonly int[] _initialSeatHp = root.Team!.Members.Select(member => member.Combat.RootState.Player.CurrentHp).ToArray();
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
        var costs = new short[HotLimits.MaxPotions];
        Array.Fill(costs, (short)-1);
        for (int slot = 0; slot < rootState.PotionSlotCount; slot++)
            if (rootState.Potions[slot] != 0)
                costs[slot] = PotionSpend(in rootState, slot, rootBundle.Rules, root.InitialPlayerMaxHp, policy.PotionStrategy.Thresholds);
        var materialization = new HotSearchPolicy(root, damage, policy, rootBundle.Rules, in rootState, costs);
        var metrics = new HotMaterializeMetrics
        {
            ExpandedNodes = route.Expanded, TotalExpandedNodes = route.Expanded,
            TransitionCount = route.Transitions, TotalTransitionCount = route.Transitions,
            SearchedTurns = route.DeepestCycle, Elapsed = route.Elapsed, TotalSearchElapsed = route.Elapsed,
            BoundaryReason = route.Best.Current.SurvivingVictory ? SearchBoundaryReason.None
                : route.Best.WaitingForPeer && route.Advice == route.Best.Path ? SearchBoundaryReason.ExternalPlayerChoice
                : route.DeepestCycle >= Horizon ? SearchBoundaryReason.AdvisoryHorizon
                : route.Expanded >= _profile.MaxExpandedNodes ? SearchBoundaryReason.NodeLimit
                : route.Elapsed.TotalMilliseconds >= _profile.SoftTimeBudgetMilliseconds ? SearchBoundaryReason.TimeLimit
                : SearchBoundaryReason.None,
        };
        var result = HotPlanMaterializer.MaterializeFromSteps(root, names, damage, policy, rootBundle,
            in materialization, costs, trace.Select(step => step.Move.Action).ToArray(),
            trace.Select(step => step.Choices).ToArray(), default, in metrics,
            trace.Select(step => step.Move.Recipient).ToArray());
        result.IsMultiplayerAdvice = true;
        result.AdvisoryHorizon = Horizon;
        result.AdvisoryTimeBudgetMilliseconds = _profile.SoftTimeBudgetMilliseconds;
        result.AdvisoryNodeBudget = _profile.MaxExpandedNodes;
        result.AdvisoryComparisonCycles = route.ComparisonCycle;
        result.AdvisoryLastSurvivor = _lastSurvivor;
        if (!_lastSurvivor)
        {
            var value = AtDepth(route.Best, route.ComparisonCycle)?.Value ?? route.Best.Current;
            result.AdvisoryObjective = _objective;
            result.AdvisoryPlannedContribution = value.Progress;
            result.AdvisorySharedDamageCredit = _advisor.CreditSharedDamage
                ? (_objective.ObservedUnattributedDamage + (double)value.UnattributedDamage) / _objective.ParticipantCount : 0;
            result.AdvisoryObjectiveWitness = value.MeetsStageObjective(_objective, route.ComparisonCycle);
        }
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
        for (int cycle = 0; cycle < Horizon && starts.Count > 0 && !Stopped; cycle++)
        {
            int layers = Horizon - cycle;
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
                            if (candidate.WaitingForPeer || facts.Won || facts.Dead || facts.Cycle >= Horizon) continue;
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
        // Preserve the decisive action even when the win follows an enemy checkpoint.
        var advice = _lastSurvivor || best.Current.SurvivingVictory ? best.Path : SelectAdvice(best.Path, observed?.Path, required,
            policy.PotionPolicy == SolverPotionPolicy.RequireAtLeastOne && previouslyUsedPotions == 0);
        return new(best, advice, depth, _deepest, _expanded, _transitions, finals.Count, _clock.Elapsed);
    }

    // Multiplayer values a root bottle at its original opportunity cost throughout the stage.
    internal static short PotionSpend(in CombatHotState state, int slot, HotRules rules, int maxHp, PotionHpThresholds thresholds)
    {
        if ((state.CombatGeneratedPotionMask & (1 << slot)) != 0) return 0;
        var def = rules.Potions[state.Potions[slot]];
        var id = HotPotionPolicy.ResolvePotionId(def);
        var entry = string.IsNullOrEmpty(def.Entry) && id != HotCustomPotionId.None ? HotPotionCatalog.Get(id).Entry : def.Entry;
        if (thresholds.TryGetOverride(entry, out int value)) return (short)value;
        return MultiplayerSearchPolicy.DefaultPotionCost(id, def.Rarity, rules.HasRenewablePotionShapedRock,
            maxHp, def.PrimaryValue, def.StrategicHpCost);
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
        string? setupPower = parent.FirstSetupPower;
        int actor = _team.LocalIndex;
        var rules = _team.Members[actor].Combat.Rules;
        ref var before = ref parent.Branch.State(actor);
        if (move.Action.Kind == HotActionKind.UsePotion)
        {
            int slot = move.Action.SlotOrHandIdx;
            var def = rules.Potions[before.Potions[slot]];
            if (policy.PotionStrategy.Resolve(slot, def.Entry) == SolverPotionDirective.Force) forced |= 1u << slot;
            cost += PotionSpend(in before, slot, rules, root.InitialPlayerMaxHp, policy.PotionStrategy.Thresholds);
            potions++;
        }
        bool opensPlayableDraw = false;
        if (move.Action.Kind == HotActionKind.PlayCard)
        {
            var card = rules.Cards[before.Cards[move.Action.SlotOrHandIdx].CardDefId];
            if (card.Type == CardType.Power) setupPower ??= card.Entry;
            ref var after = ref branch.State(actor);
            if (!waitingForPeer && card.Type == CardType.Skill && after.HistoryCardsDrawn > before.HistoryCardsDrawn
                && parent.Branch.EnemyCycles == branch.EnemyCycles && before.PlayerTurnNumber == after.PlayerTurnNumber)
                opensPlayableDraw = HasNewPlayableCard(in before, branch, actor, rules);
        }
        var path = new MultiplayerHotStep(move, prefix, parent.Path);
        var facts = Facts(branch, potions, cost);
        _deepest = Math.Max(_deepest, facts.Cycle);
        var observations = branch.EnemyCycles == parent.Branch.EnemyCycles ? parent.Cycles
            : new MultiplayerHotObservation(facts with { Comparable = true }, path, parent.Cycles);
        return [new(branch, path, observations, facts, forced, parent.Actions + 1, setupPower, waitingForPeer, opensPlayableDraw)];
    }

    private static bool HasNewPlayableCard(in CombatHotState before, HotTeamBranch branch, int actor, HotRules rules)
    {
        ref var after = ref branch.State(actor);
        for (int i = 0; i < after.HandCount; i++)
        {
            ref readonly var card = ref after.Cards[i];
            int j = 0;
            while (j < before.HandCount && before.Cards[j].CardUid != card.CardUid) j++;
            if (j < before.HandCount || !HotCombatEngine.CanPlayCard(in after, branch.Cold(actor), rules, i)) continue;

            var target = HotCombatEngine.GetEffectiveCardTargetType(in after, in card, rules.Cards[card.CardDefId], rules);
            if (target is not (TargetType.AnyAlly or TargetType.AnyPlayer)) return true;
            for (int seat = 0; seat < branch.Root.Members.Count; seat++)
                if (branch.IsLegalCardRecipient(actor, target, seat)) return true;
        }
        return false;
    }

    private MultiplayerPlanValue Facts(HotTeamBranch branch, int potions, int cost)
    {
        ref var state = ref branch.State(_team.LocalIndex);
        var rules = _team.Members[_team.LocalIndex].Combat.Rules;
        int enemyHp = HotTeamBranch.EffectiveEnemyHp(in state, rules), enemies = 0, survivors = 0;
        for (int i = 0; i < state.EnemyCount; i++)
            if (state.Enemies[i].Vital.CurrentHp > 0 || state.Enemies[i].DeathPhase == HotDeathPhase.Reviving) enemies++;
        int peerHp = 0, peerHpLoss = 0;
        for (int i = 0; i < _team.Members.Count; i++)
        {
            int hp = branch.State(i).Player.CurrentHp;
            if (hp > 0) survivors++;
            if (i == _team.LocalIndex) continue;
            peerHp += hp;
            peerHpLoss += Math.Max(0, _initialSeatHp[i] - hp);
        }
        bool won = state.TerminalOutcome == HotCombatOutcome.Victory;
        bool dead = state.Player.CurrentHp <= 0 || state.TerminalOutcome is HotCombatOutcome.Defeat or HotCombatOutcome.EventDefeat;
        return new(won || dead, won, dead, state.Player.CurrentHp, state.Player.MaxHp,
            state.Counters[(int)HotCounterSlot.PlayerCumulativeHpLost], state.DeathSaveUseCount, enemyHp, enemies,
            survivors, potions, cost, _objective.Progress(enemyHp, branch.LocalDamage, branch.TotalDamage), branch.EnemyCycles)
        {
            PeerHp = peerHp, PeerHpLoss = peerHpLoss,
            LocalDamage = branch.LocalDamage, TotalDamage = branch.TotalDamage, UnattributedDamage = branch.UnattributedDamage
        };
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

    private double OngoingCost(MultiplayerPlanValue value)
    {
        int hp = root.InitialPlayerHp;
        double remaining = (double)value.EnemyHp / Math.Max(1, root.MultiplayerObservation!.EnemyHp);
        // With no living peer, every remaining enemy HP belongs to this fight's objective,
        // regardless of who originally dealt damage or when the three-cycle ledger was opened.
        double cost = _lastSurvivor
            ? MultiplayerQuotaSelection.ResourceCost(value, _objective, hp, root.InitialPlayerMaxHp)
                + hp * Math.Pow(Math.Clamp(remaining, 0, 2), 2)
            : MultiplayerQuotaSelection.Cost(value, _objective, hp, root.InitialPlayerMaxHp, Scored(value));
        return cost + 0.25 * hp * remaining;
    }

    private (double Cost, double Uncapped) FinalCost(MultiplayerHotCandidate node, MultiplayerPlanValue stage)
    {
        int hp = root.InitialPlayerHp;
        if (node.Current.SurvivingVictory)
        {
            // A final player action can end combat between enemy checkpoints. Price the actual finish.
            double paid = MultiplayerQuotaSelection.ResourceCost(node.Current, _objective, hp, root.InitialPlayerMaxHp);
            return (paid, paid);
        }

        double cost = OngoingCost(stage);
        var end = node.Current.Dead ? node.Current : node.Cycles?.Value;
        if (end is not { } tail || tail.Cycle < stage.Cycle || tail.Cycle == stage.Cycle && !tail.Dead)
            return (cost, cost);

        double weight = 0.5 * Math.Pow(0.95, Math.Max(0, tail.Cycle - stage.Cycle - 1));
        double gain = hp * Math.Clamp((Scored(tail) - Scored(stage)) / Math.Max(1, _objective.TargetDamage), 0, 1);
        int loss = Math.Max(0, stage.Hp - tail.Hp) + Math.Max(0, stage.MaxHp - tail.MaxHp)
            + Math.Max(0, tail.PeerHpLoss - stage.PeerHpLoss) + Math.Max(0, tail.PotionCost - stage.PotionCost)
            + (Math.Max(0, tail.DeathSaves - stage.DeathSaves) + Math.Max(0, stage.TeamSurvivors - tail.TeamSurvivors)
            + (tail.Dead && !stage.Dead ? 1 : 0)) * hp;
        double estimate = cost + weight * (loss - gain);
        // Future damage can pay down remaining pressure, but cannot refund a potion, a casualty or HP already spent.
        double floor = MultiplayerQuotaSelection.ResourceCost(stage, _objective, hp, root.InitialPlayerMaxHp) + weight * loss;
        return (Math.Max(floor, estimate), estimate);
    }

    internal List<MultiplayerHotCandidate> RetainFinal(List<MultiplayerHotCandidate> input, out int cycle)
    {
        if (_lastSurvivor)
        {
            // No teammate can finish the encounter for us. Compare proven wins at the kill,
            // then prefer the longest demonstrated survival when the budget only bought a prefix.
            var survivors = input.OrderByDescending(n => n.Current.SurvivingVictory)
                .ThenBy(n => n.Current.Dead)
                .ThenByDescending(n => n.Current.SurvivingVictory ? 0 : n.Current.Cycle)
                .ThenBy(n => n.Current.SurvivingVictory
                    ? MultiplayerQuotaSelection.ResourceCost(n.Current, _objective, root.InitialPlayerHp, root.InitialPlayerMaxHp)
                    : OngoingCost(n.Current))
                .ThenBy(n => n.Current.Cycle).ThenBy(n => n.Current.EnemyHp).ThenBy(n => n.Actions)
                .Take(_profile.BeamWidth * 4).ToList();
            cycle = survivors.Count > 0 ? survivors[0].Current.Cycle : 0;
            return survivors;
        }

        int depth = cycle = input.Select(n => n.Current.Won ? _objective.RemainingCycles
            : Math.Min(_objective.RemainingCycles, n.Current.Cycle)).DefaultIfEmpty().Max();
        var ranked = input.Select(node =>
        {
            var stage = AtDepth(node, depth)?.Value ?? node.Current;
            return (Node: node, Stage: stage, Price: FinalCost(node, stage));
        }).OrderBy(n => n.Stage.Dead).ThenByDescending(n => n.Stage.Comparable)
            .ThenBy(n => n.Price.Cost).ThenByDescending(n => n.Node.Current.SurvivingVictory)
            .ThenBy(n => n.Node.Current.SurvivingVictory ? n.Node.Current.Cycle : 0)
            .ThenBy(n => n.Price.Uncapped)
            .ThenByDescending(n => n.Node.Current.SurvivingVictory ? n.Node.Current.PeerHp : n.Stage.PeerHp)
            .ThenBy(n => n.Stage.AliveEnemies).ThenBy(n => n.Stage.EnemyHp)
            .ThenByDescending(n => n.Stage.Hp).ThenBy(n => n.Node.Actions);

        var kept = new List<(MultiplayerHotCandidate Node, MultiplayerPlanValue Stage, double Cost)>();
        bool needsVictory = input.Exists(n => n.Current.SurvivingVictory);
        int limit = _profile.BeamWidth * 4;
        foreach (var item in ranked)
        {
            bool firstVictory = needsVictory && item.Node.Current.SurvivingVictory;
            if (kept.Count == limit)
            {
                if (needsVictory && !firstVictory) continue;
                if (firstVictory) kept[^1] = (item.Node, item.Stage, item.Price.Cost);
                break;
            }
            if (!firstVictory && kept.Any(k => k.Cost <= item.Price.Cost &&
                MultiplayerQuotaSelection.Dominates(k.Stage, item.Stage, root.InitialPlayerHp, root.InitialPlayerMaxHp))) continue;
            kept.Add((item.Node, item.Stage, item.Price.Cost));
            if (firstVictory) needsVictory = false;
        }
        return kept.Select(k => k.Node).ToList();
    }

    internal List<MultiplayerHotCandidate> RetainForExpansion(List<MultiplayerHotCandidate> input)
    {
        if (input.Count <= _profile.BeamWidth) return input;
        var ranked = input.OrderBy(n => n.Current.Dead).ThenBy(n => OngoingCost(n.Current)).ThenBy(n => n.Actions).ToArray();
        var representatives = new List<MultiplayerHotCandidate>();
        var selected = new HashSet<MultiplayerHotCandidate>(ReferenceEqualityComparer.Instance);
        void Take(MultiplayerHotCandidate? n)
        {
            if (n != null && selected.Add(n) && representatives.Count < _profile.BeamWidth) representatives.Add(n);
        }
        Take(ranked.MinBy(n => (n.Current.HpLost, -n.Current.Hp, -n.Branch.State(_team.LocalIndex).Player.Block)));
        Take(ranked.MinBy(n => n.Current.EnemyHp));
        var setup = ranked.FirstOrDefault(n => n.FirstSetupPower != null);
        Take(setup);
        Take(ranked[0]);
        if (setup != null && representatives.Count < _profile.BeamWidth)
            Take(ranked.FirstOrDefault(n => n.FirstSetupPower != null && n.FirstSetupPower != setup.FirstSetupPower));
        // A draw earns one expansion to try the new hand, never a score bonus.
        if (representatives.Count < _profile.BeamWidth)
            Take(ranked.FirstOrDefault(n => n.OpensPlayableDraw));
        foreach (var n in ranked) Take(n);
        return representatives;
    }
}
