// SQLite character store. Characters belong to an account, one per slot.

using DnfServer.Game;
using DnfServer.Game.Characters;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class CharacterStore
{
    private readonly string _connectionString;

    public CharacterStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
    }

    public IReadOnlyList<Character> ListByAccount(int accountId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT character_id, account_id, slot, name, job, grow_type, level, town_id, area_id, x, y, exp FROM characters WHERE account_id = @aid ORDER BY slot;";
        cmd.Parameters.AddWithValue("@aid", accountId);
        var result = new List<Character>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new Character(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetInt32(2),
                reader.GetString(3),
                (byte)reader.GetInt32(4),
                (byte)reader.GetInt32(5),
                (byte)reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt64(11)));
        }
        return result;
    }

    // Bootstrap for testing: if the account has no characters yet, create
    // one default character (job 0, Lv.1, Elvenguard 38/0) with the
    // HF-proven fashion set (avatar slots 0-9) and starter equipment, so
    // a first login can enter the town immediately. Returns the created
    // character, or null when the account already has characters.
    // TODO: replace with a real character-create opcode when the client
    // creation flow is implemented.
    public Character? EnsureDefaultCharacter(int accountId, string accountMid)
    {
        if (ListByAccount(accountId).Count > 0)
            return null;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        string name = "test" + new string(accountMid.Where(char.IsLetterOrDigit).Take(4).ToArray());
        if (string.IsNullOrEmpty(name) || name == "test")
            name = "test1";
        cmd.CommandText = "INSERT INTO characters(account_id, slot, name, job, grow_type, level, town_id, area_id, x, y) VALUES(@aid, 0, @name, 0, 5, 1, 38, 0, 1677, 222); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("@aid", accountId);
        cmd.Parameters.AddWithValue("@name", name);
        long cid = (long)cmd.ExecuteScalar()!;
        // HF 云栖 fashion set (avatar 0-9) + starter equipment.
        (int Slot, long Item)[] rows =
        {
            (0, 412550259), (1, 412560179), (2, 412570139), (3, 412500218),
            (4, 412510190), (5, 412540195), (6, 412520176), (7, 412530161),
            (8, 412580084), (9, 401590136),
            (12, 101010912), (14, 10400), (15, 14400), (16, 12400), (17, 18400), (18, 16400),
        };
        foreach (var (slot, item) in rows)
        {
            using var icmd = conn.CreateCommand();
            icmd.Transaction = tx;
            icmd.CommandText = "INSERT INTO character_appearances(character_id, slot, item_id) VALUES(@cid, @slot, @item);";
            icmd.Parameters.AddWithValue("@cid", cid);
            icmd.Parameters.AddWithValue("@slot", slot);
            icmd.Parameters.AddWithValue("@item", item);
            icmd.ExecuteNonQuery();
        }
        tx.Commit();
        return GetById((int)cid);
    }

    public Character? GetById(int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT character_id, account_id, slot, name, job, grow_type, level, town_id, area_id, x, y, exp FROM characters WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new Character(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetString(3),
            (byte)reader.GetInt32(4),
            (byte)reader.GetInt32(5),
            (byte)reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt64(11));
    }

    // Grant exp to a character (kill or quest turn-in). Returns the
    // new total exp, the new level, and whether this gain leveled
    // the character up. Level never decreases: a character whose
    // level was set directly in the DB (tests bump characters to
    // Lv.40 with exp 0) keeps it until the exp-derived level
    // passes it. Level caps at Leveling.MaxLevel (100).
    public (long TotalExp, byte NewLevel, bool LeveledUp) AddExp(int characterId, long amount)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        long exp;
        byte level;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT exp, level FROM characters WHERE character_id = @cid;";
            cmd.Parameters.AddWithValue("@cid", characterId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("character not found");
            exp = reader.GetInt64(0);
            level = (byte)reader.GetInt32(1);
        }
        long total = Math.Max(0, exp + amount);
        int derived = Leveling.LevelForTotalExp(total);
        byte newLevel = (byte)Math.Max(level, Math.Min(derived, Leveling.MaxLevel));
        bool leveledUp = newLevel > level;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE characters SET exp = @exp, level = @lvl WHERE character_id = @cid;";
            cmd.Parameters.AddWithValue("@exp", total);
            cmd.Parameters.AddWithValue("@lvl", (int)newLevel);
            cmd.Parameters.AddWithValue("@cid", characterId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return (total, newLevel, leveledUp);
    }

    // Appearance rows, read from character_appearances. One row per worn
    // slot: avatar 0-11 (fashion) + equipment 12-25 + special 26+.
    // Callers filter by packet: subtype-0 (town SelfProfile) takes avatar
    // and special slots only (equipment 12-25 would crash the 37.8
    // client there); subtype-2 (roster) takes all rows.
    public IReadOnlyDictionary<int, IReadOnlyList<AppearanceRow>> LoadAppearances(IReadOnlyList<Character> characters)
    {
        var result = characters.ToDictionary(c => c.Id, _ => (IReadOnlyList<AppearanceRow>)Array.Empty<AppearanceRow>());
        if (characters.Count == 0)
            return result;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT character_id, slot, item_id, color1, color2, state, link_item_id FROM character_appearances WHERE character_id IN (" +
            string.Join(",", characters.Select(c => c.Id)) + ") ORDER BY character_id, slot;";
        var grouped = new Dictionary<int, List<AppearanceRow>>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            int cid = reader.GetInt32(0);
            var row = new AppearanceRow(
                (byte)reader.GetInt32(1),
                (uint)reader.GetInt64(2),
                (ushort)reader.GetInt32(3),
                (ushort)reader.GetInt32(4),
                (byte)reader.GetInt32(5),
                (uint)reader.GetInt64(6));
            if (!grouped.TryGetValue(cid, out var list))
                grouped[cid] = list = new List<AppearanceRow>();
            list.Add(row);
        }
        foreach (var (cid, list) in grouped)
            result[cid] = list;
        return result;
    }

    // Backpack: add count of an item to the character's inventory
    // (character_inventory). item_id 0 = gold. Creates the row on
    // first pickup, adds to the count afterwards.
    public void AddInventoryItem(int characterId, uint itemId, int count)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO character_inventory(character_id, item_id, count) VALUES(@cid, @item, @n)
            ON CONFLICT(character_id, item_id) DO UPDATE SET count = count + excluded.count;
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        cmd.Parameters.AddWithValue("@n", count);
        cmd.ExecuteNonQuery();
    }

    // Gold held by the character (inventory row item_id 0). 0 when
    // the character has never picked up gold.
    public uint GetGold(int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT count FROM character_inventory WHERE character_id = @cid AND item_id = 0;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : (uint)(long)value;
    }

    // Non-gold inventory rows, ordered by item id (for noti 14
    // UPDATE_ITEM_LIST). Empty when the character owns nothing yet.
    public IReadOnlyList<(uint ItemId, uint Count)> GetInventory(int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT item_id, count FROM character_inventory WHERE character_id = @cid AND item_id != 0 ORDER BY item_id;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        var result = new List<(uint, uint)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(((uint)reader.GetInt64(0), (uint)reader.GetInt64(1)));
        return result;
    }

    // True when the character owns the item: a backpack row with
    // count > 0, or a worn row in character_appearances (starter
    // equipment is worn, not in the backpack). Used by the
    // enhancement service: Kelly reinforces owned gear.
    public bool IsItemOwned(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM (
                SELECT 1 FROM character_inventory WHERE character_id = @cid AND item_id = @item AND count > 0
                UNION ALL
                SELECT 1 FROM character_appearances WHERE character_id = @cid AND item_id = @item
            );
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    // Current enhancement (+level) of one item for a character
    // (character_enhancements). 0 when never enhanced.
    public int GetEnhanceLevel(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT level FROM character_enhancements WHERE character_id = @cid AND item_id = @item;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : Convert.ToInt32(value);
    }

    // Attempts spent on one item (character_enhancements). 0 when
    // never attempted.
    public int GetEnhanceAttempts(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT attempts FROM character_enhancements WHERE character_id = @cid AND item_id = @item;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : Convert.ToInt32(value);
    }

    // Store the enhancement level + attempt count for one item
    // (upsert into character_enhancements).
    public void SetEnhanceLevel(int characterId, uint itemId, int level, int attempts)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO character_enhancements(character_id, item_id, level, attempts) VALUES(@cid, @item, @lvl, @att)
            ON CONFLICT(character_id, item_id) DO UPDATE SET level = excluded.level, attempts = excluded.attempts;
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        cmd.Parameters.AddWithValue("@lvl", level);
        cmd.Parameters.AddWithValue("@att", attempts);
        cmd.ExecuteNonQuery();
    }

    // Current amplification level of one item for a character
    // (character_amplifications). 0 when never amplified.
    public int GetAmplifyLevel(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT level FROM character_amplifications WHERE character_id = @cid AND item_id = @item;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : Convert.ToInt32(value);
    }

    // Attempts spent amplifying one item (character_amplifications).
    // 0 when never attempted.
    public int GetAmplifyAttempts(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT attempts FROM character_amplifications WHERE character_id = @cid AND item_id = @item;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        object? value = cmd.ExecuteScalar();
        return value == null ? 0 : Convert.ToInt32(value);
    }

    // Store the amplification level + attempt count for one item
    // (upsert into character_amplifications).
    public void SetAmplifyLevel(int characterId, uint itemId, int level, int attempts)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO character_amplifications(character_id, item_id, level, attempts) VALUES(@cid, @item, @lvl, @att)
            ON CONFLICT(character_id, item_id) DO UPDATE SET level = excluded.level, attempts = excluded.attempts;
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        cmd.Parameters.AddWithValue("@lvl", level);
        cmd.Parameters.AddWithValue("@att", attempts);
        cmd.ExecuteNonQuery();
    }

    // Remove an item from a character entirely (a shattered item):
    // the backpack row, the worn appearance row (starter equipment
    // is worn, not in the backpack), and both the reinforcement and
    // amplification records for it. One transaction.
    // Count-model limitation: the inventory holds one row per item
    // id, so breaking removes every copy of that id the character
    // holds -- the model cannot tell the enhanced copy apart from
    // the others.
    public void RemoveItem(int characterId, uint itemId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM character_inventory WHERE character_id = @cid AND item_id = @item;
            DELETE FROM character_appearances WHERE character_id = @cid AND item_id = @item;
            DELETE FROM character_enhancements WHERE character_id = @cid AND item_id = @item;
            DELETE FROM character_amplifications WHERE character_id = @cid AND item_id = @item;
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        cmd.Parameters.AddWithValue("@item", (long)itemId);
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // True when any account already owns a character with this exact
    // name (global uniqueness -- names are checked across accounts,
    // same as the 37.8 handler's GetByName check).
    public bool IsNameTaken(string name)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM characters WHERE name = @name;";
        cmd.Parameters.AddWithValue("@name", name);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public int CountByAccount(int accountId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM characters WHERE account_id = @aid;";
        cmd.Parameters.AddWithValue("@aid", accountId);
        return (int)(long)cmd.ExecuteScalar()!;
    }

    // Create a character from a real create request (S4 op5): first
    // free slot (0..16), Lv.1, Elvenguard 38/0 (1677,222), starter
    // equipment only -- NO fashion rows (empty appearance). Throws
    // InvalidOperationException("full") when the account already has
    // MaxCharactersPerAccount characters. The caller checks the
    // name for duplicates first (no UNIQUE constraint on name).
    public Character CreateCharacter(int accountId, string name, byte job, byte growType)
    {
        const int maxSlots = 17;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        var usedSlots = new HashSet<int>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT slot FROM characters WHERE account_id = @aid;";
            cmd.Parameters.AddWithValue("@aid", accountId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                usedSlots.Add(reader.GetInt32(0));
        }
        int slot = -1;
        for (int i = 0; i < maxSlots; i++)
        {
            if (!usedSlots.Contains(i))
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            throw new InvalidOperationException("full");
        long cid;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO characters(account_id, slot, name, job, grow_type, level, town_id, area_id, x, y) VALUES(@aid, @slot, @name, @job, @grow, 1, 38, 0, 1677, 222); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@aid", accountId);
            cmd.Parameters.AddWithValue("@slot", slot);
            cmd.Parameters.AddWithValue("@name", name);
            cmd.Parameters.AddWithValue("@job", (int)job);
            cmd.Parameters.AddWithValue("@grow", (int)growType);
            cid = (long)cmd.ExecuteScalar()!;
        }
        // Starter equipment only (same 6 rows as the default
        // character). No fashion rows -- a new character wears
        // nothing until the player equips it.
        foreach (var row in DnfServer.Game.Characters.CreateCharacter.StarterEquipment)
        {
            using var icmd = conn.CreateCommand();
            icmd.Transaction = tx;
            icmd.CommandText = "INSERT INTO character_appearances(character_id, slot, item_id) VALUES(@cid, @slot, @item);";
            icmd.Parameters.AddWithValue("@cid", cid);
            icmd.Parameters.AddWithValue("@slot", row.Slot);
            icmd.Parameters.AddWithValue("@item", row.ItemId);
            icmd.ExecuteNonQuery();
        }
        tx.Commit();
        return GetById((int)cid)!;
    }
}
