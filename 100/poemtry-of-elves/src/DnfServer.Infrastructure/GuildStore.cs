// SQLite guild store: guilds + guild_members. Tables are created in
// AccountStore.EnsureSchema (the single schema entry point).
//   guilds: one row per guild; name UNIQUE; the master is a character.
//   guild_members: one row per member; character_id PRIMARY KEY, so a
//   character can be in at most one guild (DNF rule, enforced by the
//   key, not just by code). grade 0 = master, 1 = member (see
//   GuildGrades; sub-master is a later step).
// Member details (name/job/level/grow) are read from the characters
// table by JOIN, so ListMembers needs no extra CharacterStore call.

using DnfServer.Game.Guild;
using Microsoft.Data.Sqlite;

namespace DnfServer.Infrastructure;

public sealed class GuildStore
{
    private readonly string _connectionString;

    public GuildStore(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
    }

    public bool IsNameTaken(string name)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM guilds WHERE name = @name;";
        cmd.Parameters.AddWithValue("@name", name);
        return (long)cmd.ExecuteScalar()! > 0;
    }

    public Guild? GetById(int guildId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT guild_id, name, master_character_id, level FROM guilds WHERE guild_id = @gid;";
        cmd.Parameters.AddWithValue("@gid", guildId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new Guild(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3));
    }

    public Guild? GetByName(string name)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT guild_id, name, master_character_id, level FROM guilds WHERE name = @name;";
        cmd.Parameters.AddWithValue("@name", name);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new Guild(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3));
    }

    // The guild a character belongs to, if any.
    public Guild? GetByCharacter(int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT g.guild_id, g.name, g.master_character_id, g.level
            FROM guilds g JOIN guild_members m ON m.guild_id = g.guild_id
            WHERE m.character_id = @cid;
            """;
        cmd.Parameters.AddWithValue("@cid", characterId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return null;
        return new Guild(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3));
    }

    public int MemberCount(int guildId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM guild_members WHERE guild_id = @gid;";
        cmd.Parameters.AddWithValue("@gid", guildId);
        return (int)(long)cmd.ExecuteScalar()!;
    }

    // Members in join order (master first: the master is the first
    // row inserted at creation). Each entry carries the character's
    // live name/job/level/grow from the characters table.
    public IReadOnlyList<(int CharacterId, byte Level, byte Job, byte GrowType, string Name, byte Grade)> ListMembers(int guildId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.character_id, c.level, c.job, c.grow_type, c.name, m.grade
            FROM guild_members m JOIN characters c ON c.character_id = m.character_id
            WHERE m.guild_id = @gid
            ORDER BY m.rowid;
            """;
        cmd.Parameters.AddWithValue("@gid", guildId);
        var list = new List<(int, byte, byte, byte, string, byte)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add((reader.GetInt32(0), (byte)reader.GetInt32(1), (byte)reader.GetInt32(2), (byte)reader.GetInt32(3), reader.GetString(4), (byte)reader.GetInt32(5)));
        return list;
    }

    // Create a guild with `masterCharacterId` as its master (grade 0).
    // Null when the name is invalid/taken, the master is already in a
    // guild, or the master character does not exist. The guild row +
    // the master member row are written in one transaction.
    public Guild? Create(string name, int masterCharacterId)
    {
        if (!GuildPackets.IsValidName(name))
            return null;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM guild_members WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@cid", masterCharacterId);
        if ((long)cmd.ExecuteScalar()! > 0)
            return null;
        cmd.CommandText = "SELECT COUNT(*) FROM characters WHERE character_id = @cid;";
        if ((long)cmd.ExecuteScalar()! == 0)
            return null;
        cmd.CommandText = "INSERT INTO guilds(name, master_character_id, level) VALUES(@name, @master, 1);";
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@master", masterCharacterId);
        try
        {
            if (cmd.ExecuteNonQuery() != 1)
                return null;
        }
        catch (SqliteException)
        {
            return null; // duplicate name (UNIQUE) or other constraint
        }
        cmd.CommandText = "SELECT last_insert_rowid();";
        int guildId = (int)(long)cmd.ExecuteScalar()!;
        cmd.CommandText = "INSERT INTO guild_members(guild_id, character_id, grade) VALUES(@gid, @cid, 0);";
        cmd.Parameters.AddWithValue("@gid", guildId);
        if (cmd.ExecuteNonQuery() != 1)
            return null;
        tx.Commit();
        return new Guild(guildId, name, masterCharacterId, 1);
    }

    // Add a character to a guild as a plain member (grade 1). False
    // when the guild does not exist, the guild is full, or the
    // character is already in a guild.
    public bool Join(int guildId, int characterId)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM guilds WHERE guild_id = @gid;";
        cmd.Parameters.AddWithValue("@gid", guildId);
        if ((long)cmd.ExecuteScalar()! == 0)
            return false;
        cmd.CommandText = "SELECT COUNT(*) FROM guild_members WHERE guild_id = @gid;";
        if ((long)cmd.ExecuteScalar()! >= GuildRules.MaxMembers)
            return false;
        cmd.CommandText = "SELECT COUNT(*) FROM guild_members WHERE character_id = @cid;";
        cmd.Parameters.AddWithValue("@cid", characterId);
        if ((long)cmd.ExecuteScalar()! > 0)
            return false;
        cmd.CommandText = "INSERT INTO guild_members(guild_id, character_id, grade) VALUES(@gid, @cid, 1);";
        return cmd.ExecuteNonQuery() == 1 && Commit(tx);
    }

    private static bool Commit(SqliteTransaction tx)
    {
        tx.Commit();
        return true;
    }

    // Remove a character from their guild. Returns the guild they left
    // plus whether the guild was disbanded (true when the MASTER
    // leaves: a guild without its master is deleted with all members).
    // Null when the character is in no guild.
    public (Guild Guild, bool Disbanded)? Leave(int characterId)
    {
        Guild? guild = GetByCharacter(characterId);
        if (guild == null)
            return null;
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        bool disbanded = guild.MasterCharacterId == characterId;
        if (disbanded)
        {
            cmd.CommandText = "DELETE FROM guild_members WHERE guild_id = @gid;";
            cmd.Parameters.AddWithValue("@gid", guild.Id);
            cmd.ExecuteNonQuery();
            cmd.CommandText = "DELETE FROM guilds WHERE guild_id = @gid;";
            cmd.ExecuteNonQuery();
        }
        else
        {
            cmd.CommandText = "DELETE FROM guild_members WHERE character_id = @cid;";
            cmd.Parameters.AddWithValue("@cid", characterId);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        return (guild, disbanded);
    }
}
