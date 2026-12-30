using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record SeasonLevelState(
    long AccountId,
    uint Season,
    uint Experience,
    uint ClaimedRewards,
    uint Acquisitions,
    uint Revision);

public sealed record SeasonWeekRow(
    uint SourceId,
    uint SourceType,
    byte ClientSource,
    uint Count,
    uint Experience,
    uint BonusExperience);

public sealed record SeasonOathHistoryRow(uint ItemId, uint CreatedAt, byte[] CharacterName);

public enum SeasonLevelSetStatus
{
    Updated,
    Unchanged,
    DowngradeRequired
}

public sealed record SeasonLevelSetResult(
    SeasonLevelSetStatus Status,
    SeasonLevelState State,
    uint CurrentLevel);

public sealed class SqliteSeasonStore(SqliteConnectionFactory factory)
{
    public static void EnsureTables(SqliteConnection db)
    {
        using SqliteTransaction tx = db.BeginTransaction();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS account_season_level(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                season INTEGER NOT NULL CHECK(season > 0),
                experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0),
                claimed_rewards INTEGER NOT NULL DEFAULT 0 CHECK(claimed_rewards >= 0),
                acquisitions INTEGER NOT NULL DEFAULT 0 CHECK(acquisitions >= 0),
                revision INTEGER NOT NULL DEFAULT 0 CHECK(revision >= 0),
                PRIMARY KEY(account_id, season));
            CREATE TABLE IF NOT EXISTS account_season_week(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                season INTEGER NOT NULL CHECK(season > 0),
                week TEXT NOT NULL,
                source_id INTEGER NOT NULL CHECK(source_id >= 0),
                source_type INTEGER NOT NULL CHECK(source_type BETWEEN 1 AND 6),
                client_source INTEGER NOT NULL CHECK(client_source IN (0, 1)),
                count INTEGER NOT NULL DEFAULT 0 CHECK(count >= 0),
                experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0),
                bonus_experience INTEGER NOT NULL DEFAULT 0 CHECK(bonus_experience >= 0),
                PRIMARY KEY(account_id, season, week, source_id, source_type, client_source));
            CREATE TABLE IF NOT EXISTS account_season_credit(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                season INTEGER NOT NULL CHECK(season > 0),
                event_key TEXT NOT NULL,
                character_id INTEGER NOT NULL,
                source_id INTEGER NOT NULL CHECK(source_id >= 0),
                source_type INTEGER NOT NULL CHECK(source_type BETWEEN 1 AND 6),
                client_source INTEGER NOT NULL CHECK(client_source IN (0, 1)),
                difficulty INTEGER NOT NULL DEFAULT 0,
                count INTEGER NOT NULL DEFAULT 0 CHECK(count >= 0),
                bonus_percent INTEGER NOT NULL DEFAULT 0,
                require_full INTEGER NOT NULL DEFAULT 0 CHECK(require_full IN (0, 1)),
                week TEXT NOT NULL,
                experience INTEGER NOT NULL DEFAULT 0 CHECK(experience >= 0),
                PRIMARY KEY(account_id, season, event_key));
            CREATE TABLE IF NOT EXISTS account_season_oath(
                account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                season INTEGER NOT NULL CHECK(season > 0),
                ordinal INTEGER NOT NULL CHECK(ordinal > 0),
                item_id INTEGER NOT NULL CHECK(item_id > 0),
                created_at INTEGER NOT NULL CHECK(created_at >= 0),
                character_name BLOB NOT NULL,
                PRIMARY KEY(account_id, season, ordinal));
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public SeasonLevelState ReadOrCreate(long account, uint season)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        EnsureRow(db, tx, account, season);
        SeasonLevelState state = ReadState(db, tx, account, season)
            ?? throw new InvalidOperationException("CN season state was not created");
        tx.Commit();
        return state;
    }

    public SeasonLevelState? Read(long account, uint season)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction();
        return ReadState(db, tx, account, season);
    }

    public IReadOnlyList<SeasonWeekRow> ReadWeek(long account, uint season, string week)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT source_id, source_type, client_source, count, experience, bonus_experience
            FROM account_season_week
            WHERE account_id=$a AND season=$s AND week=$w
            ORDER BY source_type, source_id, client_source
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$s", season);
        cmd.Parameters.AddWithValue("$w", week);
        var rows = new List<SeasonWeekRow>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new SeasonWeekRow(
                checked((uint)reader.GetInt64(0)),
                checked((uint)reader.GetInt64(1)),
                checked((byte)reader.GetInt64(2)),
                checked((uint)reader.GetInt64(3)),
                checked((uint)reader.GetInt64(4)),
                checked((uint)reader.GetInt64(5))));
        }
        return rows;
    }

    public IReadOnlyList<SeasonOathHistoryRow> ReadOathHistory(long account, uint season)
    {
        using SqliteConnection db = factory.Open();
        using SqliteCommand cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT item_id, created_at, character_name
            FROM account_season_oath
            WHERE account_id=$a AND season=$s
            ORDER BY ordinal
            LIMIT 1000
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$s", season);
        var rows = new List<SeasonOathHistoryRow>();
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new SeasonOathHistoryRow(
                checked((uint)reader.GetInt64(0)),
                checked((uint)reader.GetInt64(1)),
                (byte[])reader[2]));
        }
        return rows;
    }

    // A top-up-only plan is a complete reward. Commit the claim only if every
    // original stack still matches and every new slot can be filled.
    private static bool Deliver(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string prefix, CashShopDelivery[] newItems, InventoryStackUpdate[] updates)
    {
        if (newItems.Length == 0 && updates.Length == 0) return false;
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$account", account);
        cmd.Parameters.AddWithValue("$character", character);
        cmd.CommandText = "SELECT 1 FROM character WHERE account_id=$account AND character_id=$character";
        if (cmd.ExecuteScalar() == null) return false;

        InventoryStackUpdates.Validate(updates);
        if (!InventoryStackUpdates.Apply(db, tx, character, updates)) return false;
        for (int i = 0; i < newItems.Length; i++)
        {
            CashShopDelivery item = newItems[i];
            if (item.State.Length != 212 || item.Address.Slot < 0) return false;
            using SqliteCommand insert = db.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary,fusion,avatar_suffix)
                SELECT $c,$key,$item,$space,$slot,$state,$sockets,$aux,$fusion,$suffix
                WHERE NOT EXISTS (SELECT 1 FROM account_material_source WHERE character_id=$c AND grant_key=$key)
                  AND NOT EXISTS (SELECT 1 FROM storage_grant_origin WHERE account_id=$a AND character_id=$c AND grant_key=$key)
                ON CONFLICT DO NOTHING
                """;
            insert.Parameters.AddWithValue("$a", account);
            insert.Parameters.AddWithValue("$c", character);
            insert.Parameters.AddWithValue("$key", $"{prefix}:{i}");
            insert.Parameters.AddWithValue("$item", item.Item);
            insert.Parameters.AddWithValue("$space", item.Address.Space);
            insert.Parameters.AddWithValue("$slot", item.Address.Slot);
            insert.Parameters.AddWithValue("$state", item.State);
            insert.Parameters.AddWithValue("$sockets", item.Sockets);
            insert.Parameters.AddWithValue("$aux", item.Auxiliary);
            insert.Parameters.AddWithValue("$fusion", item.Fusion ?? Array.Empty<byte>());
            insert.Parameters.AddWithValue("$suffix", (long)item.AvatarSuffix);
            if (insert.ExecuteNonQuery() != 1) return false;
        }
        SqliteAccountMaterialStore.Normalize(db, tx, account);
        return true;
    }

    public SeasonLevelState? ClaimStage(long account, long character, uint season, uint bitMask, uint requiredLevel,
        Func<uint, uint> levelOf, CashShopDelivery[] newItems, InventoryStackUpdate[] updates)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        EnsureRow(db, tx, account, season);
        SeasonLevelState state = ReadState(db, tx, account, season)!;
        if ((state.ClaimedRewards & bitMask) != 0 || levelOf(state.Experience) < requiredLevel)
        {
            return null;
        }
        uint claimed = state.ClaimedRewards | bitMask;
        uint revision = state.Revision + 1;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE account_season_level
                SET claimed_rewards=$claimed, revision=$revision
                WHERE account_id=$a AND season=$s AND revision=$old
                """;
            cmd.Parameters.AddWithValue("$claimed", claimed);
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.Parameters.AddWithValue("$old", state.Revision);
            if (cmd.ExecuteNonQuery() != 1)
            {
                return null;
            }
        }
        if (!Deliver(db, tx, account, character, $"season-stage:{account}:{season}:{requiredLevel}", newItems, updates))
            return null;
        tx.Commit();
        return state with { ClaimedRewards = claimed, Revision = revision };
    }

    public SeasonLevelState? AcquireOath(
        long account,
        long character,
        uint season,
        uint maxAcquisitions,
        Func<uint, uint> acquisitionCount,
        CashShopDelivery oath,
        byte[] characterName,
        uint createdAt)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        EnsureRow(db, tx, account, season);
        SeasonLevelState state = ReadState(db, tx, account, season)!;
        if (state.Acquisitions >= maxAcquisitions || acquisitionCount(state.Experience) <= state.Acquisitions)
        {
            return null;
        }
        if (oath.Item == 0 || characterName.Length == 0)
        {
            return null;
        }
        uint acquisitions = state.Acquisitions + 1;
        uint revision = state.Revision + 1;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE account_season_level
                SET acquisitions=$acq, revision=$revision
                WHERE account_id=$a AND season=$s AND revision=$old
                  AND NOT EXISTS (SELECT 1 FROM character_item WHERE character_id=$character AND item_id=$item)
                """;
            cmd.Parameters.AddWithValue("$character", character);
            cmd.Parameters.AddWithValue("$item", oath.Item);
            cmd.Parameters.AddWithValue("$acq", acquisitions);
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.Parameters.AddWithValue("$old", state.Revision);
            if (cmd.ExecuteNonQuery() != 1)
            {
                return null;
            }

            cmd.Parameters.Clear();
            cmd.CommandText = """
                INSERT INTO account_season_oath(account_id, season, ordinal, item_id, created_at, character_name)
                VALUES($a, $s, $ordinal, $i, $t, $name)
                """;
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.Parameters.AddWithValue("$ordinal", acquisitions);
            cmd.Parameters.AddWithValue("$i", oath.Item);
            cmd.Parameters.AddWithValue("$t", createdAt);
            cmd.Parameters.AddWithValue("$name", characterName);
            if (cmd.ExecuteNonQuery() != 1) return null;
        }
        if (!Deliver(db, tx, account, character, $"season-oath:{account}:{season}:{acquisitions}", [oath], []))
            return null;
        tx.Commit();
        return state with { Acquisitions = acquisitions, Revision = revision };
    }

    public SeasonLevelState? AddWeekExperience(
        long account,
        uint season,
        string week,
        long characterId,
        uint sourceId,
        uint sourceType,
        byte clientSource,
        uint count,
        uint experience,
        uint bonusExperience,
        uint difficulty,
        uint bonusPercent,
        string eventKey)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand credit = db.CreateCommand())
        {
            credit.Transaction = tx;
            credit.CommandText = """
                INSERT OR IGNORE INTO account_season_credit(
                    account_id, season, event_key, character_id, source_id, source_type, client_source,
                    difficulty, count, bonus_percent, require_full, week, experience)
                VALUES($a, $s, $key, $c, $id, $type, $cs, $difficulty, $count, $bonusPercent, 0, $week, $exp)
                """;
            credit.Parameters.AddWithValue("$a", account);
            credit.Parameters.AddWithValue("$s", season);
            credit.Parameters.AddWithValue("$key", eventKey);
            credit.Parameters.AddWithValue("$c", characterId);
            credit.Parameters.AddWithValue("$id", sourceId);
            credit.Parameters.AddWithValue("$type", sourceType);
            credit.Parameters.AddWithValue("$cs", clientSource);
            credit.Parameters.AddWithValue("$difficulty", difficulty);
            credit.Parameters.AddWithValue("$count", count);
            credit.Parameters.AddWithValue("$bonusPercent", bonusPercent);
            credit.Parameters.AddWithValue("$week", week);
            credit.Parameters.AddWithValue("$exp", experience);
            if (credit.ExecuteNonQuery() != 1)
            {
                return null;
            }
        }
        EnsureRow(db, tx, account, season);
        SeasonLevelState state = ReadState(db, tx, account, season)!;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO account_season_week(
                    account_id, season, week, source_id, source_type, client_source, count, experience, bonus_experience)
                VALUES($a, $s, $week, $id, $type, $cs, $count, $exp, $bonus)
                ON CONFLICT(account_id, season, week, source_id, source_type, client_source) DO UPDATE SET
                    count=count + excluded.count,
                    experience=experience + excluded.experience,
                    bonus_experience=bonus_experience + excluded.bonus_experience
                """;
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.Parameters.AddWithValue("$week", week);
            cmd.Parameters.AddWithValue("$id", sourceId);
            cmd.Parameters.AddWithValue("$type", sourceType);
            cmd.Parameters.AddWithValue("$cs", clientSource);
            cmd.Parameters.AddWithValue("$count", count);
            cmd.Parameters.AddWithValue("$exp", experience);
            cmd.Parameters.AddWithValue("$bonus", bonusExperience);
            cmd.ExecuteNonQuery();
        }
        uint total = experience + bonusExperience;
        uint newExperience = checked(state.Experience + total);
        uint revision = state.Revision + 1;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE account_season_level
                SET experience=$exp, revision=$revision
                WHERE account_id=$a AND season=$s
                """;
            cmd.Parameters.AddWithValue("$exp", newExperience);
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return state with { Experience = newExperience, Revision = revision };
    }

    public SeasonLevelState SetExperience(long account, uint season, uint experience)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        EnsureRow(db, tx, account, season);
        SeasonLevelState state = ReadState(db, tx, account, season)!;
        uint revision = state.Revision + 1;
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE account_season_level
                SET experience=$exp, revision=$revision
                WHERE account_id=$a AND season=$s
                """;
            cmd.Parameters.AddWithValue("$exp", experience);
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return state with { Experience = experience, Revision = revision };
    }

    public SeasonLevelSetResult SetLevelExperience(
        long account,
        uint season,
        uint targetLevel,
        uint targetExperience,
        Func<uint, uint> levelOf,
        bool confirmDowngrade)
    {
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        SeasonLevelState? existing = ReadState(db, tx, account, season);
        if (existing == null)
        {
            if (targetLevel <= 1)
            {
                return new SeasonLevelSetResult(
                    SeasonLevelSetStatus.Unchanged,
                    new SeasonLevelState(account, season, 0, 0, 0, 0),
                    1u);
            }
            EnsureRow(db, tx, account, season);
            existing = ReadState(db, tx, account, season)!;
        }

        uint currentLevel = levelOf(existing.Experience);
        if (targetLevel == currentLevel)
        {
            return new SeasonLevelSetResult(SeasonLevelSetStatus.Unchanged, existing, currentLevel);
        }
        if (targetLevel < currentLevel && !confirmDowngrade)
        {
            return new SeasonLevelSetResult(SeasonLevelSetStatus.DowngradeRequired, existing, currentLevel);
        }

        uint revision = checked(existing.Revision + 1);
        using (SqliteCommand cmd = db.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE account_season_level
                SET experience=$exp, revision=$revision
                WHERE account_id=$a AND season=$s AND revision=$old
                """;
            cmd.Parameters.AddWithValue("$exp", targetExperience);
            cmd.Parameters.AddWithValue("$revision", revision);
            cmd.Parameters.AddWithValue("$a", account);
            cmd.Parameters.AddWithValue("$s", season);
            cmd.Parameters.AddWithValue("$old", existing.Revision);
            if (cmd.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("Season level revision conflicted during update.");
            }
        }
        tx.Commit();
        return new SeasonLevelSetResult(
            SeasonLevelSetStatus.Updated,
            existing with { Experience = targetExperience, Revision = revision },
            currentLevel);
    }

    /// <summary>
    /// 修复旧版本将 legion(3)/raid(4) 误写为槽位号 2/3 的每周经验明细行，幂等且保留既有累计。
    /// </summary>
    public int RepairWeeklySourceTypes(uint season, IEnumerable<uint> legionRaidAreas, IEnumerable<uint> raidAreas)
    {
        uint[] raids = raidAreas as uint[] ?? [.. raidAreas];
        uint[] legions = legionRaidAreas as uint[] ?? [.. legionRaidAreas];
        if (raids.Length == 0 && legions.Length == 0) return 0;
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        int repaired = 0;
        // 先修 raid (3 -> 4)，再修 legion (2 -> 3)，避免 2->3 与原 3 冲突。
        foreach (uint raidArea in raids)
            repaired += MigrateWeekSourceType(db, tx, season, raidArea, oldType: 3, newType: 4);
        foreach (uint legionArea in legions)
            repaired += MigrateWeekSourceType(db, tx, season, legionArea, oldType: 2, newType: 3);
        tx.Commit();
        return repaired;
    }

    private static int MigrateWeekSourceType(SqliteConnection db, SqliteTransaction tx, uint season, uint sourceId, uint oldType, uint newType)
    {
        var rows = new List<(long AccountId, string Week, byte ClientSource, uint Count, uint Experience, uint Bonus)>();
        using (SqliteCommand select = db.CreateCommand())
        {
            select.Transaction = tx;
            select.CommandText = """
                SELECT account_id, week, client_source, count, experience, bonus_experience
                FROM account_season_week
                WHERE season=$s AND source_id=$id AND source_type=$old
                """;
            select.Parameters.AddWithValue("$s", season);
            select.Parameters.AddWithValue("$id", sourceId);
            select.Parameters.AddWithValue("$old", oldType);
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    checked((byte)reader.GetInt64(2)),
                    checked((uint)reader.GetInt64(3)),
                    checked((uint)reader.GetInt64(4)),
                    checked((uint)reader.GetInt64(5))));
            }
        }
        if (rows.Count == 0) return 0;
        foreach (var row in rows)
        {
            using (SqliteCommand upsert = db.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = """
                    INSERT INTO account_season_week(
                        account_id, season, week, source_id, source_type, client_source, count, experience, bonus_experience)
                    VALUES($a, $s, $w, $id, $new, $cs, $count, $exp, $bonus)
                    ON CONFLICT(account_id, season, week, source_id, source_type, client_source) DO UPDATE SET
                        count=count + excluded.count,
                        experience=experience + excluded.experience,
                        bonus_experience=bonus_experience + excluded.bonus_experience
                    """;
                upsert.Parameters.AddWithValue("$a", row.AccountId);
                upsert.Parameters.AddWithValue("$s", season);
                upsert.Parameters.AddWithValue("$w", row.Week);
                upsert.Parameters.AddWithValue("$id", sourceId);
                upsert.Parameters.AddWithValue("$new", newType);
                upsert.Parameters.AddWithValue("$cs", row.ClientSource);
                upsert.Parameters.AddWithValue("$count", row.Count);
                upsert.Parameters.AddWithValue("$exp", row.Experience);
                upsert.Parameters.AddWithValue("$bonus", row.Bonus);
                upsert.ExecuteNonQuery();
            }
            using (SqliteCommand del = db.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM account_season_week
                    WHERE account_id=$a AND season=$s AND week=$w AND source_id=$id AND source_type=$old AND client_source=$cs
                    """;
                del.Parameters.AddWithValue("$a", row.AccountId);
                del.Parameters.AddWithValue("$s", season);
                del.Parameters.AddWithValue("$w", row.Week);
                del.Parameters.AddWithValue("$id", sourceId);
                del.Parameters.AddWithValue("$old", oldType);
                del.Parameters.AddWithValue("$cs", row.ClientSource);
                del.ExecuteNonQuery();
            }
            using (SqliteCommand updCredit = db.CreateCommand())
            {
                updCredit.Transaction = tx;
                updCredit.CommandText = """
                    UPDATE account_season_credit
                    SET source_type=$new
                    WHERE account_id=$a AND season=$s AND source_id=$id AND source_type=$old
                    """;
                updCredit.Parameters.AddWithValue("$new", newType);
                updCredit.Parameters.AddWithValue("$a", row.AccountId);
                updCredit.Parameters.AddWithValue("$s", season);
                updCredit.Parameters.AddWithValue("$id", sourceId);
                updCredit.Parameters.AddWithValue("$old", oldType);
                updCredit.ExecuteNonQuery();
            }
        }
        return rows.Count;
    }

    private static void EnsureRow(SqliteConnection db, SqliteTransaction tx, long account, uint season)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO account_season_level(account_id, season, experience, claimed_rewards, acquisitions, revision)
            VALUES($a, $s, 0, 0, 0, 0)
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$s", season);
        cmd.ExecuteNonQuery();
    }

    private static SeasonLevelState? ReadState(SqliteConnection db, SqliteTransaction tx, long account, uint season)
    {
        using SqliteCommand cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT experience, claimed_rewards, acquisitions, revision
            FROM account_season_level
            WHERE account_id=$a AND season=$s
            """;
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$s", season);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new SeasonLevelState(
            account,
            season,
            checked((uint)reader.GetInt64(0)),
            checked((uint)reader.GetInt64(1)),
            checked((uint)reader.GetInt64(2)),
            checked((uint)reader.GetInt64(3)));
    }
}
