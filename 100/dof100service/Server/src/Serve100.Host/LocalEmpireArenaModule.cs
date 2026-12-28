using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalEmpireArenaModule
{
    // 只展示本账号本周困难最佳。基准时间来自 tagtournament.etc，不据此开放排行领奖。
    internal static byte[] BestTime(LocalEmpireBest? best)=>new PacketWriter().U32(best?.Milliseconds??0)
        .U8(best?.Job??16).U8(best?.PartnerJob??16).U8(best?.Grow??0).U8(best?.PartnerGrow??0)
        .U32(240000).U8(0).Bytes();
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143 or 15 or 16 or 39 or 42}
                ?new(route.Key,new Handler(route.Value)):route;
        foreach(ushort op in new ushort[]{1452,1453,1460,1461,1610})
        {
            int length=op==1452?4:op==1610?0:1;
            BodyProbes.Register(op,new ParseBodyProbe(body=>{if(body.Length!=length)throw new ProtocolException("Empire arena request size");}));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Handler(null));
        }
    }

    private sealed class Handler(IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            ushort op=packet.Opcode;
            byte[] body=packet.Body;
            ValueTask Send(byte cls,ushort opcode,byte[] data)=>context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,data),token);
            async ValueTask<RouteResult> Reject()
            {
                await Send(1,op,LocalEntryPackets.Failure(20));
                return new("LocalEmpireRejected");
            }
            async ValueTask<LocalEmpireOutcome?> Submit(LocalEmpireCommand command)=>
                (await session.SubmitAsync(command,token)).Outcome as LocalEmpireOutcome;
            async ValueTask Status(LocalEmpireTicket? day,LocalEmpireBest? best=null)
            {
                await Send(0,1391,day is null?new byte[3]:[1,day.Mode,day.PaidStages]);
                await Send(0,1620,BestTime(best??day?.CurrentBest(DateTimeOffset.UtcNow)));
            }
            if(context.ChannelId!=LocalChannelCatalog.EmpireArenaId)
                return inner is null?await Reject():await inner.HandleAsync(packet,context,token);
            if(inner is null)
            {
                if(op==1452&&body.Length==4&&body[0]==body[2]
                    &&await Submit(new(LocalEmpireAction.Pair,body[1],body[3],body[0])) is {Accepted:true})
                    await Send(1,op,[1,..body]);
                else if(op==1453&&body.Length==1&&await Submit(new(LocalEmpireAction.Purchase,body[0]))
                    is {Accepted:true,Assets:{} assets,Ticket:{} ticket})
                {
                    await Send(1,op,new PacketWriter().U8(1).U32(checked((uint)assets.Gold)).Bytes());
                    await Status(ticket);
                }
                else if(op is 1460 or 1461&&body.Length==1
                    &&await Submit(new(op==1460?LocalEmpireAction.Tag:LocalEmpireAction.Down,body[0])) is {Accepted:true,Team:{} active})
                {
                    await Send(1,op,[1]);
                    if(active.Defeated!=3)await Send(0,1395,[active.Role]);
                }
                else return await Reject();
                return new("LocalEmpireAccepted");
            }
            if(op==15)
            {
                uint id=LocalDungeonPackets.ReadSelector(body);
                if(!LocalEmpireArenaRules.Supported(id)||(await session.SubmitAsync(new LocalDungeonSelectCommand(id),token)).Outcome
                    is not LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened or LocalDungeonStatus.SelectorAcknowledged})return await Reject();
                await Send(1,15,[1,1,0]);
                await Send(0,27,LocalDungeonPackets.SelectorPreparation47());
                return new("LocalEmpireSelector");
            }
            var team=session.Snapshot.Get<LocalEmpireTeam>();
            var account=session.Snapshot.Get<LocalAccountSnapshot>();
            byte[]? companion=null;
            if(op==16)
            {
                if(body.Length is not (21 or 25)||!LocalEmpireArenaRules.Supported(BinaryPrimitives.ReadUInt32LittleEndian(body))||
                    account is null||team?.Resolve(account) is not {} partner)return await Reject();
                var view=LocalEntryModule.CombatView(partner) with
                    {Skills=partner.Gameplay.Skills.Select(s=>new LocalActorSkillView(s.Slot,s.Id,s.Level)).ToArray()};
                companion=LocalBlackCrowElitePackets.EmpirePartner(team.Captain,view);
            }
            var previous=session.Snapshot.Get<LocalDungeonState>();
            if(op==39&&team is {Defeated:3}&&previous?.RunId==team.Fight)return await Reject();
            var result=await inner.HandleAsync(packet,context,token);
            var run=session.Snapshot.Get<LocalDungeonState>();
            if(companion!=null&&run is {Phase:LocalDungeonPhase.Loading,Gate:LocalEmpireArenaRules.Gate}&&run.RunId!=previous?.RunId)
                await Send(0,1382,companion);
            if(result.Outcome=="LocalEntryTownReady"||op==42&&run?.Phase==LocalDungeonPhase.Idle)
            {
                if(await Submit(new(LocalEmpireAction.View)) is {Accepted:true} status)await Status(status.Ticket,status.Best);
                if(account is not null&&team?.Resolve(account) is not null)
                {
                    var ids=account.Characters.Select(c=>c.Id).ToList();
                    int first=ids.IndexOf(team.Captain),second=ids.IndexOf(team.Partner);
                    if(first>=0&&second>=0)await Send(0,1381,[team.Realm,checked((byte)first),team.Realm,checked((byte)second)]);
                }
            }
            if(op==39&&run is not null&&LocalEmpireArenaRules.Defeated(run)
                &&await Submit(new(LocalEmpireAction.Reward)) is {Accepted:true,Ticket:{} day,Assets:{} paid,Account:{} current} reward)
            {
                if(reward.ScoreOnly){await Status(day);return result;}
                var (a,b)=day.Reward(day.PaidStages);
                await LocalAssetsModule.ProjectGameplayAsync(context,packet.Sequence,current,paid,token);
                await Send(0,1390,new PacketWriter().U8(2).U32(10304532).U16((ushort)a).U32(10304533).U16((ushort)b).Bytes());
                await Status(day);
            }
            return result;
        }
    }
}
