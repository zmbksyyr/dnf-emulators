using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed record WingSeat(Guid Instance,ushort Area,int Boarded);
    private static readonly ConditionalWeakTable<GameSession,WingSeat> Wings=new();

    // Flight.From 是刚抵达的站，To 是下一站。到站后才上翼的人要等下一站。
    internal static uint PreyGuideTarget(LocalClassicRaidRun run,int area,int boarded,int elapsed)
    {
        var flight=run.Flight(elapsed);
        if(flight.From==0||boarded>=flight.Arrival-flight.Duration)return 0;
        uint id=run.StopMap(flight.From);
        bool right=id is 291100382 or 291100384 or 291100385 or 291100397;
        return area==(right?5:4)&&run.Available(elapsed).Contains(id)?id:0;
    }

    // 引导单人到站或踏入漩涡敌区，复用原生场景加载。已有选图、手动进图或回城一律不抢占。
    internal static async ValueTask ClassicMotionAsync(RouteContext context,CancellationToken token,bool areaChanged=false)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {ValidClassic:true,Finished:false,Classic:{Single:true} run,
                Timer:{Running:true} timer} raid
            ||snapshot.Get<LocalChannelState>() is not {Position:{} point} channel
            ||!LocalClassicRewards.InLobby(channel,run))return;
        uint dungeon;
        if(run.Prey)
        {
            if(areaChanged)
            {
                if(point.Area is 4 or 5)
                    Wings.AddOrUpdate(context.Session,new(raid.Instance,point.Area,timer.Elapsed(TimeProvider.System)));
                else Wings.Remove(context.Session);
                return;
            }
            if(!Wings.TryGetValue(context.Session,out var seat)||seat.Instance!=raid.Instance||seat.Area!=point.Area)return;
            dungeon=PreyGuideTarget(run,point.Area,seat.Boarded,timer.Reported);
            if(dungeon==0)return;
            Wings.AddOrUpdate(context.Session,seat with {Boarded=timer.Reported});
        }
        else
        {
            if(!areaChanged)return;
            dungeon=LocalClassicRaidRun.FiendMap(point.Area);
            if(dungeon==0||!run.Available(timer.Reported).Contains(dungeon))return;
        }
        if(snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return;
        var result=await context.Session.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0)
            {ClassicArrival=channel},token);
        if(result.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted,Apply:true} entered)return;
        await context.RecordResultAsync("LocalClassicRaidArrival",$"raid={raid.Key} area={point.Area} dungeon={dungeon}");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,
            LocalDungeonPackets.SelectorPreparation47()),token);
        await LocalDungeonFlow.SendEntryAsync(entered,context,0,false,token);
    }
}
