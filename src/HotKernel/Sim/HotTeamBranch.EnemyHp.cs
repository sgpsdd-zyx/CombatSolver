namespace CombatSolver.HotKernel;

internal sealed partial class HotTeamBranch
{
    internal static int EffectiveEnemyHp(in CombatHotState state, HotRules rules)
    {
        int hp = 0;
        for (int i = 0; i < state.EnemyCount; i++)
        {
            ref readonly var enemy = ref state.Enemies[i];
            if (enemy.SteamPhase != 0 || enemy.DeathPhase == HotDeathPhase.PermanentlyDead) continue;
            int remaining = Math.Max(0, enemy.Vital.CurrentHp);
            byte owner = (byte)(3 + i);
            var model = rules.Monsters[enemy.MonsterDefId];
            if (model.MonsterId == HotMonsterId.TestSubject &&
                HotCombatEngine.GetPowerAmountById(in state, rules, owner, HotPowerId.AdaptablePower) > 0)
            {
                var forms = model.StaticInts ?? throw new InvalidOperationException("Missing captured Test Subject form HP.");
                if (enemy.AiRegs[0] < 1) remaining = checked(remaining + forms["SecondFormHp"]);
                if (enemy.AiRegs[0] < 2) remaining = checked(remaining + forms["ThirdFormHp"]);
            }
            else if (remaining == 0 && enemy.DeathPhase == HotDeathPhase.Reviving)
            {
                int reattach = HotCombatEngine.GetPowerAmountById(in state, rules, owner, HotPowerId.ReattachPower);
                if (reattach > 0)
                {
                    for (int other = 0; other < state.EnemyCount; other++)
                        if (other != i && state.Enemies[other].DeathPhase != HotDeathPhase.PermanentlyDead &&
                            HotCombatEngine.GetPowerAmountById(in state, rules, (byte)(3 + other), HotPowerId.ReattachPower) > 0)
                        {
                            remaining = reattach;
                            break;
                        }
                }
                else if (HotCombatEngine.GetPowerAmountById(in state, rules, owner, HotPowerId.IllusionPower) > 0)
                    remaining = enemy.Vital.MaxHp;
            }
            hp = checked(hp + remaining);
        }
        return hp;
    }
}
