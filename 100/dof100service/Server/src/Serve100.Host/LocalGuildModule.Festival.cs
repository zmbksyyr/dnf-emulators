using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Game.LocalGuildFestival;
using F=Serve100.Protocol.LocalGuildFestivalPackets;

namespace Serve100.Host;

public sealed partial class LocalGuildService
{
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> FestivalRoutes(
        IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,ILocalQuestCatalog? quests=null)
    {
        foreach(var route in routes)
        {
            if(route.Key is not {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1})
            {yield return route;continue;}
            if(route.Key.Opcode is 1776 or 1777)continue;
            yield return route.Key.Opcode is 21 or 31 or 36 or 507 or 1715 or 120 or 143
                ?new(route.Key,new FestivalHandler(this,quests,route.Value)):route;
        }
        foreach(ushort op in new ushort[]{1776,1777})
        {
            var handler=new FestivalHandler(this,quests,null);
            BodyProbes.Register(op,handler);
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,op),handler);
        }
    }
    private sealed class FestivalDisplay
    {
        public ushort Actor,Room,Area,Owner;
        public long Epoch,Revision,Day;
        public byte[] State=[];
    }
    private readonly ConditionalWeakTable<GameSession,FestivalDisplay> _festivalDisplays=new();
    private async Task<LocalGuildFestivalOutcome?> FestivalAsync(GameSession session,ushort actor,ushort op,
        ushort sequence,uint action,ushort value,LocalGuildFestivalMission? mission,CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if(_registry.Of(actor) is not {} guild||guild.Member(actor) is not {} member)return null;
            var command=new LocalGuildFestivalCommand(actor,new(guild.Id,guild.CreatedAt),member.Grade,op,sequence,action,value,mission);
            return (await session.SubmitAsync(command,token)).Outcome as LocalGuildFestivalOutcome;
        }
        finally{_gate.Release();}
    }
    private sealed class FestivalHandler(LocalGuildService service,ILocalQuestCatalog? quests,IFrameHandler? inner):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket p)=>p.Opcode switch
        {
            1776=>p.Body.Length==25,1777=>p.Body.Length==13,_=>inner is not IBodyProbe probe||probe.Accepts(p)
        };
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var session=context.Session;
            ValueTask Send(byte cls,ushort id,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,cls,id,packet.Sequence,body),token);
            ValueTask<RouteResult> Pass()=>inner!.HandleAsync(packet,context,token);
            ushort op=packet.Opcode,value=0;
            uint action=0;
            bool valid=true;
            RouteResult? prior=null;
            LocalQuestTicketDto? ticket=null;
            switch(op)
            {
                case 21:
                    if(packet.Body.Length!=17||BitConverter.ToUInt32(packet.Body,8)!=Shop&&BitConverter.ToUInt32(packet.Body,12)!=Merchant)
                        return await Pass();
                    action=BitConverter.ToUInt32(packet.Body);
                    valid=BitConverter.ToUInt32(packet.Body,8)==Shop&&BitConverter.ToUInt32(packet.Body,12)==Merchant
                        &&BitConverter.ToUInt32(packet.Body,4)==1&&packet.Body[16]==0;
                    break;
                case 507:
                    if(packet.Body.Length!=19||LocalQuestTicketPackets.Read(packet.Body) is not {Action:255 or 257} use)return await Pass();
                    ticket=use;action=use.Action;value=use.Slot;
                    valid=use is {List:0,Reserved:0,Argument0:0,Argument1:0};
                    break;
                case 31:
                    if(session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} c}
                        ||ActiveMission(c,service._clock.GetUtcNow()) is not {} mission||LocalQuestsPackets.ReadId(packet.Body,31)!=mission.Quest
                        ||service.GuildOf(c.Id)!=c.Gameplay.GuildFestival!.MissionGuild)return await Pass();
                    await Send(1,31,LocalQuestsPackets.Accepted(mission.Quest,1));
                    return new("GuildFestivalConfirmed");
                case 1776:valid=F.ReadGame(packet.Body,out action,out value);break;
                case 1777:valid=packet.Body.Length==13;break;
                default:
                    prior=await Pass();
                    if(session.Snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} selected}
                        ||!service.IsMember(selected.Id))return prior;
                    if(selected.Town!=8&&session.Snapshot.Get<LocalGuildFestivalView>() is not {NextMinute:>0})return prior;
                    op=0;break;
            }
            var before=session.Snapshot.Get<LocalAccountSnapshot>();
            var result=valid&&before?.Selected is {} actor
                ?await service.FestivalAsync(session,actor.Id,op,packet.Sequence,action,value,
                    (op==21&&action==Ticket||op==507&&action==255)?(quests as ILocalGuildFestivalCatalog)?.FestivalMission:null,token)
                :null;
            if(result is not {View:{} view,Progress:{} progress,Hall:{} hall})
            {
                if(prior!=null)return prior;
                await Send(1,op,ticket!=null?LocalQuestTicketPackets.Rejected(ticket):LocalCommercePackets.Rejected(20));
                if(result?.Error is {} message)await Send(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.SystemLine(message));
                return new("GuildFestivalRejected",result?.Error);
            }
            var current=session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            var display=service._festivalDisplays.GetOrCreateValue(session);
            bool same=display.Actor==view.Actor&&display.Epoch==view.Epoch;
            if(op==21)
            {
                var assets=result.Assets!;
                var row=LocalItemRules.All(assets).Single(x=>x.Location==0&&x.Slot==result.Slot);
                uint medals=LocalItemRules.All(assets).FirstOrDefault(x=>x.Location==0&&x.Slot==2&&x.Template.TemplateId==2)?.Count??0;
                var item=LocalAssetsModule.ItemView(row);
                await Send(1,21,LocalCommercePackets.Bought((uint)assets.Gold,medals,(uint)assets.Cera,
                    new(row.Slot,action,1,row.Attributes.Durability,LocalAssetsPackets.ItemRow(item))));
                await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta((uint)assets.Gold,[item],[]));
            }
            if(ticket!=null)await Send(1,507,LocalQuestTicketPackets.Accepted(ticket));
            if(op==1776)await Send(1,1776,F.Ack(action));
            if(op==1777)await Send(1,1777,F.Dance(DanceBox,progress.Dances));
            if(op==507||op==1776&&action==1)await Send(0,14,LocalAssetsPackets.OrdinaryBagDelta(null,[],[value]));
            if(quests!=null&&(op==507&&action==255||same&&display.Day!=progress.Day&&current.Gameplay.GuildFestival?.Mission!=null))
                await Send(0,561,LocalQuestsModule.ProjectionPackets(current,session.Snapshot.Get<LocalAssetsSnapshot>()!,quests)
                    .Single(p=>p.Opcode==561).Body);
            bool open=LocalFestivalCalendar.Active(2528,service.Now);
            uint state=view.Until>0?1u:same&&display.State.Length==11&&(display.State[3]==1||display.State[3]==2&&view.Area==3)?2u:0u;
            var status=F.Status(open?progress.Plays:0,open?progress.Boxes:0,open?progress.Dances:0,state,view.Until);
            if((open||same)&&(!same||!display.State.AsSpan().SequenceEqual(status)))await Send(0,1919,status);
            if(op==1776&&action==4)await Send(0,509,new PacketWriter().U16(current.Id).Bytes());
            if(op==1776&&action==6&&result.Round is {} hand)
            {
                await Send(0,1916,F.Result(hand.Turn,Outcome(value,result.Rival),value,result.Rival));
                if(hand.Turn==Rounds)await Send(0,1916,F.Prize(VictoryBox,result.Boxes));
                else await Send(0,1917,F.Turn(hand.Turn+1,hand.Owner));
            }
            var room=open&&Lobby(current)?hall.Room:null;
            if(room==null&&same&&display.Room!=0&&!(op==1776&&action==6))
                await Send(0,511,new PacketWriter().U16(display.Room).U16(display.Owner).Bytes());
            if(room!=null&&(room.Contains(current.Id)||!room.Started))
            {
                bool resume=!same||display.Room!=room.Number||display.Area!=view.Area;
                if(resume||!room.Started&&display.Revision!=hall.Revision)
                    await Send(0,497,F.Lobby(room.Number,room.Owner,room.Name,room.Guests));
                if(room.Started&&room.Owner==current.Id&&(resume||op==1776&&action==5))
                {
                    await Send(0,1915,F.Roster(room.Owner));
                    await Send(0,1917,F.Turn(room.Turn+1,room.Owner));
                }
            }
            display.Epoch=view.Epoch;display.Actor=view.Actor;display.Day=progress.Day;
            display.State=status;display.Revision=hall.Revision;display.Area=view.Area;
            display.Room=room?.Number??0;display.Owner=room?.Owner??0;
            if(op==1777||result.Boxes>0)await LocalCommerceModule.ProjectMailAlarmAsync(context,packet.Sequence,result.Account!,token);
            return prior??new("GuildFestivalApplied");
        }
    }
}
