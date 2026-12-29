using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

// [SERVER_POLICY] The pinned challenge has nine numbered solo stages. Only a paid
// first stage may start a chain. No ordinary dungeon completion can stand in for it.
public sealed record WeeklyChallengeEntry(uint Dungeon, int Day, int Week)
{
    public const uint First = 100000531, Last = 100000539;
    internal bool Admit(SqliteConnection db, SqliteTransaction tx, long account, long character, string run, bool paid, bool replay, bool waived = false)
    {
        if (tx.Connection != db || Day < Week || Week < 20000101 || Dungeon is < First or > Last || paid != (Dungeon == First)
            || !Guid.TryParseExact(run, "N", out var guid) || guid == Guid.Empty) return false;
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$r", run); q.Parameters.AddWithValue("$d", Dungeon);
        q.Parameters.AddWithValue("$day", Day); q.Parameters.AddWithValue("$w", Week);
        int Count(string sql) { q.CommandText = sql; return Convert.ToInt32(q.ExecuteScalar()); }
        if (Count("SELECT count(*) FROM sqlite_master WHERE name='independent_weekly96_slot' AND type='table'") != 1 ||
            Count("""
                SELECT count(*) FROM independent_weekly96_slot s JOIN character c USING(account_id,character_id)
                WHERE account_id=$a AND character_id=$c AND week=$w AND mission=37 AND c.level>=100
                AND EXISTS(SELECT 1 FROM character_finished_quest WHERE character_id=$c AND quest_id=12312)
                """) != 1) return false;
        q.CommandText = """
            CREATE TABLE IF NOT EXISTS independent_weekly96_challenge(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                day INTEGER NOT NULL, week INTEGER NOT NULL, chain_id TEXT NOT NULL, run_id TEXT PRIMARY KEY,
                dungeon INTEGER NOT NULL CHECK(dungeon BETWEEN 100000531 AND 100000539),
                waived INTEGER NOT NULL CHECK(waived IN(0,1)),
                cleared INTEGER NOT NULL DEFAULT 0 CHECK(cleared IN(0,1)),
                UNIQUE(character_id,day,dungeon), UNIQUE(chain_id,dungeon));
            CREATE INDEX IF NOT EXISTS ix_challenge_week ON independent_weekly96_challenge(account_id,week,dungeon,character_id);
            """;
        q.ExecuteNonQuery();
        q.Parameters.AddWithValue("$free", waived ? 1 : 0);
        if (replay) return Count("""
            SELECT count(*) FROM independent_weekly96_challenge r JOIN character_adventure_state s USING(character_id,run_id)
            WHERE r.account_id=$a AND character_id=$c AND r.day=$day AND r.week=$w AND r.dungeon=$d AND r.run_id=$r AND r.cleared=0 AND s.closed=0 AND r.waived=$free
            """)==1;
        if (Count("SELECT count(*) FROM independent_weekly96_challenge WHERE run_id=$r OR (character_id=$c AND day=$day AND dungeon=$d)") != 0) return false;
        string chain = run;
        if (paid)
        {
            if (Count("SELECT count(*) FROM independent_weekly96_challenge WHERE character_id=$c AND week=$w AND dungeon=100000531") >= 2 ||
                !SqliteSpecialDungeonBindings.Apply(db, tx, new(account, character), new((int)First, "challenge:" + Week.ToString(System.Globalization.CultureInfo.InvariantCulture), 3))) return false;
        }
        else
        {
            q.CommandText = """
                SELECT chain_id FROM independent_weekly96_challenge WHERE account_id=$a AND character_id=$c
                AND day=$day AND week=$w AND dungeon=$d-1 AND cleared=1
                """;
            if (q.ExecuteScalar() is not string previous) return false;
            chain = previous;
        }
        q.Parameters.AddWithValue("$chain", chain);
        q.CommandText = """
            INSERT INTO independent_weekly96_challenge(account_id,character_id,day,week,chain_id,run_id,dungeon,waived)
            VALUES($a,$c,$day,$w,$chain,$r,$d,$free)
            """;
        return q.ExecuteNonQuery() == 1;
    }

    // Called by the first successful settlement only. Mark the stage and verify the
    // complete prefix, including the exact first-stage fatigue receipt, before credit.
    internal static bool Clear(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string run, uint dungeon, out int week, out string chain)
    {
        week = 0; chain = string.Empty;
        if (dungeon is < First or > Last || tx.Connection != db) return false;
        using var q = db.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("$a", account); q.Parameters.AddWithValue("$c", character);
        q.Parameters.AddWithValue("$r", run); q.Parameters.AddWithValue("$d", dungeon);
        q.CommandText = """
            SELECT week,chain_id,day FROM independent_weekly96_challenge WHERE account_id=$a AND character_id=$c
            AND run_id=$r AND dungeon=$d AND cleared=0
            """;
        int day;
        using (var row = q.ExecuteReader())
        {
            if (!row.Read()) return false;
            week = row.GetInt32(0); chain = row.GetString(1); day = row.GetInt32(2);
        }
        q.Parameters.AddWithValue("$w", week); q.Parameters.AddWithValue("$chain", chain); q.Parameters.AddWithValue("$day", day);
        q.CommandText = """
            SELECT count(*) FROM independent_weekly96_challenge r JOIN character_dungeon_run c USING(character_id,run_id)
            WHERE r.character_id=$c AND r.account_id=$a AND r.chain_id=$chain AND r.day=$day AND r.week=$w AND r.dungeon<=$d
            AND r.dungeon=c.dungeon_id AND (r.cleared=1 OR r.run_id=$r)
            AND (r.dungeon<>100000531 OR (r.run_id=$chain AND EXISTS(SELECT 1 FROM ordinary_room_fatigue_receipt f
                WHERE f.character_id=$c AND f.run_id=$chain AND f.room=0 AND f.layer=-1 AND f.cost=30
                AND f.charged=CASE r.waived WHEN 1 THEN 0 ELSE 30 END)))
            """;
        if (Convert.ToInt32(q.ExecuteScalar()) != dungeon - First + 1) return false;
        q.CommandText = "UPDATE independent_weekly96_challenge SET cleared=1 WHERE run_id=$r AND character_id=$c AND cleared=0";
        return q.ExecuteNonQuery() == 1;
    }
}

public sealed class SqliteAdventureStore(SqliteConnectionFactory factory)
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

	/// <summary>
	/// Persists the first active ordinary-dungeon snapshot when admission has no
	/// fatigue transaction to carry it. The unique open-run row and active-special-
	/// dungeon guard keep entry idempotent and prevent replacing another live run.
	/// </summary>
	public bool SaveInitialOrdinary(long account, long character, AdventureCheckpoint checkpoint, int? detectiveWeek = null, WeeklyChallengeEntry? challenge = null)
	{
		Validate(checkpoint);
		if (checkpoint.ExpectedRevision != -1 || checkpoint.Closed)
		{
			throw new ArgumentException("Initial ordinary entry must be an open first snapshot", nameof(checkpoint));
		}

		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		if (Convert.ToInt64(command.ExecuteScalar()) != 1)
		{
			return false;
		}

		command.Parameters.Clear();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)";
		command.Parameters.AddWithValue("$character", character);
		if (Convert.ToInt32(command.ExecuteScalar()) != 0)
		{
			return false;
		}

		command.Parameters.Clear();
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$run", checkpoint.RunId);
		command.Parameters.AddWithValue("$payload", checkpoint.Payload);
		command.CommandText = "INSERT INTO character_adventure_state(character_id,run_id,revision,payload,closed)\r\nVALUES($character,$run,0,$payload,0)\r\nON CONFLICT(character_id) DO UPDATE SET run_id=$run,revision=0,payload=$payload,closed=0\r\nWHERE character_adventure_state.closed=1 AND character_adventure_state.run_id<>$run";
        bool created = command.ExecuteNonQuery() == 1;
        if (!created && !Matches(connection, transaction, character, checkpoint)) return false;
        if (challenge != null && (detectiveWeek != null || !challenge.Admit(connection,transaction,account,character,checkpoint.RunId,false,!created)))
            return false;
        // A resumed detective snapshot is not another admission. Hitting the quota or
        // losing the assignment rolls the new snapshot back with the attempted charge.
        if (created && detectiveWeek is int week)
        {
            if (week < 20000101) return false;
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$character", character);
            command.Parameters.AddWithValue("$account", account);
            command.Parameters.AddWithValue("$week", week);
            command.CommandText = """
                INSERT INTO special_dungeon_usage(character_id,content,period,counter,stage,count)
                SELECT $character,'chn_weekdungeon',CAST($week AS TEXT),'weekly',300000215,1
                WHERE EXISTS(SELECT 1 FROM independent_weekly96_slot
                    WHERE account_id=$account AND character_id=$character AND week=$week AND mission=5)
                ON CONFLICT(character_id,content,period,counter,stage)
                DO UPDATE SET count=count+1 WHERE count<3
                """;
            if (command.ExecuteNonQuery() != 1) return false;
        }
		transaction.Commit();
		return true;
	}

	/// <summary>
	/// Persists the first ordinary-dungeon checkpoint after its settlement/card plan
	/// has been frozen. Ordinary admission is intentionally not persisted, so this
	/// is the one allowed initial snapshot outside the admission transaction.
	/// </summary>
	public bool SaveSettledOrdinary(long account, long character, AdventureCheckpoint checkpoint)
	{
		Validate(checkpoint);
		if (checkpoint.ExpectedRevision != -1 || checkpoint.Closed)
		{
			throw new ArgumentException("Initial ordinary settlement must be an open first snapshot", nameof(checkpoint));
		}

		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = connection.CreateCommand();
		command.Transaction = transaction;
		command.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		if (Convert.ToInt64(command.ExecuteScalar()) != 1)
		{
			return false;
		}

		command.Parameters.Clear();
		command.CommandText = "SELECT EXISTS(SELECT 1 FROM special_dungeon_member WHERE character_id=$character AND active=1)";
		command.Parameters.AddWithValue("$character", character);
		if (Convert.ToInt32(command.ExecuteScalar()) != 0)
		{
			return false;
		}

		command.Parameters.Clear();
		command.Parameters.AddWithValue("$character", character);
		command.Parameters.AddWithValue("$run", checkpoint.RunId);
		command.Parameters.AddWithValue("$payload", checkpoint.Payload);
		command.CommandText = "INSERT INTO character_adventure_state(character_id,run_id,revision,payload,closed)\r\nVALUES($character,$run,0,$payload,0)\r\nON CONFLICT(character_id) DO UPDATE SET run_id=$run,revision=0,payload=$payload,closed=0\r\nWHERE character_adventure_state.closed=1 AND character_adventure_state.run_id<>$run";
		if (command.ExecuteNonQuery() != 1 && !Matches(connection, transaction, character, checkpoint))
		{
			return false;
		}
		transaction.Commit();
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
