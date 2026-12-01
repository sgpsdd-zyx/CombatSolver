using MegaCrit.Sts2.Core.Entities.Cards;

namespace CombatSolver.HotKernel;

internal sealed partial class HotTeamBranch
{
    internal void ModifyAllyBlock(int seat, HotExecScratch scratch, HotHookMask hook, ref HotHookArgs args)
    {
        using var focus = EnterSeat(scratch, seat);
        args.RemoteBlockDonor = false;
        args.RemoteBlockRecipient = true;
        args.CardIdx = -1;
        HotCombatEngine.DispatchHooks(ref State(seat), ref Cold(seat), Rules(seat), scratch, hook, ref args);
    }

    internal void SettleAllyBlock(int seat, HotExecScratch scratch, int gained, ushort cardDefId)
    {
        using var focus = EnterSeat(scratch, seat);
        HotCombatEngine.SettleBlock(ref State(seat), ref Cold(seat), Rules(seat), scratch, 0, gained, true, -1, cardDefId);
    }

    internal bool IsLegalCardRecipient(int actor, TargetType type, int? recipient)
    {
        if (type is not (TargetType.AnyAlly or TargetType.AnyPlayer)) return !recipient.HasValue;
        return recipient is int seat && (uint)seat < (uint)_states.Length && State(seat).Player.CurrentHp > 0
            && (type == TargetType.AnyPlayer || seat != actor);
    }

    internal bool TryPlayAlliedCard(HotExecScratch scratch, in HotCard playedCard, HotCardDef def)
    {
        if (def.Target is not (TargetType.AnyAlly or TargetType.AnyPlayer or TargetType.AllAllies)) return false;
        int actor = scratch.TeamSeat;
        int? recipient = scratch.CardRecipient;
        if (def.Target != TargetType.AllAllies && (playedCard.CardUid != scratch.TargetedCardUid ||
            actor != Local || !IsLegalCardRecipient(actor, def.Target, recipient)))
            throw new NotSupportedException($"No authoritative ally target for {def.Entry}.");
        for (int order = 0; order < _states.Length; order++)
        {
            int seat = def.CardId == HotCustomCardId.SelfDeprecate
                ? (order == 0 ? actor : order <= actor ? order - 1 : order) : order;
            if ((State(seat).Player.CurrentHp <= 0 && def.CardId != HotCustomCardId.OneForAll)
                || (def.Target != TargetType.AllAllies && seat != recipient)) continue;
            byte source = TranslateSlot(actor, seat, 0);
            using var focus = EnterSeat(scratch, seat);
            var rules = Rules(seat);
            ref var state = ref State(seat);
            ref var cold = ref Cold(seat);
            // Dynamic values belong to the played card even when its effect runs on another player's piles.
            var card = playedCard;
            int Value(string key)
            {
                if (Array.IndexOf(def.OrderedVarNames, key) < 0)
                    throw new InvalidOperationException($"Missing {key} in captured {def.Entry}.");
                return HotCombatEngine.GetNamedVarInt(in card, def, key, 0);
            }
            void Grant(HotPowerId power, string key) =>
                HotCombatEngine.ApplyPowerById(ref State(seat), ref Cold(seat), rules, scratch, 0, source, power, Value(key), isCardSource: true);
            void Block(int to, int amount)
            {
                using var active = EnterSeat(scratch, actor);
                int index = HotCombatEngine.FindCardIndexByUid(in State(actor), HotPileKind.Play, card.CardUid);
                HotCombatEngine.GainBlockInternal(ref State(actor), ref Cold(actor), Rules(actor), scratch, 0,
                    amount, true, index, card.CardDefId, recipient: to == actor ? null : to);
            }
            void Generate(HotCustomCardId id, int count)
            {
                ushort generated = rules.GetCardDefId(id);
                if (generated == 0) throw new InvalidOperationException($"Missing generated {id} for {def.Entry}.");
                for (int i = 0; i < count && !scratch.NeedsChoice; i++)
                    HotCombatEngine.AddGeneratedFixedCard(ref State(seat), ref Cold(seat), rules, scratch,
                        generated, HotPileKind.Hand, -1, upgraded: false, createdByPlayer: true, creatorSeat: actor);
            }
            switch (def.CardId)
            {
                case HotCustomCardId.Intercept:
                    Block(actor, def.GetBlock(card.UpgradeLevel, card.Var1Delta));
                    HotCombatEngine.ApplyPowerById(ref state, ref cold, rules, scratch, 0, source, HotPowerId.CoveredPower, 1, true);
                    using (EnterSeat(scratch, actor))
                    {
                        if (HotCombatEngine.GetPowerAmountById(in State(actor), Rules(actor), 0, HotPowerId.InterceptPower) == 0)
                            HotCombatEngine.ApplyPowerById(ref State(actor), ref Cold(actor), Rules(actor), scratch, 0,
                                TranslateSlot(seat, actor, 0), HotPowerId.InterceptPower, 1);
                    }
                    break;
                case HotCustomCardId.ImitationLearning:
                    using (EnterSeat(scratch, actor))
                    {
                        byte target = TranslateSlot(seat, actor, 0);
                        int i = FindLearning(actor, target);
                        if (i >= 0) State(actor).Powers[i].Amount += Value("ImitationLearningPower");
                        else
                        {
                            int added = HotCombatEngine.AddPowerInstance(ref State(actor), Rules(actor), 0, 0,
                                Rules(actor).GetPowerDefId(HotPowerId.ImitationLearningPower), Value("ImitationLearningPower"));
                            State(actor).Powers[added].Aux0 = target;
                        }
                    }
                    break;
                case HotCustomCardId.Soulbound:
                    HotCombatEngine.ApplyPowerById(ref state, ref cold, rules, scratch, 0, source, HotPowerId.SoulboundPower, 1, true);
                    break;
                case HotCustomCardId.Lift:
                case HotCustomCardId.Rally:
                    Block(seat, def.GetBlock(card.UpgradeLevel, card.Var1Delta));
                    break;
                case HotCustomCardId.Constellation:
                    HotCombatEngine.DrawCards(ref state, ref cold, rules, scratch, Value("Cards"), fromHandDraw: false);
                    if (!scratch.NeedsChoice)
                    {
                        HotCombatEngine.GainEnergy(ref state, rules, Value("Energy"));
                        Block(seat, def.GetBlock(card.UpgradeLevel, card.Var1Delta));
                    }
                    break;
                case HotCustomCardId.Mimic:
                    Block(actor, Value("CalculationBase") + Value("CalculationExtra") * state.Player.Block);
                    break;
                case HotCustomCardId.DemonicShield:
                    using (EnterSeat(scratch, actor))
                    {
                        int index = HotCombatEngine.FindCardIndexByUid(in State(actor), HotPileKind.Play, card.CardUid);
                        HotCombatEngine.DealDamageInternal(ref State(actor), ref Cold(actor), Rules(actor), scratch,
                            0, 0, Value("HpLoss"), false, true, index, card.CardDefId);
                    }
                    if (!scratch.NeedsChoice)
                        Block(seat, Value("CalculationBase") + Value("CalculationExtra") * State(actor).Player.Block);
                    break;
                case HotCustomCardId.Ignition:
                    HotCombatEngine.ChannelOrb(ref state, ref cold, rules, scratch, HotOrbId.Plasma);
                    break;
                case HotCustomCardId.BladeSymphony:
                    Generate(HotCustomCardId.Shiv, Value("Cards"));
                    break;
                case HotCustomCardId.SelfDeprecate:
                    Generate(seat == actor ? HotCustomCardId.Sadness : HotCustomCardId.Joy, Value(seat == actor ? "Sadness" : "Joy"));
                    break;
                case HotCustomCardId.GlimpseBeyond:
                    HotRegentNecro.AddSoulsToPile(ref state, ref cold, rules, scratch, Value("Cards"), HotPileKind.Draw, -2, false, actor);
                    break;
                case HotCustomCardId.Largesse:
                    HotRegentNecro.GenerateDistinctCardsFromPool(ref state, ref cold, rules, scratch,
                        HotRegentNecro.GetColorlessPool(rules), 1, HotPileKind.Hand, card.UpgradeLevel > 0, HotCustomCardId.None);
                    break;
                case HotCustomCardId.Tutor:
                    if (state.DrawCount > 0 && HotCombatEngine.TrySelectMandatorySingleCard(ref state, rules, scratch,
                        HotPileKind.Draw, HotChoiceKind.DrawPile, rules.GetCardDefId(def.CardId), HotCustomCardId.None, out int selected, cold: cold)
                        && selected >= 0)
                        HotCombatEngine.MoveCardToHandOrDiscard(ref state, selected);
                    break;
                case HotCustomCardId.BelieveInYou:
                case HotCustomCardId.EnergySurge:
                    HotCombatEngine.GainEnergy(ref state, rules, Value("Energy"));
                    break;
                case HotCustomCardId.Blaze: Grant(HotPowerId.StrengthPower, "Strength"); break;
                case HotCustomCardId.Coordinate: Grant(HotPowerId.CoordinatePower, "Strength"); break;
                case HotCustomCardId.Fade: Grant(HotPowerId.FadePower, "Dexterity"); break;
                case HotCustomCardId.Concoct: Grant(HotPowerId.ConcoctPower, "ConcoctPower"); break;
                case HotCustomCardId.Enrapture:
                    Grant(HotPowerId.VigorPower, "VigorPower");
                    if (!scratch.NeedsChoice) Grant(HotPowerId.StretchPower, "StretchPower");
                    break;
                case HotCustomCardId.Yoga: Grant(HotPowerId.StretchPower, "StretchPower"); break;
                case HotCustomCardId.Plot: Grant(HotPowerId.DrawCardsNextTurnPower, "Cards"); break;
                case HotCustomCardId.OneForAll: Grant(HotPowerId.OneForAllPower, "OneForAllPower"); break;
                case HotCustomCardId.LegionOfBone:
                    HotCombatEngine.SummonOsty(ref state, ref cold, rules, scratch, Value("Summon"));
                    break;
                case HotCustomCardId.HuddleUp:
                    HotCombatEngine.DrawCards(ref state, ref cold, rules, scratch, Value("Cards"), fromHandDraw: false);
                    break;
                default:
                    throw new NotSupportedException($"Unmodeled multiplayer card {def.Entry} with target {def.Target}.");
            }
            if (scratch.NeedsChoice) break;
        }
        return true;
    }
}
