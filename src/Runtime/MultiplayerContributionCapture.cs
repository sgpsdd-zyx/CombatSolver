using CombatSolver.HotKernel;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Players;

namespace CombatSolver;

internal static class MultiplayerContributionCapture
{
    // Native history carries Dealer separately from Actor/Receiver. Only read it at the root.
    public static MultiplayerRootObservation Capture(CombatState live, HotTeamRoot team,
        Player player)
    {
        var localRoot = team.Members[team.LocalIndex].Combat;
        var state = localRoot.RootState;
        long local = 0, total = 0, unattributed = 0;
        foreach (var entry in CombatManager.Instance.History.Entries.OfType<DamageReceivedEntry>())
        {
            if (entry.Receiver.Side != CombatSide.Enemy) continue;
            int damage = MultiplayerDamageAttribution.HpDamage(entry.Result);
            total = checked(total + damage);
            if (MultiplayerDamageAttribution.IsLocal(entry.Dealer, player)) local = checked(local + damage);
            if (entry.Dealer == null) unattributed = checked(unattributed + damage);
        }
        return new(live.RoundNumber, HotTeamBranch.EffectiveEnemyHp(in state, localRoot.Rules),
            player.Creature.CurrentHp, player.Creature.MaxHp,
            Array.AsReadOnly(live.Players.Where(peer => peer.Creature.IsAlive)
                .Select(peer => peer.NetId).Order().ToArray()), local, total)
        {
            UnattributedDamage = unattributed,
        };
    }
}
