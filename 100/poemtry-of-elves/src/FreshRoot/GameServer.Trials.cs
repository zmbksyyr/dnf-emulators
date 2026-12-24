using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    private static bool TrialActive(GameSession s)=>s.Grief!=null || s.Gathering!=null ||
        s.Altar!=null || s.Tournament!=null || s.Abaddon!=null;
    private async Task<byte[]> TrialSelectorAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.Town!=38 || s.Area!=5 || s.Selected.Level<90 ||
            !QuestCatalog.EffectiveCompleted(s.Selected).Contains(3280u) || _store.GriefView(s.Selected) is not {} page)
            return new byte[47];
        await SendAsync(stream,s,0,1286,page.Account,"grief1286");
        await SendAsync(stream,s,0,1291,page.Clear,"grief1291");
        foreach(uint id in new[]{5115u,page.Role.Dungeon}.Distinct())
            await SendAsync(stream,s,0,537,[..BitConverter.GetBytes(id),(byte)(page.Allowed?page.Role.Left:0),255],"grief537");
        return page.Selector();
    }
    private async Task TrialRoomAsync(Stream stream,GameSession s)
    {
        byte[] map;
        if(s.Altar!=null)map=s.Altar.StartMap();
        else
        {
            var room=s.ActiveDungeonRoute.Rooms[s.Room];
            s.KilledByMap.TryGetValue(room.Id,out var dead);
            map=Packets.StartMap(room.Id,523124044u,dead,0,Packets.TrialActors(room.Id));
            map[0]=room.X;map[1]=room.Y;
        }
        await SendAsync(stream,s,0,29,map,"trial-map29");
    }
    private async Task<bool> RouteTrialAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        uint id=body.Length>=4?BitConverter.ToUInt32(body):0;
        Task Fail()=>SendAsync(stream,s,1,op,Packets.Fail(20),"trial-denied");
        if(op==16 && (id is 120 or 121 or 123 or 124 or 9608 or 11006 or 11007 ||
            AbaddonCN.Is(id) || GriefTowerCN.Handles(id)))
        {
            if(!StandardEquipmentTown(s) || IsDuelChannel(s) || s.PartyId!=0 || s.ActiveDungeonRoute!=null ||
                body.Length<5 || body[4]>4 || EpicReplay(s,op,s.EpicSequence)){await Fail();return true;}
            RememberEpic(s,op,s.EpicSequence);
            var before=s.Selected;
            if(_store.StartTrial(s,id,body[4],out var route) is not {} saved)
            {
                ClearThird(s);
                await Fail();return true;
            }
            ApplyTicketRow(s,saved);
            PrepareThird(s,route,body[4]);
            await SendAsync(stream,s,0,9,NativePartyInfo(s,refresh:false),"trial-party");
            await SendAsync(stream,s,1,16,Packets.Ack(3,(byte)s.Selected.Id,(byte)(s.Selected.Id>>8)),"trial16");
            await SendThirdProfileAsync(stream,s);
            if(s.Tournament is {} tour)
            {
                await SendAsync(stream,s,0,372,tour.Bracket(),"tournament372");
                await SendAsync(stream,s,0,373,tour.Arena(),"tournament373");
            }
            else
            {
                var info=Packets.DungeonInfo(s.DungeonId,s.DungeonDifficulty);
                SirocoQuestChain.ApplyDungeonInfo(info,route);
                await SendAsync(stream,s,0,28,info,"trial28");
                await TrialRoomAsync(stream,s);
            }
            await SendAsync(stream,s,0,36,FatiguePacketFor(s),"trial36");
            return true;
        }
        if(!TrialActive(s) || op is 42 or 72 or 4 or 7)return false;
        if(!CurrentPlayer(s))return true;
        if(op is not (37 or 39 or 45 or 46 or 449 or 450 or 255 or 258 or 317))return false;
        if(s.ActiveDungeonRoute?.Dungeon!=s.DungeonId || s.Selected.Id!=s.TrialCharacter || s.PartyId!=0 ||
            EpicReplay(s,op,s.EpicSequence)){await Fail();return true;}
        RememberEpic(s,op,s.EpicSequence);
        if(op==37)
        {
            if(s.Altar!=null){await LoadAltarAsync(stream,s);return true;}
            return false;
        }
        if(op is 449 or 450){await HandleTournamentCardAsync(stream,s,op,body);return true;}
        if(s.Phase!="Dungeon" || s.PlayerDead || s.SettlementPublished)return true;
        if(op==46)
        {
            if(s.Op31Sent)await EndTrialAsync(stream,s);
            return true;
        }
        if(op==45)
        {
            if(body.Length<2 || s.SettlementStarted){await Fail();return true;}
            var rooms=s.ActiveDungeonRoute.Rooms;
            int next=Array.FindIndex(rooms,r=>r.X==body[0] && r.Y==body[1]);
            if(next<0 || !(s.Abaddon?.CanMove(s,rooms[next])==true || s.Gathering?.CanMove(s,rooms[next])==true ||
                s.Altar?.NextRoom(body)==true)){await Fail();return true;}
            s.Room=next;s.MapId=rooms[next].Id;s.RoomKills.Clear();s.Phase="DungeonSelect";
            await SendAsync(stream,s,1,45,Packets.Ack(),"trial-move");
            await TrialRoomAsync(stream,s);
            return true;
        }
        if(s.Altar!=null)
        {
            if(op is 255 or 258 or 317)await HandleAltarAsync(stream,s,op,body);
            return true;
        }
        if(op!=39 || body.Length<38 || body[37]!=0 || ThirdObjects.IsObjectReport(body) || s.SettlementStarted)return true;
        if(s.Tournament is {} match)
        {
            if(!match.Current(s) || match.Crowned || id!=401u+match.Wins)return true;
            if(match.PublicMatch)
            {
                if(match.Wins<3)
                {
                    if(_store.NextShonan(s.Selected) is not {} next){await Fail();return true;}
                    ApplyTicketRow(s,next);
                    await SendAsync(stream,s,0,36,FatiguePacketFor(s),"shonan-fatigue");
                }
                // CurrentCode advances with Score. Credit the defeated opponent exactly once.
                if(!await CreditTrialEnemyAsync(stream,s,match.CurrentCode)){await Fail();return true;}
                match.Score(id,match.ExperienceForWin(),match.Wins==3?SoulTournament.DrawJades():0);
            }
            else match.Defeat(id);
            await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"tournament38");
            if(match.Crowned)await EndTrialAsync(stream,s);
            return true;
        }
        if(s.Abaddon?.Ready(s)==false || s.Grief?.Matches(s)==false || s.Gathering?.Active(s)==false ||
            !Packets.TrialActors(s.MapId).Any(a=>a.Item1==id && a.Item2!=1))return true;
        if(!s.KilledByMap.TryGetValue(s.MapId,out var dead))s.KilledByMap[s.MapId]=dead=[];
        if(!dead.Add(id))return true;
        s.RoomKills.Add(id);
        s.Abaddon?.NoteKill(s,id);
        await SendAsync(stream,s,0,38,Packets.GroundDeath((ushort)id,0,[]),"trial38");
        if(s.Abaddon?.Won(s)==true || s.Grief?.Won(s)==true || s.Gathering?.Won(s)==true)
            await EndTrialAsync(stream,s);
        else if(s.Abaddon is {Source.Deep:false} pit && pit.Depth>pit.Persisted &&
            _store.FinishTrial(s,true) is {} updated)
        {
            pit.Persisted=pit.Depth;
            await SendObjectiveAsync(stream,s,updated);
        }
        return true;
    }

    private async Task EndTrialAsync(Stream stream,GameSession s)
    {
        if(s.SettlementPublished)return;
        s.Op31Sent=true;
        if(_store.FinishTrial(s) is not {} saved)
        {
            await ActivityFeedbackAsync(stream,s,"结算未保存，请整理背包后重试。");
            return;
        }
        s.SettlementStarted=s.SettlementPublished=s.FreeCardClaimed=true;
        await SendObjectiveAsync(stream,s,saved);
        await SeriesFactAsync(stream,s,"clear",s.DungeonId);
        if(s.Tournament is {} tour)await SendAsync(stream,s,0,374,tour.Result(),"tournament374");
        else
        {
            await SendAsync(stream,s,0,31,[0],"trial-clear31");
            uint elapsed=(uint)Math.Max(1,(DateTimeOffset.UtcNow-s.DungeonEnteredAt).TotalMilliseconds);
            await SendAsync(stream,s,0,34,Packets.PlayResult((ushort)s.Selected.Id,elapsed,0,[(ushort)s.Selected.Id]),"trial34");
        }
        await SendAsync(stream,s,0,261,[1],"trial261");
    }

    private async Task<bool> CreditTrialEnemyAsync(Stream stream,GameSession s,uint code)
    {
        var drops=_store.GrantQuestCollections(s.Selected,s.DungeonId,s.DungeonDifficulty,code);
        if(drops.Row==null)return false;
        if(drops.Updates.Count!=0)await SendObjectiveAsync(stream,s,drops.Row);
        var hunt=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,code,difficulty:s.DungeonDifficulty);
        if(hunt.Changed && hunt.Row!=null)ApplyTicketRow(s,hunt.Row);
        return true;
    }
    private async Task LoadAltarAsync(Stream stream, GameSession s)
    {
        if (s.Altar is not {} run || !CurrentPlayer(s) || s.Phase is not ("DungeonSelect" or "Dungeon") ||
            s.DungeonId!=run.Dungeon || s.MapId!=run.Map || s.SettlementStarted) return;
        bool first=!run.Loaded;
        run.Loaded=true;
        s.Phase="Dungeon";
        await SendAsync(stream,s,1,37,Packets.Ack(),"altar-load37");
        await SendAsync(stream,s,0,30,new byte[5],"altar-loaded30");
        if (first) await SendAsync(stream,s,0,215,run.Interval(),"altar-interval215");
    }

    private async Task HandleAltarAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (!CurrentPlayer(s) || s.Altar is not {} run || !run.Current(s) || run.Won) return;
        if (op==255)
        {
            var slain=run.Deaths(body);
            if (slain.Length==0) return;
            foreach (var enemy in slain)
            {
                if (!run.Current(s) || !run.Active.ContainsKey(enemy.Actor)) return;
                if (!await CreditTrialEnemyAsync(stream,s,enemy.Code))
                {
                    await ActivityFeedbackAsync(stream,s,"本次任务材料未保存，请检查任务栏空间。");
                    return;
                }
                run.Active.Remove(enemy.Actor);
                s.Kills++;
            }
            if (run.Active.Count!=0 || !run.Prepared) return;
            run.Advance();
            if (run.Won)
            {
                await EndTrialAsync(stream,s);
            }
            else if (run.RoomDone)
                await ActivityFeedbackAsync(stream,s,"本房间五轮试炼已完成，请从右侧进入下一个房间。");
            else
                await SendAsync(stream,s,0,215,run.Interval(),"altar-next215");
            return;
        }
        if (op==317)
        {
            if (!run.Waiting || !run.NeedChoice || run.Choice!=0 || body.Length!=1 || body[0] is not (1 or 2))
            {
                await SendAsync(stream,s,1,317,Packets.Fail(20),"altar-choice-denied317");
                return;
            }
            run.Choice=body[0];
            await SendAsync(stream,s,1,317,new byte[]{1,run.Choice},"altar-choice317");
        }
        else if (op==258 && run.Waiting && body.Length==0 && !run.Prepared)
            run.Prepared=true;
        else return;

        if (run.StartRound() is not {} spawn) return;
        var time=new List<byte>{1,(byte)(run.Round+1)};
        Wire.PutU32(time,0);
        Wire.PutU32(time,0);
        await SendAsync(stream,s,0,214,time.ToArray(),"altar-round214");
        await SendAsync(stream,s,0,210,spawn,"altar-enemies210");
    }

    private async Task HandleTournamentCardAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        var run = s.Tournament;
        if (run != null && run.Current(s) && run.Crowned && s.SettlementPublished)
        {
            if (op == 449 && body.Length == 0)
            {
                run.CardsOpen = true;
                var ack = new byte[9];
                ack[0] = 1; // the client consumes eight reserved bytes
                await SendAsync(stream,s,1,op,ack,"tournament-cards449");
                return;
            }
            if (op == 450 && body.Length == 2)
            {
                await SendAsync(stream,s,1,op,run.SelectCard(body[0],body[1]),"tournament-choice450");
                return;
            }
        }
        await SendAsync(stream,s,1,op,Packets.Fail(7),"tournament-cards-unavailable");
    }
}
