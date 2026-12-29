using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record TitleAchievementDefinition(int QuestId, int CheckCount, int? RewardItemId)
{
    internal TitleUseRule? UseRule { get; init; }
}

internal sealed record TitleUseRule(int MinLevel, int MaxLevel, int[] Items);

internal sealed record TitleUseAward(TitleUseRule Rule, int Item, int Category, int Slot,
    Cn115TitleWire110Store Book, Cn115Inventory Inventory, uint Quality);

public sealed class Cn115TitleAchievementCatalog
{
    public const int MinQuestId = 1;
    public const int MaxQuestId = 65534;
    public const int MaxCheckCount = 65535;

    private readonly IReadOnlyDictionary<int, TitleAchievementDefinition> entries;

    public int Count => entries.Count;

    public IReadOnlyList<int> QuestIds => entries.Keys.Order().ToArray();

    public IReadOnlySet<uint> UseItems { get; }

    public Cn115TitleAchievementCatalog(IReadOnlyDictionary<int, TitleAchievementDefinition> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        this.entries = entries;
        UseItems = entries.Values.Where(d => d.UseRule != null)
            .SelectMany(d => d.UseRule!.Items).Select(item => (uint)item).ToHashSet();
    }

    public bool TryGet(int questId, out TitleAchievementDefinition definition)
    {
        return entries.TryGetValue(questId, out definition!);
    }

    public static Cn115TitleAchievementCatalog LoadFromPvf(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var map = new Dictionary<int, TitleAchievementDefinition>();
        if (!source.Contains("list/quest.lst"))
        {
            return new Cn115TitleAchievementCatalog(map);
        }

        IReadOnlyList<PvfToken> listTokens = source.Read("list/quest.lst");
        for (int i = 0; i + 1 < listTokens.Count; i++)
        {
            if (!listTokens[i].IsInteger || listTokens[i + 1].Text is not string rawPath)
            {
                continue;
            }
            int questId = listTokens[i].Bits;
            i++;
            if (questId is < MinQuestId or > MaxQuestId)
            {
                continue;
            }
            string path = rawPath.ToLowerInvariant();
            if (!path.StartsWith("n_quest/title/", StringComparison.Ordinal) || !source.Contains(path))
            {
                continue;
            }

            IReadOnlyList<PvfToken> tokens;
            try
            {
                tokens = source.Read(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or PvfFormatException or InvalidDataException)
            {
                continue;
            }

            TitleAchievementDefinition? def = ParseTitleQuest(questId, tokens);
            if (def != null)
            {
                map[questId] = def;
            }
        }
        return new Cn115TitleAchievementCatalog(map);
    }

    public static TitleAchievementDefinition? ParseTitleQuest(int questId, IReadOnlyList<PvfToken> tokens)
    {
        if (questId is < MinQuestId or > MaxQuestId || tokens.Count == 0)
        {
            return null;
        }
        bool isTitleGrade = false;
        int checkCountTags = 0;
        int checkCount = 0;
        int? rewardItemId = null;
        for (int i = 0; i < tokens.Count; i++)
        {
            string? label = tokens[i].Label;
            if (label == null)
            {
                continue;
            }
            switch (label)
            {
                case "grade":
                    if (i + 1 < tokens.Count && tokens[i + 1].Label == "title")
                    {
                        isTitleGrade = true;
                    }
                    break;
                case "check count":
                    checkCountTags++;
                    if (i + 1 < tokens.Count && tokens[i + 1].IsInteger)
                    {
                        checkCount = tokens[i + 1].Bits;
                    }
                    break;
                case "reward type":
                    if (i + 1 < tokens.Count && tokens[i + 1].Label == "item")
                    {
                        for (int j = i + 2; j < tokens.Count; j++)
                        {
                            string? inner = tokens[j].Label;
                            if (inner == "reward int data")
                            {
                                if (j + 1 < tokens.Count && tokens[j + 1].IsInteger && tokens[j + 1].Bits > 0)
                                {
                                    rewardItemId = tokens[j + 1].Bits;
                                }
                                break;
                            }
                            if (inner != null)
                            {
                                break;
                            }
                        }
                    }
                    break;
            }
        }

        if (!isTitleGrade || checkCountTags != 1 || checkCount is < 1 or > MaxCheckCount)
        {
            return null;
        }
        return new TitleAchievementDefinition(questId, checkCount, rewardItemId)
        {
            UseRule = ParseUseRule(tokens, rewardItemId)
        };
    }

    // A single fixed reward, no selection/postal/extra conditions. [int data]
    // is an alternative count followed by (item, 1) pairs, not an item count to grant.
    private static TitleUseRule? ParseUseRule(IReadOnlyList<PvfToken> tokens, int? reward)
    {
        if (reward is not > 0 || !tokens.Any(t => t.Label == "use item")) return null;
        var labels = new Dictionary<string, int>();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Label is not string label) continue;
            if (label is not ("grade" or "title" or "check count" or "/check count" or "limit showing msg"
                or "level" or "type" or "use item" or "int data" or "/int data" or "reward type"
                or "item" or "reward int data" or "/reward int data" or "reward selection int data"
                or "/reward selection int data" or "condition message" or "condition data" or "/condition data")
                || !labels.TryAdd(label, i)) return null;
        }
        int[] Data(string tag) => labels.TryGetValue(tag, out int index)
            ? tokens.Skip(index + 1).TakeWhile(t => t.IsInteger).Select(t => t.Bits).ToArray() : [];
        bool Closed(string tag, int length) => labels.TryGetValue(tag, out int start)
            && labels.TryGetValue("/" + tag, out int end) && end == start + 1 + length;
        var levels = Data("level");
        var items = Data("int data");
        var rewards = Data("reward int data");
        if (!labels.TryGetValue("type", out int type) || labels["use item"] != type + 1
            || levels.Length != 2 || levels[0] < 1 || levels[0] > levels[1] || levels[1] > 10000
            || items.Length < 3 || items[0] is < 1 or > 50 || items.Length != 1 + items[0] * 2
            || !Closed("int data", items.Length) || !Closed("check count", 1)
            || rewards.Length != 2 || rewards[0] != reward || rewards[1] != 1 || !Closed("reward int data", 2)
            || !Closed("reward selection int data", 0)) return null;
        var unique = new HashSet<int>();
        for (int i = 1; i < items.Length; i += 2)
            if (items[i] <= 0 || items[i + 1] != 1 || !unique.Add(items[i])) return null;
        return new(levels[0], levels[1], unique.ToArray());
    }
}

public sealed class Cn115TitleAchievementStore
{
    public const uint MaxAnimationItemId = 4294967294u;

    private readonly SqliteConnectionFactory factory;
    private readonly object gate = new();
    private bool migrated;

    public Cn115TitleAchievementStore(SqliteConnectionFactory factory)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public void EnsureSchema()
    {
        lock (gate)
        {
            if (migrated)
            {
                return;
            }
            using SqliteConnection connection = factory.Open();
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = SqliteInventoryStore.TitleUseSchema + """
                CREATE TABLE IF NOT EXISTS character_title_achievement(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
                    remaining INTEGER NOT NULL CHECK(remaining BETWEEN 1 AND 65535),
                    PRIMARY KEY(character_id, quest_id)
                );
                CREATE TABLE IF NOT EXISTS character_title_achievement_completed(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    quest_id INTEGER NOT NULL CHECK(quest_id BETWEEN 1 AND 65534),
                    completed_at INTEGER NOT NULL,
                    PRIMARY KEY(character_id, quest_id)
                );
                CREATE TABLE IF NOT EXISTS character_title_progress_request(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    sequence INTEGER NOT NULL CHECK(sequence BETWEEN 0 AND 65535),
                    quest_id INTEGER NOT NULL, delta INTEGER NOT NULL, expires_at INTEGER NOT NULL,
                    PRIMARY KEY(character_id, sequence)
                );
                CREATE INDEX IF NOT EXISTS ix_title_progress_expiry ON character_title_progress_request(character_id, expires_at);
                CREATE TABLE IF NOT EXISTS character_title_animation(
                    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294)
                );
                """;
            cmd.ExecuteNonQuery();
            migrated = true;
        }
    }

    public (bool Applied, uint Remaining) Progress(long account, long character, int questId, uint delta, int targetCount, long now)
        => Progress(account, character, questId, delta, targetCount, now, null);

    internal (bool Applied, uint Remaining) Progress(long account, long character, int questId, uint delta, int targetCount, long now, ushort? sequence,
        TitleUseAward? award = null)
    {
        EnsureSchema();
        if (questId is < Cn115TitleAchievementCatalog.MinQuestId or > Cn115TitleAchievementCatalog.MaxQuestId
            || delta == 0
            || targetCount is < 1 or > Cn115TitleAchievementCatalog.MaxCheckCount)
        {
            return (false, 0);
        }

        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterExists(connection, transaction, account, character))
        {
            transaction.Rollback();
            return (false, 0);
        }

        using (SqliteCommand doneCmd = connection.CreateCommand())
        {
            doneCmd.Transaction = transaction;
            doneCmd.CommandText = "SELECT 1 FROM character_title_achievement_completed WHERE character_id=$c AND quest_id=$q";
            doneCmd.Parameters.AddWithValue("$c", character);
            doneCmd.Parameters.AddWithValue("$q", questId);
            if (doneCmd.ExecuteScalar() != null)
            {
                transaction.Commit();
                return (true, 0);
            }
        }

        long current = targetCount;
        using (SqliteCommand readCmd = connection.CreateCommand())
        {
            readCmd.Transaction = transaction;
            readCmd.CommandText = "SELECT remaining FROM character_title_achievement WHERE character_id=$c AND quest_id=$q";
            readCmd.Parameters.AddWithValue("$c", character);
            readCmd.Parameters.AddWithValue("$q", questId);
            object? scalar = readCmd.ExecuteScalar();
            if (scalar != null && scalar != DBNull.Value)
            {
                current = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            }
        }

        // C409 is only a refresh signal for verified item-use quests. Neither a
        // pre-upgrade client counter nor the packet delta proves a use.
        if (award != null)
        {
            using var evidence = connection.CreateCommand();
            evidence.Transaction = transaction;
            evidence.Parameters.AddWithValue("$c", character);
            evidence.Parameters.AddWithValue("$min", award.Rule.MinLevel);
            evidence.Parameters.AddWithValue("$max", award.Rule.MaxLevel);
            string[] keys = award.Rule.Items.Select((_, i) => "$item" + i).ToArray();
            for (int i = 0; i < keys.Length; i++) evidence.Parameters.AddWithValue(keys[i], award.Rule.Items[i]);
            evidence.CommandText = $"""
                SELECT COALESCE(SUM(uses),0) FROM character_title_use_count
                WHERE character_id=$c AND use_level BETWEEN $min AND $max AND item_id IN ({string.Join(",", keys)})
                """;
            current = targetCount;
            delta = (uint)Math.Min(current, (long)evidence.ExecuteScalar()!);
            if (delta == current)
            {
                byte[] state = award.Inventory.NewItemState((uint)award.Item, award.Quality);
                if (!award.Book.GrantAchievement(connection, transaction, character, questId, award.Item, award.Slot, state, now))
                    return (false, 0);
            }
        }
        // Match the economic wire retry window. Bind the sequence in the same
        // transaction as the delta, and never replay a stale remaining count.
        else if (sequence.HasValue)
        {
            using var receipt = connection.CreateCommand();
            receipt.Transaction = transaction;
            receipt.Parameters.AddWithValue("$c", character);
            receipt.Parameters.AddWithValue("$now", now);
            receipt.CommandText = "DELETE FROM character_title_progress_request WHERE character_id=$c AND expires_at<$now";
            receipt.ExecuteNonQuery();
            receipt.Parameters.AddWithValue("$seq", (int)sequence.Value);
            receipt.Parameters.AddWithValue("$q", questId);
            receipt.Parameters.AddWithValue("$d", (long)delta);
            receipt.CommandText = """
                INSERT INTO character_title_progress_request(character_id,sequence,quest_id,delta,expires_at)
                VALUES ($c,$seq,$q,$d,$now+900)
                ON CONFLICT(character_id,sequence) DO UPDATE SET
                    quest_id=excluded.quest_id,delta=excluded.delta,expires_at=excluded.expires_at
                WHERE quest_id<>excluded.quest_id OR delta<>excluded.delta
                """;
            if (receipt.ExecuteNonQuery() == 0)
            {
                transaction.Commit();
                return (true, (uint)current);
            }
        }
        long next = delta >= current ? 0 : current - delta;
        if (next == 0)
        {
            using (SqliteCommand delCmd = connection.CreateCommand())
            {
                delCmd.Transaction = transaction;
                delCmd.CommandText = "DELETE FROM character_title_achievement WHERE character_id=$c AND quest_id=$q";
                delCmd.Parameters.AddWithValue("$c", character);
                delCmd.Parameters.AddWithValue("$q", questId);
                delCmd.ExecuteNonQuery();
            }
            using SqliteCommand insDone = connection.CreateCommand();
            insDone.Transaction = transaction;
            insDone.CommandText = """
                INSERT INTO character_title_achievement_completed(character_id, quest_id, completed_at)
                VALUES($c, $q, $at)
                ON CONFLICT(character_id, quest_id) DO NOTHING
                """;
            insDone.Parameters.AddWithValue("$c", character);
            insDone.Parameters.AddWithValue("$q", questId);
            insDone.Parameters.AddWithValue("$at", now);
            insDone.ExecuteNonQuery();
        }
        else
        {
            using SqliteCommand upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO character_title_achievement(character_id, quest_id, remaining)
                VALUES($c, $q, $r)
                ON CONFLICT(character_id, quest_id) DO UPDATE SET remaining = excluded.remaining
                """;
            upsert.Parameters.AddWithValue("$c", character);
            upsert.Parameters.AddWithValue("$q", questId);
            upsert.Parameters.AddWithValue("$r", next);
            upsert.ExecuteNonQuery();
        }

        transaction.Commit();
        return (true, (uint)next);
    }

    public int CompleteAll(long account, long character, IReadOnlyCollection<int> questIds, long now)
    {
        EnsureSchema();
        if (questIds == null || questIds.Count == 0)
        {
            return 0;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterExists(connection, transaction, account, character))
        {
            transaction.Rollback();
            return 0;
        }
        int inserted = 0;
        using SqliteCommand delCmd = connection.CreateCommand();
        delCmd.Transaction = transaction;
        delCmd.CommandText = "DELETE FROM character_title_achievement WHERE character_id=$c AND quest_id=$q";
        delCmd.Parameters.AddWithValue("$c", character);
        delCmd.Parameters.AddWithValue("$q", 0);

        using SqliteCommand insCmd = connection.CreateCommand();
        insCmd.Transaction = transaction;
        insCmd.CommandText = """
            INSERT INTO character_title_achievement_completed(character_id, quest_id, completed_at)
            VALUES($c, $q, $at)
            ON CONFLICT(character_id, quest_id) DO NOTHING
            """;
        insCmd.Parameters.AddWithValue("$c", character);
        insCmd.Parameters.AddWithValue("$q", 0);
        insCmd.Parameters.AddWithValue("$at", now);

        foreach (int questId in questIds.Distinct())
        {
            if (questId is < Cn115TitleAchievementCatalog.MinQuestId or > Cn115TitleAchievementCatalog.MaxQuestId)
            {
                continue;
            }
            delCmd.Parameters["$q"].Value = questId;
            delCmd.ExecuteNonQuery();
            insCmd.Parameters["$q"].Value = questId;
            if (insCmd.ExecuteNonQuery() > 0)
            {
                inserted++;
            }
        }
        transaction.Commit();
        return inserted;
    }

    public List<(uint QuestId, uint Remaining)> ListForLogin(long character)
    {
        EnsureSchema();
        var list = new List<(uint QuestId, uint Remaining)>();
        if (character <= 0)
        {
            return list;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT quest_id, remaining FROM character_title_achievement WHERE character_id=$c
            UNION ALL
            SELECT quest_id, 0 AS remaining FROM character_title_achievement_completed WHERE character_id=$c
            ORDER BY quest_id ASC
            """;
        cmd.Parameters.AddWithValue("$c", character);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add((checked((uint)reader.GetInt64(0)), checked((uint)reader.GetInt64(1))));
        }
        return list;
    }

    public uint GetAnimation(long character)
    {
        EnsureSchema();
        if (character <= 0)
        {
            return 0;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_id FROM character_title_animation WHERE character_id=$c";
        cmd.Parameters.AddWithValue("$c", character);
        object? scalar = cmd.ExecuteScalar();
        return scalar == null || scalar == DBNull.Value ? 0u : checked((uint)Convert.ToInt64(scalar, CultureInfo.InvariantCulture));
    }

    public bool SetAnimation(long account, long character, uint itemId)
    {
        EnsureSchema();
        if (itemId > MaxAnimationItemId)
        {
            return false;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterExists(connection, transaction, account, character))
        {
            transaction.Rollback();
            return false;
        }
        if (itemId == 0)
        {
            using SqliteCommand del = connection.CreateCommand();
            del.Transaction = transaction;
            del.CommandText = "DELETE FROM character_title_animation WHERE character_id=$c";
            del.Parameters.AddWithValue("$c", character);
            del.ExecuteNonQuery();
        }
        else
        {
            using SqliteCommand upsert = connection.CreateCommand();
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO character_title_animation(character_id, item_id)
                VALUES($c, $i)
                ON CONFLICT(character_id) DO UPDATE SET item_id = excluded.item_id
                """;
            upsert.Parameters.AddWithValue("$c", character);
            upsert.Parameters.AddWithValue("$i", (long)itemId);
            upsert.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    private static bool CharacterExists(SqliteConnection connection, SqliteTransaction transaction, long account, long character)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
        cmd.Parameters.AddWithValue("$c", character);
        cmd.Parameters.AddWithValue("$a", account);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }
}

public static class Cn115TitleAchievementWire
{
    public const byte CategoryWire = 1;
    public const byte SyncCategory = 0;
    public const ushort ProgressOp = 409;
    public const ushort SyncOp = 345;
    public const ushort AnimationOp = 560;
    public const int EntryStride = 10;
    public const int TrailerBytes = 16;

    private sealed class LoginSyncMarker
    {
        public long CharacterId;
        public bool Synced;
    }

    private static readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> LoginSyncState = new();

    public static byte[] BuildProgressReply(uint questId, uint remaining)
    {
        // Live 1.1.0 S409 (16B): u8 status=1, u32 questId, u32 remaining, 7 zero bytes.
        byte[] body = new byte[16];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), questId);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5, 4), remaining);
        return body;
    }

    public static byte[] BuildSyncBody(IReadOnlyList<(uint QuestId, uint Remaining)> entries)
    {
        // Live 1.1.0 N345 (DNF.exe 0x4fe7300): u32 count + count * (u32 questId, u16 rem0, u16 rem1, u16 rem2)
        // + 16B trailing 4 x u32 array read via CStream::Read(buf, 16) right after the loop, aligned to 8B.
        int unpadded = 4 + entries.Count * EntryStride + TrailerBytes;
        int aligned = (unpadded + 7) & ~7;
        byte[] body = new byte[aligned];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), (uint)entries.Count);
        int cursor = 4;
        foreach (var (questId, remaining) in entries)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(cursor, 4), questId);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(cursor + 4, 4), remaining);
            cursor += EntryStride;
        }
        return body;
    }

    public static async Task TrySyncLoginAsync(
        GameConnectionState connection,
        Cn115TitleAchievementStore store,
        long characterId,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (characterId <= 0 || connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        LoginSyncMarker marker = LoginSyncState.GetOrCreateValue(connection);
        lock (marker)
        {
            if (marker.CharacterId == characterId && marker.Synced)
            {
                return;
            }
            marker.CharacterId = characterId;
            marker.Synced = true;
        }

        List<(uint QuestId, uint Remaining)> entries = store.ListForLogin(characterId);
        if (entries.Count == 0)
        {
            return;
        }
        await Cn115TitleBookWire.SendAsync(connection, SyncCategory, SyncOp, BuildSyncBody(entries), "TITLE-ACHIEVEMENT-LOGIN", log, ct).ConfigureAwait(false);
    }
}

public sealed class Cn115TitleAchievementHandler : IGameMessageHandler
{
    private readonly Cn115TitleAchievementStore store;
    private readonly Func<Cn115TitleAchievementCatalog?> catalogFactory;
    private readonly Cn115Inventory? inventory;
    private readonly Cn115TitleWire110Store? book;
    private readonly PvfTitleCollectionCatalog? collection;
    private readonly uint quality;
    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public byte Category => Cn115TitleAchievementWire.CategoryWire;
    public ushort OpCode => Cn115TitleAchievementWire.ProgressOp;

    public Cn115TitleAchievementHandler(
        Cn115TitleAchievementStore store,
        Func<Cn115TitleAchievementCatalog?> catalogFactory,
        ICharacterStore characters,
        IProtocolLog log,
        Cn115Inventory? inventory = null,
        Cn115TitleWire110Store? book = null,
        PvfTitleCollectionCatalog? collection = null,
        uint quality = 999999995u)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.catalogFactory = catalogFactory ?? throw new ArgumentNullException(nameof(catalogFactory));
        this.inventory = inventory;
        this.book = book;
        this.collection = collection;
        this.quality = quality;
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var owner = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(owner) || owner.Account is not long accountId || owner.Character is not long characterId
            || characters.Find(accountId, characterId) is not { } character)
        {
            return;
        }
        byte[] body;
        try
        {
            body = Cn115TitleBookWire.OpenBody(connection, OpCode, frame.Span);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"C409 decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        if (body.Length < 8)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"C409 body={body.Length}B < 8B", connection.ConnectionId);
            return;
        }
        uint questId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
        uint delta = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4, 4));
        if (questId is < Cn115TitleAchievementCatalog.MinQuestId or > Cn115TitleAchievementCatalog.MaxQuestId || delta == 0)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"C409 rejected quest={questId} delta={delta}", connection.ConnectionId);
            return;
        }
        Cn115TitleAchievementCatalog? catalog = catalogFactory();
        if (catalog == null || !catalog.TryGet((int)questId, out TitleAchievementDefinition definition))
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ACHIEVEMENT", $"C409 unknown title quest={questId}", connection.ConnectionId);
            return;
        }

        TitleUseAward? award = null;
        if (definition.UseRule is { } rule && definition.RewardItemId is int item)
        {
            if (character.Level < rule.MinLevel || character.Level > rule.MaxLevel || book == null ||
                inventory == null || collection == null || inventory.Rule((uint)item)?.Type != PvfTitleCatalogCn115.TitleTypeToken ||
                !collection.TryGet((uint)item, out int category, out int index) ||
                !collection.Entries.Any(e => e.GroupId == questId && e.ItemId == item && e.Category == category && e.Index == index))
                return;
            int slot = Cn115TitleWire110Store.BookSlot(category, index);
            if (slot < 0) return;
            book.EnsureSchema();
            award = new(rule, item, category, slot, book, inventory, quality);
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!connection.Session.Owns(owner)) return;
        var (applied, remaining) = store.Progress(accountId, characterId, (int)questId, delta, definition.CheckCount, now,
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]), award);
        if (!applied || !connection.Session.Owns(owner))
        {
            return;
        }
        await Cn115TitleBookWire.SendAsync(
            connection,
            Cn115TitleAchievementWire.CategoryWire,
            Cn115TitleAchievementWire.ProgressOp,
            Cn115TitleAchievementWire.BuildProgressReply(questId, remaining),
            "TITLE-ACHIEVEMENT-REPLY",
            log,
            ct).ConfigureAwait(false);
        if (award != null && remaining == 0 && connection.Session.Owns(owner))
            await Cn115TitleBookWire.RefreshCategoryAsync(connection, award.Book, characterId, award.Category, log, ct).ConfigureAwait(false);
    }
}

public sealed class Cn115TitleAnimationHandler : IGameMessageHandler
{
    private readonly Cn115TitleAchievementStore store;
    private readonly ICharacterStore characters;
    private readonly ITitleCatalogCn115? titleCatalog;
    private readonly IProtocolLog log;

    public byte Category => Cn115TitleAchievementWire.CategoryWire;
    public ushort OpCode => Cn115TitleAchievementWire.AnimationOp;

    public Cn115TitleAnimationHandler(
        Cn115TitleAchievementStore store,
        ICharacterStore characters,
        IProtocolLog log,
        ITitleCatalogCn115? titleCatalog = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        this.titleCatalog = titleCatalog;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId
            || connection.Session.SelectedCharacterId is not long characterId
            || characters.Find(accountId, characterId) == null)
        {
            return;
        }
        byte[] body;
        try
        {
            body = Cn115TitleBookWire.OpenBody(connection, OpCode, frame.Span);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ANIM", $"C560 decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        if (body.Length < 4)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ANIM", $"C560 body={body.Length}B < 4B", connection.ConnectionId);
            return;
        }
        uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4));
        if (itemId > Cn115TitleAchievementStore.MaxAnimationItemId)
        {
            log.Write(ProtocolLogLevel.Warn, "TITLE-ANIM", $"C560 rejected itemId={itemId}", connection.ConnectionId);
            return;
        }
        if (itemId > 0 && titleCatalog != null)
        {
            if (!titleCatalog.Available || titleCatalog.Find((int)itemId) == null)
            {
                log.Write(ProtocolLogLevel.Warn, "TITLE-ANIM", $"C560 rejected non-title itemId={itemId}", connection.ConnectionId);
                return;
            }
        }
        if (!store.SetAnimation(accountId, characterId, itemId))
        {
            return;
        }
        await Cn115TitleBookWire.SendAsync(
            connection,
            Cn115TitleAchievementWire.CategoryWire,
            Cn115TitleAchievementWire.AnimationOp,
            Cn115TitleBookWire.BuildAnimationReply(itemId),
            "TITLE-ANIM-REPLY",
            log,
            ct).ConfigureAwait(false);
    }
}
