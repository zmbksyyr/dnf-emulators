#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Achievements(SqliteConnectionFactory database, ICharacterStore characters, Cn115Inventory inventory)
{
    private static readonly Dictionary<int, (int Id, int Category, int Group, int Threshold, int Points)> Catalog =
        Cn115Achievement115Data.Entries.ToDictionary(x => x.Id);

    // CN reputation.cos. The signed sentinel clears a previously selected nameplate.
    public static bool ValidReputation(int value) =>
        value is -1 or (>= 2 and <= 8) or 10 or 11 or (>= 13 and <= 15) or 23 or 24 or (>= 27 and <= 70);

    public int Reputation(long account)
    {
        using var db = database.Open();
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("$a", account);
        return Reputation(cmd);
    }

    private static int Reputation(SqliteCommand cmd)
    {
        cmd.CommandText = "SELECT reputation FROM account_achievement_settings WHERE account_id=$a";
        return cmd.ExecuteScalar() is long r && r is >= -1 and <= 70 && ValidReputation((int)r) ? (int)r : -1;
    }

    // Select, claim and save all read one consistent view. Claim points come only from the server catalog.
    public byte[]? Snapshot(long account, long character, int kind = 0, int id = 0, int? reputation = null)
    {
        if (kind is < 0 or > 2 || (kind == 2 && !Catalog.ContainsKey(id)) ||
            (reputation.HasValue && !ValidReputation(reputation.Value))) return null;
        if (kind == 1)
        {
            if (id is >= 1 and <= 5) id *= 100;
            if (id is not (100 or 200 or 300 or 400 or 500)) return null;
        }
        using var db = database.Open();
        using var tx = db.BeginTransaction(deferred: false);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$ch", character);
        cmd.CommandText = "SELECT 1 FROM character WHERE account_id=$a AND character_id=$ch";
        if (cmd.ExecuteScalar() == null) return null;

        // cleartype.cos 101003..101018,101035,101037. Target object 20 means job zero.
        cmd.CommandText = """
            INSERT INTO account_achievement_progress(account_id,achievement_id,progress,maximum)
            SELECT $a,CASE job WHEN 16 THEN 1101035 WHEN 17 THEN 1101037 ELSE 1101003+job END,MAX(level),115
            FROM character WHERE account_id=$a AND job BETWEEN 0 AND 17 GROUP BY job
            ON CONFLICT(account_id,achievement_id) DO UPDATE SET
                progress=MAX(progress,excluded.progress),maximum=MAX(maximum,excluded.maximum)
                WHERE progress<excluded.progress OR maximum<excluded.maximum
            """;
        cmd.ExecuteNonQuery();
        if (reputation is int rep)
        {
            cmd.Parameters.AddWithValue("$r", rep);
            cmd.CommandText = """
                INSERT INTO account_achievement_settings(account_id,reputation) VALUES($a,$r)
                ON CONFLICT(account_id) DO UPDATE SET reputation=excluded.reputation
                """;
            cmd.ExecuteNonQuery();
        }

        Dictionary<int, int> progress = [];
        cmd.CommandText = "SELECT achievement_id,MIN(MAX(progress,0),2147483647) FROM account_achievement_progress WHERE account_id=$a";
        using (var rows = cmd.ExecuteReader())
            while (rows.Read()) progress[rows.GetInt32(0)] = rows.GetInt32(1);
        if (kind != 0)
        {
            cmd.CommandText = """
                INSERT INTO account_achievement_claims(account_id,kind,object_id,points,category,character_id,claimed_at)
                SELECT $a,2,$id,$points,$cat,$ch,unixepoch() FROM account_achievement_progress
                WHERE account_id=$a AND achievement_id=$id AND progress>=$goal
                ON CONFLICT(account_id,kind,object_id) DO NOTHING
                """;
            var ach = cmd.Parameters.Add("$id", SqliteType.Integer);
            var points = cmd.Parameters.Add("$points", SqliteType.Integer);
            var cat = cmd.Parameters.Add("$cat", SqliteType.Integer);
            var goal = cmd.Parameters.Add("$goal", SqliteType.Integer);
            foreach (var def in Catalog.Values)
            {
                if ((kind == 1 ? def.Category : def.Id) != id || def.Threshold < 1 ||
                    progress.GetValueOrDefault(def.Id) < def.Threshold) continue;
                ach.Value = def.Id;
                points.Value = def.Points;
                cat.Value = def.Category;
                goal.Value = def.Threshold;
                cmd.ExecuteNonQuery();
            }
        }
        HashSet<int> done = [];
        Dictionary<int, int> totals = [];
        cmd.CommandText = "SELECT object_id,points FROM account_achievement_claims WHERE account_id=$a AND kind=2";
        using (var rows = cmd.ExecuteReader())
            while (rows.Read())
            {
                if (!Catalog.TryGetValue(rows.GetInt32(0), out var def) || !done.Add(def.Id)) continue;
                totals[def.Category] = totals.GetValueOrDefault(def.Category) + Math.Clamp(rows.GetInt32(1), 0, def.Points);
            }
        int total = totals.Values.Sum();
        List<(int, int, int)> categories = [(1, 0, total)];
        for (int cat = 100; cat <= 500; cat += 100) categories.Add((cat, 0, totals.GetValueOrDefault(cat)));
        var entries = Catalog.Values.OrderBy(x => x.Id).Select(x => (x.Id, done.Contains(x.Id) ? 2 : 1,
            Math.Max(progress.GetValueOrDefault(x.Id), done.Contains(x.Id) ? x.Threshold : 0), 0, 0)).ToList();
        var notice = BuildNotice(categories, entries, total, Reputation(cmd), done.Count * 100f / Catalog.Count);
        tx.Commit();
        return notice;
    }

    public async Task LoginAsync(GameConnectionState c, CharacterRecord player, CancellationToken ct)
    {
        var owner = c.Session.ReadIdentity();
        if (owner.Account != player.AccountId || owner.Character != player.Id || !c.Session.Owns(owner) ||
            c.AchievementOwner == owner || c.Cn115KeyMaterial is not { Length: 334 }) return;
        if (Snapshot(player.AccountId, player.Id) is { } notice && c.Session.Owns(owner))
        {
            await Cn115ExplorerClub.SendAsync(c, 0, 2168, notice, ct);
            if (c.Session.Owns(owner)) c.AchievementOwner = owner;
        }
    }

    public sealed class Request(ushort op, Cn115Achievements service) : IGameMessageHandler
    {
        public byte Category => 1;
        public ushort OpCode => op;
        public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct) =>
            service.HandleAsync(c, op, frame, ct);
    }

    private async Task HandleAsync(GameConnectionState c, ushort op, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var owner = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || owner.Account is not long account ||
            owner.Character is not long id || !c.Session.Owns(owner) || c.Cn115KeyMaterial is not { Length: 334 } ||
            frame.Length != (op == 1983 ? 29 : 17)) return;
        byte[] body = Cn115TitleBookWire.OpenBody(c, op, frame.Span);
        int value = BinaryPrimitives.ReadInt32LittleEndian(body);
        if (op == 1983 && (value is not (1 or 2) || body.AsSpan(8).IndexOfAnyExcept((byte)0) >= 0)) return;
        var notice = op == 1983 ? Snapshot(account, id, value, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4)))
            : Snapshot(account, id, reputation: value);
        if (notice == null || !c.Session.Owns(owner)) return;
        await Cn115ExplorerClub.SendAsync(c, 0, 2168, notice, ct);
        if (op != 1984 || !c.Session.Owns(owner)) return; // 1983 has no ACK in CN115.
        await Cn115ExplorerClub.SendAsync(c, 0, 1984, body, ct);
        if (c.Session.Owns(owner) && c.QuestAdventure == null && !c.QuestDungeonMenu &&
            (!c.SceneEntrySent || c.TutorialReturnSent) && characters.Find(account, id) is { } player)
            await c.Sink.SendAsync(inventory.BuildAppearance(c, player), "CN115 reputation appearance", ct);
    }

    public const int CategoryRowBytes = 12;
    public const int AchievementRowBytes = 20;
    public const int NoticeTailBytes = 10; // u32 + u16 + f32

    private static byte[] BuildNotice(
        IReadOnlyList<(int Id, int X, int Y)> categories,
        IReadOnlyList<(int Id, int Stage, int Progress, int D, int E)> entries,
        int tail1,
        int tail2,
        float tail3)
    {
        int size = 4 + categories.Count * CategoryRowBytes
                   + 4 + entries.Count * AchievementRowBytes
                   + NoticeTailBytes;
        byte[] buf = new byte[size];
        int c = 0;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), categories.Count);
        c += 4;
        foreach ((int id, int x, int y) in categories)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), id);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 4), x);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 8), y);
            c += CategoryRowBytes;
        }
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), entries.Count);
        c += 4;
        foreach ((int id, int stage, int progress, int d, int e) in entries)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), id);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 4), stage);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 8), progress);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 12), d);
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c + 16), e);
            c += AchievementRowBytes;
        }
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), tail1);
        c += 4;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(c), unchecked((ushort)tail2));
        c += 2;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(c), BitConverter.SingleToInt32Bits(tail3));
        c += 4;
        if (c != size)
        {
            throw new InvalidOperationException("notice size mismatch");
        }
        return buf;
    }
}
