using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>A21 迁移角色的称号簿：选角后按五个分类下发。没有称号簿数据的存档不发。</summary>
public static class LocalTitleBookPackets
{
    public const ushort NotificationOpcode=358;
    private const int RecordSize=85;
    // general、specific、pvp、despair、event 每类的格数。
    private static readonly int[] Capacities=[80,170,50,100,100];

    /// <summary>玩家存档路径，启动时设置；为空时不下发。</summary>
    public static string? DatabasePath {get;set;}

    public static byte[] Category(int category,ReadOnlySpan<byte> blob)
    {
        var rows=new PacketWriter();int count=0;
        for(int i=0;i<Capacities[category]&&(i+1)*RecordSize<=blob.Length;i++)
        {
            // 每条记录前 22 字节就是下发内容：格子 U16、称号 I32，其余字段原样。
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
