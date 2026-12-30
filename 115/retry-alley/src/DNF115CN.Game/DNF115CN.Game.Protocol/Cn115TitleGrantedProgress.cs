using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Completion-only C409 projection. Never creates counters, grants, or client history.</summary>
internal static class Cn115TitleGrantedProgress
{
    internal static TitleProgressCn115.State? Read(SqliteConnectionFactory factory, PvfContentStore quests,
        PvfTitleCollectionCatalog catalog, long account, long character, uint key)
    {
        if (account <= 0 || character <= 0 || key is 0 or > int.MaxValue) return null;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = factory.DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        using (var setup = connection.CreateCommand())
        { setup.CommandText = "PRAGMA query_only=ON; PRAGMA busy_timeout=5000;"; setup.ExecuteNonQuery(); }
        using var transaction = connection.BeginTransaction(deferred: true);
        var state = Read(connection, transaction, quests, catalog, account, character, key);
        transaction.Commit();
        return state;
    }

    internal static TitleProgressCn115.State? Read(SqliteConnection connection, SqliteTransaction transaction,
        PvfContentStore quests, PvfTitleCollectionCatalog catalog, long account, long character, uint key)
    {
        if (account <= 0 || character <= 0 || key is 0 or > int.MaxValue) return null;
        var entries = catalog.Entries.Where(e => e.QuestId == key && e.Category is >= 0 and < PvfTitleCollectionCatalog.EventCategory).ToArray();
        if (entries.Length != 1) return null;
        var entry = entries[0];
        if (entry.ItemId <= 0 || !catalog.IsCanonicalSlot((uint)entry.ItemId, entry.Category, entry.Index)) return null;
        var quest = quests.FindQuest((int)key);
        if (quest is null || quest.Id != key || quest.Sections.ValueKind != JsonValueKind.Object
            || !SingleString(quest.Sections, "[grade]", "[title]")
            || !SingleString(quest.Sections, "[reward type]", "[item]")
            || !quest.Sections.TryGetProperty("[reward int data]", out var reward)
            || reward.ValueKind != JsonValueKind.Array || reward.GetArrayLength() != 1
            || reward[0].ValueKind != JsonValueKind.Array || reward[0].GetArrayLength() != 2
            || reward[0][0].ValueKind != JsonValueKind.Number
            || !reward[0][0].TryGetInt32(out int item) || item != entry.ItemId
            || reward[0][1].ValueKind != JsonValueKind.Number
            || !reward[0][1].TryGetInt32(out int count) || count != 1) return null;
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT i.state,i.slot FROM character c
            JOIN cn115_character_title_book b ON b.character_id=c.character_id AND b.item_id=$item AND b.source=$source
            JOIN character_item i ON i.character_id=b.character_id AND i.item_id=b.item_id AND i.space=100 AND i.slot=$slot
            WHERE c.character_id=$character AND c.account_id=$account
            """;
        command.Parameters.AddWithValue("$item", entry.ItemId);
        command.Parameters.AddWithValue("$source", Cn115TitleAchievements.SourceOf(entry.QuestId));
        command.Parameters.AddWithValue("$slot", Cn115TitleMoveCandidateStore.BookSlot(entry.Category, entry.Index));
        command.Parameters.AddWithValue("$character", character);
        command.Parameters.AddWithValue("$account", account);
        bool owned;
        using (var reader = command.ExecuteReader())
        {
            owned = reader.Read();
            if (owned)
            {
                byte[] state = reader.GetFieldValue<byte[]>(0);
                if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != entry.ItemId
                    || BinaryPrimitives.ReadInt16LittleEndian(state) != reader.GetInt64(1) || reader.Read())
                    throw new InvalidDataException("Title achievement completion has an invalid canonical instance");
            }
        }
        return owned ? new TitleProgressCn115.State(key, 0, true) : null;
    }

    private static bool SingleString(JsonElement sections, string name, string value)
        => sections.TryGetProperty(name, out var rows) && rows.ValueKind == JsonValueKind.Array
            && rows.GetArrayLength() == 1 && rows[0].ValueKind == JsonValueKind.Array
            && rows[0].GetArrayLength() == 1 && rows[0][0].ValueKind == JsonValueKind.String
            && rows[0][0].GetString() == value;
}
