namespace CombatSolver.HotKernel;

internal sealed record HotTeamMemberRoot(ulong NetId, HotRootBundle Combat,
    IReadOnlyList<byte> AllySlots, bool ReadyToEndTurn);

// A participant owns a complete hot player state, including their private generation RNG.
// Slots in the shared enemy roster have the same order in every participant's import.
internal sealed class HotTeamRoot(int localIndex, HotTeamMemberRoot[] members, ulong[] extraTurnPlayers,
    IReadOnlyDictionary<(int Seat, uint Enemy), byte[]> impaledTails, decimal enemyBlockMultiplier)
{
    internal IReadOnlyDictionary<(int Seat, uint Enemy), byte[]> ImpaledTails { get; } = impaledTails;
    public int LocalIndex { get; } = localIndex;
    public decimal EnemyBlockMultiplier { get; } = enemyBlockMultiplier;
    public IReadOnlyList<HotTeamMemberRoot> Members { get; } = Array.AsReadOnly(members);
    public IReadOnlyList<ulong> ExtraTurnPlayers { get; } = Array.AsReadOnly(extraTurnPlayers);

    public HotTeamBranch Fork(MultiplayerTurnSetup? pending = null) => new(this, pending);
}

internal sealed partial class HotTeamBranch
{
    private readonly CombatHotState[] _states;
    private readonly HotColdSidecar?[] _cold;
    private IReadOnlyDictionary<(int Seat, uint Enemy), byte[]> _impaledTails;
    internal IReadOnlyDictionary<(int Seat, uint Enemy), byte[]> ImpaledTails => _impaledTails;
    private readonly bool[] _ready;
    private readonly bool[] _extra;
    public int EnemyCycles { get; private set; }
    public int? ChoiceOwner { get; private set; }
    public HotTeamRoot Root { get; }
    public long TotalDamage { get; private set; }
    public long LocalDamage { get; private set; }
    public long UnattributedDamage { get; private set; }

    private MultiplayerTurnSetup? _pendingStart;
    internal bool Ready(int seat) => _ready[seat];
    internal bool Extra(int seat) => _extra[seat];

    internal HotTeamBranch(HotTeamRoot root, MultiplayerTurnSetup? pending = null)
    {
        Root = root;
        _impaledTails = root.ImpaledTails;
        _pendingStart = pending;
        _states = root.Members.Select(member => member.Combat.RootState).ToArray();
        _ready = root.Members.Select(member => member.ReadyToEndTurn).ToArray();
        _extra = root.Members.Select(member => root.ExtraTurnPlayers.Contains(member.NetId)).ToArray();
        _cold = root.Members.Select(member => member.Combat.RootCold).ToArray();
    }

    private HotTeamBranch(HotTeamBranch parent)
    {
        Root = parent.Root;
        _impaledTails = parent._impaledTails;
        _pendingStart = parent._pendingStart;
        TotalDamage = parent.TotalDamage;
        LocalDamage = parent.LocalDamage;
        UnattributedDamage = parent.UnattributedDamage;
        _states = (CombatHotState[])parent._states.Clone();
        _ready = (bool[])parent._ready.Clone();
        _extra = (bool[])parent._extra.Clone();
        EnemyCycles = parent.EnemyCycles;
        ChoiceOwner = parent.ChoiceOwner;
        _cold = (HotColdSidecar?[])parent._cold.Clone();
    }

    public HotTeamBranch Fork() => new(this);
    public ref CombatHotState State(int member) => ref _states[member];
    public ref HotColdSidecar? Cold(int member) => ref _cold[member];

    public HotHash128 ComputeHash()
    {
        var hash = HotHash128Accumulator.Create();
        hash.MixUInt64((ulong)Root.LocalIndex);
        hash.MixUInt64((ulong)_states.Length);
        hash.MixUInt64((ulong)(_pendingStart?.RelicIndex + 1 ?? 0));

        Span<byte> buffer = stackalloc byte[HotLimits.MaxPackedStateBytes];
        for (int i = 0; i < _states.Length; i++)
        {
            hash.MixUInt64(Root.Members[i].NetId);
            hash.MixUInt64(_ready[i] ? 1UL : 0UL);
            hash.MixUInt64(_extra[i] ? 1UL : 0UL);
            var state = _states[i];
            var cold = _cold[i];
            int length = HotStatePacker.Pack(ref state, ref cold, buffer);
            HotHash128 key = HotHash.ComputeHash(buffer[..length], cold);
            hash.MixUInt64(key.Lo);
            hash.MixUInt64(key.Hi);
        }
        foreach (var entry in _impaledTails.OrderBy(e => e.Key.Seat).ThenBy(e => e.Key.Enemy))
        {
            hash.MixUInt64((ulong)entry.Key.Seat);
            hash.MixUInt64(entry.Key.Enemy);
            hash.MixUInt64((ulong)entry.Value.Length);
            foreach (byte index in entry.Value) hash.MixUInt64(index);
        }
        return hash.Finish();
    }
}
