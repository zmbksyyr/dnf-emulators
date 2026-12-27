using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteAdventureStore(SqliteConnectionFactory factory)
{
	public SavedAdventure? Find(long account, long character)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT s.run_id,s.revision,s.payload,s.closed FROM character_adventure_state s\r\nJOIN character c ON c.character_id=s.character_id\r\nWHERE c.account_id=$account AND c.character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? new SavedAdventure(sqliteDataReader.GetString(0), sqliteDataReader.GetInt64(1), (byte[])sqliteDataReader[2], sqliteDataReader.GetBoolean(3)) : null;
	}

	public bool Save(long account, long character, AdventureCheckpoint checkpoint)
	{
		Validate(checkpoint);
		if (checkpoint.ExpectedRevision < 0)
		{
			throw new ArgumentException("Entry must share its admission transaction");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1 || (!Apply(sqliteConnection, sqliteTransaction, character, checkpoint) && !Matches(sqliteConnection, sqliteTransaction, character, checkpoint)))
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}

	internal static void Validate(AdventureCheckpoint? state)
	{
		bool flag = (object)state != null;
		if (flag)
		{
			bool flag2 = string.IsNullOrWhiteSpace(state.RunId) || state.RunId.Length > 64 || state.ExpectedRevision < -1 || state.ExpectedRevision == long.MaxValue;
			if (!flag2)
			{
				int num = state.Payload.Length;
				bool flag3 = ((num > 2097152 || num == 0) ? true : false);
				flag2 = flag3;
			}
			flag = flag2 || (state.ExpectedRevision == -1 && state.Closed);
		}
		if (flag)
		{
			throw new ArgumentException("Invalid adventure checkpoint");
		}
	}

	internal static bool Matches(SqliteConnection connection, SqliteTransaction transaction, long character, AdventureCheckpoint state)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT run_id,revision,payload,closed FROM character_adventure_state WHERE character_id=$character";
		sqliteCommand.Parameters.AddWithValue("$character", character);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() && sqliteDataReader.GetString(0) == state.RunId && sqliteDataReader.GetInt64(1) == state.ExpectedRevision + 1 && sqliteDataReader.GetBoolean(3) == state.Closed && ((ReadOnlySpan<byte>)((byte[])sqliteDataReader[2]).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)state.Payload);
	}

	internal static bool Apply(SqliteConnection connection, SqliteTransaction transaction, long character, AdventureCheckpoint state)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$run", state.RunId);
		sqliteCommand.Parameters.AddWithValue("$payload", state.Payload);
		sqliteCommand.Parameters.AddWithValue("$closed", state.Closed ? 1 : 0);
		sqliteCommand.Parameters.AddWithValue("$previous", state.ExpectedRevision);
		if (state.ExpectedRevision == -1)
		{
			sqliteCommand.CommandText = "SELECT EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != 0)
			{
				return false;
			}
		}
		if (state.ExpectedRevision == -1)
		{
			sqliteCommand.CommandText = "INSERT INTO character_adventure_state(character_id,run_id,revision,payload,closed)\r\nVALUES($character,$run,0,$payload,0)\r\nON CONFLICT(character_id) DO UPDATE SET run_id=$run,revision=0,payload=$payload,closed=0\r\nWHERE character_adventure_state.closed=1 AND character_adventure_state.run_id<>$run";
		}
		else
		{
			sqliteCommand.CommandText = "UPDATE character_adventure_state SET revision=revision+1,payload=$payload,closed=$closed\r\nWHERE character_id=$character AND run_id=$run AND revision=$previous AND closed=0";
		}
		return sqliteCommand.ExecuteNonQuery() == 1;
	}
}
