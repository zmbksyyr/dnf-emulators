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
        if(result.Status=="Opened")
        {
            var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
            await Notice(23,LocalEntryPackets.Area(actor));
            await Notice(24,LocalEntryPackets.Town(actor));
            await Notice(2,LocalActorProjection.Mode1(context,actor));
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                await Notice(13,LocalAssetsModule.BagPacket(assets));
            var options=raid.Options!;
            await Notice(RosterOpcode,Roster(raid.Key,new(options.Raid,options.Title,options.Option0,
                options.Option1,options.Option2,options.Filter),Member(leader),started:true));
        }
        if(Current()&&context.Session.Snapshot.Get<LocalDungeonState>() is {Gate:LocalOzmaGuide.Gate,DungeonCleared:true} cleared
            &&raid.Guide.LastRun==cleared.RunId)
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
        if(snapshot.Get<LocalRaidState>() is not {Timer:{Running:true} timer} raid
            ||snapshot.Get<LocalAccountSnapshot>()?.Selected is not {} leader)return;
        var run=snapshot.Get<LocalDungeonState>();
        bool inside=run is {Gate:LocalOzmaGuide.Gate,Definition:not null,DungeonCleared:false,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
        if(entered&&!inside)return;
        var progress=new LocalOzmaProgress(raid.Guide.Phase,raid.Guide.Cleared,raid.Guide.AuxiliaryReset);
        var clock=new LocalRaidClock(timer.StartedAt,Math.Max(timer.Reported,progress.AuxiliaryReset),inside&&!opening?run!.Definition!.Id:0u);
        foreach(var row in OzmaNotices(clock,Member(leader),progress,opening,entered,status,changed))
        {
            if(!ReferenceEquals(context.Session.Snapshot.Get<LocalRaidState>(),raid))return;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,sequence,row.Body),token);
        }
    }
}
