using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed record WingSeat(Guid Instance,ushort Area,int Boarded);
    private static readonly ConditionalWeakTable<GameSession,WingSeat> Wings=new();
    private sealed record FiendView(Guid Instance,uint[] Cleared,(int Area,int End,int Serial,int Kind)[] Enemies);
    private static readonly ConditionalWeakTable<GameSession,FiendView> FiendViews=new();

    // Fiendwar_Town00..11.map 的出口方向。只在首战前顺路经过拐点时提示。
    internal static string? FiendDirections(int area,byte? from,bool opening)=>opening
        ?"漩涡已开战。按 Ins 收起战况图，用方向键走进出口。中路从基地正右出发，空房继续走，遇敌自动进图。"
        :(from,area) switch
        {
            (3,6)=>"上路 02：跑到最右端，按上进 03。接着走右上门到 04、05。",
            (2,4)=>"中路 11：走到右上角按上进 12，再走右上门到 13，往正右进 14。",
            (2,5)=>"下路 18：向右穿门到 19。GO 是路标，用方向键过门。",
            (5,8)=>"下路 19：跑到最右端，按上进 20。左门会退回 18。",
            (8,12)=>"下路 20：走到右下方按下进 21，再往正右进 22。",
            _=>null
        };

    // Flight.From 是刚抵达的站，To 是下一站。到站后才上翼的人要等下一站。
    internal static uint PreyGuideTarget(LocalClassicRaidRun run,int area,int boarded,int elapsed)
    {
        var flight=run.Flight(elapsed);
        if(flight.From==0||boarded>=flight.Arrival-flight.Duration)return 0;
        uint id=run.StopMap(flight.From);
        bool right=id is 291100382 or 291100384 or 291100385 or 291100397;
        return area==(right?5:4)&&run.Available(elapsed).Contains(id)?id:0;
    }

    // 普雷引导到站、漩涡踏入敌区或敌军到达当前地块时，复用原生场景加载。
    internal static async ValueTask ClassicMotionAsync(RouteContext context,CancellationToken token,bool areaChanged=false,
        LocalClassicRaidRun? previous=null)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {ValidClassic:true,Finished:false,Classic:{} run,
                Timer:{Running:true} timer} raid
            ||snapshot.Get<LocalChannelState>() is not {Position:{} point} channel
            ||!LocalClassicRewards.InLobby(channel,run))return;
        uint dungeon;
        if(run.Prey)
        {
            if(!run.Single)return;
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
            // 仅在敌军刚到的那一拍触发，撤退回到原地时不反复拉进同一场。
            if(!areaChanged&&(run.Single||previous==null||!run.Forces.Any(w=>w.Area==point.Area
                &&!previous.Forces.Any(old=>old.Area==point.Area&&old.Serial==w.Serial))))return;
            dungeon=run.FiendEncounter(point.Area,timer.Elapsed(TimeProvider.System)).Dungeon;
            if(dungeon==0)return;
        }
        if(snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true)return;
        var world=Connected.TryGetValue(context.Session,out var peer)?peer.Directory.World:null;
        int partySize=1;
        LocalRaidSquadEntry? raidSquad=null;
        if(!run.Single&&world!=null)
        {
            var (role,count,squad)=await world.DungeonEntryPartyAsync(context.Session,token);
            if(role==PartyDungeonRole.Member)return;
            partySize=count;
            raidSquad=squad;
        }
        var result=await context.Session.SubmitAsync(new LocalDungeonEnterCommand(dungeon,true,0)
            {ClassicArrival=channel,PartySize=partySize,RaidSquad=raidSquad},token);
        if(result.Outcome is not LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted,Apply:true} entered)return;
        if(world!=null)await world.SetInDungeonAsync(context.Session,true,token);
        await context.RecordResultAsync("LocalClassicRaidArrival",$"raid={raid.Key} area={point.Area} dungeon={dungeon} party={partySize}");
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,27,0,
            LocalDungeonPackets.SelectorPreparation47()),token);
        await LocalDungeonFlow.SendEntryAsync(entered,context,0,false,token,
            partySize>1?()=>world!.StartPartyDungeonAsync(context.Session,entered.Run,token):null);
    }
}
