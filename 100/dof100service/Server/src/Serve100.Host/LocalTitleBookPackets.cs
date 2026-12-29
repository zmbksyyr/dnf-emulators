using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>读取 A21 迁移档的五类称号。由 LocalTitleQuestModule 合并进本版 N344、N345。</summary>
public static class LocalTitleBookPackets
{
    private const int RecordSize=85;
    // general、specific、pvp、despair、event 每类的格数。
    private static readonly int[] Capacities=[80,170,50,100,100];

    /// <summary>玩家存档路径，启动时设置。为空时没有迁移记录。</summary>
    public static string? DatabasePath {get;set;}

    public static byte[] Category(int category,ReadOnlySpan<byte> blob)
    {
        var rows=new PacketWriter();int count=0;
        for(int i=0;i<Capacities[category]&&(i+1)*RecordSize<=blob.Length;i++)
        {
            // 前 22 字节为基础行。N344 在合并整页时再补扩展长度和有效期。
            var row=blob.Slice(i*RecordSize,22);
            if(BinaryPrimitives.ReadInt32LittleEndian(row[2..])<=0)continue;
            rows.Raw(row);count++;
        }
        return new PacketWriter().U8(0).U16(0).I32(category).I32(count).Raw(rows.Bytes()).Bytes();
    }

    public static IReadOnlyList<byte[]> Build(int character)
    {
        if(string.IsNullOrEmpty(DatabasePath))return [];
        try
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=DatabasePath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            db.Open();using var command=db.CreateCommand();
            command.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='character_titlebook'";
            if(command.ExecuteScalar() is null)return [];
            command.CommandText="SELECT general,specific,pvp,despair,event FROM character_titlebook WHERE character_id=$id";
            command.Parameters.AddWithValue("$id",character);
            using var reader=command.ExecuteReader();if(!reader.Read())return [];
            return Enumerable.Range(0,Capacities.Length).Select(i=>Category(i,reader.IsDBNull(i)?[]:(byte[])reader.GetValue(i))).ToArray();
        }
        catch(SqliteException ex)
        {
            // 称号簿只影响显示，读不到也要让玩家进游戏。
            Console.WriteLine($"TitleBookReadFailed character={character}: {ex.Message}");return [];
        }
    }
}
