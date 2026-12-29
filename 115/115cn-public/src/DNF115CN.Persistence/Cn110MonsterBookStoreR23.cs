#nullable enable
using System;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed record Cn110MonsterPiece(int Number,int Count);
public sealed record Cn110MonsterGrade(int Collection,int From,int Piece,int Cost);

public sealed partial class SqliteInventoryStore
{
    static void EnsureMonsterBook(SqliteCommand cmd)
    {
        cmd.CommandText="""
        CREATE TABLE IF NOT EXISTS character_monster_piece(
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            piece_no INTEGER NOT NULL CHECK(piece_no > 0),
            count INTEGER NOT NULL CHECK(count BETWEEN 1 AND 2147483647),
            PRIMARY KEY(character_id, piece_no));
        CREATE TABLE IF NOT EXISTS character_monster_collection(
            character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
            collection_no INTEGER NOT NULL CHECK(collection_no > 0),
            grade INTEGER NOT NULL CHECK(grade BETWEEN 1 AND 255),
            PRIMARY KEY(character_id, collection_no));
        """;
        cmd.ExecuteNonQuery();
    }

    static bool AddMonsterPiece(SqliteConnection db,SqliteTransaction tx,long character,Cn110MonsterPiece piece)
    {
        if (piece.Number<=0 || piece.Count<=0) return false;
        using var cmd=db.CreateCommand(); cmd.Transaction=tx;
        EnsureMonsterBook(cmd);
        cmd.CommandText="""
        INSERT INTO character_monster_piece(character_id,piece_no,count) VALUES($c,$p,$n)
        ON CONFLICT(character_id,piece_no) DO UPDATE SET count=count+$n WHERE count<=2147483647-$n;
        """;
        cmd.Parameters.AddWithValue("$c",character); cmd.Parameters.AddWithValue("$p",piece.Number);
        cmd.Parameters.AddWithValue("$n",piece.Count);
        return cmd.ExecuteNonQuery()==1;
    }

    public int MonsterGrade(long account,long character,int collection)
    {
        using var db=factory.Open(); using var cmd=db.CreateCommand(); EnsureMonsterBook(cmd);
        cmd.CommandText="SELECT grade FROM character_monster_collection JOIN character USING(character_id) WHERE account_id=$a AND character_id=$c AND collection_no=$id";
        cmd.Parameters.AddWithValue("$a",account); cmd.Parameters.AddWithValue("$c",character);
        cmd.Parameters.AddWithValue("$id",collection);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    static bool AdvanceMonsterGrade(SqliteConnection db,SqliteTransaction tx,long character,Cn110MonsterGrade grade)
    {
        if (grade.From is <0 or >=255 || grade.Cost<=0 || grade.Collection<=0 || grade.Piece<=0) return false;
        using var cmd=db.CreateCommand(); cmd.Transaction=tx; EnsureMonsterBook(cmd);
        cmd.Parameters.AddWithValue("$c",character); cmd.Parameters.AddWithValue("$p",grade.Piece);
        cmd.Parameters.AddWithValue("$n",grade.Cost); cmd.Parameters.AddWithValue("$id",grade.Collection);
        cmd.Parameters.AddWithValue("$from",grade.From);
        cmd.CommandText="DELETE FROM character_monster_piece WHERE character_id=$c AND piece_no=$p AND count=$n";
        if (cmd.ExecuteNonQuery()==0)
        {
            cmd.CommandText="UPDATE character_monster_piece SET count=count-$n WHERE character_id=$c AND piece_no=$p AND count>$n";
            if (cmd.ExecuteNonQuery()!=1) return false;
        }
        cmd.CommandText=grade.From==0
            ? "INSERT OR IGNORE INTO character_monster_collection(character_id,collection_no,grade) VALUES($c,$id,1)"
            : "UPDATE character_monster_collection SET grade=grade+1 WHERE character_id=$c AND collection_no=$id AND grade=$from";
        return cmd.ExecuteNonQuery()==1;
    }
}

public sealed partial class SqliteInventoryStore
{
    public (int Kind,int Number,int Value)[] MonsterBook(long account,long character)
    {
        using var db=factory.Open(); using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('character_monster_piece','character_monster_collection')";
        if (Convert.ToInt32(cmd.ExecuteScalar())==0) return [];
        EnsureMonsterBook(cmd);
        cmd.CommandText="""
        SELECT 0,piece_no,count FROM character_monster_piece JOIN character USING(character_id) WHERE account_id=$a AND character_id=$c
        UNION ALL SELECT 1,collection_no,grade FROM character_monster_collection JOIN character USING(character_id) WHERE account_id=$a AND character_id=$c
        ORDER BY 1,2
        """;
        cmd.Parameters.AddWithValue("$a",account); cmd.Parameters.AddWithValue("$c",character);
        using var reader=cmd.ExecuteReader();
        var rows=new System.Collections.Generic.List<(int,int,int)>();
        while(reader.Read()) rows.Add((reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2)));
        return rows.ToArray();
    }
}
