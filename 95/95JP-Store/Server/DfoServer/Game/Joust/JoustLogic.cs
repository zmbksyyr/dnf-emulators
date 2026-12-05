using System.Collections.Immutable;
using DfoServer.GameWorld.Joust;

namespace DfoServer.Game.Joust;

internal enum JoustBetError
{
    None,
    Unavailable,
    LevelTooLow,
    InvalidRequest,
    KnightUnavailable,
    RoundLimit,
    SettlementRequired,
    SourceInvalid,
    SourceInsufficient
}

internal readonly record struct JoustOpening(ushort Round, uint TotalSupport, ImmutableArray<JoustOpeningRider> Riders);

internal readonly record struct JoustOpeningRider(byte Id, byte AttackType, float Multiplier, ushort Wins, ushort Losses, byte Status, uint Support);

internal readonly record struct JoustMatch(byte Winner, byte WinnerAction, byte Loser, byte LoserAction);

internal readonly record struct JoustTournament(ushort Round, JoustMatch[] Matches)
{
    public byte Champion => Matches[6].Winner;
}

internal static class JoustLogic
{
    public const uint SingleAccountMultiplier = 3;
    public const byte OpeningKnightCount = 8;
    public const float MaximumMultiplier = 999;

    static readonly byte[] RegularKnightIds = [1, 0, 2, 3, 4, 5, 7];
    static readonly byte[] MysteryKnightIds = [6, 8, 9, 10, 11];

    public static ImmutableArray<JoustRider> SelectOpeningRiders(JoustCatalog catalog, ushort round)
    {
        var byId = catalog.Riders.ToDictionary(rider => rider.Id);
        var selected = ImmutableArray.CreateBuilder<JoustRider>(OpeningKnightCount);
        foreach (byte id in RegularKnightIds) selected.Add(byId[id]);
        byte mystery = MysteryKnightIds[(uint)(round * 1103515245u + 12345u) % (uint)MysteryKnightIds.Length];
        selected.Add(byId[mystery]);
        return selected.MoveToImmutable();
    }

    public static JoustOpening Opening(JoustCatalog catalog, ushort round, IEnumerable<JoustCharacterState> ledgers)
    {
        var riders = SelectOpeningRiders(catalog, round);
        var support = new uint[OpeningKnightCount];
        uint total = 0;
        foreach (var ledger in ledgers)
        {
            if (!ledger.ActiveRound(round)) continue;
            for (int index = 0; index < riders.Length; index++)
            {
                uint amount = ledger.SupportFor(riders[index].Id);
                if (amount == 0) continue;
                support[index] = checked(support[index] + amount);
                total = checked(total + amount);
            }
        }
        var openingRiders = ImmutableArray.CreateBuilder<JoustOpeningRider>(OpeningKnightCount);
        for (int index = 0; index < riders.Length; index++)
        {
            float multiplier = 1f;
            if (support[index] > 0) multiplier = Math.Min(MaximumMultiplier, total / (float)support[index]);
            byte status = index == OpeningKnightCount - 1 ? (byte)1 : (byte)0;
            openingRiders.Add(new(riders[index].Id, riders[index].AttackType, multiplier, 0, 0, status, support[index]));
        }
        return new JoustOpening(round, total, openingRiders.MoveToImmutable());
    }

    public static JoustBetError CanBet(JoustCatalog catalog, JoustCharacterState state, byte level,
        ushort round, byte knight, uint amount, int sourceItemId)
    {
        if (amount == 0 || amount > catalog.Config.MaxBetting) return JoustBetError.InvalidRequest;
        if (level < catalog.Config.MinLevel) return JoustBetError.LevelTooLow;
        if (state.Pending && state.Round != round) return JoustBetError.SettlementRequired;
        if (SelectOpeningRiders(catalog, round).All(rider => rider.Id != knight)) return JoustBetError.KnightUnavailable;
        if (sourceItemId != JoustCatalog.KnightCoinId && sourceItemId != JoustCatalog.SimpleKnightCoinId)
            return JoustBetError.SourceInvalid;
        if (state.ActiveRound(round))
        {
            if (state.SourceItemId != 0 && state.SourceItemId != sourceItemId) return JoustBetError.SourceInvalid;
            if (state.Amount > catalog.Config.MaxBetting - amount) return JoustBetError.RoundLimit;
        }
        return JoustBetError.None;
    }

    public static JoustTournament Tournament(JoustCatalog catalog, ushort round)
    {
        var riders = SelectOpeningRiders(catalog, round);
        var participants = riders.Select(rider => rider.Id).ToArray();
        var matches = new JoustMatch[7];
        int matchIndex = 0;
        var next = new byte[4];
        for (int index = 0; index < participants.Length; index += 2)
        {
            matches[matchIndex] = SimulateMatch(catalog, round, matchIndex, participants[index], participants[index + 1]);
            next[matchIndex] = matches[matchIndex].Winner;
            matchIndex++;
        }
        var semi = new byte[2];
        for (int index = 0; index < next.Length; index += 2)
        {
            matches[matchIndex] = SimulateMatch(catalog, round, matchIndex, next[index], next[index + 1]);
            semi[matchIndex - 4] = matches[matchIndex].Winner;
            matchIndex++;
        }
        matches[matchIndex] = SimulateMatch(catalog, round, matchIndex, semi[0], semi[1]);
        return new JoustTournament(round, matches);
    }

    static JoustMatch SimulateMatch(JoustCatalog catalog, ushort round, int index, byte leftId, byte rightId)
    {
        var left = catalog.Rider(leftId) ?? throw new InvalidDataException("joust rider missing");
        var right = catalog.Rider(rightId) ?? throw new InvalidDataException("joust rider missing");
        byte winner = leftId, loser = rightId;
        if (MatchCoin(round, index, leftId, rightId)) { winner = rightId; loser = leftId; }
        var winnerRider = winner == leftId ? left : right;
        var loserRider = loser == leftId ? left : right;
        byte winnerAction = BattleAction(winnerRider, loserRider.AttackType);
        byte loserAction = BattleAction(loserRider, winnerRider.AttackType);
        return new JoustMatch(winner, winnerAction, loser, loserAction);
    }

    static bool MatchCoin(ushort round, int index, byte left, byte right)
    {
        ulong value = (ulong)round << 40 ^ (ulong)(uint)(index + 1) << 32 ^ (ulong)left << 8 ^ right;
        value ^= 0x6A6F7573745F7631; // "joust_v1"
        ulong mixed = value + 0x9E3779B97F4A7C15;
        mixed = (mixed ^ (mixed >> 30)) * 0xBF58476D1CE4E5B9;
        mixed = (mixed ^ (mixed >> 27)) * 0x94D049BB133111EB;
        mixed ^= mixed >> 31;
        return (mixed & (1UL << 63)) != 0;
    }

    static byte BattleAction(JoustRider rider, byte opponentAttackType)
    {
        // PVF 骑士攻击类型实测覆盖 0/1/27/28；动作字节仅影响客户端招式动画，未知类型归入第 0 组，绝不因展示数据断开连接。
        if (rider.Win.Length != 28 || rider.Loss.Length != 28) return 0;
        return opponentAttackType switch
        {
            2 => 1,
            3 => 2,
            4 => 3,
            _ => 0
        };
    }

    public static uint Payout(uint winningAmount, uint poolTotal, uint winnerSupport, bool singleAccountOdds)
    {
        if (winningAmount == 0) return 0;
        if (singleAccountOdds) return checked(winningAmount * SingleAccountMultiplier);
        if (winnerSupport == 0) return winningAmount;
        double multiplier = Math.Min(999d, (double)poolTotal / winnerSupport);
        return checked((uint)Math.Floor(winningAmount * multiplier));
    }
}
