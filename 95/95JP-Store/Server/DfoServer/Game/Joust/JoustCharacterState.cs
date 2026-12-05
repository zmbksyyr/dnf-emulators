using System.Collections.Immutable;

namespace DfoServer.Game.Joust;

internal sealed record JoustCharacterState(
    ushort Round,
    byte Knight,
    uint Amount,
    int SourceItemId,
    bool Pending,
    long LastBetUnix,
    byte Winner,
    uint Payout,
    long SettledUnix,
    ImmutableDictionary<byte, uint> KnightAmounts)
{
    public static JoustCharacterState Empty { get; } = new(0, 0, 0, 0, false, 0, 0, 0, 0, ImmutableDictionary<byte, uint>.Empty);

    // ImmutableDictionary 按引用比较；快照守卫需要逐字段结构比较。
    public static bool Same(JoustCharacterState left, JoustCharacterState right) =>
        left.Round == right.Round && left.Knight == right.Knight && left.Amount == right.Amount &&
        left.SourceItemId == right.SourceItemId && left.Pending == right.Pending &&
        left.LastBetUnix == right.LastBetUnix && left.Winner == right.Winner && left.Payout == right.Payout &&
        left.SettledUnix == right.SettledUnix && left.KnightAmounts.Count == right.KnightAmounts.Count &&
        left.KnightAmounts.All(pair => right.KnightAmounts.GetValueOrDefault(pair.Key) == pair.Value);

    public bool ActiveRound(ushort round) => Round == round && Amount > 0;

    public uint SupportFor(byte knight) => KnightAmounts.GetValueOrDefault(knight);

    public JoustCharacterState CommitBet(ushort round, byte knight, uint amount, int sourceItemId, long unix)
    {
        uint total = checked(Amount + amount);
        var amounts = KnightAmounts.SetItem(knight, KnightAmounts.GetValueOrDefault(knight) + amount);
        return this with
        {
            Round = round,
            Knight = knight,
            Amount = total,
            SourceItemId = sourceItemId,
            Pending = true,
            LastBetUnix = unix,
            KnightAmounts = amounts
        };
    }

    public JoustCharacterState MarkSettled(byte winner, uint payout, long unix) =>
        this with { Pending = false, Winner = winner, Payout = payout, SettledUnix = unix };
}
