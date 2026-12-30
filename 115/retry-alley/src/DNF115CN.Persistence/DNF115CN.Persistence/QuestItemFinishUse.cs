using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

/// <summary>A PVF-qualified permanent quest item, consumed by the existing quest reward transaction.</summary>
public sealed record QuestItemFinishUse(string OperationKey, byte[] RequestIdentity,
    InventoryItemRecord Source, byte[]? RemainingState, uint? ExpectedRemaining,
    byte[] UseResponse, CharacterRecord ExpectedCharacter, InventoryUseCooldown? Cooldown = null)
{
    /// <summary>Additional PVF-qualified slot completions committed by this one source use.</summary>
    public QuestItemFinishTarget[] AdditionalTargets { get; init; } = Array.Empty<QuestItemFinishTarget>();
    public Action? EnsureCurrentSelection { get; init; }
    public Action? ValidateNewUse { get; init; }
}

public sealed record QuestItemFinishTarget(ushort Quest, uint? ExpectedRemaining, byte[] Response, bool AccountScoped = false);

internal static class QuestItemFinishTransaction
{
    internal static void Validate(QuestItemFinishUse use, long account, long character,
        IReadOnlyList<QuestItemConsumption> consumed)
    {
        ArgumentNullException.ThrowIfNull(use);
        if (string.IsNullOrWhiteSpace(use.OperationKey) || use.OperationKey.Length > 128
            || use.RequestIdentity.Length is < 1 or > 65536 || use.UseResponse.Length is < 1 or > 65536
            || use.ExpectedCharacter.AccountId != account || use.ExpectedCharacter.Id != character
            || use.Source.Instance <= 0 || use.Source.Address.Space != 0 || use.Source.Address.Slot is < 65 or > 120
            || use.Source.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(use.Source.State.AsSpan(2)) != use.Source.Item)
            throw new ArgumentException("Invalid quest-item completion identity");
        if (use.AdditionalTargets.Length > 127
            || use.AdditionalTargets.Any(t => t.Quest is 0 or ushort.MaxValue || t.Response.Length is < 1 or > 65536 || t.AccountScoped)
            || use.AdditionalTargets.Select(t => t.Quest).Distinct().Count() != use.AdditionalTargets.Length)
            throw new ArgumentException("Invalid additional quest-item targets");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(use.Source.State.AsSpan(6));
        if (count == 0 || (count == 1) != (use.RemainingState is null))
            throw new ArgumentException("Quest item must consume exactly one owned unit");
        if (use.RemainingState is { } remaining)
        {
            byte[] expected = use.Source.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(6), count - 1);
            if (!remaining.AsSpan().SequenceEqual(expected))
                throw new ArgumentException("Quest-item remaining instance changed non-count data");
        }
        QuestItemConsumption[] matching = consumed.Where(c => c.Expected.Instance == use.Source.Instance).ToArray();
        if (matching.Length != 1 || !Same(matching[0].Expected, use.Source)
            || !Bytes(matching[0].RemainingState, use.RemainingState))
            throw new ArgumentException("Quest item is not the exact one-unit quest consumption");
        if (use.Cooldown is { } cooldown && (string.IsNullOrWhiteSpace(cooldown.Key)
            || cooldown.Key.Length > 128 || cooldown.NowMilliseconds < 0 || cooldown.UntilMilliseconds < cooldown.NowMilliseconds))
            throw new ArgumentException("Invalid quest-item cooldown");
    }

    // A receipt is read before current source/quest state so a committed retransmit is recoverable.
    internal static bool Prepare(SqliteConnection connection, SqliteTransaction transaction,
        long account, long character, ushort quest, CharacterRecord current, QuestItemFinishUse use,
        out byte[]? replay)
    {
        replay = null;
        use.EnsureCurrentSelection?.Invoke();
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.Parameters.AddWithValue("$a", account); command.Parameters.AddWithValue("$c", character);
        command.Parameters.AddWithValue("$q", quest); command.Parameters.AddWithValue("$k", use.OperationKey);
        command.CommandText = "SELECT request_hash,response FROM character_item_use WHERE character_id=$c AND operation_key=$k";
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                if (!SHA256.HashData(use.RequestIdentity).AsSpan().SequenceEqual((byte[])reader[0]))
                    throw new InvalidDataException("Quest-item key already belongs to another request");
                if (!use.UseResponse.AsSpan().SequenceEqual((byte[])reader[1]))
                    throw new InvalidDataException("Quest-item replay response differs from committed receipt");
                use.EnsureCurrentSelection?.Invoke();
                replay = (byte[])reader[1]; return true;
            }
        }
        var cooldown = use.Cooldown;
        // Only a new request quotes a full cooldown after acquiring the writer.
        if (cooldown?.CurrentUnixMilliseconds is { } clock)
        {
            long duration = cooldown.UntilMilliseconds - cooldown.NowMilliseconds;
            long now = clock();
            use.EnsureCurrentSelection?.Invoke();
            if (now < 0) throw new ArgumentOutOfRangeException(nameof(use), "Negative cooldown clock");
            cooldown = cooldown with { NowMilliseconds = now, UntilMilliseconds = checked(now + duration) };
        }
        use.ValidateNewUse?.Invoke();
        use.EnsureCurrentSelection?.Invoke();
        CharacterRecord expected = use.ExpectedCharacter;
        if (current.Id != expected.Id || current.AccountId != expected.AccountId || current.Level != expected.Level
            || current.Job != expected.Job || current.Growth != expected.Growth || current.Experience != expected.Experience
            || current.Awakening != expected.Awakening || current.TutorialCompleted != expected.TutorialCompleted
            || current.EquipmentSlots != expected.EquipmentSlots || current.TownId != expected.TownId || current.AreaId != expected.AreaId
            || current.CreatedAsOdyssey != expected.CreatedAsOdyssey || current.OdysseyGraduated != expected.OdysseyGraduated)
            return false;
        command.CommandText = "SELECT 1 FROM character_finished_quest WHERE character_id=$c AND quest_id=$q UNION ALL SELECT 1 FROM account_finished_quest WHERE account_id=$a AND quest_id=$q LIMIT 1";
        if (command.ExecuteScalar() is not null) return false;
        command.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$c AND quest_id=$q";
        object? active = command.ExecuteScalar();
        if (use.ExpectedRemaining.HasValue ? active is not long n || n != use.ExpectedRemaining.Value : active is not null)
            return false;
        foreach (QuestItemFinishTarget target in use.AdditionalTargets)
        {
            command.Parameters["$q"].Value = target.Quest;
            command.CommandText = "SELECT 1 FROM character_finished_quest WHERE character_id=$c AND quest_id=$q UNION ALL SELECT 1 FROM account_finished_quest WHERE account_id=$a AND quest_id=$q LIMIT 1";
            if (command.ExecuteScalar() is not null) return false;
            command.CommandText = "SELECT remaining FROM character_quest WHERE character_id=$c AND quest_id=$q";
            object? extraActive = command.ExecuteScalar();
            if (target.ExpectedRemaining.HasValue
                ? extraActive is not long extraRemaining || extraRemaining != target.ExpectedRemaining.Value
                : extraActive is not null) return false;
        }
        command.Parameters["$q"].Value = quest;
        command.Parameters.AddWithValue("$i", use.Source.Instance);
        command.CommandText = "SELECT instance_id,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix FROM character_item WHERE character_id=$c AND instance_id=$i";
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) return false;
            var actual = new InventoryItemRecord(reader.GetInt64(0), checked((uint)reader.GetInt64(1)),
                new ItemAddress(checked((byte)reader.GetInt32(2)), checked((short)reader.GetInt32(3))),
                (byte[])reader[4], (byte[])reader[5], (byte[])reader[6])
                { Fusion = reader.IsDBNull(7) ? null : (byte[])reader[7], AvatarSuffix = checked((uint)reader.GetInt64(8)) };
            if (!Same(actual, use.Source)) return false;
        }
        if (cooldown != null)
        {
            command.Parameters.AddWithValue("$cool", cooldown.Key); command.Parameters.AddWithValue("$until", cooldown.UntilMilliseconds);
            command.CommandText = "SELECT until_ms FROM character_item_cooldown WHERE character_id=$c AND cooldown_key=$cool";
            if (command.ExecuteScalar() is long until && until > cooldown.NowMilliseconds) return false;
            command.CommandText = "INSERT INTO character_item_cooldown(character_id,cooldown_key,until_ms) VALUES($c,$cool,$until) ON CONFLICT(character_id,cooldown_key) DO UPDATE SET until_ms=$until";
            command.ExecuteNonQuery();
        }
        // The only readiness override is inside the same transaction as exact source consumption and rewards.
        command.CommandText = active is null
            ? "INSERT INTO character_quest(character_id,quest_id,remaining) VALUES($c,$q,0)"
            : "UPDATE character_quest SET remaining=0 WHERE character_id=$c AND quest_id=$q";
        return command.ExecuteNonQuery() == 1;
    }

    internal static void CompleteAdditional(SqliteConnection connection, SqliteTransaction transaction,
        long character, QuestItemFinishUse use)
    {
        foreach (QuestItemFinishTarget target in use.AdditionalTargets)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT INTO character_finished_quest(character_id,quest_id,response) VALUES($c,$q,$r);"
                + "DELETE FROM character_quest WHERE character_id=$c AND quest_id=$q;"
                + "DELETE FROM character_quest_answer WHERE character_id=$c AND quest_id=$q;"
                + "DELETE FROM character_quest_event WHERE character_id=$c AND quest_id=$q;";
            command.Parameters.AddWithValue("$c", character);
            command.Parameters.AddWithValue("$q", target.Quest);
            command.Parameters.AddWithValue("$r", target.Response);
            command.ExecuteNonQuery();
        }
    }

    internal static byte[] Record(SqliteConnection connection, SqliteTransaction transaction, long character, QuestItemFinishUse use)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($c,$k,$h,$r)";
        command.Parameters.AddWithValue("$c", character); command.Parameters.AddWithValue("$k", use.OperationKey);
        byte[] receipt = use.UseResponse.ToArray();
        command.Parameters.AddWithValue("$h", SHA256.HashData(use.RequestIdentity)); command.Parameters.AddWithValue("$r", receipt);
        command.ExecuteNonQuery();
        return receipt;
    }

    private static bool Bytes(byte[]? left, byte[]? right) => left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);
    private static bool Same(InventoryItemRecord left, InventoryItemRecord right) => left.Instance == right.Instance
        && left.Item == right.Item && left.Address == right.Address && left.AvatarSuffix == right.AvatarSuffix
        && Bytes(left.State, right.State) && Bytes(left.Sockets, right.Sockets) && Bytes(left.Auxiliary, right.Auxiliary)
        && (left.Fusion ?? Array.Empty<byte>()).AsSpan().SequenceEqual(right.Fusion ?? Array.Empty<byte>());
}
