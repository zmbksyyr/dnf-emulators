using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Account-scoped elite squad companion persistence aligned with 1.1.0 dnf115cn.db tables
/// account_elite_companion_state and account_elite_companion_member.
/// Note: dungeon AI combat puppet spawning is not simulated by this store; it provides exact
/// C1719 / S1719 / N1754 selection persistence and login synchronization.
/// </summary>
public sealed class Cn115EliteCompanionStore
{
    public const ushort DefaultMode = 2;
    public const int MaxCompanions = 3;
    public const int SkillUsageBytes = 120;

    private readonly SqliteConnectionFactory factory;
    private readonly object gate = new();
    private bool migrated;

    public Cn115EliteCompanionStore(SqliteConnectionFactory factory)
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
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS account_elite_companion_state(
                    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                    mode INTEGER NOT NULL CHECK(mode BETWEEN 1 AND 65535),
                    revision INTEGER NOT NULL CHECK(revision>=1),
                    PRIMARY KEY(account_id,mode)
                );
                CREATE TABLE IF NOT EXISTS account_elite_companion_member(
                    account_id INTEGER NOT NULL,
                    mode INTEGER NOT NULL,
                    position INTEGER NOT NULL CHECK(position BETWEEN 0 AND 2),
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    skill_usage BLOB NOT NULL CHECK(length(skill_usage)=120),
                    PRIMARY KEY(account_id,mode,position),
                    UNIQUE(account_id,mode,character_id),
                    FOREIGN KEY(account_id,mode) REFERENCES account_elite_companion_state(account_id,mode) ON DELETE CASCADE
                );
                """;
            cmd.ExecuteNonQuery();
            migrated = true;
        }
    }

    public (bool Applied, int[] CompactedSlots, string Reason) SaveSelection(
        long accountId,
        long playingCharacterId,
        ushort mode,
        ReadOnlySpan<int> requestedSlots)
    {
        EnsureSchema();
        if (mode == 0)
        {
            return (false, new[] { -1, -1, -1 }, "mode=0");
        }

        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        if (!CharacterBelongsToAccount(connection, transaction, accountId, playingCharacterId))
        {
            transaction.Rollback();
            return (false, new[] { -1, -1, -1 }, "identity");
        }

        var selectedChars = new List<(long CharacterId, int Slot)>(MaxCompanions);
        var seenChars = new HashSet<long>();
        foreach (int slot in requestedSlots)
        {
            if (slot < 0)
            {
                continue;
            }
            (long charId, bool found) = FindCharacterBySlot(connection, transaction, accountId, slot);
            if (!found || charId == playingCharacterId)
            {
                transaction.Rollback();
                return (false, new[] { -1, -1, -1 }, $"invalid companion slot={slot}");
            }
            if (seenChars.Add(charId) && selectedChars.Count < MaxCompanions)
            {
                selectedChars.Add((charId, slot));
            }
        }

        using (SqliteCommand stateCmd = connection.CreateCommand())
        {
            stateCmd.Transaction = transaction;
            stateCmd.CommandText = """
                INSERT INTO account_elite_companion_state(account_id, mode, revision)
                VALUES($a, $m, 1)
                ON CONFLICT(account_id, mode) DO UPDATE SET revision = revision + 1
                """;
            stateCmd.Parameters.AddWithValue("$a", accountId);
            stateCmd.Parameters.AddWithValue("$m", (int)mode);
            stateCmd.ExecuteNonQuery();
        }

        ReplaceMembers(connection, transaction, accountId, mode, selectedChars);

        transaction.Commit();
        int[] compacted = new[] { -1, -1, -1 };
        for (int i = 0; i < selectedChars.Count; i++)
        {
            compacted[i] = selectedChars[i].Slot;
        }
        return (true, compacted, string.Empty);
    }

    public (bool Applied, int[] CompactedSlots, string Reason) SaveAccountSelection(
        long accountId,
        ushort mode,
        ReadOnlySpan<int> requestedSlots)
    {
        EnsureSchema();
        if (accountId <= 0 || mode == 0)
        {
            return (false, new[] { -1, -1, -1 }, "invalid account or mode");
        }

        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        var result = SaveAccountSelectionInTransaction(connection, transaction, accountId, mode, requestedSlots);
        if (!result.Applied)
        {
            transaction.Rollback();
            return result;
        }

        transaction.Commit();
        return result;
    }

    public (bool Applied, int[] CompactedSlots, string Reason) SaveAccountSelectionInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long accountId,
        ushort mode,
        ReadOnlySpan<int> requestedSlots)
    {
        if (accountId <= 0 || mode == 0)
        {
            return (false, new[] { -1, -1, -1 }, "invalid account or mode");
        }

        var selectedChars = new List<(long CharacterId, int Slot)>(MaxCompanions);
        var seenChars = new HashSet<long>();
        foreach (int slot in requestedSlots)
        {
            if (slot < 0)
            {
                continue;
            }
            (long charId, bool found) = FindCharacterBySlot(connection, transaction, accountId, slot);
            if (!found)
            {
                return (false, new[] { -1, -1, -1 }, $"invalid companion slot={slot}");
            }
            if (seenChars.Add(charId) && selectedChars.Count < MaxCompanions)
            {
                selectedChars.Add((charId, slot));
            }
        }

        using (SqliteCommand stateCmd = connection.CreateCommand())
        {
            stateCmd.Transaction = transaction;
            stateCmd.CommandText = """
                INSERT INTO account_elite_companion_state(account_id, mode, revision)
                VALUES($a, $m, 1)
                ON CONFLICT(account_id, mode) DO UPDATE SET revision = revision + 1
                """;
            stateCmd.Parameters.AddWithValue("$a", accountId);
            stateCmd.Parameters.AddWithValue("$m", (int)mode);
            stateCmd.ExecuteNonQuery();
        }

        ReplaceMembers(connection, transaction, accountId, mode, selectedChars);

        int[] compacted = new[] { -1, -1, -1 };
        for (int i = 0; i < selectedChars.Count; i++)
        {
            compacted[i] = selectedChars[i].Slot;
        }
        return (true, compacted, string.Empty);
    }

    private static void ReplaceMembers(SqliteConnection connection, SqliteTransaction transaction,
        long accountId, ushort mode, IReadOnlyList<(long CharacterId, int Slot)> selectedChars)
    {
        // The position may change, but a retained character keeps its own skill switches.
        var usage = new Dictionary<long, byte[]>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT character_id, skill_usage FROM account_elite_companion_member WHERE account_id=$a AND mode=$m";
            read.Parameters.AddWithValue("$a", accountId);
            read.Parameters.AddWithValue("$m", (int)mode);
            using SqliteDataReader r = read.ExecuteReader();
            while (r.Read()) usage[r.GetInt64(0)] = (byte[])r.GetValue(1);
        }
        using (SqliteCommand delCmd = connection.CreateCommand())
        {
            delCmd.Transaction = transaction;
            delCmd.CommandText = "DELETE FROM account_elite_companion_member WHERE account_id=$a AND mode=$m";
            delCmd.Parameters.AddWithValue("$a", accountId);
            delCmd.Parameters.AddWithValue("$m", (int)mode);
            delCmd.ExecuteNonQuery();
        }

        byte[] emptySkillUsage = new byte[SkillUsageBytes];
        for (int pos = 0; pos < selectedChars.Count; pos++)
        {
            using SqliteCommand insCmd = connection.CreateCommand();
            insCmd.Transaction = transaction;
            insCmd.CommandText = """
                INSERT INTO account_elite_companion_member(account_id, mode, position, character_id, skill_usage)
                VALUES($a, $m, $p, $c, $u)
                """;
            insCmd.Parameters.AddWithValue("$a", accountId);
            insCmd.Parameters.AddWithValue("$m", (int)mode);
            insCmd.Parameters.AddWithValue("$p", pos);
            insCmd.Parameters.AddWithValue("$c", selectedChars[pos].CharacterId);
            insCmd.Parameters.AddWithValue("$u", usage.GetValueOrDefault(selectedChars[pos].CharacterId, emptySkillUsage));
            insCmd.ExecuteNonQuery();
        }
    }

    public int[] LoadAccountSelectionSlots(long accountId, ushort mode = DefaultMode)
    {
        EnsureSchema();
        int[] result = new[] { -1, -1, -1 };
        if (accountId <= 0 || mode == 0)
        {
            return result;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.slot
            FROM account_elite_companion_member m
            JOIN character c ON c.character_id = m.character_id AND c.account_id = m.account_id
            WHERE m.account_id = $a AND m.mode = $m
            ORDER BY m.position ASC
            LIMIT 3
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$m", (int)mode);
        using SqliteDataReader reader = cmd.ExecuteReader();
        int i = 0;
        while (reader.Read() && i < MaxCompanions)
        {
            result[i++] = reader.GetInt32(0);
        }
        return result;
    }

    public int[] LoadSelectionSlots(long accountId, long playingCharacterId, ushort mode = DefaultMode)
    {
        EnsureSchema();
        int[] result = new[] { -1, -1, -1 };
        if (accountId <= 0 || playingCharacterId <= 0 || mode == 0)
        {
            return result;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.slot
            FROM account_elite_companion_member m
            JOIN character c ON c.character_id = m.character_id AND c.account_id = m.account_id
            WHERE m.account_id = $a AND m.mode = $m AND m.character_id <> $playing
            ORDER BY m.position ASC
            LIMIT 3
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$m", (int)mode);
        cmd.Parameters.AddWithValue("$playing", playingCharacterId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        int i = 0;
        while (reader.Read() && i < MaxCompanions)
        {
            result[i++] = reader.GetInt32(0);
        }
        return result;
    }

    private static bool CharacterBelongsToAccount(SqliteConnection connection, SqliteTransaction transaction, long accountId, long characterId)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
        cmd.Parameters.AddWithValue("$c", characterId);
        cmd.Parameters.AddWithValue("$a", accountId);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    private static (long CharacterId, bool Found) FindCharacterBySlot(SqliteConnection connection, SqliteTransaction transaction, long accountId, int slot)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT character_id FROM character WHERE account_id=$a AND slot=$s LIMIT 1";
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$s", slot);
        object? scalar = cmd.ExecuteScalar();
        if (scalar == null || scalar == DBNull.Value)
        {
            return (0, false);
        }
        return (Convert.ToInt64(scalar, CultureInfo.InvariantCulture), true);
    }
}

public static class Cn115EliteCompanionWire
{
    public const byte CategoryWire = 1;
    public const byte SyncCategory = 0;
    public const ushort SelectOp = 1719;
    public const ushort SyncOp = 1754;
    public const int SyncBodyBytes = 522;
    public const int MinimumRequestBytes = 39;

    private sealed class LoginSyncMarker
    {
        public long CharacterId;
        public bool Synced;
    }

    private static readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> LoginSyncState = new();

    public static byte[] BuildReply8()
    {
        // Live 1.1.0 S1719 (8B): 01 00 00 00 00 00 00 00.
        return new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 };
    }

    public static byte[] BuildSync522(ushort mode, ReadOnlySpan<int> compactedSlots)
    {
        // Live 1.1.0 N1754 (522B):
        //   b[0]=1, b[1]=0, u16@2=mode, i32@24=-1, i32@28=slot0, i32@32=slot1, i32@36=slot2.
        byte[] body = new byte[SyncBodyBytes];
        body[0] = 1;
        body[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2, 2), mode);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(24, 4), -1);
        for (int i = 0; i < Cn115EliteCompanionStore.MaxCompanions; i++)
        {
            int slot = i < compactedSlots.Length ? compactedSlots[i] : -1;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(28 + i * 4, 4), slot);
        }
        return body;
    }

    public static async Task TrySyncLoginAsync(
        GameConnectionState connection,
        Cn115AiCompanionService ai,
        long accountId,
        long characterId,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (accountId <= 0 || characterId <= 0 || connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 })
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

        // Project exactly what C1811 can deploy, without clearing a paused account's saved squad.
        int[] slots = ai.GetTownSlots(accountId, characterId);
        await SendSync522Async(
            connection,
            BuildSync522(Cn115EliteCompanionStore.DefaultMode, slots),
            "ELITE-LOGIN-SYNC",
            log,
            ct).ConfigureAwait(false);
    }

    public static void ResetLoginSync(GameConnectionState connection)
    {
        if (LoginSyncState.TryGetValue(connection, out LoginSyncMarker? marker))
        {
            lock (marker)
            {
                marker.CharacterId = 0;
                marker.Synced = false;
            }
        }
    }

    public static async Task SendSync522Async(
        GameConnectionState connection,
        byte[] plain522,
        string label,
        IProtocolLog log,
        CancellationToken ct)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        // Live 1.1.0 N1754 is sent zlib-compressed (comp=1) with exact 522B uncompressed body.
        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zs.Write(plain522);
            }
            compressed = ms.ToArray();
        }
        byte[] encrypted = Cn115PacketCipher.Transform(keys, SyncOp, compressed, encrypt: true);
        byte[] frame = GamePacketCn115.Seal(SyncCategory, SyncOp, encrypted, compressed: true);
        using CancellationTokenSource sendCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        sendCts.CancelAfter(TimeSpan.FromSeconds(2));
        await connection.Sink.SendAsync(frame, $"CN115 {label} op={SyncOp}", sendCts.Token).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, label, $"cat={SyncCategory} op={SyncOp} plain={plain522.Length} comp=1", connection.ConnectionId);
    }
}

public sealed class Cn115EliteCompanionHandler : IGameMessageHandler
{
    private readonly Cn115EliteCompanionStore store;
    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public Cn115AiCompanionService? AiCompanions { get; set; }

    public byte Category => Cn115EliteCompanionWire.CategoryWire;
    public ushort OpCode => Cn115EliteCompanionWire.SelectOp;

    public Cn115EliteCompanionHandler(Cn115EliteCompanionStore store, ICharacterStore characters, IProtocolLog log)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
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
            log.Write(ProtocolLogLevel.Warn, "ELITE", $"C1719 decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        if (body.Length < Cn115EliteCompanionWire.MinimumRequestBytes)
        {
            log.Write(ProtocolLogLevel.Warn, "ELITE", $"C1719 body={body.Length}B < {Cn115EliteCompanionWire.MinimumRequestBytes}B", connection.ConnectionId);
            return;
        }

        // Live 1.1.0 C1719 (520B): u16@1 = mode (2), 4 x i32 at offsets 23, 27, 31, 35 (character.slot, -1 empty).
        ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1, 2));
        if (mode == Cn115EliteCompanionStore.DefaultMode && AiCompanions != null
            && Cn115AiCompanionService.SelectionLocked(connection))
        {
            // Do not replace the frozen combat roster or overwrite the next run's saved squad.
            await Handlers.Cn115ChatHandler.SendLocalChatNoticeAsync(connection, (ushort)characterId,
                Cn115AiCompanionService.LockedNotice, ct).ConfigureAwait(false);
            return;
        }
        Span<int> slots = stackalloc int[4];
        for (int i = 0; i < 4; i++)
        {
            slots[i] = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(23 + i * 4, 4));
        }
        var (applied, compacted, reason) = store.SaveSelection(accountId, characterId, mode, slots);
        if (!applied)
        {
            log.Write(ProtocolLogLevel.Warn, "ELITE", $"C1719 rejected: {reason}", connection.ConnectionId);
            return;
        }

        // Live 1.1.0 order: N1754 sync (comp=1, 522B plain) immediately followed by S1719 reply (8B).
        if (mode == Cn115EliteCompanionStore.DefaultMode && AiCompanions != null)
            compacted = AiCompanions.GetTownSlots(accountId, characterId);
        await Cn115EliteCompanionWire.SendSync522Async(
            connection,
            Cn115EliteCompanionWire.BuildSync522(mode, compacted),
            "ELITE-SYNC",
            log,
            ct).ConfigureAwait(false);
        await Cn115TitleBookWire.SendAsync(
            connection,
            Cn115EliteCompanionWire.CategoryWire,
            Cn115EliteCompanionWire.SelectOp,
            Cn115EliteCompanionWire.BuildReply8(),
            "ELITE-REPLY",
            log,
            ct).ConfigureAwait(false);
        AiCompanions?.OnSelectionChanged(accountId, characterId);
        if (mode == Cn115EliteCompanionStore.DefaultMode && AiCompanions != null)
        {
            // N1754 alone does not retire the previous town N9 party on a native roster edit.
            await AiCompanions.RefreshTownRosterAsync(connection, accountId, characterId,
                AiCompanions.GetConfig(accountId).Enabled, ct, selectionAlreadySynced: true).ConfigureAwait(false);
        }
    }
}

public static class Cn115GuildWire110
{
    public const byte CategoryWire = 1;
    public const ushort NameCheckOp156 = 156;
    public const ushort NameCheckOp731 = 731;
    public const ushort CreateOp733 = 733;

    private static readonly Encoding GbkStrict = InitializeGbk();

    private static Encoding InitializeGbk()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static bool TryReadGuildName(ReadOnlySpan<byte> body, int offset, out string name)
    {
        name = string.Empty;
        if (offset < 0 || body.Length < offset + 4)
        {
            return false;
        }
        uint len = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
        if (len == 0 || len > 32 || body.Length < offset + 4 + (int)len)
        {
            return false;
        }
        try
        {
            string decoded = GbkStrict.GetString(body.Slice(offset + 4, (int)len));
            if (string.IsNullOrWhiteSpace(decoded) || decoded != decoded.Trim() || decoded.Any(char.IsControl))
            {
                return false;
            }
            name = decoded;
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public static bool IsNameTaken(SqliteConnectionFactory factory, string name)
    {
        using SqliteConnection connection = factory.Open();
        if (TableExists(connection, "cn110_guild_r28"))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_guild_r28 WHERE name=$n COLLATE NOCASE)";
            cmd.Parameters.AddWithValue("$n", name);
            if (Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
            {
                return true;
            }
        }
        if (TableExists(connection, "cn110_guild_proposal_r28"))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM cn110_guild_proposal_r28 WHERE name=$n COLLATE NOCASE)";
            cmd.Parameters.AddWithValue("$n", name);
            if (Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1)
            {
                return true;
            }
        }
        return false;
    }

    public static byte[] BuildNameCheckReply(bool available)
    {
        // Live 1.1.0 S156 / S731 (16B): 01 00... when available.
        byte[] body = new byte[16];
        if (available)
        {
            body[0] = 1;
        }
        else
        {
            body[0] = 0;
            body[1] = 1;
        }
        return body;
    }

    public static byte[] BuildCreateFailedReply(byte errorCode = 3)
    {
        // Live 1.1.0 S733 (8B): 00 03 00 00 00 00 00 00 (requires online party members).
        byte[] body = new byte[8];
        body[0] = 0;
        body[1] = errorCode;
        return body;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t)";
        cmd.Parameters.AddWithValue("$t", tableName);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }
}

public sealed class Cn115GuildNameCheckHandler : IGameMessageHandler
{
    private readonly SqliteConnectionFactory factory;
    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public byte Category => Cn115GuildWire110.CategoryWire;
    public ushort OpCode { get; }

    public Cn115GuildNameCheckHandler(ushort opcode, SqliteConnectionFactory factory, ICharacterStore characters, IProtocolLog log)
    {
        if (opcode is not (Cn115GuildWire110.NameCheckOp156 or Cn115GuildWire110.NameCheckOp731))
        {
            throw new ArgumentOutOfRangeException(nameof(opcode), "Only opcodes 156 and 731 are supported.");
        }
        OpCode = opcode;
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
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
            log.Write(ProtocolLogLevel.Warn, "GUILD-WIRE", $"C{OpCode} decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        bool available = Cn115GuildWire110.TryReadGuildName(body, 0, out string name)
            && !Cn115GuildWire110.IsNameTaken(factory, name);
        await Cn115TitleBookWire.SendAsync(
            connection,
            Cn115GuildWire110.CategoryWire,
            OpCode,
            Cn115GuildWire110.BuildNameCheckReply(available),
            $"GUILD-CHECK-{OpCode}",
            log,
            ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Replicates live 1.1.0 C733 solo failure reply (00 03 00 00 00 00 00 00).
/// Successful founding packet is intentionally not fabricated because live capture only
/// recorded the solo failure path (requires online founding party members).
/// </summary>
public sealed class Cn115GuildCreateProbeHandler : IGameMessageHandler
{
    private readonly SqliteConnectionFactory factory;
    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public byte Category => Cn115GuildWire110.CategoryWire;
    public ushort OpCode => Cn115GuildWire110.CreateOp733;

    public Cn115GuildCreateProbeHandler(SqliteConnectionFactory factory, ICharacterStore characters, IProtocolLog log)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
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
            log.Write(ProtocolLogLevel.Warn, "GUILD-WIRE", $"C733 decrypt failed: {ex.Message}", connection.ConnectionId);
            return;
        }
        byte errorCode = Cn115GuildWire110.TryReadGuildName(body, 1, out string name) && !Cn115GuildWire110.IsNameTaken(factory, name)
            ? (byte)3
            : (byte)1;
        await Cn115TitleBookWire.SendAsync(
            connection,
            Cn115GuildWire110.CategoryWire,
            OpCode,
            Cn115GuildWire110.BuildCreateFailedReply(errorCode),
            "GUILD-CREATE-733",
            log,
            ct).ConfigureAwait(false);
    }
}

public sealed class Cn115LoginAck1499Handler : IGameMessageHandler
{
    public const byte CategoryWire = 1;
    public const ushort AckOp = 1499;

    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public byte Category => CategoryWire;
    public ushort OpCode => AckOp;

    public Cn115LoginAck1499Handler(ICharacterStore characters, IProtocolLog log)
    {
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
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
            return;
        }
        if (body.Length < 2)
        {
            return;
        }
        // Live 1.1.0 (4/4 logins): C1499 0100 0100 ... -> S1499 01 0100 0000000000 (8B).
        byte[] reply = new byte[8];
        reply[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1, 2), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2)));
        await Cn115TitleBookWire.SendAsync(connection, CategoryWire, OpCode, reply, "LOGIN-ACK-1499", log, ct).ConfigureAwait(false);
    }
}

public sealed class Cn115InteractAck2251Handler : IGameMessageHandler
{
    public const byte CategoryWire = 1;
    public const ushort AckOp = 2251;

    private readonly ICharacterStore characters;
    private readonly IProtocolLog log;

    public byte Category => CategoryWire;
    public ushort OpCode => AckOp;

    public Cn115InteractAck2251Handler(ICharacterStore characters, IProtocolLog log)
    {
        this.characters = characters ?? throw new ArgumentNullException(nameof(characters));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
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
            return;
        }
        if (body.Length < 4)
        {
            return;
        }
        // Live 1.1.0: C2251 u32 id -> S2251 01 + u32 id + u8 1 + 00 00 (8B).
        byte[] reply = new byte[8];
        reply[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(1, 4), BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(0, 4)));
        reply[5] = 1;
        await Cn115TitleBookWire.SendAsync(connection, CategoryWire, OpCode, reply, "INTERACT-ACK-2251", log, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Live 1.1.0 N2836 (104B): real counts for the 12 star-stone shard stackables (10415215..10415226)
/// read from account_material plus character/account item stack state, followed by an 8-byte zero trailer.
/// </summary>
public static class Cn115StarShardSyncWire
{
    public const byte SyncCategory = 0;
    public const ushort SyncOp = 2836;
    public const uint FirstShardItemId = 10415215u;
    public const int ShardCount = 12;
    public const int BodyBytes = 104;

    private sealed class LoginSyncMarker
    {
        public long CharacterId;
        public uint[]? LastCounts;
    }

    private static readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> LoginSyncState = new();

    public static void Reset(GameConnectionState connection)
    {
        LoginSyncState.Remove(connection);
    }

    public static byte[] BuildBody(ReadOnlySpan<uint> counts)
    {
        byte[] body = new byte[BodyBytes];
        for (int i = 0; i < ShardCount; i++)
        {
            int off = i * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(off, 4), FirstShardItemId + (uint)i);
            uint count = i < counts.Length ? counts[i] : 0u;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(off + 4, 4), count);
        }
        return body;
    }

    public static uint[] ReadCounts(SqliteConnectionFactory factory, long accountId, long characterId)
    {
        uint[] counts = new uint[ShardCount];
        DateTimeOffset utcNow = DateTimeOffset.UtcNow;
        using SqliteConnection connection = factory.Open();
        if (TableExists(connection, "account_material"))
        {
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT item_id, count FROM account_material WHERE account_id=$a AND item_id BETWEEN $lo AND $hi";
            cmd.Parameters.AddWithValue("$a", accountId);
            cmd.Parameters.AddWithValue("$lo", (long)FirstShardItemId);
            cmd.Parameters.AddWithValue("$hi", (long)(FirstShardItemId + ShardCount - 1));
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                int idx = (int)(reader.GetInt64(0) - FirstShardItemId);
                long cnt = reader.GetInt64(1);
                if (idx >= 0 && idx < ShardCount && cnt > 0)
                {
                    long sum = (long)counts[idx] + cnt;
                    counts[idx] = sum >= uint.MaxValue ? uint.MaxValue : (uint)sum;
                }
            }
        }
        ReadStateTable(connection, "character_item", "character_id", characterId, counts, utcNow);
        ReadStateTable(connection, "account_storage_item", "account_id", accountId, counts, utcNow);
        ReadStateTable(connection, "account_common_item", "account_id", accountId, counts, utcNow);
        ReadStateTable(connection, "account_inventory_item", "account_id", accountId, counts, utcNow);
        return counts;
    }

    private static void ReadStateTable(SqliteConnection connection, string table, string ownerColumn, long ownerId, uint[] counts, DateTimeOffset now)
    {
        if (!TableExists(connection, table))
        {
            return;
        }
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT item_id, state FROM {table} WHERE {ownerColumn}=$owner AND item_id BETWEEN $lo AND $hi";
        cmd.Parameters.AddWithValue("$owner", ownerId);
        cmd.Parameters.AddWithValue("$lo", (long)FirstShardItemId);
        cmd.Parameters.AddWithValue("$hi", (long)(FirstShardItemId + ShardCount - 1));
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int idx = (int)(reader.GetInt64(0) - FirstShardItemId);
            byte[] state = reader.IsDBNull(1) ? Array.Empty<byte>() : (byte[])reader.GetValue(1);
            if (idx >= 0 && idx < ShardCount && state.Length >= 10 && (state.Length != 212 || !Cn115ItemExpiration.IsExpired(state, null, now, false)))
            {
                uint qty = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6, 4));
                long sum = (long)counts[idx] + qty;
                counts[idx] = sum >= uint.MaxValue ? uint.MaxValue : (uint)sum;
            }
        }
    }

    public static async Task TrySyncLoginAsync(
        GameConnectionState connection,
        SqliteConnectionFactory factory,
        long accountId,
        long characterId,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (accountId <= 0 || characterId <= 0 || connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        uint[] counts = ReadCounts(factory, accountId, characterId);
        LoginSyncMarker marker = LoginSyncState.GetOrCreateValue(connection);
        lock (marker)
        {
            if (marker.CharacterId == characterId && marker.LastCounts != null && marker.LastCounts.AsSpan().SequenceEqual(counts))
            {
                return;
            }
            marker.CharacterId = characterId;
            marker.LastCounts = counts.ToArray();
        }

        await Cn115TitleBookWire.SendAsync(connection, SyncCategory, SyncOp, BuildBody(counts), "STAR-SHARD-LOGIN", log, ct).ConfigureAwait(false);
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name=$t)";
        cmd.Parameters.AddWithValue("$t", tableName);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }
}

/// <summary>
/// Persists peak character fame in the exact 1.1.0 table schema character_fame_maximum
/// and builds live N2257 frames (16B: u16 type, u32 currentFame, u32 maxFame, 6 zero bytes).
/// </summary>
public sealed class Cn115FameMaximumStore
{
    private readonly SqliteConnectionFactory factory;
    private readonly object gate = new();
    private bool migrated;

    public Cn115FameMaximumStore(SqliteConnectionFactory factory)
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
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS character_fame_maximum(
                    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,
                    maximum INTEGER NOT NULL CHECK(maximum BETWEEN 0 AND 4294967295)
                );
                """;
            cmd.ExecuteNonQuery();
            migrated = true;
        }
    }

    public uint RecordAndGetMax(long characterId, uint currentFame)
    {
        EnsureSchema();
        if (characterId <= 0)
        {
            return currentFame;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
        using (SqliteCommand upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO character_fame_maximum(character_id, maximum)
                VALUES($c, $f)
                ON CONFLICT(character_id) DO UPDATE SET maximum = MAX(character_fame_maximum.maximum, excluded.maximum)
                """;
            upsert.Parameters.AddWithValue("$c", characterId);
            upsert.Parameters.AddWithValue("$f", (long)currentFame);
            upsert.ExecuteNonQuery();
        }
        uint peak;
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT maximum FROM character_fame_maximum WHERE character_id=$c";
            read.Parameters.AddWithValue("$c", characterId);
            object? scalar = read.ExecuteScalar();
            peak = scalar == null || scalar == DBNull.Value
                ? currentFame
                : checked((uint)Convert.ToInt64(scalar, CultureInfo.InvariantCulture));
        }
        transaction.Commit();
        return peak;
    }

    public uint GetMax(long characterId)
    {
        EnsureSchema();
        if (characterId <= 0)
        {
            return 0u;
        }
        using SqliteConnection connection = factory.Open();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT maximum FROM character_fame_maximum WHERE character_id=$c";
        cmd.Parameters.AddWithValue("$c", characterId);
        object? scalar = cmd.ExecuteScalar();
        return scalar == null || scalar == DBNull.Value
            ? 0u
            : checked((uint)Convert.ToInt64(scalar, CultureInfo.InvariantCulture));
    }
}

public static class Cn115FameMaximumWire
{
    public const byte SyncCategory = 0;
    public const ushort SyncOp = 2257;
    // Live 1.1.0 capture emitted u16=4 consistently (8/8 frames) on character 4 (fame 234483);
    // the older baseline fixture had hardcoded 020016ef000016ef0000 (u16=2, fame 61206).
    public const ushort Live110Type = 4;

    private sealed class LoginSyncMarker
    {
        public long CharacterId;
        public bool Synced;
    }

    private static readonly ConditionalWeakTable<GameConnectionState, LoginSyncMarker> LoginSyncState = new();

    public static byte[] Build(uint currentFame, uint maxFame, ushort type = Live110Type)
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), type);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2, 4), currentFame);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6, 4), Math.Max(currentFame, maxFame));
        return body;
    }

    public static byte[] BuildForCharacter(Cn115Inventory? inventory, Cn115FameMaximumStore? store, CharacterRecord character)
    {
        uint current = inventory?.Fame(character) ?? 0u;
        uint max = store != null ? store.RecordAndGetMax(character.Id, current) : current;
        return Build(current, max);
    }

    public static async Task TrySyncLoginAsync(
        GameConnectionState connection,
        Cn115Inventory? inventory,
        Cn115FameMaximumStore store,
        CharacterRecord character,
        IProtocolLog log,
        CancellationToken ct)
    {
        if (character.Id <= 0 || connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        LoginSyncMarker marker = LoginSyncState.GetOrCreateValue(connection);
        lock (marker)
        {
            if (marker.CharacterId == character.Id && marker.Synced)
            {
                return;
            }
            marker.CharacterId = character.Id;
            marker.Synced = true;
        }

        byte[] body = BuildForCharacter(inventory, store, character);
        await Cn115TitleBookWire.SendAsync(connection, SyncCategory, SyncOp, body, "FAME-MAX-LOGIN", log, ct).ConfigureAwait(false);
    }
}
