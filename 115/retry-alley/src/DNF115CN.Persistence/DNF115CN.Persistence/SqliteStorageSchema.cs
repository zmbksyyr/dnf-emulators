using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

internal static class SqliteStorageSchema
{
	internal static void Apply(SqliteConnection connection, SqliteTransaction transaction)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "CREATE TABLE character_storage_capacity(\n    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,\n    space INTEGER NOT NULL CHECK(space IN(2,49)), capacity INTEGER NOT NULL CHECK(capacity BETWEEN 1 AND 32767),\n    PRIMARY KEY(character_id,space));\nCREATE TABLE account_storage(\n    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,\n    capacity INTEGER NOT NULL DEFAULT 0 CHECK(capacity BETWEEN 0 AND 32767),\n    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295));\nCREATE TABLE account_storage_item(\n    instance_id INTEGER PRIMARY KEY, account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 4294967294),\n    slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 32767),\n    state BLOB NOT NULL CHECK(length(state) BETWEEN 1 AND 65536),\n    sockets BLOB NOT NULL CHECK(length(sockets)<=65536), auxiliary BLOB NOT NULL CHECK(length(auxiliary)<=65536),\n    UNIQUE(account_id,slot));\nCREATE TABLE storage_grant_origin(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    character_id INTEGER NOT NULL, grant_key TEXT NOT NULL, item_id INTEGER NOT NULL,\n    PRIMARY KEY(character_id,grant_key));\nCREATE TABLE storage_operation(\n    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,\n    operation_key TEXT NOT NULL, character_id INTEGER NOT NULL, fingerprint BLOB NOT NULL CHECK(length(fingerprint)=32),\n    response BLOB NOT NULL, before_revision TEXT NOT NULL, after_revision TEXT NOT NULL, created_at INTEGER NOT NULL,\n    PRIMARY KEY(account_id,operation_key));";
		sqliteCommand.ExecuteNonQuery();
        sqliteCommand.CommandText = "CREATE TABLE IF NOT EXISTS released_character_name(name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,reusable_at INTEGER NOT NULL CHECK(reusable_at>0))";
        sqliteCommand.ExecuteNonQuery();
	}
}
