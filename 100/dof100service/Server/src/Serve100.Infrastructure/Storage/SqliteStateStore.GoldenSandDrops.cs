using System.Text.Json;
using Serve100.Game;
using Db=Serve100.Infrastructure.Storage.NativeSaveExport.Database;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore:ILocalGoldenSandStore
{
    private const string SandDomain="golden_sand_pickups";
    public bool GoldenSandRecommended(uint dungeon,byte level)
        =>_playersRoot!=null&&_activityCatalog?.Recommended(dungeon,level)==true;
    private LocalGoldenSandDay SandDay(Db sql,long uid)
    {
        long day=LocalProgressionRules.DayKey(OnlineClock.GetUtcNow());
        string? raw=AdventureDoc(sql,uid,SandDomain);
        if(raw is null)return new(day,[]);
        var state=JsonSerializer.Deserialize<LocalGoldenSandDay>(raw);
        if(state?.Found is null||state.Day>day||state.Found.Count>LocalGoldenSandDrops.Cap)
            throw new InvalidDataException("黄金之沙拾取记录无效。");
        return state.At(day);
    }
    public Task<LocalGoldenSandDay> ReadGoldenSandAsync(LocalAccountSnapshot account,CancellationToken token)
        =>ReadActivityAsync(account,(sql,uid,_)=>SandDay(sql,uid),token);

    public ValueTask<IPreparedLocalAssetsWrite> PrepareGoldenSandAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalDungeonGroundDrop drop,CancellationToken token)
        =>PrepareGameplayChangeCore(account,before,character,after,null,token,onWrite:sql=>
        {
            if(!LocalFestivalCalendar.Active(2403)||drop.OwnerActorKey!=character.Id
                ||drop.Reward is not {GoldenSand:true,Template.TemplateId:LocalGoldenSandDrops.Sand,StackCount:1})
                throw new InvalidDataException("黄金之沙活动已关闭或掉落无效。");
            long uid=AdventureUid(sql,account.Account);
            var next=SandDay(sql,uid).Take(LocalProgressionRules.DayKey(OnlineClock.GetUtcNow()),drop.DeathKey);
            WriteActivityDocument(sql,uid,SandDomain,JsonSerializer.SerializeToNode(next)!.AsObject());
        });
}
