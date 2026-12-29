using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalGoldenSandStore
{
    bool GoldenSandRecommended(uint dungeon,byte level);
    Task<LocalGoldenSandDay> ReadGoldenSandAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGoldenSandAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalDungeonGroundDrop drop,CancellationToken token);
}

public sealed record LocalGoldenSandDay(long Day,ImmutableHashSet<string> Found)
{
    public LocalGoldenSandDay At(long today)=>today>Day?new(today,[]):this;
    public LocalGoldenSandDay Take(long today,string source)
    {
        var state=At(today);
        if(state.Day!=today||state.Found.Count>=LocalGoldenSandDrops.Cap||state.Found.Contains(source))
            throw new InvalidDataException("黄金之沙已拾取或已达当日上限。");
        return state with {Found=state.Found.Add(source)};
    }
}

// DNF100CN-Perfect fe7b0a06 Activities03/GameServer.GoldenDust.cs.
// The local dungeon owner already preserves a unique committed death key per actor and room.
public static class LocalGoldenSandDrops
{
    public const uint Sand=490009248;
    public const int Cap=50;
    public static bool Draw(uint seed,LocalDungeonRoom room,ushort actor)
        =>new Random(HashCode.Combine(2403,seed,room.MapId,room.X,room.Y,actor)).Next(10)==0;
    public static bool Eligible(LocalDungeonState run,LocalDungeonMonster monster)
        =>run.Definition is {AllowsOrdinaryMonsterDrops:true,DedicatedDropsOnly:false,EventDungeon:false,Tournament:null,
                WeiyangDrops:null,Aeterna:null,SirocoRewards:null,ClassicReward:null,OzmaRewards:null}
            &&!LocalOculusRewardRules.Supported(run.Definition.Id)
            &&monster is {Code:not (0 or 110410 or 109011603 or 56718),Type:not 5,Dummy:false,StoryFriend:false,
                AiScriptIndex:null,ElevatorController:false,BlocksRoom:true,HellPhase:not 8};

    internal static async ValueTask<LocalDungeonDropReward?> RollAsync(ILocalGoldenSandStore store,LocalAccountSnapshot account,
        LocalDungeonState run,LocalDungeonRoom room,ushort actor,LocalDungeonMonster monster,Func<uint,LocalItemTemplate?> items,
        CancellationToken token)
    {
        if(!LocalFestivalCalendar.Active(2403)||!Eligible(run,monster)
            ||!store.GoldenSandRecommended(run.Definition!.Id,run.RewardLevel))return null;
        // The reference uses 1 in 10 per enemy. Retain the draw across a rolled-back C39.
        string source=LocalDungeonCombatRules.DeathKey(run,room,actor);
        if(!Draw(run.Seed,room,actor))return null;
        if(items(Sand) is not {Kind:LocalItemKind.Stackable,TemplateId:Sand} sand)return null;
        var state=await store.ReadGoldenSandAsync(account,token);
        int pending=run.GroundDrops.Values.Count(d=>d.Reward.GoldenSand&&d.RoomX==room.X&&d.RoomY==room.Y);
        if(state.Found.Count+pending>=Cap||state.Found.Contains(source))return null;
        return new(0,sand){StackCount=1,PvfDungeonReward=true,GoldenSand=true};
    }
}
