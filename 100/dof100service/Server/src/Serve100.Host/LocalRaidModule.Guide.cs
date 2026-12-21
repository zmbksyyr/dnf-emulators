using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    // Reuse the connection lifecycle clock. A prior tick cannot publish to a new character or raid.
    internal static async ValueTask PulseAsync(RouteContext context,LocalRaidState expected,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Pulse,
            LocalChannelInformationPackets.ServerGroup,LocalActorProjection.Channel(context),expected.Key),token);
        if(effect.Outcome is not LocalRaidOutcome {Next:{} raid,Leader:{} leader,Channel:{Position:{} point}} result)return;
        bool Current()=>ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid);
        if(!Current())return;
        async ValueTask Notice(ushort op,byte[] body)
        {
            if(Current())await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),token);
        }
        if(result.Status=="ReturnExpired")
        {
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is not {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate,Phase:LocalDungeonPhase.Ready or LocalDungeonPhase.Selecting})return;
            SessionCommand command=run.Phase==LocalDungeonPhase.Selecting?new LocalDungeonSelectionReturnCommand():new LocalDungeonReturnCommand(true);
            var returned=await context.Session.SubmitAsync(command,token);
            if(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
                await LocalRevivalModule.SendAsync(town,context,0,42,token);
            return;
        }
        if(result.Status=="GuideFailed")
        {
            await LocalRaidCardsModule.GuideFailureAsync(context,raid,Member(leader),token);
            if(result is {Account:{} account,Assets:{} refunded}&&Current())
            {
                await Notice(13,LocalAssetsModule.BagPacket(refunded));
                if(Current())await LocalCommerceModule.ProjectMailAlarmAsync(context,0,account,token);
            }
            return;
        }
        if(result.Status=="Expired")
        {
            await SyncDirectoryAsync(context,raid);
            var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notice(RosterOpcode,Removed(result.Key));
            await Notice(StateOpcode,ClearedState());
            await Notice(23,LocalEntryPackets.Area(actor));
            await Notice(24,LocalEntryPackets.Town(actor));
            await Notice(CountersOpcode,Counters());
            return;
        }
        if(result.Status=="Opened")
        {
            await SyncDirectoryAsync(context,raid);
            var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notice(23,LocalEntryPackets.Area(actor));
            await Notice(24,LocalEntryPackets.Town(actor));
            await Notice(2,LocalActorProjection.Mode1(context,actor));
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await Notice(13,LocalAssetsModule.BagPacket(assets));
            await Notice(RosterOpcode,RosterBytes(context,raid,true));
        }
        if(Current()&&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate,DungeonCleared:true} cleared
            &&raid.LastRun==cleared.RunId)
        {
            var returned=await context.Session.SubmitAsync(new LocalDungeonReturnCommand {OzmaRun=cleared.RunId},token);
            if(returned.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Returned} town)
            {
                await LocalRevivalModule.SendAsync(town,context,0,42,token);
                if(Current())await BoardAsync(context,0,token,changed:true);
            }
            return;
        }
        if(Current())await BoardAsync(context,0,token,opening:result.Status=="Opened");
    }

    private static LocalRaidMember Member(LocalCharacter c)=>new(c.Id,c.Name,c.Job,c.Gameplay.Progression.GrowType,c.Level);
    internal static async ValueTask BoardAsync(RouteContext context,ushort sequence,CancellationToken token,
        bool opening=false,bool entered=false,bool status=false,bool changed=false)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalRaidState>() is not {Timer:{Running:true} timer,GuideFailed:false} raid
            ||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} leader)return;
        if(await LocalRaidCardsModule.ShowAsync(context,sequence,token))return;
        var run=snapshot.Get<LocalDungeonState>();
        bool inside=run is {Gate:LocalOzmaGuide.Gate or LocalSirocoRun.Gate,Definition:not null,DungeonCleared:false,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        if(entered&&!inside)return;
        if(entered&&Shared(context)!=null)
        {
            await PositionsAsync(context);
            entered=false;
        }
        var progress=new LocalOzmaProgress(raid.Guide.Phase,raid.Guide.Cleared,raid.Guide.AuxiliaryReset,raid.Sanity);
        var clock=new LocalRaidClock(timer.StartedAt,Math.Max(timer.Reported,progress.AuxiliaryReset),inside&&!opening?run!.Definition!.Id:0u);
        var open=raid.Available(clock.ElapsedSeconds).ToHashSet();
        // Another squad may advance the floor while this member finishes the old map.
        if(Shared(context)!=null&&!open.Contains(clock.CurrentDungeon))clock=clock with {CurrentDungeon=0};
        var notices=raid.Siroco is {} siroco
            ?SirocoNotices(clock,Member(leader),siroco.Phase,siroco.Cleared,open,
                siroco.Single,siroco.Finished,opening,entered,status,changed)
            :raid.Guide.Normal
            ?NormalOzmaNotices(clock,Member(leader),progress,open,opening,entered,status,changed)
            :OzmaNotices(clock,Member(leader),progress,opening,entered,status,changed);
        foreach(var row in notices)
        {
            if(!ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid))return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,sequence,row.Body),token);
        }
    }
}
