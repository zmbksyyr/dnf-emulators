using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalPrivilegeModule
{
    private sealed record Stamp(Guid Owner,long Epoch,int Character,LocalPrivilegeState State,bool Active,int Day);
    private sealed class Projection {public Stamp? Last;public Guid BuffRun;}
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,Action<uint> prepare,
        Func<DateTimeOffset>? clock=null)
    {
        BodyProbes.Register(LocalPrivilegePackets.PanelOpcode,new ParseBodyProbe(body=>LocalPrivilegePackets.ReadClaim(body)));
        BodyProbes.Register(LocalPrivilegePackets.TeleportOpcode,new ParseBodyProbe(body=>LocalPrivilegePackets.ReadTeleport(body)));
        clock??=()=>DateTimeOffset.UtcNow;
        var sent=new ConditionalWeakTable<GameSession,Projection>();
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,new Handler(route.Value,sent,prepare,clock)):route;
        foreach(ushort opcode in new[]{LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.TeleportOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(null,sent,prepare,clock));
    }
    private sealed class Handler(IFrameHandler? inner,ConditionalWeakTable<GameSession,Projection> sent,Action<uint> prepare,
        Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ValueTask Send(byte cls,ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
            ValueTask Text(string text)=>Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(text));
            async Task<LocalPrivilegeOutcome> Submit(int tier)
            {
                var effect=await context.Session.SubmitAsync(new LocalPrivilegeCommand(tier),token);
                var outcome=effect.Outcome as LocalPrivilegeOutcome??throw new ProtocolException("Privilege owner omitted its result");
                if(outcome.Status=="LeaseLost")throw new ProtocolException("Privilege account owner is retired");
                return outcome;
            }
            var result=inner is not null?await inner.HandleAsync(packet,context,token)
                :packet.Opcode==LocalPrivilegePackets.TeleportOpcode?await Teleport():await Claim();
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is null||!LocalEntryRules.Owns(account,context.Session.Id)){sent.Remove(context.Session);return result;}
            // 从未购买过的账号不多发任何包。
            if(account.Premium.Privilege==LocalPrivilegeState.Empty)
            {
                if(inner is null&&packet.Opcode==LocalPrivilegePackets.PanelOpcode)
                    await Send(0,LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.Panel(false,0,false,0,0,LocalPrivilegeRules.Season,0));
                return result;
            }
            var projection=sent.GetOrCreateValue(context.Session);
            await DungeonBuff();
            if(account.Phase!=LocalEntryPhase.TownReady||context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})return result;
            var now=clock();int day=LocalPrivilegeRules.Day(now);
            if(account.Premium.Privilege.Active(now)&&account.Premium.Privilege.LastDay<day&&projection.Last?.Day!=day)
            {
                var visit=await Submit(LocalPrivilegeRules.Visit);
                await context.RecordResultAsync("LocalPrivilegeVisit"+visit.Status,visit.Reason??"Login day recorded");
                account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
            }
            var state=account.Premium.Privilege;bool active=state.Active(now);
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,account.Selected!.Id,state,active,day);
            var last=projection.Last;
            if(last==stamp&&packet.Opcode!=LocalPrivilegePackets.PanelOpcode)return result;
            // 进城时的角色包已带标志；只有在城内购买或到期才需要重发自己的外观。
            if(last is not null&&last.Character==stamp.Character&&last.Active!=active||last is null&&packet.Opcode==64&&active)
                await Send(0,2,LocalActorProjection.Mode0(context,LocalEntryModule.View(account.Selected)));
            await Send(0,LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.Panel(active,checked((uint)state.ExpiresAt),LocalPrivilegeRules.DailyReady(state,now),
                (uint)state.Days,state.Claimed,LocalPrivilegeRules.Season,(uint)Math.Max(0,(state.ExpiresAt-now.ToUnixTimeSeconds()+86399)/86400)));
            projection.Last=stamp;
            return result;

            async Task DungeonBuff()
            {
                var run=context.Session.Snapshot.Get<LocalDungeonState>();
                bool wanted=run is {Phase:LocalDungeonPhase.Ready,Definition:{} dungeon}&&run.RunId!=Guid.Empty
                    &&LocalPrivilegeRules.HasDungeonBuff(dungeon.Id)&&account!.Premium.Privilege.Active(clock());
                Guid next=wanted?run!.RunId:Guid.Empty;
                if(next==projection.BuffRun)return;
                if(projection.BuffRun!=Guid.Empty)await Send(0,LocalPrivilegePackets.BuffRemoveOpcode,LocalPrivilegePackets.BuffRemove(LocalPrivilegeRules.DungeonBuff));
                if(wanted)await Send(0,LocalPrivilegePackets.BuffAddOpcode,LocalPrivilegePackets.BuffAdd(LocalPrivilegeRules.DungeonBuff,checked((uint)account!.Premium.Privilege.ExpiresAt)));
                projection.BuffRun=next;
            }
            async Task<RouteResult> Claim()
            {
                LocalPrivilegeOutcome? outcome=null;string? reason=null;
                try
                {
                    var (group,key)=LocalPrivilegePackets.ReadClaim(packet.Body);
                    int tier=group==0&&key==0?LocalPrivilegeRules.Daily:-3;
                    if(group==1)for(int i=0;i<LocalPrivilegeRules.Rewards.Length;i++)if(LocalPrivilegeRules.Rewards[i].Days==key)tier=i;
                    if(tier==-3)reason="Unknown privilege reward selection";
                    else
                    {
                        uint box=tier==LocalPrivilegeRules.Daily?LocalPrivilegeRules.DailyBox:LocalPrivilegeRules.Rewards[tier].Box;
                        await Task.Run(()=>prepare(box),token);
                        outcome=await Submit(tier);reason=outcome.Reason;
                    }
                }
                catch(ProtocolException ex) when(ex.Message.StartsWith("Invalid privilege claim",StringComparison.Ordinal)){reason=ex.Message;}
                catch(InvalidDataException ex){reason=ex.Message;}
                bool ok=outcome?.Status=="Saved";
                await Send(1,LocalPrivilegePackets.PanelOpcode,LocalPrivilegePackets.Claimed(ok));
                if(ok)await Send(0,13,LocalAssetsModule.BagPacket(outcome!.Assets!));
                else await Text("优享礼遇奖励领取失败："+reason switch
                {
                    "Privilege service is not active"=>"特权未生效或已到期。",
                    "Privilege daily reward is already claimed"=>"今天的礼盒已经领过，早上 6 点后再来。",
                    "Privilege login days are insufficient"=>"累计登录天数还不够。",
                    "Privilege login reward is already claimed"=>"这个累计礼盒已经领过。",
                    "Asset destination category is full"=>"背包已满。",
                    _=>"请在城镇重试。"
                });
                await context.RecordResultAsync("LocalPrivilegeClaim"+(outcome?.Status??"Rejected"),reason??"Reward and claim committed together");
                return new("LocalPrivilegeClaim"+(outcome?.Status??"Rejected"),reason);
            }
            async Task<RouteResult> Teleport()
            {
                LocalTeleportOutcome? outcome=null;string? reason=null;
                try
                {
                    var use=LocalPrivilegePackets.ReadTeleport(packet.Body);
                    var effect=await context.Session.SubmitAsync(new LocalTeleportCommand(packet.Sequence,0,LocalPrivilegeRules.TemplateId,
                        LocalPrivilegeTeleportDefinition.List,use.Town,use.Area,use.X,use.Y),token);
                    outcome=effect.Outcome as LocalTeleportOutcome??throw new ProtocolException("Teleport owner omitted its result");
                    if(outcome.Result==LocalTeleportStatus.LeaseLost)throw new ProtocolException("Teleport account lease lost");
                    reason=outcome.Reason;
                }
                catch(ProtocolException ex) when(ex.Message.StartsWith("Invalid privilege teleport",StringComparison.Ordinal)){reason=ex.Message;}
                bool ok=outcome?.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
                await Send(1,LocalPrivilegePackets.TeleportOpcode,LocalPrivilegePackets.Teleported(ok,reason=="Privilege teleport is cooling down"));
                if(ok)
                {
                    var actor=LocalEntryModule.View(outcome!.Account.Selected!);
                    await Send(0,23,LocalEntryPackets.Area(actor));await Send(0,24,LocalEntryPackets.Town(actor));
                }
                await context.RecordResultAsync("LocalPrivilegeTeleport"+(outcome?.Result.ToString()??"Rejected"),reason??"Town move committed");
                return new("LocalPrivilegeTeleport"+(outcome?.Result.ToString()??"Rejected"),reason);
            }
        }
    }
}
