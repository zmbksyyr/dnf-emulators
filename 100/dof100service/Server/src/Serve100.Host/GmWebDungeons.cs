using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace Serve100.Host;

public sealed partial class GmWebService
{
    // An installation without the optional extracted GmCatalog still has its
    // live PVF-backed monster/maze pool. It is not a raw DGN declaration nor
    // proof that the selected player meets the quest/ticket/level conditions.
    private object? preparedDungeonCatalog,preparedDungeonDetails;

    private IResult PreparedDungeonDirectory(string path)
    {
        if(path=="dungeon-difficulty/details")
            return JsonResult(preparedDungeonDetails??=PreparedDungeonDetails());
        if(preparedDungeonCatalog!=null)return JsonResult(preparedDungeonCatalog);
        var dungeons=DungeonRows().Select(row=>new
        {
            row.Id,row.Name,row.MinimumLevel,basisLevel=row.Level,
            category=row.Definitions.All(d=>!d.QuestConnections.IsEmpty)?"quest":"ordinary",
            supported=row.Difficulties.Select(n=>(int)n).ToArray(),
            declared=Array.Empty<bool>(),enterable=true,prepared=true,monsters=row.Monsters
        }).ToArray();
        return JsonResult(preparedDungeonCatalog=new
        {
            prepared=true,total=dungeons.Length,enterable=dungeons.Length,
            difficulties=LocalGmOperatorService.DifficultyNames,dungeons
        });
    }

    private object PreparedDungeonDetails()
    {
        var rows=DungeonRows();
        var gates=Dungeons!.EntranceReport.Entries.Where(e=>e.Status is "Registered" or "PreparedId").ToLookup(e=>e.Dungeon);
        var details=rows.Select(row=>new
        {
            row.Id,prepared=true,
            mazes=row.Definitions.GroupBy(d=>d.MazeIndex).OrderBy(g=>g.Key).Select(group=>new
            {
                index=group.Key,
                questIds=group.SelectMany(d=>d.QuestConnections).Distinct().Order().ToArray(),
                ordinary=group.Any(d=>d.QuestConnections.IsEmpty),
                maps=group.SelectMany(d=>Serve100.Game.LocalDungeonNavigation.OrderedRooms(d)).Select(r=>r.MapId).Distinct().Count()
            }).ToArray(),
            worldmaps=gates[row.Id].Select(e=>e.Gate).Distinct().Order().ToArray(),
            namedMonsters=row.Definitions.SelectMany(d=>d.NamedMonsterCodes??[]).Distinct().Order().ToArray()
        }).ToArray();
        return new {prepared=true,details};
    }

    private object PreparedDungeonStatus(SqliteConnection db,SqliteTransaction tx,Identity identity,string action)
    {
        int id=GmNativeCharacter.DungeonId(action);
        var row=DungeonRows().FirstOrDefault(d=>d.Id==id)??throw new InvalidDataException("本服没有装载这个副本。");
        return GmNativeCharacter.PreparedDifficulty(db,tx,identity.Cid,identity.Uid,id,row.Name,row.MinimumLevel,
            row.Difficulties.Select(n=>(int)n).ToArray());
    }
}
