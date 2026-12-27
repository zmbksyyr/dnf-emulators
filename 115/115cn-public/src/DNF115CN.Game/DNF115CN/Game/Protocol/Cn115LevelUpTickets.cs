#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Atomic service for <c>[level up ticket]</c> (action 39, C410 / S410).
/// Consumes the ticket stack, records cooldown and <c>character_item_use</c> replay receipt,
/// and updates <c>character.level</c> + <c>character.experience</c> (which also triggers
/// <c>explorer_character_experience</c>) within a single immediate SQLite transaction.
/// </summary>
public sealed class Cn115LevelUpTickets(
    SqliteConnectionFactory database,
    Func<uint, PvfContentRecord?> stackables,
    Cn115Inventory inventory,
    PvfQuestRewards rewards,
    PvfSkillCatalog? skills,
    Cn115BootstrapOptions options,
    Func<int, int>? random = null,
    TimeProvider? clock = null)
{
    public sealed record Outcome(
        bool Replayed,
        byte[] Response,
        uint TicketItemId,
        byte PreviousLevel,
        byte NewLevel,
        long PreviousExperience,
        long NewExperience,
        long GainedExp,
        ushort GainedSp,
        ushort GainedTp);

    public sealed class FailureException(ushort errorCode, string message) : IOException(message)
    {
        public ushort ErrorCode { get; } = errorCode;
    }

    private readonly SqliteConnectionFactory _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly Func<uint, PvfContentRecord?> _stackables = stackables ?? throw new ArgumentNullException(nameof(stackables));
    private readonly Cn115Inventory _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    private readonly PvfQuestRewards _rewards = rewards ?? throw new ArgumentNullException(nameof(rewards));
    private readonly PvfSkillCatalog? _skills = skills;
    private readonly Cn115BootstrapOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly Func<int, int>? _random = random;

    public TimeProvider Clock { get; set; } = clock ?? inventory?.Store.Clock ?? TimeProvider.System;

    public Cn115LevelUpTickets(
        SqliteConnectionFactory database,
        PvfContentStore stackables,
        Cn115Inventory inventory,
        PvfQuestRewards rewards,
        PvfSkillCatalog? skills,
        Cn115BootstrapOptions options,
        Func<int, int>? random = null,
        TimeProvider? clock = null)
        : this(database, Lookup(stackables), inventory, rewards, skills, options, random, clock)
    {
    }

    public Outcome Use(CharacterRecord character, string key, byte[] identity)
    {
        ArgumentNullException.ThrowIfNull(character);
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
        {
            throw new ArgumentException("Invalid level-up ticket operation key", nameof(key));
        }
        if (identity.Length == 0 || identity.Length > 65536)
        {
            throw new ArgumentException("Invalid level-up ticket request identity", nameof(identity));
        }

        LevelUpTicketCn115.Request request;
        try
        {
            request = LevelUpTicketCn115.Parse(identity);
        }
        catch (InvalidDataException ex)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, ex.Message);
        }

        if (request.TicketSpace != 0)
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorInvalidItem,
                $"Level-up ticket must be in main inventory (space={request.TicketSpace})");
        }
        short ticketSlot = checked((short)request.TicketSlot);
        byte[] requestHash = SHA256.HashData(identity);

        using SqliteConnection connection = _database.Open();
        using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);

        (byte currentLevel, long currentExperience, byte currentJob, bool isOdyssey) = ReadLiveCharacter(
            connection,
            transaction,
            character.AccountId,
            character.Id);

        Outcome? replayed = TryReadReplay(
            connection,
            transaction,
            character.Id,
            key,
            requestHash,
            currentLevel,
            currentExperience);
        if (replayed != null)
        {
            return replayed;
        }

        InventoryItemRecord source = ReadOwnedItem(connection, transaction, character.Id, ticketSlot);
        if (source.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
            || source.Sockets.Length != 0
            || source.Auxiliary.Length != 0
            || source.Fusion is { Length: > 0 })
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, "Invalid level-up ticket item state");
        }
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, "Empty level-up ticket stack");
        }

        PvfContentRecord script = _stackables(source.Item)
            ?? throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, $"Missing PVF script for ticket {source.Item}");

        PvfLevelUpTicket.Rule rule;
        PvfStackableInventoryRules.Rule slotRule;
        try
        {
            rule = PvfLevelUpTicket.Read(script, _inventory.ItemsNeverExpire);
            slotRule = PvfStackableInventoryRules.Read(script);
        }
        catch (InvalidDataException ex)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, ex.Message);
        }

        if (!Cn115StackableSlots.CanPlace(slotRule, ticketSlot, _options))
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorInvalidItem,
                $"Level-up ticket {source.Item} is in an invalid inventory slot {ticketSlot}");
        }

        if (isOdyssey && !rule.AllowsOdyssey)
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorRestricted,
                $"Level-up ticket {source.Item} cannot be used by Odyssey characters");
        }

        string? jobToken = ResolveJobToken(character with { Job = currentJob });
        if (!rule.AllowsJob(jobToken))
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorConditionNotMet,
                $"Job '{jobToken ?? currentJob.ToString()}' cannot use level-up ticket {source.Item}");
        }

        DateTimeOffset utcNow = Clock.GetUtcNow();
        if (Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, utcNow, _inventory.ItemsNeverExpire))
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, $"Level-up ticket {source.Item} has expired");
        }
        if (!_inventory.ItemsNeverExpire && rule.HasTimedExpiryTag)
        {
            uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(Cn115ItemExpiration.Offset));
            if (deadline is 0u or uint.MaxValue)
            {
                throw new FailureException(
                    LevelUpTicketCn115.ErrorInvalidItem,
                    $"Timed level-up ticket {source.Item} has no instance deadline");
            }
        }

        byte maxServerLevel = Math.Min((byte)115, Math.Max((byte)1, _options.SupportedTownMaximumLevel));
        if (currentLevel >= maxServerLevel)
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorCannotUse,
                $"Character is already at maximum level {maxServerLevel}");
        }
        if (currentLevel < rule.MinimumLevel || currentLevel > rule.MaximumLevel)
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorConditionNotMet,
                $"Character level {currentLevel} is outside ticket {source.Item} range {rule.MinimumLevel}~{rule.MaximumLevel}");
        }

        if (rule.CooldownMilliseconds > 0)
        {
            ApplyCooldown(connection, transaction, character.Id, source.Item, rule, utcNow);
        }

        int levelsToGain = rule.RollLevels(_random);
        byte newLevel = checked((byte)Math.Min(currentLevel + levelsToGain, maxServerLevel));
        if (newLevel <= currentLevel)
        {
            throw new FailureException(
                LevelUpTicketCn115.ErrorCannotUse,
                $"Level-up ticket {source.Item} would not increase character level {currentLevel}");
        }

        long targetMinExperience = _rewards.MinimumExperience(newLevel);
        long newExperience = Math.Max(currentExperience, targetMinExperience);
        long gainedExp = checked(newExperience - currentExperience);
        ushort gainedSp = CalculateGainedSp(currentLevel, newLevel);
        const ushort gainedTp = 0;

        byte[] response = LevelUpTicketCn115.Success(
            request.TicketSlot,
            request.TicketSpace,
            gainedExp,
            gainedSp,
            gainedTp);

        ConsumeTicketItem(connection, transaction, character.Id, source, count);
        UpdateCharacterProgress(
            connection,
            transaction,
            character.AccountId,
            character.Id,
            currentLevel,
            currentExperience,
            newLevel,
            newExperience);
        InsertReplayReceipt(connection, transaction, character.Id, key, requestHash, response);

        transaction.Commit();

        return new Outcome(
            Replayed: false,
            Response: response,
            TicketItemId: source.Item,
            PreviousLevel: currentLevel,
            NewLevel: newLevel,
            PreviousExperience: currentExperience,
            NewExperience: newExperience,
            GainedExp: gainedExp,
            GainedSp: gainedSp,
            GainedTp: gainedTp);
    }

    private string? ResolveJobToken(CharacterRecord character)
    {
        if (_skills != null)
        {
            return _skills.For(character.Job).JobToken;
        }
        return _inventory.JobToken(character);
    }

    private ushort CalculateGainedSp(byte oldLevel, byte newLevel)
    {
        PvfSkillCatalog? catalog = _skills ?? _inventory.Skills?.Catalog;
        if (catalog == null)
        {
            return 0;
        }
        int delta = catalog.TotalSp(newLevel) - catalog.TotalSp(oldLevel);
        return delta > 0 ? checked((ushort)delta) : (ushort)0;
    }

    private static (byte Level, long Experience, byte Job, bool IsOdyssey) ReadLiveCharacter(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long accountId,
        long characterId)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT level, experience, job, odyssey_created, odyssey_graduated FROM character WHERE account_id=$account AND character_id=$character";
        cmd.Parameters.AddWithValue("$account", accountId);
        cmd.Parameters.AddWithValue("$character", characterId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new FailureException(LevelUpTicketCn115.ErrorSystem, "Character ownership mismatch");
        }
        byte level = checked((byte)reader.GetInt32(0));
        long experience = reader.GetInt64(1);
        byte job = checked((byte)reader.GetInt32(2));
        bool odysseyCreated = reader.GetBoolean(3);
        bool odysseyGraduated = reader.GetBoolean(4);
        return (level, experience, job, odysseyCreated && !odysseyGraduated);
    }

    private static Outcome? TryReadReplay(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long characterId,
        string key,
        byte[] requestHash,
        byte currentLevel,
        long currentExperience)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT request_hash, response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
        cmd.Parameters.AddWithValue("$character", characterId);
        cmd.Parameters.AddWithValue("$key", key);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        byte[] storedHash = (byte[])reader[0];
        if (!((ReadOnlySpan<byte>)requestHash).SequenceEqual(storedHash))
        {
            throw new FailureException(LevelUpTicketCn115.ErrorSystem, "Level-up ticket operation key belongs to another request");
        }
        byte[] storedResponse = (byte[])reader[1];
        LevelUpTicketCn115.Response parsed = LevelUpTicketCn115.ParseResponse(storedResponse);
        return new Outcome(
            Replayed: true,
            Response: storedResponse,
            TicketItemId: 0u,
            PreviousLevel: currentLevel,
            NewLevel: currentLevel,
            PreviousExperience: currentExperience,
            NewExperience: currentExperience,
            GainedExp: parsed.GainedExp,
            GainedSp: parsed.GainedSp,
            GainedTp: parsed.GainedTp);
    }

    private static InventoryItemRecord ReadOwnedItem(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long characterId,
        short slot)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT instance_id, item_id, space, slot, state, sockets, auxiliary, fusion, avatar_suffix FROM character_item WHERE character_id=$character AND space=0 AND slot=$slot";
        cmd.Parameters.AddWithValue("$character", characterId);
        cmd.Parameters.AddWithValue("$slot", slot);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new FailureException(LevelUpTicketCn115.ErrorInvalidItem, $"Missing level-up ticket in slot {slot}");
        }
        return checked(new InventoryItemRecord(
            reader.GetInt64(0),
            (uint)reader.GetInt64(1),
            new ItemAddress((byte)reader.GetInt32(2), (short)reader.GetInt32(3)),
            (byte[])reader[4],
            (byte[])reader[5],
            (byte[])reader[6])
        {
            Fusion = FusionItemSnapshot.Optional((byte[])reader[7]),
            AvatarSuffix = (uint)reader.GetInt64(8)
        });
    }

    private static void ApplyCooldown(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long characterId,
        uint itemId,
        PvfLevelUpTicket.Rule rule,
        DateTimeOffset utcNow)
    {
        long nowMs = utcNow.ToUnixTimeMilliseconds();
        long untilMs = checked(nowMs + rule.CooldownMilliseconds);
        string cooldownKey = rule.CooldownGroup is int group
            ? $"group:{group}"
            : $"item:{itemId}";

        using SqliteCommand selectCmd = connection.CreateCommand();
        selectCmd.Transaction = transaction;
        selectCmd.CommandText = "SELECT until_ms FROM character_item_cooldown WHERE character_id=$character AND cooldown_key=$cooldown";
        selectCmd.Parameters.AddWithValue("$character", characterId);
        selectCmd.Parameters.AddWithValue("$cooldown", cooldownKey);
        if (selectCmd.ExecuteScalar() is long activeUntil && activeUntil > nowMs)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorCannotUse, $"Level-up ticket {itemId} is on cooldown");
        }

        using SqliteCommand upsertCmd = connection.CreateCommand();
        upsertCmd.Transaction = transaction;
        upsertCmd.CommandText = "INSERT INTO character_item_cooldown(character_id, cooldown_key, until_ms) VALUES($character, $cooldown, $until) ON CONFLICT(character_id, cooldown_key) DO UPDATE SET until_ms=$until";
        upsertCmd.Parameters.AddWithValue("$character", characterId);
        upsertCmd.Parameters.AddWithValue("$cooldown", cooldownKey);
        upsertCmd.Parameters.AddWithValue("$until", untilMs);
        upsertCmd.ExecuteNonQuery();
    }

    private static void ConsumeTicketItem(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long characterId,
        InventoryItemRecord source,
        uint count)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.Parameters.AddWithValue("$character", characterId);
        cmd.Parameters.AddWithValue("$instance", source.Instance);
        if (count == 1)
        {
            cmd.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
        }
        else
        {
            byte[] remaining = source.State.AsSpan().ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
            cmd.Parameters.AddWithValue("$remaining", remaining);
            cmd.CommandText = "UPDATE character_item SET state=$remaining WHERE character_id=$character AND instance_id=$instance";
        }
        if (cmd.ExecuteNonQuery() != 1)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorSystem, "Level-up ticket changed before commit");
        }
    }

    private static void UpdateCharacterProgress(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long accountId,
        long characterId,
        byte oldLevel,
        long oldExperience,
        byte newLevel,
        long newExperience)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "UPDATE character SET level=$newLevel, experience=$newExp WHERE account_id=$account AND character_id=$character AND level=$oldLevel AND experience=$oldExp";
        cmd.Parameters.AddWithValue("$account", accountId);
        cmd.Parameters.AddWithValue("$character", characterId);
        cmd.Parameters.AddWithValue("$oldLevel", oldLevel);
        cmd.Parameters.AddWithValue("$oldExp", oldExperience);
        cmd.Parameters.AddWithValue("$newLevel", newLevel);
        cmd.Parameters.AddWithValue("$newExp", newExperience);
        if (cmd.ExecuteNonQuery() != 1)
        {
            throw new FailureException(LevelUpTicketCn115.ErrorSystem, "Character level changed before commit");
        }
    }

    private static void InsertReplayReceipt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long characterId,
        string key,
        byte[] requestHash,
        byte[] response)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT INTO character_item_use(character_id, operation_key, request_hash, response) VALUES($character, $key, $hash, $response)";
        cmd.Parameters.AddWithValue("$character", characterId);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$hash", requestHash);
        cmd.Parameters.AddWithValue("$response", response);
        cmd.ExecuteNonQuery();
    }

    private static Func<uint, PvfContentRecord?> Lookup(PvfContentStore stackables)
    {
        ArgumentNullException.ThrowIfNull(stackables);
        return id => stackables.FindStackable(id);
    }
}
