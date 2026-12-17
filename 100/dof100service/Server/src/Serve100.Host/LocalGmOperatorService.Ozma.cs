using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    // Restore a waiting roster using the server-initiated 98/2 sequence. No unsolicited ACK656 or C658.
    internal async Task<LocalGmOperatorReply> CreateOzmaGuideAsync(ushort character,CancellationToken token)
    {
        static LocalGmOperatorReply Reject(string reason)=>new("Rejected",Guid.Empty,reason);
        if(!LocalGmEnabled||route is null||character is 0 or ushort.MaxValue)return Reject("需要本机 GM 权限和有效角色。");
        var candidates=_sessions.Values.Select(s=>(Session:s,Snapshot:s.Snapshot))
            .Where(p=>p.Snapshot.Active&&p.Snapshot.Get<LocalAccountSnapshot>() is
                {Account:LocalAccountSnapshot.LocalAccount,Phase:LocalEntryPhase.TownReady,Selected:{} c}&&c.Id==character).ToArray();
        if(candidates.Length!=1)return Reject("请先用目标角色进入 CH.78 奥兹玛攻坚战（单人）。");
        var (owner,snapshot)=candidates[0];
        if(route(owner) is not {ChannelId:78} connection||!ReferenceEquals(connection.Session,owner))
            return Reject("请先切换到 CH.78 奥兹玛攻坚战（单人）。");
        var account=snapshot.Get<LocalAccountSnapshot>()!;
        var target=new LocalGmSelection(owner.Id,account.Account,character,account.Epoch,snapshot.Get<LocalChannelState>()?.SelectionGeneration);
        var options=new LocalRaidOptions(7,"Guide78",1,0,0,7);
        await LocalRevivalModule.ProjectionGate.WaitAsync(token);
        try
        {
            var result=await owner.SubmitAsync(new LocalRaidCommand(LocalRaidAction.Create,
                LocalChannelInformationPackets.ServerGroup,78,Options:options,AllocateNumber:LocalRaidModule.Next,OperatorTarget:target),token);
            if(result.Outcome is not LocalRaidOutcome {Status:"Created" or "Replayed",Leader:{} leader,Channel.Position:{} point} outcome)
                return Reject("无法创建引导队。请检查等级、教程和进行中的 12422 任务，已有队伍请先退出。");
            bool sent=await NotifyCommittedAsync(account,async (context,ct)=>
            {
                async ValueTask Notice(ushort op,byte[] body)
                {
                    var current=owner.Snapshot;
                    if(context.ChannelId!=78||!target.Matches(owner.Id,current)
                        ||current.Get<LocalRaidState>() is not {Timer:null} team||team.Key!=outcome.Key)throw new LocalEntryLeaseException();
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,0,body),ct);
                }
                var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
                await Notice(23,LocalEntryPackets.Area(actor));
                await Notice(24,LocalEntryPackets.Town(actor));
                await Notice(RosterOpcode,Roster(outcome.Key,new(options.Raid,options.Title,options.Option0,
                    options.Option1,options.Option2,options.Filter),new(leader.Id,leader.Name,leader.Job,leader.Gameplay.Progression.GrowType,leader.Level)));
                await Notice(StateOpcode,ClearedState());
                await Notice(2066,GuideSanity(leader.Id));
                await Notice(1330,GuideStatus());
                foreach(var row in QueryNotifications(leader.Id,true,1))await Notice(row.Opcode,row.Body);
            },CancellationToken.None);
            return sent?new(outcome.Status,Guid.Empty):Reject("队伍已创建，通知未完成。请在原频道再次点击同步。");
        }
        finally{LocalRevivalModule.ProjectionGate.Release();}
    }
}
