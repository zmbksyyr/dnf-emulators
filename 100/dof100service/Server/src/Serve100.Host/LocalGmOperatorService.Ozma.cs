using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    internal Task<LocalGmOperatorReply> CreateOzmaGuideAsync(ushort character,CancellationToken token)
        =>OperateOzmaGuideAsync(character,false,token);
    internal Task<LocalGmOperatorReply> StartOzmaGuideAsync(ushort character,CancellationToken token)
        =>OperateOzmaGuideAsync(character,true,token);
    private async Task<LocalGmOperatorReply> OperateOzmaGuideAsync(ushort character,bool start,CancellationToken token)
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
        var key=snapshot.Get<LocalRaidState>()?.Key??0;
        if(start&&key==0)return Reject("请先在 CH.78 创建奥兹玛单人引导队。");
        var options=new LocalRaidOptions(7,"Guide78",1,0,0,7);
        await LocalRevivalModule.ProjectionGate(owner).WaitAsync(token);
        try
        {
            byte group=LocalChannelInformationPackets.ServerGroup;
            var command=start?new LocalRaidCommand(LocalRaidAction.Start,group,78,key,OperatorTarget:target)
                :new LocalRaidCommand(LocalRaidAction.Create,group,78,Options:options,AllocateNumber:LocalRaidModule.Next,OperatorTarget:target);
            var result=await owner.SubmitAsync(command,token);
            if(result.Outcome is not LocalRaidOutcome {Leader:{} leader,Channel.Position:{} point} outcome
                ||(start?outcome.Status!="Starting":outcome.Status is not ("Created" or "Replayed")))
                return Reject(start?"当前队伍不能开战，请检查是否为单人引导队且尚未开始。"
                    :"无法创建引导队。请检查等级、教程和进行中的 12422 任务，已有队伍请先退出。");
            bool sent=await NotifyCommittedAsync(account,async (context,ct)=>
            {
                async ValueTask Send(ushort op,byte[] body,byte kind=0)
                {
                    var current=owner.Snapshot;
                    if(context.ChannelId!=78||!target.Matches(owner.Id,current)
                        ||current.Get<LocalRaidState>() is not {} team||team.Key!=outcome.Key
                        ||(start?team.Timer is not {Running:false}:team.Timer!=null))throw new LocalEntryLeaseException();
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,0,body),ct);
                }
                if(start)
                {
                    await Send(581,StartNotice());
                    await Send(StateOpcode,StartingState());
                    return;
                }
                var actor=LocalEntryModule.View(leader) with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),
                    X=point.X,Y=point.Y,Direction=point.Direction,AreaState=1};
                await Send(RosterOpcode,Roster(outcome.Key,new(options.Raid,options.Title,options.Option0,
                    options.Option1,options.Option2,options.Filter),new(leader.Id,leader.Name,leader.Job,leader.Gameplay.Progression.GrowType,leader.Level)));
                // A roster lists visible teams. Bind this player to the committed team before moving areas.
                await Send(CreateOpcode,Created(outcome.Key),1);
                await Send(23,LocalEntryPackets.Area(actor));
                await Send(24,LocalEntryPackets.Town(actor));
                await Send(CountersOpcode,Counters());
            },CancellationToken.None);
            return sent?new(outcome.Status,Guid.Empty):Reject(start?"攻坚倒计时已开始，通知未完成，请检查游戏界面。"
                :"队伍已创建，通知未完成。请在原频道再次点击同步。");
        }
        finally{LocalRevivalModule.ProjectionGate(owner).Release();}
    }
}
