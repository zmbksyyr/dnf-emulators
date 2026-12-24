using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

internal static class GmDropPreview
{
    private static (int Equipment,int World) Rates(SqliteConnection db,SqliteTransaction tx)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        cmd.CommandText="""
            SELECT equipment_drop_percent,world_drop_percent FROM native_play_policy WHERE id=1
            """;
        using var reader=cmd.ExecuteReader();
        return reader.Read()?(reader.GetInt32(0),reader.GetInt32(1)):(100,100);
    }

    internal static object Catalog(SqliteConnection db,SqliteTransaction tx,JsonElement? pvf=null)
    {
        var info=pvf??GmNativeCatalog.Get("drop-catalog")??throw new InvalidDataException("未加载本版掉落目录。");
        var rates=Rates(db,tx);
        // 目录与并发预览共用缓存。只替换响应中的设置，避免改写缓存。
        var output=info.EnumerateObject().ToDictionary(p=>p.Name,p=>(object)p.Value);
        output["equipmentDropPercent"]=rates.Equipment;
        output["worldDropPercent"]=rates.World;
        return output;
    }

    // 普通装备与世界掉落分别按原始整数概率缩放并封顶。自带、独立掉落沿用本版原表。
    private static int Effective(int original,int percent,int scale)=>
        (int)Math.Min(scale,(long)original*percent/100);

    internal static object Read(SqliteConnection db,SqliteTransaction tx,int dungeonId,int difficulty)
    {
        if(dungeonId<=0||difficulty is <0 or >4)throw new InvalidDataException("副本编号或难度无效。");
        var info=GmNativeCatalog.Get("drop-preview")??throw new InvalidDataException("未加载本版掉落预览目录。");
        if(!info.GetProperty("maps").TryGetProperty(dungeonId.ToString(CultureInfo.InvariantCulture),out var dungeon))
            throw new InvalidDataException("该副本没有可用的普通地图掉落档案。");
        if(!dungeon.TryGetProperty(difficulty.ToString(CultureInfo.InvariantCulture),out var monsters))
            throw new InvalidDataException("请选择该副本支持的难度。");

        var rates=Rates(db,tx);
        int equipmentScale=info.GetProperty("equipmentScale").GetInt32();
        int worldScale=info.GetProperty("worldScale").GetInt32();
        var rows=monsters.EnumerateArray().Select(row=>
        {
            int equipmentOriginal=row.GetProperty("equipmentOriginal").GetInt32();
            int worldOriginal=row.GetProperty("worldOriginal").GetInt32();
            return new
            {
                monster=row.GetProperty("monster"),name=row.GetProperty("name"),level=row.GetProperty("level"),
                kind=row.GetProperty("kind"),maps=row.GetProperty("maps"),equipmentOriginal,
                equipmentEffective=Effective(equipmentOriginal,rates.Equipment,equipmentScale),worldOriginal,
                worldEffective=Effective(worldOriginal,rates.World,worldScale),
                mob=row.GetProperty("mob"),independent=row.GetProperty("independent")
            };
        }).ToArray();
        return new
        {
            dungeonId,name=dungeon.GetProperty("name"),difficulty=info.GetProperty("difficulties")[difficulty],
            equipmentDropPercent=rates.Equipment,worldDropPercent=rates.World,equipmentScale,worldScale,
            independentScale=info.GetProperty("independentScale"),rows
        };
    }
}
