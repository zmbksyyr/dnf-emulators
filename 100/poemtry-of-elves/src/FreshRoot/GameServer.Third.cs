using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    private void ClearThird(GameSession s)
    {
        s.ActiveDungeonRoute=null;
        s.Grief=null;s.Gathering=null;s.Tournament=null;s.Abaddon=null;s.Altar=null;
        s.Expedition=null;
        s.Land=null;
        s.Hope=null;
        s.Grave=null;
        _rubyWindows.Remove(s);
        _rubySales03.Remove(s);
    }

    private async Task RecoverHopeAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Selected is not {} row || !row.StateJson.Contains(CharStore.HopeQueue,StringComparison.Ordinal))return;
        if(_store.ClaimHopeCard(row) is not {} saved)
        {
            await ActivityFeedbackAsync(stream,s,"代号：希望 · 翻牌奖励已保留，整理背包后重新选择角色领取。");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendCraftChangesAsync(stream,s,row);
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(saved)),"hope-recover-wallet14");
    }

    private async Task RestoreThirdAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Phase!="Town")return;
        await DeliverLandMailAsync(s);
        await RecoverHopeAsync(stream,s);
        if(CharStore.HopeUnlocked(s.Selected))await RefreshHopeAsync(stream,s);
        if(s.Selected.Level<70)await SendCareerCountAsync(stream,s);
        await PublishLandCountAsync(stream,s);
        await PublishGraveAsync(stream,s,true);
        await PublishRubyWindowAsync(stream,s,true);
    }

    private async Task<bool> RouteThirdAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        bool active=s.ActiveDungeonRoute!=null;
        uint id=body.Length>=4?BitConverter.ToUInt32(body):0;
        Task Fail()=>SendAsync(stream,s,1,op,Packets.Fail(20),"third-refused");
        bool Replay()
        {
            var seq=s.EpicSequence;
            if(!CurrentPlayer(s) || IsDuelChannel(s) || EpicReplay(s,op,seq))return true;
            RememberEpic(s,op,seq);
            return false;
        }
        if(await HandleCareerPreviewAsync(stream,s,op,body))return true;
        // V34 waits for a success byte and a signed 32-bit selection before
        // retrying C15/C16. Only C16 may reserve entries or charge fatigue.
        if(op==1590)
        {
            if(body.Length!=0 || !CurrentPlayer(s) || s.Phase!="Town" || IsDuelChannel(s) ||
                IsAnyRaidChannel(s) || !CharStore.HopeUnlocked(s.Selected))
                await Fail();
            else
            {
                await SendAsync(stream,s,0,537,CharStore.HopeEntryCounts(s.Selected,DateTimeOffset.UtcNow),"hope-preview537");
                await SendAsync(stream,s,1,1590,Packets.AckU32(0),"hope-preview1590");
            }
            return true;
        }
        if(op==16 && (id is CharStore.HopeDungeon or LostLandCN.Dungeon or GraveTowerCN.Dungeon || RubyFloor03.Managed(id)))
        {
            if(body.Length<5 || body[4]>4 || Replay())await Fail();
            else await EnterThirdAsync(stream,s,id);
            return true;
        }
        if(op==777)
        {
            if(Replay() || IsAnyRaidChannel(s))await Fail();
            else await ChangeLowLevelCareerAsync(stream,s,body);
            return true;
        }
        if(op==25 && s.Selected!=null && CharStore.GetInventory(s.Selected).Any(v=>v.Slot==id && LostLandCN.Drawing(v.ItemId)!=null))
        {
            if(Replay() || s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0)await Fail();
            else await HandleAssemblyAsync(stream,s,body);
            return true;
        }
        if(op==21 && body.Length>=12 && BitConverter.ToUInt32(body,8)==RubyTownShop03)
        {
            if(body.Length!=17 || body[16]!=0 || s.Phase!="Town" || Replay())await Fail();
            else await TakeRubyByGrade03Async(stream,s,body);
            return true;
        }
        if(op is 1719 or 1875)
        {
            if(Replay())await Fail();
            else if(op==1719)await SelectRubyBoxesAsync(stream,s,body);
            else await CombineRubyBoxesAsync(stream,s,body);
            return true;
        }
        if(op is 507 or 44 && s.Selected!=null && body.Length>=2)
        {
            ushort slot=BitConverter.ToUInt16(body);
            long item=CharStore.GetInventory(s.Selected).FirstOrDefault(i=>i.Slot==slot).ItemId;
            if(op==507 && item==10307551)
            {
                if(Replay() || !await HandleHopeActionAsync(stream,s,body))await Fail();
                return true;
            }
            if(op==44 && (LostLandCN.Ticket(item) || LostLandCN.Supply(item) || CharStore.HopeUseTicket(item)))
            {
                if(body.Length<15 || body[2]!=0 || BitConverter.ToUInt32(body,7)!=item || Replay())await Fail();
                else if(LostLandCN.Ticket(item))await UseLandTicketAsync(stream,s,slot,BitConverter.ToUInt32(body,3),item);
                else if(LostLandCN.Supply(item))await UseLandSupplyAsync(stream,s,slot,BitConverter.ToUInt32(body,3),item);
                else if(s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 &&
                    s.Selected is {} before && _store.RestoreHope(before,slot,item,DateTimeOffset.UtcNow) is {} after)
                {
                    ApplyTicketRow(s,after);
                    await ConfirmLandItemAsync(stream,s,slot,BitConverter.ToUInt32(body,3),item);
                    await SendCraftChangesAsync(stream,s,before);
                    await RefreshHopeAsync(stream,s);
                }
                else await Fail();
                return true;
            }
        }
        if(!active)
        {
            if(op==15 && CurrentPlayer(s) && s.Phase=="Town")
            {
                if(s.Town==42 && s.Area==0)await RefreshRubyTownAsync(stream,s,DateTimeOffset.UtcNow);
                if(AtGraveGate(s))await PublishGraveAsync(stream,s);
                if(AtJoann(s))await PublishLandCountAsync(stream,s);
            }
            return false;
        }
        if(!CurrentPlayer(s))return true;
        // A V34 client retries C39 until it sees N38. Acknowledge a known death
        // even on a repeated sequence, without issuing loot or clear credit twice.
        if(op==39 && s.Hope is {} retry && s.Phase=="Dungeon" && IsHopeMonsterReport(body) &&
            retry.Active(s) && s.KilledByMap.TryGetValue(s.MapId,out var confirmed) && confirmed.Contains(id))
        {
            await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"hope-death-replay38");
            return true;
        }
        if(op is 39 or 45 or 72 && Replay()){await Fail();return true;}
        switch(op)
        {
            case 37:
                if(s.Grave!=null)await LoadGraveAsync(stream,s);
                else if(s.Phase is "DungeonSelect" or "Dungeon")
                {
                    await SendAsync(stream,s,1,37,Packets.Ack(),"third-load37");
                    if(s.Phase=="Dungeon")break;
                    s.Phase="Dungeon";
                    s.Land?.Load();
                    s.Abaddon?.Loaded(s);
                    s.Expedition?.Begin();
                    await SendAsync(stream,s,0,30,new byte[5],"third-ready30");
                    await SendAsync(stream,s,0,19,SkillInfoFor(s,false,AvailableSp(s,s.Selected.Level),AvailableTp(s)),"third-skills19");
                    await SendSkillSwitchAsync(stream,s,"finish-1361");
                }
                break;
            case 39:
                if(s.Grave!=null)await GraveDefeatAsync(stream,s,body);
                else if(s.Land!=null && LostLandCN.ChestCode(id))await LandChestAsync(stream,s,body);
                else await ThirdKillAsync(stream,s,body,id);
                break;
            case 45:
                if(s.Land!=null)await MoveLandAsync(stream,s,body);
                else if(s.Grave!=null)await MoveGraveAsync(stream,s,body);
                else if(!await ThirdMoveAsync(stream,s,body))await Fail();
                break;
            case 43:
                if(body.Length<4 || s.PlayerDead || s.Land?.Playing(s)==false ||
                    !s.GroundDrops.TryGetValue(id,out var drop) || drop.Map!=s.MapId || drop.Picked)await Fail();
                else if(RubyFloor03.Find(s)!=null)await PickRubyStone03Async(stream,s,drop);
                else await HandleDungeonPickupAsync(stream,s,body);
                break;
            case 520 when s.Land!=null: await LandSummonAsync(stream,s,body);break;
            case 1892 or 1893 when s.Grave!=null:await EndGraveAsync(stream,s,body,op==1893);break;
            case 46:
                if(s.Land!=null)await FinishLandAsync(stream,s);
                else if(s.Grave==null)await ThirdResultAsync(stream,s);
                break;
            case 70 or 71:
                if(s.Hope!=null && s.SettlementPublished && s.CardRound!=null)return false;
                break;
            case 40 when s.Grave!=null:
                if(s.Phase=="Dungeon" && body.Length==6 && !s.SettlementStarted)
                {
                    s.PlayerDead=true;
                    s.Grave.Ended=true;
                    await PublishPlayerLifeAsync(s);
                }
                break;
            case 41 when s.Grave!=null || RubyFloor03.Find(s)!=null:await Fail();break;
            case 117 when s.Grave!=null || s.Land!=null:break;
            case 72:
                if(body.Length is not (2 or 3) || body[0] is not (1 or 2) || body[1]>3 ||
                    body[0]==2 && (body.Length!=3 || body[2]!=1)){await Fail();break;}
                if(RubyFloor03.Find(s)!=null && s.SettlementPublished && body[1]==0)
                    await ContinueRubyAsync(stream,s,body);
                else if(s.Land!=null || s.Grave!=null || s.SettlementPublished || body[1]==2)
                {
                    await SendAsync(stream,s,1,72,[1,body[0],body[1]],"third-return72");
                    if(body[0]==1)await DispatchCoreAsync(stream,s,"third-return",42,[]);
                }
                else await Fail();
                break;
            case 42:
                if(s.Land is {} land && !await PayLandChestsAsync(stream,s,land)){await Fail();break;}
                if(s.Grave is {} grave)await DeliverGraveAsync(stream,s,grave);
                if(s.Hope!=null)await RecoverHopeAsync(stream,s);
                ClearThird(s);
                s.CardEquipment=0;s.CardRound=null;s.AutoCardDue=default;
                s.SettlementStarted=s.SettlementPublished=s.CardLayoutReady=s.CardScrollReady=false;
                s.GroundDrops.Clear();s.DungeonId=s.MapId=0;s.DungeonEnteredAt=default;s.PlayerDead=false;
                return false;
            case 15 or 16:await Fail();break;
            case 38:break;
            default:return false;
        }
        return true;
    }

    private async Task SendThirdProfileAsync(Stream stream,GameSession s)
    {
        var permission=S100LogBytes.DungeonOp5.ToArray();
        BitConverter.GetBytes(s.DungeonId).CopyTo(permission,2);
        await SendAsync(stream,s,0,5,permission,"third-permission5");
        await SendAsync(stream,s,0,105,[0],"third-105");
        await SendAsync(stream,s,0,2,DungeonUserInfo637For(s),"third-actor2");
        await RestoreAppearanceAsync(stream,s);
        await SendJadesAsync(stream,s);
        await SendSelfActorAsync(stream,s,DungeonUserInfo549For(s),"third-detail2");
        await SendItemMain13Async(stream,s);
        await SendDungeonGearAsync(stream,s);
    }

    private bool ValidHopeGroup(GameSession s,GameSession[] group)
    {
        if(group.Length is <1 or >4 || !group.Contains(s))return false;
        if(group.Length==1 && s.PartyId==0)return CurrentPlayer(s);
        return s.PartyId!=0 && group.SequenceEqual(SpecialMembers(s));
    }

    private static void PrepareThird(GameSession p,SirocoQuestChain.Layout route,byte difficulty)
    {
        if(p.Phase=="Town")
        {
            p.PreDungeonTown=p.Town;p.PreDungeonArea=p.Area;p.PreDungeonX=p.X;p.PreDungeonY=p.Y;p.PreDungeonDir=p.Dir;
        }
        p.ActiveDungeonRoute=route;
        p.DungeonId=route.Dungeon;p.DungeonDifficulty=difficulty;
        p.MapId=route.First;p.Room=Array.FindIndex(route.Rooms,r=>r.Id==route.First);
        p.SirocoChainQuest=0;p.StoryParty=null;p.Season=null;p.LoadedEliteParty=null;
        p.DungeonEnteredAt=DateTimeOffset.UtcNow;
        p.GroundDrops.Clear();p.PickedDrops.Clear();p.KilledByMap.Clear();p.RoomKills.Clear();
        p.KillSummary.Reset();p.FatigueRooms.Clear();p.LoadedStoryRooms.Clear();
        p.PlayerDead=p.SettlementStarted=p.SettlementPublished=p.Op31Sent=false;
        p.CardScrollReady=p.CardLayoutReady=p.FreeCardClaimed=p.PaidCardRevealed=false;
        p.CardEquipment=0;p.FreeCardIndex=p.PaidCardIndex=-1;p.CardRound=null;p.AutoCardDue=default;
        p.Phase="DungeonSelect";
    }

    private async Task EnterThirdAsync(Stream stream,GameSession s,uint id)
    {
        Task Deny()=>SendAsync(stream,s,1,16,Packets.Fail(20),"third-entry-rejected16");
        bool Allowed(GameSession p)=>CurrentPlayer(p) && p.SpecialRunKind==0 && p.SpecialRunPartyId==0 &&
            !IsAnyRaidChannel(p) && !IsDuelChannel(p) && p.Stream!=null && p.Town==s.Town && p.Area==s.Area;
        if(!Allowed(s) || s.Phase!="Town" && !(RubyFloor03.Managed(id) && RubyFloor03.Find(s)!=null))
        {await Deny();return;}
        GameSession[] group=[s];
        var now=DateTimeOffset.UtcNow;
        if(id==CharStore.HopeDungeon)
        {
            if(s.PartyId!=0)group=SpecialMembers(s);
            if(!ValidHopeGroup(s,group) || group[0]!=s || group.Any(p=>!Allowed(p) || p.Phase!="Town"))
            {await Deny();return;}
            var maze=OperationHope.Plan(s.Selected,Random.Shared).Layout.Maze;
            var roster=group.Select(p=>(ushort)p.Selected.Id).ToArray();
            var plans=group.Select(p=>new OperationHope.Run(p.Selected.Id,maze){Group=group,Roster=roster}).ToArray();
            var before=group.Select(p=>p.Selected).ToArray();
            var after=before.Select((p,i)=>_store.PlanHopeEntry(p,plans[i].Token,maze,now)).ToArray();
            if(!_store.SaveHopeGroup(before,after)){await Deny();return;}
            for(int i=0;i<group.Length;i++)
            {
                ApplyTicketRow(group[i],after[i]);
                group[i].Hope=plans[i];
                PrepareThird(group[i],plans[i].Layout,2);
            }
        }
        else if(s.PartyId!=0){await Deny();return;}
        else if(id==GraveTowerCN.Dungeon)
        {
            if(await EnterGraveAsync(stream,s) is not {} run){await Deny();return;}
            s.Grave=run;
            PrepareThird(s,GraveTowerCN.Route,2);
        }
        else if(id==LostLandCN.Dungeon && MayEnterLand(s))
        {
            var land=new LostLandCN.Run(s.Selected);
            if(_store.EnterLand(s.Selected,land,AdventureLedger.Day(now)) is not {} after){await Deny();return;}
            ApplyTicketRow(s,after);s.Land=land;
            PrepareThird(s,land.Route,0);
        }
        else if(SelectRuby03(s,id) is {} floor && _store.EnterRuby03(s.Selected,floor,now,RubyFloor03.Find(s)) is {} saved)
        {
            ApplyTicketRow(s,saved);
            PrepareThird(s,floor.Route,2);
        }
        else {await Deny();return;}
        foreach(var p in group)
        {
            var port=p.Stream;
            await SendAsync(port,p,0,9,NativePartyInfo(p,refresh:p.PartyId!=0),"third-party9");
            await SendAsync(port,p,1,16,Packets.Ack(3,(byte)p.Selected.Id,(byte)(p.Selected.Id>>8)),"third-accept16");
            await SendThirdProfileAsync(port,p);
            var info=Packets.DungeonInfo(p.DungeonId,p.DungeonDifficulty);
            SirocoQuestChain.ApplyDungeonInfo(info,p.ActiveDungeonRoute);
            await SendAsync(port,p,0,28,info,"third-grid28");
            if(p.Hope!=null)await RefreshHopeAsync(port,p);
            if(p.Land!=null)await PublishLandCountAsync(port,p);
            if(p.Grave!=null)await PublishGraveAsync(port,p);
            if(RubyFloor03.Find(p) is {} ruby)await PublishRubyFloorAsync(port,p,ruby);
        }
        await SendThirdMapsAsync(group);
        foreach(var p in group)await SendToSessionAsync(p,0,120,S100LogBytes.TownOp120Noti,"third-120");
    }

    private async Task SendThirdMapsAsync(GameSession[] group)
    {
        // Introduce each other player exactly once before N29, including three- and four-player rooms.
        foreach(var viewer in group)
        foreach(var peer in group)
        {
            if(viewer==peer)continue;
            await SendToSessionAsync(viewer,0,2,DungeonUserInfo637For(peer,peer:true),"hope-peer0");
            await SendToSessionAsync(viewer,0,2,DungeonUserInfo549For(peer),"hope-peer1");
        }
        foreach(var p in group)
        {
            byte[] packet;
            var room=p.ActiveDungeonRoute.Rooms[p.Room];
            p.KilledByMap.TryGetValue(room.Id,out var dead);
            if(p.Hope!=null)
            {
                var actors=OperationHope.Cells[room.Id].Monsters.Select((m,i)=>((ushort)(402+i),(uint)Math.Abs(m),
                    (byte)95,(byte)(m<0?3:0),(byte)0,(byte)255)).ToArray();
                packet=Packets.StartMap(room.Id,523124044u,dead,0,actors);
                packet[0]=room.X;packet[1]=room.Y;
            }
            else if(p.Expedition!=null)packet=p.Expedition.Map(p);
            else if(p.Land!=null)packet=p.Land.Map(p);
            else if(p.Grave!=null)packet=p.Grave.Map();
            else packet=RubyFloor03.Find(p).Map(room.Id,dead);
            await SendToSessionAsync(p,0,29,packet,"third-room29");
            await SendToSessionAsync(p,0,36,FatiguePacketFor(p),"third-fatigue36");
        }
    }

    private bool HopeTogether(GameSession s,GameSession[] group) =>
        ValidHopeGroup(s,group) && group.All(p=>p.Phase=="Dungeon" && p.MapId==s.MapId &&
            !p.SettlementStarted && p.Hope?.Group==group && p.Hope.Active(p));

    private async Task<bool> ThirdMoveAsync(Stream stream,GameSession s,byte[] body)
    {
        if(s.PlayerDead || s.Phase!="Dungeon" || body.Length<2 || s.SettlementStarted)return false;
        var rooms=s.ActiveDungeonRoute.Rooms;
        int index=Array.FindIndex(rooms,r=>r.X==body[0] && r.Y==body[1]);
        if(index<0)return false;
        var target=rooms[index];
        GameSession[] group=[s];
        if(s.Hope is {} hope)
        {
            group=hope.Group;
            if(!HopeTogether(s,group) || group[0]!=s)return false;
            var before=group.Select(p=>p.Selected).ToArray();
            var now=DateTimeOffset.UtcNow;
            var after=group.Select(p=>p.Hope.Advance(_store,p,target,now)).ToArray();
            if(!_store.SaveHopeGroup(before,after))return false;
            for(int i=0;i<group.Length;i++)
            {
                ApplyTicketRow(group[i],after[i]);
                group[i].Hope.Path.Add(target.Id);
            }
        }
        else if(RubyFloor03.Find(s)?.CanMove(s,target)!=true)return false;
        foreach(var p in group)
        {
            p.Room=index;p.MapId=target.Id;p.RoomKills.Clear();
            p.Phase="DungeonSelect";
        }
        foreach(var p in group)await SendToSessionAsync(p,1,45,Packets.Ack(),"third-move45");
        await SendThirdMapsAsync(group);
        return true;
    }

    private static List<DungeonGroundDrop> HopeDrops(GameSession s,ushort actor)
    {
        int code=OperationHope.Cells[s.MapId].Monsters[actor-402];
        var drops=new List<DungeonGroundDrop>();
        var rolls=new List<(long Item,long Count)>();
        OperationHope.AppendHopeLoot(s,actor,(uint)Math.Abs(code),(byte)(code<0?3:0),rolls,Random.Shared);
        foreach(var item in rolls)
        {
            ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
            var drop=new DungeonGroundDrop(200000u+scene,scene,item.Item,item.Count,s.MapId);
            s.GroundDrops.Add(drop.Key,drop);
            drops.Add(drop);
        }
        return drops;
    }

    // Hope uses monster placements only. V34 combat reports include extra
    // attack data. Byte 37 alone is not an object discriminator for those.
    private static bool IsHopeMonsterReport(byte[] body) =>
        (body.Length is 74 or 88 || (body.Length>=38 && body[37]==0)) && !ThirdObjects.IsObjectReport(body);

    private async Task ThirdKillAsync(Stream stream,GameSession s,byte[] body,uint actor)
    {
        if(s.Phase!="Dungeon" || s.PlayerDead || s.SettlementStarted || actor>ushort.MaxValue || body.Length<38)return;
        bool obj=ThirdObjects.IsObjectReport(body);
        if(s.Hope==null && !obj && body[37]!=0)return;
        GameSession[] group=[s];
        var ruby=RubyFloor03.Find(s);
        if(s.Hope is {} hope)
        {
            group=hope.Group;
            if(!IsHopeMonsterReport(body) || !HopeTogether(s,group) || actor<402 ||
                !OperationHope.Cells.TryGetValue(s.MapId,out var cell) || actor-402>=cell.Monsters.Length)
            {
                _log.Write($"DIAG hope-death-ignored map={s.MapId} actor={actor} length={body.Length} flag37={body[37]} object={obj} party={group.Length}");
                return;
            }
            if(s.RoomKills.Count==0)
                _log.Write($"DIAG hope-first-death map={s.MapId} actor={actor} length={body.Length} flag37={body[37]}");
        }
        else if(s.Land is {} land)
        {
            if(!land.Playing(s) || !CharStore.HasLandEntry(s.Selected,land))return;
            if(!obj && land.IsHunter(actor))
            {
                land.DefeatHunter();
                await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)actor,0,[]),"land-hunter38");
                return;
            }
            if((actor==37080)!=obj || !land.CanDefeat(s,actor))return;
        }
        else if(!RubyDeathAllowed03(s) || ruby==null || !ruby.Actors[s.MapId].Any(a=>a.Actor==actor && (a.Object!=0)==obj))return;
        if(!s.KilledByMap.TryGetValue(s.MapId,out var killed) || !killed.Contains(actor))
        {
            foreach(var p in group)
            {
                IEnumerable<DungeonGroundDrop> drops=p.Hope!=null ? HopeDrops(p,(ushort)actor) :
                    ruby!=null ? RollRubyStone03(p,(ushort)actor) : LandGround(p,(ushort)actor);
                if(!p.KilledByMap.TryGetValue(p.MapId,out var dead))p.KilledByMap[p.MapId]=dead=[];
                dead.Add(actor);
                p.RoomKills.Add(actor);
                p.Land?.NoteKill(actor);
                p.Land?.EarnKeys(p,actor);
                await SendToSessionAsync(p,0,38,Packets.GroundDeath((ushort)actor,0,drops),"third-ground38");
            }
        }
        if(s.Hope!=null && group.All(p=>p.Hope.Won(p)))
        {
            var after=group.Select(CharStore.PlanHopeCard).ToArray();
            if(!_store.SaveHopeGroup(group.Select(p=>p.Selected).ToArray(),after))return;
            var round=new SettlementCardRound(group);
            for(int i=0;i<group.Length;i++)
            {
                ApplyTicketRow(group[i],after[i]);
                group[i].CardRound=round;
                round.Gold[i]=(uint)group[i].Hope.Gold;
                round.HopeCounts[i]=group[i].Hope.Count;
            }
        }
        else if(ruby?.Won(s)==true)
        {
            s.SettlementStarted=true;
            if(!SaveRubyClear03(s)){s.SettlementStarted=false;return;}
        }
        else return;
        foreach(var p in group)
        {
            p.SettlementStarted=p.Op31Sent=true;
            await SendToSessionAsync(p,0,31,[0],"third-clear31");
        }
    }

    private async Task ThirdResultAsync(Stream stream,GameSession s)
    {
        if(s.Phase!="Dungeon" || !s.SettlementStarted || !s.Op31Sent || s.SettlementPublished)return;
        if(s.Hope==null && RubyFloor03.Find(s)==null)return;
        // Use the entry roster even if a teammate has returned to character selection.
        var recipients=s.Hope?.Roster ?? new ushort[]{(ushort)s.Selected.Id};
        s.SettlementPublished=true;
        var elapsed=(uint)Math.Clamp((DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds,1,int.MaxValue);
        await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)s.Selected.Id,elapsed,0,recipients),"third-result34");
        if(s.Hope==null){await PublishRubyClear03Async(stream,s);return;}
        var round=s.CardRound;
        var materials=round.HopeCounts.ToDictionary(x=>x.Key,
            x=>new (uint Item,uint Count)[]{(OperationHope.BrightFragment,x.Value)});
        await SendAsync(stream,s,0,35,Packets.ClearReward(0,0,CardMemberSlot(s),round.Rewards,materials,
            round.Gold,round.PaidRewards,SettlementCardRound.PaidCost),"hope-clear35");
        s.CardScrollReady=true;
    }

    private async Task<bool> ClaimHopeFlipAsync(Stream stream,GameSession s,int requested)
    {
        if(!CurrentPlayer(s) || s.Phase!="Dungeon" || !s.SettlementPublished || !s.CardLayoutReady ||
            s.CardRound is not {} round || s.Hope?.Won(s)!=true)return false;
        if(s.FreeCardClaimed)return requested<0 || s.FreeCardIndex==requested;
        int card=requested<0?PickRandomFreeCard(round):requested;
        var before=s.Selected;
        if(card is <0 or >3 || round.FreeOwners.ContainsKey(card) || _store.ClaimHopeCard(before) is not {} after)return false;
        ApplyTicketRow(s,after);
        s.FreeCardIndex=card;s.FreeCardClaimed=true;s.AutoCardDue=default;
        round.FreeOwners[card]=CardMemberSlot(s);
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(after)),"hope-wallet14");
        return true;
    }
}
