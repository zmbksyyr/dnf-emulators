using System;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
	public int ArmoryHolyPartSet(long account, long character)
	{
		using var db = factory.Open();
		using var command = db.CreateCommand();
		command.CommandText = """
			SELECT s.holy_part_set FROM character_armory_state s JOIN character c USING(character_id)
			WHERE c.account_id=$account AND c.character_id=$character
			""";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		return Convert.ToInt32(command.ExecuteScalar());
	}
}
