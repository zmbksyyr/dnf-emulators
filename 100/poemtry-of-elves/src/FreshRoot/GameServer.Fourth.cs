using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task RestoreFourthAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s))return;
        await ReturnOrphanBidAsync(s);
        await DeliverFourthMailAsync(s);
        await WeeklyProgressAsync(stream,s,WeeklyEvent.Login);
        if(ExpeditionChannel(s))await PublishExpeditionAsync(stream,s);
    }

    private async Task<bool> RouteFourthAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        uint id=body.Length>=4?BitConverter.ToUInt32(body):0;
        Task Fail()=>SendAsync(stream,s,1,op,Packets.Fail(20),"fourth-denied");
        bool Replay()
        {
            if(!CurrentPlayer(s) || IsDuelChannel(s) || EpicReplay(s,op,s.EpicSequence))return true;
            RememberEpic(s,op,s.EpicSequence);
            return false;
        }
        if(op==18 && await SkillCostAsync(stream,s,body))return true;
        if(op==38)await SkillTitleCastAsync(stream,s,body);
        if(op==1901)
        {
            if(Replay())await Fail();
            else await HandleRaidBidAsync(stream,s,body);
            return true;
        }
        if(op==1919)
        {
            if(Replay() || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0)await Fail();
            else await ClaimWeeklyButtonAsync(stream,s,body);
            return true;
        }
        if(op==36 && body.Length>=9 && !s.ChannelEntryAreaPending && (id==47 || ExpeditionChannel(s)))
        {
            if(id!=47 || !ExpeditionChannel(s) || !CurrentPlayer(s) || s.Phase!="Town" ||
                !AeternaStory.Open(s.Selected,body[4]) || _store.ExpeditionProfile(s.Selected) is not {} profile ||
                profile.Level<AeternaCN.AreaLevel(body[4]))
            {await Fail();return true;}
        }
        if(op==16 && (ExpeditionChannel(s) || AeternaCN.Arenas.ContainsKey(id)))
        {await Fail();return true;}
        if(op==44 && s.Selected!=null && body.Length>=2)
        {
            ushort slot=BitConverter.ToUInt16(body);
            long item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
            if(AeternaCN.Capsule(item)>0)
            {
                if(body.Length<15 || body[2]!=0 || BitConverter.ToUInt32(body,7)!=item || Replay())await Fail();
                else await UseExpeditionCapsuleAsync(stream,s,slot,BitConverter.ToUInt32(body,3),item);
                return true;
            }
        }
        if(op is >=1858 and <=1862)
        {
            if(Replay() || !ExpeditionTown(s) || ExpeditionAreaDenial(s)!=null)await Fail();
            else if(op==1858)await EnterExpeditionAsync(stream,s,body);
            else if(op==1859)await ClaimExpeditionLevelAsync(stream,s,body);
            else if(op==1860)await ClaimExpeditionDailyAsync(stream,s,body);
            else if(op==1861)await ExpeditionWorkshopAsync(stream,s,body);
            else await ClaimExpeditionBookAsync(stream,s,body);
            return true;
        }
        if(s.Expedition is not {} run)return false;
        if(!CurrentPlayer(s))return true;
        if(op is 39 or 45 && Replay()){await Fail();return true;}
        switch(op)
        {
            case 45:
                int index=body.Length<2?-1:Array.FindIndex(run.Layout.Rooms,r=>r.X==body[0] && r.Y==body[1]);
                if(index<0 || s.PlayerDead || run.Group[0]!=s || !ExpeditionTogether(s,run) ||
                    run.Group.Any(p=>!p.Expedition.CanMove(p,run.Layout.Rooms[index])))
                {await Fail();break;}
                foreach(var p in run.Group)
                {
                    p.Room=index;p.MapId=run.Layout.Rooms[index].Id;p.RoomKills.Clear();p.Phase="DungeonSelect";
                }
                foreach(var p in run.Group)await SendToSessionAsync(p,1,45,Packets.Ack(),"expedition-move45");
                await SendThirdMapsAsync(run.Group);
                break;
            case 39:
                if(body.Length>=38 && body[37]==0 && !ThirdObjects.IsObjectReport(body))
                    await ExpeditionKillAsync(s,run,id);
                break;
            case 43:
                if(body.Length<4 || !run.CanPickUp(s,id) || s.GroundDrops[id].Picked)await Fail();
                else await HandleDungeonPickupAsync(stream,s,body);
                break;
            case 46:
                if(!run.Matches(s) || !s.Op31Sent || !s.SettlementStarted || s.SettlementPublished)break;
                s.SettlementPublished=true;
                var time=(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,1,int.MaxValue);
                var ids=run.Roster;
                await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)run.Character,time,0,ids),"expedition-34");
                await SendAsync(stream,s,0,261,[SettlementOptions(s)],"expedition-options261");
                await ReportExpeditionClearAsync(stream,s,run);
                break;
            case 72:
                if(body.Length<2 || body[0]!=1 || body[1]!=2 && !s.SettlementPublished)await Fail();
                else
                {
                    await SendAsync(stream,s,1,72,[1,body[0],body[1]],"expedition-72");
                    await DispatchCoreAsync(stream,s,"expedition-return",42,[]);
                    await PublishExpeditionAsync(stream,s);
                }
                break;
            case 42:
                if(CharStore.ExpeditionPaid(s.Selected,run))
                {
                    var root=System.Text.Json.Nodes.JsonNode.Parse(s.Selected.StateJson).AsObject();
                    root.Remove(CharStore.ExpeditionStamp);
                    var clean=s.Selected with {StateJson=root.ToJsonString()};
                    if(_store.CommitPartyStates([s.Selected],[clean]))ApplyTicketRow(s,clean);
                }
                return false;
            case 70 or 71 or 117: break;
            default:return false;
        }
        return true;
    }

    private async Task EnterExpeditionAsync(Stream stream,GameSession s,byte[] body)
    {
        var first=SelectExpedition(s,body,out string reason);
        if(first==null){await DenyExpeditionAsync(stream,s,reason);return;}
        GameSession[] group=s.PartyId==0?[s]:SpecialMembers(s);
        if(!ValidHopeGroup(s,group) || group[0]!=s || group.Any(p=>p.Stream==null || p.GamePort!=s.GamePort ||
           p.Area!=s.Area || p.ActiveDungeonRoute!=null || !ExpeditionTown(p)))
        {await DenyExpeditionAsync(stream,s,"请由队长在全员到达同一区域后发起挑战");return;}
        var now=DateTimeOffset.UtcNow;
        var before=group.Select(p=>p.Selected).ToArray();
        var plans=new AeternaCN.Run[group.Length];
        var after=new CharRow[group.Length];
        var roster=before.Select(p=>(ushort)p.Id).ToArray();
        for(int i=0;i<group.Length;i++)
        {
            var chosen=i==0?first:SelectExpedition(group[i],body,out reason);
            if(chosen==null){await DenyExpeditionAsync(stream,s,reason);return;}
            var plan=plans[i]=new(before[i],first.Pick,first.Route){Group=group,Roster=roster};
            after[i]=_store.PlanExpedition(before[i],plan,now,out reason);
            if(after[i]==null){await DenyExpeditionAsync(stream,s,reason);return;}
        }
        if(!_store.CommitPartyStates(before,after)){await DenyExpeditionAsync(stream,s,"入场记录已变化");return;}
        FieldFor(s,s.Area).Consume(first.Pick,Environment.TickCount64);
        for(int i=0;i<group.Length;i++)
        {
            var p=group[i];
            ApplyTicketRow(p,after[i]);p.Expedition=plans[i];
            PrepareThird(p,plans[i].Layout,first.Pick.Arena.Difficulty);
        }
        for(int i=0;i<group.Length;i++)
        {
            var p=group[i];
            await AcceptExpeditionAsync(p.Stream,p,plans[i]);
            await SendAsync(p.Stream,p,0,9,NativePartyInfo(p,refresh:p.PartyId!=0),"expedition-party9");
            await SendCraftChangesAsync(p.Stream,p,before[i]);
            await SendThirdProfileAsync(p.Stream,p);
            var info=Packets.DungeonInfo(p.DungeonId,p.DungeonDifficulty);
            SirocoQuestChain.ApplyDungeonInfo(info,p.ActiveDungeonRoute);
            await SendAsync(p.Stream,p,0,28,info,"expedition-grid28");
        }
        await SendThirdMapsAsync(group);
        foreach(var p in _online.Values.Where(p=>p.GamePort==s.GamePort && p.Area==s.Area && ExpeditionTown(p)).ToArray())
            await SendExpeditionFieldAsync(p.Stream,p,true);
    }

    private bool ExpeditionTogether(GameSession s,AeternaCN.Run run) =>
        ValidHopeGroup(s,run.Group) && run.Group.All(p=>CurrentPlayer(p) && p.GamePort==s.GamePort &&
        p.Expedition?.Group==run.Group && p.Phase=="Dungeon" && p.MapId==s.MapId && p.Expedition.Matches(p));

    private async Task ExpeditionKillAsync(GameSession s,AeternaCN.Run run,uint actor)
    {
        if(!ExpeditionTogether(s,run) || !run.CanDefeat(s,actor) ||
            run.Group.Any(p=>!p.Expedition.CanDefeat(p,actor,mirrored:true)))return;
        foreach(var p in run.Group)
        {
            var drops=ExpeditionGround(p,(ushort)actor);
            if(!p.KilledByMap.TryGetValue(p.MapId,out var dead))p.KilledByMap[p.MapId]=dead=new();
            dead.Add(actor);p.RoomKills.Add(actor);p.Expedition.Defeated(p);
            await SendToSessionAsync(p,0,38,Packets.GroundDeath((ushort)actor,0,drops),"expedition-ground38");
        }
        foreach(var p in run.Group)await TryFinishExpeditionAsync(p);
    }

    private async Task TryFinishExpeditionAsync(GameSession s)
    {
        if(s.SettlementStarted || s.Expedition?.Won(s)!=true || !CurrentPlayer(s))return;
        s.SettlementStarted=true;
        try
        {
            var saved=_store.CommitExpeditionClear(s);
            if(saved==null)return;
            ApplyTicketRow(s,saved);s.Op31Sent=true;
            await SendToSessionAsync(s,0,31,[0],"expedition-clear31");
        }
        finally{if(!s.Op31Sent)s.SettlementStarted=false;}
    }
}
