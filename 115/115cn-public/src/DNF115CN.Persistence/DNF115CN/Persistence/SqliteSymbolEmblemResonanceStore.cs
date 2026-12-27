#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SymbolEmblemResonanceRecord(long Revision, string RulesHash, byte[] Symbols, byte[] Board);

public sealed class SqliteSymbolEmblemResonanceStore(SqliteConnectionFactory factory)
{
	public const int RulesHashLength = 64;

	public const int SymbolsSize = 15;

	public const int BoardSize = 136;

	public SymbolEmblemResonanceRecord? Read(long account, long character)
	{
		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: true);
		SymbolEmblemResonanceRecord? record = ReadCore(db, tx, account, character);
		tx.Commit();
		return record;
	}

	private static SymbolEmblemResonanceRecord? ReadCore(SqliteConnection db, SqliteTransaction tx, long account, long character)
	{
		using (SqliteCommand exists = db.CreateCommand())
		{
			exists.Transaction = tx;
			exists.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_emblem_resonance'";
			if (exists.ExecuteScalar() is null)
			{
				return null;
			}
		}
		using SqliteCommand command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = """
			SELECT r.revision, r.rules_hash, r.symbols, r.board
			FROM character_emblem_resonance r
			JOIN character c ON c.character_id = r.character_id
			WHERE c.account_id = $account AND c.character_id = $character
			""";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		using SqliteDataReader reader = command.ExecuteReader();
		if (!reader.Read())
		{
			return null;
		}
		return new SymbolEmblemResonanceRecord(
			reader.GetInt64(0),
			reader.GetString(1),
			(byte[])reader[2],
			(byte[])reader[3]);
	}

	public InventoryUseResult? Commit(
		long account,
		long character,
		string key,
		byte[] identity,
		SymbolEmblemResonanceRecord? expected,
		SymbolEmblemResonanceRecord next,
		IReadOnlyList<EquipmentMaterialConsumption> materials,
		byte[] response,
		SpecialDungeonMail? mail = null)
	{
		ArgumentNullException.ThrowIfNull(identity);
		ArgumentNullException.ThrowIfNull(next);
		ArgumentNullException.ThrowIfNull(materials);
		ArgumentNullException.ThrowIfNull(response);

		if (string.IsNullOrWhiteSpace(key) || key.Length > 128
			|| identity.Length == 0 || identity.Length > 65536
			|| response.Length == 0 || response.Length > 65536)
		{
			throw new ArgumentException("Invalid symbol emblem resonance transaction envelope");
		}
		ValidateRecord(next);
		if (expected != null)
		{
			ValidateRecord(expected);
			if (next.Revision != checked(expected.Revision + 1))
			{
				throw new ArgumentException("Invalid symbol emblem resonance revision progression");
			}
		}
		else if (next.Revision != 1)
		{
			throw new ArgumentException("Initial symbol emblem resonance revision must be 1");
		}
		if (materials.Count > 64
			|| materials.Select(m => RowKey(m.Item)).Distinct().Count() != materials.Count
			|| materials.Any(m => !IsValidMaterialConsumption(m)))
		{
			throw new ArgumentException("Invalid symbol emblem resonance material consumption");
		}

		using SqliteConnection db = factory.Open();
		using SqliteTransaction tx = db.BeginTransaction(deferred: false);
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$key", key);
		cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
		if (Convert.ToInt32(cmd.ExecuteScalar()) != 1)
		{
			return null;
		}

		byte[] requestHash = SHA256.HashData(identity);
		cmd.CommandText = "SELECT request_hash, response FROM character_item_use WHERE character_id=$character AND operation_key=$key";
		using (SqliteDataReader reader = cmd.ExecuteReader())
		{
			if (reader.Read())
			{
				return ((ReadOnlySpan<byte>)requestHash).SequenceEqual((byte[])reader[0])
					? new InventoryUseResult(Replayed: true, (byte[])reader[1])
					: null;
			}
		}

		SymbolEmblemResonanceRecord? current = ReadCore(db, tx, account, character);
		if (!Same(current, expected))
		{
			return null;
		}

		using (SqliteCommand upsert = db.CreateCommand())
		{
			upsert.Transaction = tx;
			upsert.Parameters.AddWithValue("$character", character);
			upsert.Parameters.AddWithValue("$rev", next.Revision);
			upsert.Parameters.AddWithValue("$rules", next.RulesHash);
			upsert.Parameters.AddWithValue("$symbols", next.Symbols);
			upsert.Parameters.AddWithValue("$board", next.Board);
			if (expected == null)
			{
				upsert.CommandText = """
					INSERT INTO character_emblem_resonance(character_id, revision, rules_hash, symbols, board)
					VALUES($character, $rev, $rules, $symbols, $board)
					""";
			}
			else
			{
				upsert.Parameters.AddWithValue("$expectedRev", expected.Revision);
				upsert.CommandText = """
					UPDATE character_emblem_resonance
					SET revision=$rev, rules_hash=$rules, symbols=$symbols, board=$board
					WHERE character_id=$character AND revision=$expectedRev
					""";
			}
			if (upsert.ExecuteNonQuery() != 1)
			{
				return null;
			}
		}

		foreach (EquipmentMaterialConsumption material in materials)
		{
			uint beforeCount = BinaryPrimitives.ReadUInt32LittleEndian(material.Item.State.AsSpan(6));
			byte[]? afterState = null;
			if (beforeCount > material.Count)
			{
				afterState = material.Item.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(afterState.AsSpan(6), beforeCount - material.Count);
			}
			if (!ConsumeMaterial(db, tx, account, character, material.Item, afterState))
			{
				return null;
			}
		}

		if (mail != null && !SqliteInventoryStore.QueueMail(db, tx, account, character, mail.Request, mail.Sender, mail.Attachments, mail.CreatedAt, mail.ExpiresAt))
		{
			return null;
		}

		cmd.Parameters.AddWithValue("$hash", requestHash);
		cmd.Parameters.AddWithValue("$response", response);
		cmd.CommandText = "INSERT INTO character_item_use(character_id, operation_key, request_hash, response) VALUES($character, $key, $hash, $response)";
		cmd.ExecuteNonQuery();

		tx.Commit();
		return new InventoryUseResult(Replayed: false, response.ToArray());
	}

	private static bool ConsumeMaterial(SqliteConnection db, SqliteTransaction tx, long account, long character, InventoryItemRecord before, byte[]? after)
	{
		if (SqliteAccountCommonItemStore.IsAccountSpace(before.Address.Space))
		{
			return SqliteAccountCommonItemStore.Replace(db, tx, account, before, after);
		}
		using SqliteCommand cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$instance", before.Instance);
		cmd.Parameters.AddWithValue("$item", before.Item);
		cmd.Parameters.AddWithValue("$space", before.Address.Space);
		cmd.Parameters.AddWithValue("$slot", before.Address.Slot);
		cmd.Parameters.AddWithValue("$before", before.State);
		if (after != null)
		{
			cmd.Parameters.AddWithValue("$after", after);
		}
		cmd.CommandText = (after == null ? "DELETE FROM character_item" : "UPDATE character_item SET state=$after")
			+ " WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND length(sockets)=0 AND length(auxiliary)=0 AND length(fusion)=0";
		return cmd.ExecuteNonQuery() == 1;
	}

	private static bool Same(SymbolEmblemResonanceRecord? left, SymbolEmblemResonanceRecord? right)
	{
		if (left is null || right is null)
		{
			return left is null && right is null;
		}
		return left.Revision == right.Revision
			&& string.Equals(left.RulesHash, right.RulesHash, StringComparison.Ordinal)
			&& ((ReadOnlySpan<byte>)left.Symbols).SequenceEqual(right.Symbols)
			&& ((ReadOnlySpan<byte>)left.Board).SequenceEqual(right.Board);
	}

	private static void ValidateRecord(SymbolEmblemResonanceRecord record)
	{
		if (record.Revision <= 0
			|| string.IsNullOrEmpty(record.RulesHash)
			|| record.RulesHash.Length != RulesHashLength
			|| record.Symbols == null || record.Symbols.Length != SymbolsSize
			|| record.Board == null || record.Board.Length != BoardSize)
		{
			throw new ArgumentException("Invalid symbol emblem resonance record");
		}
	}

	private static bool IsValidMaterialConsumption(EquipmentMaterialConsumption m)
	{
		if (m.Item == null || m.Item.Instance <= 0 || m.Item.State == null || m.Item.State.Length != 212)
		{
			return false;
		}
		bool validSpace = (m.Item.Address.Space == 0 && m.Item.Address.Slot >= 2)
			|| (SqliteAccountCommonItemStore.IsAccountSpace(m.Item.Address.Space)
				&& m.Item.Address.Slot >= 0
				&& m.Item.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(m.Item.Address.Space));
		if (!validSpace || m.Item.Sockets.Length != 0 || m.Item.Auxiliary.Length != 0 || (m.Item.Fusion != null && m.Item.Fusion.Length > 0))
		{
			return false;
		}
		if (m.Item.Item == 0 || m.Item.Item > int.MaxValue || BinaryPrimitives.ReadUInt32LittleEndian(m.Item.State.AsSpan(2)) != m.Item.Item)
		{
			return false;
		}
		uint owned = BinaryPrimitives.ReadUInt32LittleEndian(m.Item.State.AsSpan(6));
		return m.Count > 0 && m.Count <= owned && owned <= int.MaxValue;
	}

	private static (byte Table, long Instance) RowKey(InventoryItemRecord item)
	{
		return (SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) ? item.Address.Space : (byte)0, item.Instance);
	}
}
