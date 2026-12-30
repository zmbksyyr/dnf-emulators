using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
	public int ArmoryHolyPartSet(long account, long character) => ArmoryEquipmentView(account, character).Set;

	// A simultaneous C2260 must not produce a new designation with old stock.
	public (IReadOnlyList<ArmoryItemRecord> Stock, int Set, IReadOnlyList<(ItemAddress Address, uint Item)> Equipped)
		ArmorySnapshot(long account, long character)
	{
		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: true);
		var stock = ReadArmory(db, tx, account, character);
		var (set, equipped) = ReadArmoryEquipment(db, tx, account, character);
		tx.Commit();
		return (stock, set, equipped);
	}

	// N2610 的阶段信息只依赖身上的五件防具。用 (character_id, space, slot)
	// 唯一索引读取，不加载背包中每件物品的状态、镶嵌和融合数据。
	public (int Set, IReadOnlyList<(ItemAddress Address, uint Item)> Equipped) ArmoryEquipmentView(long account, long character)
	{
		using var db = factory.Open();
		return ReadArmoryEquipment(db, null, account, character);
	}

	private static (int Set, IReadOnlyList<(ItemAddress Address, uint Item)> Equipped) ReadArmoryEquipment(
		SqliteConnection db, SqliteTransaction? tx, long account, long character)
	{
		using var command = db.CreateCommand();
		command.Transaction = tx;
		command.CommandText = """
			SELECT COALESCE(s.holy_part_set,0),i.slot,i.item_id
			FROM character c
			LEFT JOIN character_armory_state s ON s.character_id=c.character_id
			LEFT JOIN character_item i ON i.character_id=c.character_id AND i.space=3 AND i.slot BETWEEN 14 AND 18
			WHERE c.account_id=$account AND c.character_id=$character
			""";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		using var rows = command.ExecuteReader();
		int set = 0;
		var equipped = new List<(ItemAddress, uint)>(5);
		while (rows.Read())
		{
			set = rows.GetInt32(0);
			if (!rows.IsDBNull(1))
				equipped.Add((new ItemAddress(3, rows.GetInt16(1)), checked((uint)rows.GetInt64(2))));
		}
		return (set, equipped);
	}
}
