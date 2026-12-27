using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

internal static class SqliteGmPointSchema
{
	public static void Migrate(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE character_gm_bonus_v69(\r\n    character_id INTEGER PRIMARY KEY REFERENCES character(character_id) ON DELETE CASCADE,\r\n    sp INTEGER NOT NULL DEFAULT 0 CHECK(sp BETWEEN 0 AND 65535),\r\n    customization INTEGER NOT NULL DEFAULT 0\r\n        CHECK(typeof(customization)='integer' AND customization BETWEEN 0 AND 2147483647));\r\nINSERT INTO character_gm_bonus_v69 SELECT character_id,sp,customization FROM character_gm_bonus;\r\nDROP TABLE character_gm_bonus;\r\nALTER TABLE character_gm_bonus_v69 RENAME TO character_gm_bonus;";
		sqliteCommand.ExecuteNonQuery();
	}
}
