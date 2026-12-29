using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>[SERVER_POLICY] Count one committed C18 material operation, never requested quantity or free use.</summary>
internal sealed class Cn115TitleSharedMaterialUse(SqliteConnectionFactory factory, Cn115TitleMoveCandidateStore titles,
    PvfContentStore content, PvfTitleCollectionCatalog catalog, Cn115TitleUseRuleset rules)
{
    public const int Quest = 6532;
    public const uint Material = 3037;
    private Cn115TitleUseRule Rule => rules.Rules.Single();

    public void InstallSchema()
    {
        using var db = factory.Open(); using var tx = db.BeginTransaction(deferred: false); using var c = db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = """
            CREATE TABLE IF NOT EXISTS title_shared_use_fact(
              character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
              operation_key TEXT NOT NULL,request_hash BLOB NOT NULL CHECK(length(request_hash)=32),
              item_id INTEGER NOT NULL CHECK(item_id=3037),actor_level INTEGER NOT NULL,
              rule_hash TEXT NOT NULL,created_at INTEGER NOT NULL,
              PRIMARY KEY(character_id,operation_key),
              FOREIGN KEY(character_id,operation_key) REFERENCES character_item_use(character_id,operation_key) ON DELETE RESTRICT);
            CREATE TABLE IF NOT EXISTS title_shared_use_complete(
              character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
              quest_id INTEGER NOT NULL CHECK(quest_id=6532),rule_hash TEXT NOT NULL,item_id INTEGER NOT NULL,
              completing_operation_key TEXT NOT NULL,completed_at INTEGER NOT NULL,
              PRIMARY KEY(character_id,quest_id),
              FOREIGN KEY(character_id,completing_operation_key) REFERENCES title_shared_use_fact(character_id,operation_key) ON DELETE RESTRICT);
            """;
        c.ExecuteNonQuery(); tx.Commit();
    }

    private static SqliteCommand Cmd(SqliteConnection db, SqliteTransaction tx, string sql, long account, long character)
    {
        var c=db.CreateCommand(); c.Transaction=tx; c.CommandText=sql;
        c.Parameters.AddWithValue("$a",account); c.Parameters.AddWithValue("$c",character); return c;
    }

    public bool Apply(SqliteConnection db, SqliteTransaction tx, long account, long character,
        string operation, byte[] identity)
    {
        if (!ReferenceEquals(tx.Connection, db) || !string.Equals(Path.GetFullPath(db.DataSource), factory.DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Material title requires authoritative transaction");
        byte[] hash=SHA256.HashData(identity); int level;
        using (var c=Cmd(db,tx,"SELECT c.level,r.request_hash FROM character c JOIN character_item_use r ON r.character_id=c.character_id WHERE c.account_id=$a AND c.character_id=$c AND r.operation_key=$k",account,character))
        {
            c.Parameters.AddWithValue("$k",operation); using var row=c.ExecuteReader();
            if (!row.Read() || !row.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(hash)) throw new InvalidDataException("Material title receipt mismatch");
            level=row.GetInt32(0); if (level is < 1 or > 150) throw new InvalidDataException("Material title actor level");
        }
        if (level < Rule.MinimumLevel || level > Rule.MaximumLevel) return true;
        if (Cn115TitleGrantedProgress.Read(db,tx,content,catalog,account,character,Quest) is { Completed: true }) return true;
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var c=Cmd(db,tx,"INSERT INTO title_shared_use_fact(character_id,operation_key,request_hash,item_id,actor_level,rule_hash,created_at) VALUES($c,$k,$h,3037,$level,$rule,$now)",account,character))
        {
            c.Parameters.AddWithValue("$k",operation); c.Parameters.AddWithValue("$h",hash); c.Parameters.AddWithValue("$level",level);
            c.Parameters.AddWithValue("$rule",Rule.Hash); c.Parameters.AddWithValue("$now",now); c.ExecuteNonQuery();
        }
        using (var c=Cmd(db,tx,"SELECT 1 FROM title_shared_use_complete WHERE character_id=$c AND quest_id=6532",account,character))
            if (c.ExecuteScalar() != null) return true;
        int remaining=Rule.Required;
        using (var c=Cmd(db,tx,"SELECT ruleset_hash,required,remaining FROM title_use_progress WHERE character_id=$c AND quest_id=6532",account,character))
        using (var row=c.ExecuteReader()) if (row.Read())
        {
            if (row.GetString(0)!=Rule.Hash || row.GetInt32(1)!=Rule.Required || row.GetInt32(2) is < 1 or > 10000)
                throw new InvalidDataException("Material title rule migration required");
            remaining=row.GetInt32(2);
        }
        if (--remaining > 0)
        {
            using var c=Cmd(db,tx,"INSERT INTO title_use_progress(character_id,quest_id,ruleset_hash,required,remaining) VALUES($c,6532,$rule,$required,$remaining) ON CONFLICT(character_id,quest_id) DO UPDATE SET remaining=excluded.remaining",account,character);
            c.Parameters.AddWithValue("$rule",Rule.Hash); c.Parameters.AddWithValue("$required",Rule.Required); c.Parameters.AddWithValue("$remaining",remaining); c.ExecuteNonQuery();
        }
        else
        {
            var grant=titles.GrantInTransaction(db,tx,account,character,Rule.RewardItem,Rule.Category,Rule.Index,Cn115TitleAchievements.SourceOf(Quest),now);
            if (!grant.Applied) throw new InvalidDataException("Material title reward rejected: "+grant.Reason);
            using var c=Cmd(db,tx,"INSERT INTO title_shared_use_complete(character_id,quest_id,rule_hash,item_id,completing_operation_key,completed_at) VALUES($c,6532,$rule,$item,$k,$now); DELETE FROM title_use_progress WHERE character_id=$c AND quest_id=6532",account,character);
            c.Parameters.AddWithValue("$rule",Rule.Hash); c.Parameters.AddWithValue("$item",Rule.RewardItem); c.Parameters.AddWithValue("$k",operation); c.Parameters.AddWithValue("$now",now); c.ExecuteNonQuery();
        }
        return true;
    }

    public TitleProgressCn115.State? Read(SqliteConnection db, SqliteTransaction tx, long account, long character)
    {
        int level; using (var c=Cmd(db,tx,"SELECT level FROM character WHERE account_id=$a AND character_id=$c",account,character))
        { object? value=c.ExecuteScalar(); if (value is null) throw new InvalidDataException("Material title actor missing"); level=Convert.ToInt32(value); }
        using (var c=Cmd(db,tx,"SELECT x.rule_hash,x.item_id,f.request_hash,r.request_hash,f.rule_hash FROM title_shared_use_complete x JOIN title_shared_use_fact f ON f.character_id=x.character_id AND f.operation_key=x.completing_operation_key JOIN character_item_use r ON r.character_id=f.character_id AND r.operation_key=f.operation_key WHERE x.character_id=$c AND x.quest_id=6532",account,character))
        using (var row=c.ExecuteReader()) if (row.Read())
        {
            if (row.GetString(0)!=Rule.Hash || row.GetInt32(1)!=Rule.RewardItem || row.GetString(4)!=Rule.Hash || !row.GetFieldValue<byte[]>(2).AsSpan().SequenceEqual(row.GetFieldValue<byte[]>(3)))
                throw new InvalidDataException("Material title completion receipt mismatch");
            row.Close();
            if (Cn115TitleGrantedProgress.Read(db,tx,content,catalog,account,character,Quest) is not { Completed: true })
                throw new InvalidDataException("Material title canonical reward missing");
            return new TitleProgressCn115.State(Quest,0,true);
        }
        using (var c=Cmd(db,tx,"SELECT ruleset_hash,required,remaining FROM title_use_progress WHERE character_id=$c AND quest_id=6532",account,character))
        using (var row=c.ExecuteReader()) if (row.Read())
        {
            if (row.GetString(0)!=Rule.Hash || row.GetInt32(1)!=Rule.Required || row.GetInt32(2) is < 1 or > 10000)
                throw new InvalidDataException("Material title progress mismatch");
            return new TitleProgressCn115.State(Quest,checked((uint)row.GetInt32(2)),false);
        }
        if (Cn115TitleGrantedProgress.Read(db,tx,content,catalog,account,character,Quest) is { Completed: true } owned) return owned;
        return level >= Rule.MinimumLevel && level <= Rule.MaximumLevel ? new TitleProgressCn115.State(Quest,checked((uint)Rule.Required),false) : null;
    }
}