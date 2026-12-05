using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using DfoServer.Game.Accounts;
using DfoServer.Game.Characters;
using DfoServer.Game.Joust;
using Microsoft.Data.Sqlite;

namespace DfoServer.Persistence;

internal sealed partial class CharacterRepository
{
    static JoustCharacterState ReadJoust(SqliteConnection db, ushort id, SqliteTransaction? tx)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            SELECT round,knight,amount,source_item_id,pending,last_bet_unix,winner,payout,settled_unix,knight_amounts
            FROM character_joust WHERE character_id=$id
            """;
        query.Parameters.AddWithValue("$id", id);
        using var row = query.ExecuteReader();
        if (!row.Read()) return JoustCharacterState.Empty;
        var state = new JoustCharacterState(
            checked((ushort)row.GetInt64(0)),
            checked((byte)row.GetInt64(1)),
            checked((uint)row.GetInt64(2)),
            row.GetInt32(3),
            row.GetInt64(4) != 0,
            row.GetInt64(5),
            checked((byte)row.GetInt64(6)),
            checked((uint)row.GetInt64(7)),
            row.GetInt64(8),
            DeserializeKnightAmounts(row.IsDBNull(9) ? null : row.GetString(9)));
        return state;
    }

    static void WriteJoust(SqliteConnection db, SqliteTransaction tx, string account, ushort id, JoustCharacterState value)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            INSERT INTO character_joust(character_id,account,round,knight,amount,source_item_id,pending,last_bet_unix,winner,payout,settled_unix,knight_amounts)
            VALUES($id,$account,$round,$knight,$amount,$source,$pending,$lastBet,$winner,$payout,$settled,$amounts)
            ON CONFLICT(character_id) DO UPDATE SET round=$round,knight=$knight,amount=$amount,source_item_id=$source,pending=$pending,
              last_bet_unix=$lastBet,winner=$winner,payout=$payout,settled_unix=$settled,knight_amounts=$amounts WHERE account=$account
            """;
        query.Parameters.AddWithValue("$id", id);
        query.Parameters.AddWithValue("$account", account);
        query.Parameters.AddWithValue("$round", (long)value.Round);
        query.Parameters.AddWithValue("$knight", (long)value.Knight);
        query.Parameters.AddWithValue("$amount", (long)value.Amount);
        query.Parameters.AddWithValue("$source", value.SourceItemId);
        query.Parameters.AddWithValue("$pending", value.Pending ? 1L : 0L);
        query.Parameters.AddWithValue("$lastBet", value.LastBetUnix);
        query.Parameters.AddWithValue("$winner", (long)value.Winner);
        query.Parameters.AddWithValue("$payout", (long)value.Payout);
        query.Parameters.AddWithValue("$settled", value.SettledUnix);
        query.Parameters.AddWithValue("$amounts", SerializeKnightAmounts(value.KnightAmounts));
        if (query.ExecuteNonQuery() != 1) throw new InvalidOperationException("马战记录不属于当前角色账号");
    }

    static string SerializeKnightAmounts(ImmutableDictionary<byte, uint> amounts) =>
        JsonSerializer.Serialize(amounts.ToDictionary(pair => pair.Key.ToString(CultureInfo.InvariantCulture), pair => pair.Value));

    static ImmutableDictionary<byte, uint> DeserializeKnightAmounts(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return ImmutableDictionary<byte, uint>.Empty;
        var parsed = JsonSerializer.Deserialize<Dictionary<string, uint>>(json) ?? [];
        return parsed.ToImmutableDictionary(
            pair => byte.Parse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture),
            pair => pair.Value);
    }

    public Character CommitJoustBet(AccountOwners.Lease owner, Character expected, JoustCharacterState state, DateTimeOffset now) =>
        CommitJoust(owner, expected, state, "CommitJoustBet");

    // 结算：冠军由调用方按确定性赛程给出；奖池快照首个结算者聚合落库，后续结算者沿用同一快照。
    public Character CommitJoustSettlement(AccountOwners.Lease owner, Character expected, byte champion, DateTimeOffset now) =>
        owner.Execute(() =>
    {
        using var db = database.Open();
        using var write = db.BeginWrite("CharacterRepository.CommitJoustSettlement", deferred: true);
        using var tx = write.Transaction;
        var current = Require(db, tx, owner.Account, expected.Name);
        if (!JoustCharacterState.Same(current.Joust, expected.Joust) || current.Revision != expected.Revision)
            throw new InvalidOperationException("马战角色快照已变化");
        ushort round = current.Joust.Round;
        uint winnerSupport, totalPool;
        if (ReadJoustRoundRow(db, tx, round) is { } row)
        {
            winnerSupport = row.WinnerSupport;
            totalPool = row.TotalPool;
        }
        else
        {
            winnerSupport = AggregateKnightSupport(db, tx, round, champion);
            totalPool = AggregateTotalPool(db, tx, round);
            double multiplier = winnerSupport > 0 ? Math.Min(999d, (double)totalPool / winnerSupport) : 0d;
            WriteJoustRound(db, tx, round, champion, multiplier, winnerSupport, totalPool, now.ToUnixTimeSeconds());
        }
        // 官方倍率随动：本角色按自己投在该冠军身上的份额比例分得奖池（上限 999 倍）。
        uint payout = JoustLogic.Payout(current.Joust.SupportFor(champion), totalPool, winnerSupport, singleAccountOdds: false);
        var settled = current.Joust.MarkSettled(champion, payout, now.ToUnixTimeSeconds());
        WriteJoust(db, tx, owner.Account, current.Id, settled);
        var committed = Require(db, tx, owner.Account, expected.Name);
        tx.Commit();
        return committed;
    });

    Character CommitJoust(AccountOwners.Lease owner, Character expected, JoustCharacterState state, string source) => owner.Execute(() =>
    {
        using var db = database.Open();
        using var write = db.BeginWrite("CharacterRepository." + source, deferred: true);
        using var tx = write.Transaction;
        var current = Require(db, tx, owner.Account, expected.Name);
        if (!JoustCharacterState.Same(current.Joust, expected.Joust) || current.Revision != expected.Revision)
            throw new InvalidOperationException("马战角色快照已变化");
        WriteJoust(db, tx, owner.Account, expected.Id, state);
        var committed = Require(db, tx, owner.Account, expected.Name);
        tx.Commit();
        return committed;
    });

    readonly record struct JoustRoundRow(uint WinnerSupport, uint TotalPool);

    static JoustRoundRow? ReadJoustRoundRow(SqliteConnection db, SqliteTransaction tx, ushort round)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT winner_support,total_pool FROM joust_rounds WHERE round=$round";
        query.Parameters.AddWithValue("$round", (long)round);
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new(checked((uint)row.GetInt64(0)), checked((uint)row.GetInt64(1)));
    }

    static uint AggregateKnightSupport(SqliteConnection db, SqliteTransaction tx, ushort round, byte champion)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            SELECT COALESCE((SELECT SUM(je.value) FROM character_joust c, json_each(c.knight_amounts) je
              WHERE c.round=$round AND c.pending=1 AND je.key=$champion), 0)
            """;
        query.Parameters.AddWithValue("$round", (long)round);
        query.Parameters.AddWithValue("$champion", champion.ToString(CultureInfo.InvariantCulture));
        return checked((uint)(long)query.ExecuteScalar()!);
    }

    static uint AggregateTotalPool(SqliteConnection db, SqliteTransaction tx, ushort round)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = "SELECT COALESCE(SUM(amount),0) FROM character_joust WHERE round=$round AND pending=1";
        query.Parameters.AddWithValue("$round", (long)round);
        return checked((uint)(long)query.ExecuteScalar()!);
    }

    // 每期冠军幂等落库：多个角色在同回合结算时只有首个写入生效（奖池快照与倍率一并冻结）。
    static void WriteJoustRound(SqliteConnection db, SqliteTransaction tx, ushort round, byte champion, double multiplier,
        uint winnerSupport, uint totalPool, long settledUnix)
    {
        using var query = db.CreateCommand();
        query.Transaction = tx;
        query.CommandText = """
            INSERT INTO joust_rounds(round,champion,multiplier,settled_unix,winner_support,total_pool)
            VALUES($round,$champion,$multiplier,$settled,$support,$pool)
            ON CONFLICT(round) DO NOTHING
            """;
        query.Parameters.AddWithValue("$round", (long)round);
        query.Parameters.AddWithValue("$champion", (long)champion);
        query.Parameters.AddWithValue("$multiplier", multiplier);
        query.Parameters.AddWithValue("$settled", settledUnix);
        query.Parameters.AddWithValue("$support", (long)winnerSupport);
        query.Parameters.AddWithValue("$pool", (long)totalPool);
        query.ExecuteNonQuery();
    }

    public IReadOnlyList<(ushort Round, byte Champion, float Multiplier)> ReadJoustRounds(AccountOwners.Lease owner, int limit) =>
        owner.Execute<IReadOnlyList<(ushort Round, byte Champion, float Multiplier)>>(() =>
    {
        using var db = database.Open();
        using var query = db.CreateCommand();
        query.CommandText = "SELECT round,champion,multiplier FROM joust_rounds ORDER BY round DESC LIMIT $limit";
        query.Parameters.AddWithValue("$limit", Math.Clamp(limit, 0, 500));
        using var row = query.ExecuteReader();
        var rounds = new List<(ushort Round, byte Champion, float Multiplier)>();
        while (row.Read())
            rounds.Add((checked((ushort)row.GetInt64(0)), checked((byte)row.GetInt64(1)), (float)row.GetDouble(2)));
        return rounds;
    });
}
