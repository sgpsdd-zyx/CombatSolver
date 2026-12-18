using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Enchantments;

namespace CombatSolver;

internal sealed record SolverCardTextIdentity(string Id, int Upgrade, string OriginalTitle);
internal sealed record SolverRelicTextIdentity(string Id, string OriginalTitle, string Summary,
    int? OwnerPlayerNumber = null, bool OwnerIsLocal = false);

// Stable presentation metadata survives route reuse; it carries no live model or search node.
internal sealed record SolverActionTextIdentity(
    string CardId, int Upgrade, string PotionId, bool EndTurn, bool DirectEndTurn,
    IReadOnlyList<IReadOnlyList<SolverCardTextIdentity>> Choices,
    IReadOnlyList<SolverRelicTextIdentity> Relics)
{
    public string CardEnchantmentId { get; init; } = "";

    public bool ShowSpiralTitle { get; init; }

    public bool HasSameIdentity(SolverActionTextIdentity? other)
    {
        if (other == null || CardId != other.CardId || Upgrade != other.Upgrade
            || PotionId != other.PotionId || EndTurn != other.EndTurn
            || DirectEndTurn != other.DirectEndTurn || CardEnchantmentId != other.CardEnchantmentId
            || ShowSpiralTitle != other.ShowSpiralTitle || Choices.Count != other.Choices.Count || !Relics.SequenceEqual(other.Relics))
            return false;
        for (int index = 0; index < Choices.Count; index++)
            if (!Choices[index].SequenceEqual(other.Choices[index])) return false;
        return true;
    }

    public static SolverOverlayActionSnapshot Refresh(SolverOverlayActionSnapshot snapshot)
    {
        if (snapshot.TextIdentity is not { } identity) return snapshot;
        string title = identity.EndTurn ? SolverText.Get(identity.DirectEndTurn ? "直接结束" : "结束回合")
            : identity.PotionId.Length > 0 ? SolverUiModelNames.Potion(identity.PotionId, snapshot.Title)
            : SolverUiModelNames.Card(identity.CardId, identity.Upgrade, snapshot.Title);
        string? choices = identity.Choices.Count == 0 ? null : string.Join(" / ", identity.Choices.Select(choice =>
            choice.Count == 0 ? SolverText.Get("不选") : SolverText.Format($"选 {string.Join("、", choice.Select(card => SolverUiModelNames.Card(card.Id, card.Upgrade, card.OriginalTitle)))}")));
        if (identity.CardEnchantmentId == "INKY")
            title += $"（{ModelDb.Enchantment<Inky>().Title.GetFormattedText()}）";
        else if (identity.ShowSpiralTitle)
            title += $"（{ModelDb.Enchantment<Spiral>().Title.GetFormattedText()}）";
        string[] relics = identity.Relics.Select(RelicLabel).ToArray();
        string tooltip = (identity.EndTurn ? SolverText.Get("结束回合") : title)
            + (identity.PotionId.Length > 0 || snapshot.VisualKind == SolverOverlayActionVisualKind.Potion ? SolverText.Get("（药水）") : "")
            + (snapshot.TargetName.Length > 0 ? $"→{snapshot.TargetName}" : "")
            + (relics.Length > 0 ? $" [{string.Join("、", relics)}]" : "")
            + (choices == null ? "" : $"（{choices}）")
            + (snapshot.Kills.Count > 0 ? SolverText.Format($"，击杀 {string.Join("、", snapshot.Kills)}") : "");
        return snapshot with { Title = title, ChoiceText = choices, RelicLabels = relics, Tooltip = tooltip };
    }

    private static string RelicLabel(SolverRelicTextIdentity relic)
    {
        string label = SolverUiModelNames.Relic(relic.Id, relic.OriginalTitle)
            + SolverRelicEffectText.Format(relic.Summary);
        return relic.OwnerPlayerNumber is { } number
            ? relic.OwnerIsLocal ? SolverText.Format($"自己：{label}") : SolverText.Format($"队友 {number}：{label}")
            : label;
    }
}

// Accessed only at the main-thread UI projection boundary. Language changes invalidate display caches.
internal static class SolverUiModelNames
{
    public static string Card(string id, int upgrade, string original)
        => id.Length == 0 ? original : SolverDisplayNames.LocalizedCardTitle(id, upgrade, original);

    public static string Potion(string id, string original)
        => LocString.GetIfExists("potions", id + ".title")?.GetFormattedText() ?? original;

    public static string Relic(string id, string original)
        => LocString.GetIfExists("relics", id + ".title")?.GetFormattedText() ?? original;
}
