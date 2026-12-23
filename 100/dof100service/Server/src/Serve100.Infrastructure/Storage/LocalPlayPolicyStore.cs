using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>从玩家库读取“倍率设置”。没有设置过时为本版原规则。</summary>
public static class LocalPlayPolicyStore
{
    public static LocalPlayPolicy Load(string database)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        using var command=db.CreateCommand();
        command.CommandText="SELECT 1 FROM sqlite_master WHERE type='table' AND name='native_play_policy'";
        if(command.ExecuteScalar() is null)return LocalPlayPolicy.Original;
        command.CommandText="""
            SELECT equipment_drop_percent,world_drop_percent,wisdom_epic_drop_percent,wisdom_mythic_drop_percent,
                fatigue_multiplier,free_entry_materials,ignore_entry_limits FROM native_play_policy WHERE id=1
            """;
        using var row=command.ExecuteReader();
        return row.Read()?new(row.GetInt32(0),row.GetInt32(1),row.GetInt32(2),
                row.GetInt32(3)==LocalPlayPolicy.Maximum?LocalPlayPolicy.GuaranteedMythic:row.GetInt32(3),row.GetInt32(4),row.GetBoolean(5),row.GetBoolean(6))
            :LocalPlayPolicy.Original;
    }
}
