using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 // Test-server policy (2026-12-07 user): ordinary Oculus accepts 2-4 players.
 // Original requirements for abyss/single modes are retained.
 // Abyss Oculus (mode3) requires4; single modes2/6 require1; Evildom accepts2-4.
 public static bool IsSpecialPartySizeAllowed(byte kind,ushort mode,int count){
  if(kind is not (5 or 6))return false;
  if(mode is 2 or 6)return count==1;
  if(kind==6&&mode==0)return count is >=2 and <=4;
  if(kind==6&&mode==3)return count==4;
  return count is >=2 and <=4;
 }
 private readonly System.Threading.AsyncLocal<GameSession> _specialDispatch=new();
 private async Task StartSpecialDungeonAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  await _partyGate.WaitAsync();try{
  byte kind=SpecialPartyKind(s);uint entry=SpecialDungeons.Entry(kind,s.SpecialPartyMode);var party=SpecialMembers(s);
  bool leader=party.Length>0&&party[0]==s;
  bool waiting=party.All(p=>p.Phase=="Town"&&p.Town==s.Town&&p.Area==s.Area)&&(kind==6?s.Town==81&&s.Area==(s.SpecialPartyMode==3?4u:2u):s.Town==67&&s.Area==2);
  bool mode=IsSpecialPartySizeAllowed(kind,s.SpecialPartyMode,party.Length);
  if(body.Length!=0||kind!=(op==1736?6:5)||!leader||entry==0||SpecialDungeons.Find(entry)==null){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-invalid");return;}
  if(party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==kind)){await SendAsync(stream,s,1,op,new byte[]{1},"special-start-replay");return;}
  if(!waiting||!mode||party.Any(p=>p.SpecialRunPartyId!=0||!CurrentPlayer(p)||p.Stream==null)){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-members-not-ready");return;}
  // Oculus entry gate: Lv100 (17173 / DNF 官网）. No fame gate: the server has no
  // fame/antimagic value or formula anywhere (full-tree grep: 0 hits), so the
  // 5750/5938 thresholds cannot be checked; no quest gate either: the pre-quest
  // IDs (复活圣殿 - 天空之城下端 / 枷锁中的亡灵) are not in quest-catalog.json
  // (it carries no quest names at all). Both are recorded as not-found, not guessed.
  if(kind==6&&party.Any(p=>p.Selected==null||p.Selected.Level<100)){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-start-level");_log.Write($"DIAG special-start-level party={s.PartyId} mode={s.SpecialPartyMode} levels=[{string.Join(",",party.Select(p=>p.Selected?.Level))}]");return;}
  var rows=_store.StartSpecialParty(party.Select(p=>p.Selected).ToArray(),kind,s.SpecialPartyMode,DateTimeOffset.UtcNow);
  if(rows==null){await SendAsync(stream,s,1,op,Packets.Fail(22),"special-start-no-entry");_log.Write($"DIAG special-start-no-entry party={s.PartyId} kind={kind} mode={s.SpecialPartyMode} members={party.Length}");return;}
  var evildom=kind==5?new EvildomRun(s.SpecialPartyMode,DateTimeOffset.UtcNow):null;
  var oculus=kind==6?new OculusRun(s.SpecialPartyMode,DateTimeOffset.UtcNow):null;
  for(int i=0;i<party.Length;i++){party[i].ReturnedFromEvildom=false;party[i].Evildom=evildom;party[i].Oculus=oculus;party[i].OculusMovieDone=false;party[i].OculusNotifyState=-1;party[i].OculusRewards=Array.Empty<(uint,uint)>();ApplyTicketRow(party[i],rows[i]);party[i].SpecialRunPartyId=s.PartyId;party[i].SpecialRunKind=kind;party[i].SpecialRunMembers=party.Length;party[i].SpecialPartyMode=s.SpecialPartyMode;}
  int fatigueCost=CharStore.SpecialFatigueCost(kind,s.SpecialPartyMode);
  _log.Write($"DIAG special-start-accepted party={s.PartyId} kind={kind} mode={s.SpecialPartyMode} members={party.Length} fatigue={fatigueCost} coinLimit={oculus?.CoinLimit} expires={(oculus?.ExpiresAt?.ToString("o")??"none")}");
  foreach(var p in party)await BattlePassFactAsync(p.Stream,p,3,fatigueCost);
  await SendAsync(stream,s,1,op,new byte[]{1},"special-start-accepted");
  foreach(var p in party){await SendSpecialRunningAsync(p.Stream,p);await SendDungeonCountsAsync(p.Stream,p);await SendToSessionAsync(p,0,9,NativePartyInfo(p,refresh:true),"special-start-counts9");}
  // Evildom begins in the waiting town with its operation map. Only the
  // player's subsequent C16 selection may enter a sector; unsolicited dungeon
  // scene packets here black out the waiting-room background.
  if(kind==6){var select=new byte[25];BitConverter.GetBytes(entry).CopyTo(select,0);select[4]=4; // All four current-PVF Oculus entries designate difficulty4.
   foreach(var p in party){await SendAsync(p.Stream,p,0,27,new byte[47],"special-start-selector27");await SpecialDispatchAsync(p,remote,16,select);}
  }
  }finally{_partyGate.Release();}
 }
 private GameSession[] SpecialMembers(GameSession s){
  var members=_parties.Members(s.PartyId);var sessions=new List<GameSession>();
  foreach(var m in members){if(!_online.TryGetValue((int)m.Item2,out var p)||!CurrentPlayer(p)||p.Account!=m.Item1||p.PartyId!=s.PartyId||p.GamePort!=s.GamePort||p.Stream==null)return Array.Empty<GameSession>();sessions.Add(p);}return sessions.ToArray();
 }
 private async Task SpecialDispatchAsync(GameSession p,string remote,ushort op,byte[] body){var previous=_specialDispatch.Value;_specialDispatch.Value=p;try{await DispatchAsync(p.Stream,p,remote,op,body);}finally{_specialDispatch.Value=previous;}}
 private async Task<bool> RouteSpecialPartyAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  if(op==16 && _specialDispatch.Value!=s && s.Prey?.Flight!=null){
   await SendAsync(stream,s,1,16,Packets.Fail(20),"prey-wait-for-station");return true;
  }
  if(_specialDispatch.Value!=s&&s.SpecialRunKind==6&&s.Oculus?.Completed==true&&op is 42 or 72 or 1735)return await FinishOculusPartyAsync(stream,s,remote,op,body);

  // C42/C72 can arrive from either client after the team was already moved.
  // The waiting town is not a dungeon exit. C1735 remains the explicit abandon
  // command. A new entry or character selection resets the per-session marker.
  if(_specialDispatch.Value!=s && s.ReturnedFromEvildom && s.Phase=="Town" &&
     s.DungeonId==0 && s.SpecialRunKind is 0 or 5 && op is 42 or 72){
   if(op==42 && body.Length==0)await SendAsync(stream,s,1,42,new byte[]{1},"evildom-return-replay42");
   else if(op==72 && body.Length is 2 or 3 && body[1] is 1 or 2)
    await SendAsync(stream,s,1,72,new byte[]{1,1,body[1]},"evildom-return-replay72");
   else await SendAsync(stream,s,1,op,Packets.Fail(20),"evildom-return-invalid");
   return true;
  }
  if(_specialDispatch.Value!=s&&s.SpecialRunKind==5&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId){
   if(op==1645 && s.Evildom?.Completed==true && s.Evildom.Cleared.Contains(s.DungeonId) && body.Length==1){
    await SendAsync(stream,s,1,1645,new byte[]{1},"evildom-movie-finished1645");
    _log.Write($"DIAG evildom-movie char={s.Selected?.Id} result={body[0]}");
    return true;
   }
   if(op==15)return await SelectEvildomSectorAsync(stream,s,remote,body);
   if(op==72&&s.Evildom?.Cleared.Contains(s.DungeonId)==true)return await ChooseEvildomClearAsync(stream,s,remote,body);
  }

  if(_specialDispatch.Value!=s&&op==1735){
   if(s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId)return await AbandonSpecialPartyAsync(stream,s,remote,body,op);
   await SendAsync(stream,s,1,op,Packets.Fail(20),"special-abandon-inactive1735");return true;
  }
  if(_specialDispatch.Value!=s&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&op==72&&((s.SpecialRunKind==7&&s.Exile!=null&&s.Exile.IsCleared(s.DungeonId))||(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.SettlementStarted)||(s.SpecialRunKind==10&&s.Sirocco!=null&&s.SettlementStarted)||(s.SpecialRunKind==8&&s.Ozma!=null&&s.SettlementStarted)||(s.SpecialRunKind==9&&s.Prey!=null&&s.SettlementStarted)||(s.SpecialRunKind==12&&s.CosmoFiend!=null&&s.SettlementStarted))){
   if(body.Length>=2&&body[0]==2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"special-cleared-preview72");return true;}
   foreach(var member in SpecialMembers(s))await SendAsync(member.Stream,member,1,72,new byte[]{1,1,body.Length>1?body[1]:(byte)2},"special-cleared-ack72");
   return await RetreatSpecialPartyAsync(stream,s,remote,Array.Empty<byte>(),true);
  }
  if(_specialDispatch.Value!=s&&op==72&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&!s.SettlementPublished)return await RetreatSpecialPartyAsync(stream,s,remote,body);
  if(_specialDispatch.Value!=s&&s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId&&op==42){
   if(s.SpecialRunKind==5&&s.Evildom!=null&&s.Evildom.Cleared.Contains(s.DungeonId))return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==7&&s.Exile!=null&&s.Exile.IsCleared(s.DungeonId))return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==11&&s.BlackCrow!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==10&&s.Sirocco!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==8&&s.Ozma!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   if(s.SpecialRunKind==9&&s.Prey!=null&&s.SettlementStarted){
    var members=SpecialMembers(s);
    if(s.Prey.Flight!=null && body.Length==0 && members.FirstOrDefault()==s &&
       members.All(p=>p.Phase=="Dungeon" && p.DungeonId==s.DungeonId))
     foreach(var peer in members)await SendToSessionAsync(peer,1,72,[1,1,2],"prey-close-dungeon-menu72");
    return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   }
   if(s.SpecialRunKind==12&&s.CosmoFiend!=null&&s.SettlementStarted)return await RetreatSpecialPartyAsync(stream,s,remote,body,true);
   return await AbandonSpecialPartyAsync(stream,s,remote,body);
  }
  // 黑鸦之境没有开始 op: 队长 op16 就是入场点. 下面守卫要求已有 run
  // (SpecialRunPartyId!=0), 所以 2 人以上队伍的新入场必须在这里先建 run +
  // 全队扣费, 再放行到守卫后的 fan-out. 单人 (1 人) 不在这里建, 由 case 16 处理.
  if(_specialDispatch.Value!=s&&op==16&&s.SpecialRunPartyId==0&&SpecialPartyKind(s)==11&&body.Length>=5&&BlackCrowRun.IsBlackCrowDungeon(BitConverter.ToUInt32(body,0))&&!BlackCrowRun.IsDailyDungeon(BitConverter.ToUInt32(body,0))){
   await _partyGate.WaitAsync();try{var party0=SpecialMembers(s);
    if(party0.Length>=2&&!await TryStartBlackCrowEntryAsync(stream,s,BitConverter.ToUInt32(body,0),party0)){await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-blackcrow-entry-denied");return true;}
   }finally{_partyGate.Release();}
  }
  if(_specialDispatch.Value==s||s.SpecialRunPartyId==0||s.SpecialRunPartyId!=s.PartyId||op is not (16 or 45 or 39))return false;
  await _partyGate.WaitAsync();try{var party=SpecialMembers(s);
   // The special layout also serves standalone traversal. Only a linked raid
   // has C1900 participants and owns the personal gates.
   if(s.SpecialRunKind==8 && s.Ozma is { Link.Seats.Count: > 0 } && op==45 && (party.Any(InOzmaPersonalRoom) ||
      (body.Length>=2 && IsOzmaPersonalMap(s.RoomForSession(body[0],body[1]).MapId)))){
    await SendAsync(stream,s,1,45,Packets.Fail(20),"ozma-personal-room-locked");return true;
   }
   if(s.SpecialRunKind==8 && op==39 && InOzmaPersonalRoom(s))return true;
   if(party.Length==1&&s.SpecialRunMembers==1)return false;if(party.Length!=s.SpecialRunMembers||party.Length<2){if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-member-missing");return true;}
   if(IsIndependentThrone(s)&&op is 45 or 39){await RouteThroneCommandAsync(s,party,remote,op,body);return true;}
   bool valid=party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==s.SpecialRunKind);
   if(op==16){
    valid=valid&&party[0]==s&&body.Length>=5&&body[4]<=4&&SpecialDungeons.Allows(s.SpecialRunKind,s.SpecialPartyMode,BitConverter.ToUInt32(body,0))&&(s.SpecialRunKind!=5||s.Evildom?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=8||s.Ozma?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true &&
        party.All(member=>member.Ozma==s.Ozma && member.Selected!=null && s.Ozma.CheckThrone(BitConverter.ToUInt32(body,0),member.Selected.Id,DateTimeOffset.UtcNow)))&&(s.SpecialRunKind!=9||s.Prey?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=10||s.Sirocco?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=12||s.CosmoFiend?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=7||s.Exile?.CanEnter(BitConverter.ToUInt32(body,0),DateTimeOffset.UtcNow)==true)&&(s.SpecialRunKind!=11||s.BlackCrow?.CanEnter(BitConverter.ToUInt32(body,0))==true);
    bool cleared=valid&&s.SpecialRunKind==5&&EvildomPartyCleared(s,party);
    bool direct=valid && party.All(p=>p.DungeonId==s.DungeonId && CanTransferOzma(p,BitConverter.ToUInt32(body,0)));
    valid=valid&&(party.All(p=>p.Phase=="Town")||cleared||direct);
    if(s.Ozma is {Phase:2} encounter && body.Length>=5){
     uint room=BitConverter.ToUInt32(body,0);
     int retry=party.Max(p=>encounter.RetrySeconds(p.Selected.Id,DateTimeOffset.UtcNow));
     if(OzmaRun.Phase2Dungeons.Contains(room) && retry>0)valid=false;
     _log.Write($"DIAG ozma-entry16 retry={retry} direct={direct} char={s.Selected.Id} dungeon={room} accepted={valid} leader={party[0]==s} open={encounter.Unlocked.Contains(room)} cleared={encounter.Cleared.Contains(room)} party={string.Join(",",party.Select(p=>$"{p.Selected.Id}/{p.Phase}/sanityOk={encounter.CheckThrone(room,p.Selected.Id,DateTimeOffset.UtcNow)}"))}");
     if(valid)encounter.ResetThroneRevives(room);
    }
    if(valid&&cleared){if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,op,Packets.Fail(22),"evildom-next-reward-full");return true;}await ReturnEvildomPartyAsync(party,remote);}
   }
   else valid=valid&&party.All(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId);
   if(op==45&&valid&&body.Length>=2&&s.RoomForSession(body[0],body[1]).MapId==s.MapId){
    await SendAsync(stream,s,1,45,new byte[]{1},"special-party-follow-replay45");return true;
   }
   if(op==45){valid=valid&&party[0]==s&&body.Length>=2;if(valid){var target=s.RoomForSession(body[0],body[1]);valid=target.Index>=0&&target.MapId!=s.MapId;}}
   if(valid&&op==45&&s.SpecialRunKind==6&&s.Oculus!=null){var target=s.RoomForSession(body[0],body[1]);valid=s.Oculus.Rules.Plans.Length==0||s.Oculus.CanMove(s.MapId,target.MapId,RoomClearedFor(s),DateTimeOffset.UtcNow);if(valid&&s.Oculus.Floor(target.MapId)>s.Oculus.Floor(s.MapId)){s.Oculus.CurrentFloor=s.Oculus.Floor(target.MapId);foreach(var member in party.Where(p=>p.PlayerDead)){member.PlayerDead=false;foreach(var viewer in party)await SendAsync(viewer.Stream,viewer,0,32,PlayerLife32(member),"oculus-floor-free-revive32");}}}
   // Mode 3 (abyss) 15-minute limit: no entry / no room move once expired (official: over time = fail).
   if(valid&&(op is 16 or 45)&&s.SpecialRunKind==6&&(s.Oculus?.Expired(DateTimeOffset.UtcNow)==true||s.Oculus?.Completed==true)){valid=false;_log.Write($"DIAG oculus-time-expired party={s.PartyId} op={op} dungeon={s.DungeonId} map={s.MapId}");}
   // DIAG fix-evildom-room-sync: non-leader follow. A member who walks through
   // the door after the leader already moved gets Fail(20) (leader-only), and the
   // client may move locally anyway, desyncing MapId and leaving the party in
   // different rooms / invisible to each other. If the leader is already in the
   // target room, let this member follow them there instead of denying.
   if(op==45&&!valid&&body.Length>=2&&party.Length>0&&party[0]!=s&&party[0].Phase=="Dungeon"&&party[0].DungeonId==s.DungeonId){var followTarget=s.RoomForSession(body[0],body[1]);if(followTarget.Index>=0&&followTarget.MapId!=s.MapId&&followTarget.MapId==party[0].MapId){_log.Write($"DIAG special-party-follow45 char={s.Selected?.Id} from={s.MapId} target={followTarget.MapId} leader={party[0].Selected?.Id}");await SpecialDispatchAsync(s,remote,op,body);return true;}}
   if(!valid){if(op==45&&s.Oculus!=null&&body.Length>=2){var target=s.RoomForSession(body[0],body[1]);s.Oculus.Cells.TryGetValue(s.MapId,out var cell);_log.Write($"DIAG oculus-move-denied char={s.Selected?.Id} source={s.MapId} target={target.MapId} grid={body[0]},{body[1]} kind={cell?.Kind} roomCleared={RoomClearedFor(s)} soryunCleared={s.Oculus.Cells.Values.Any(c=>c.Kind==4&&c.Cleared)} partyMaps={string.Join(",",party.Select(p=>p.MapId))}");}if(op!=39)await SendAsync(stream,s,1,op,Packets.Fail(20),"special-party-transition-denied");return true;}
   if(op==16 && s.SpecialRunKind==12 && s.CosmoFiend?.Field is {} battlefield){
    var target=CosmoFiendWarRun.RaidArea(BitConverter.ToUInt32(body,0));
    if(party.Any(m=>m.CosmoFiend!=s.CosmoFiend || m.Town!=57 || !s.CosmoFiend.CanStep(m.Area,target)) ||
        (target<30 && !battlefield.HasFight(target))){
     await SendAsync(stream,s,1,16,Packets.Fail(20),"fiendwar-cannot-enter-sector");
     return true;
    }
    byte maze=battlefield.Maze(target);
    // Take one snapshot for the whole party, before sending the first selector.
    foreach(var member in party)member.FiendMaze=maze;
   }
   bool crossing=op==16 && s.Phase=="Dungeon" && s.Ozma is {Phase:2};
   if(op==16)foreach(var p in party)await SendAsync(p.Stream,p,0,27,new byte[47],"special-party-selector27");
   foreach(var p in party){
    if(op==39 && InOzmaPersonalRoom(p) && OzmaParentRoomClearing(p,body))
     await ReturnOzmaPersonalLockedAsync(p,p.OzmaPersonal,DateTimeOffset.UtcNow,false);
    await SpecialDispatchAsync(p,remote,op,body);
   }
   if(crossing)await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
   else if(op==16 && s.CosmoFiend is {Field:not null} war && s.Phase=="Dungeon"){
    war.Field.Engage(CosmoFiendWarRun.RaidArea(s.DungeonId));
    await BroadcastRaidMarksAsync(s);
   }
   else if(op==16 && s.Ozma!=null)await BroadcastRaidMarksAsync(s);
   return true;
  }finally{_partyGate.Release();}
 }
 private async Task<bool> RetreatSpecialPartyAsync(Stream stream,GameSession s,string remote,byte[] body,bool clearedReturn=false){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   bool shape=clearedReturn?body.Length==0&&party.Length>0&&party[0]==s:body.Length==3&&body[0] is 1 or 2&&body[1]==2&&body[2]==1;
   bool active=party.Length>0&&party.Length==s.SpecialRunMembers&&party.All(p=>p.SpecialRunPartyId==s.PartyId&&p.SpecialRunKind==s.SpecialRunKind&&(!p.SettlementStarted||clearedReturn));
   bool parked=active&&party.All(p=>p.Phase=="Town");
   bool ready=active&&party.All(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId);
   if(!shape||(!parked&&!ready)){await SendAsync(stream,s,1,72,new byte[]{0,20,0,2},"special-retreat-denied72");return true;}
   if(!clearedReturn)await SendAsync(stream,s,1,72,new byte[]{1,body[0],2},"special-retreat-ack72");
   if((!clearedReturn&&body[0]==2)||parked)return true;
   if(!clearedReturn && s.CosmoFiend?.Field is {} field){
    field.GiveUp(CosmoFiendWarRun.RaidArea(s.DungeonId));
    if(CosmoFiendWarRun.Worlds.Contains(s.DungeonId))field.SetWorlds(false);
   }
   if(clearedReturn&&s.SpecialRunKind==5){
    if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,42,Packets.Fail(22),"evildom-return-reward-full42");return true;}
    await ReturnEvildomPartyAsync(party,remote);return true;
   }
   if(clearedReturn){
    if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,42,Packets.Fail(22),"special-return-reward-full42");return true;}
   }
   bool clearRun=clearedReturn&&((s.SpecialRunKind==5&&s.Evildom?.Completed==true)||(s.SpecialRunKind==8&&s.Ozma?.Finished==true)||(s.SpecialRunKind==9&&s.Prey?.Finished==true)||(s.SpecialRunKind==10&&s.Sirocco?.Finished==true)||(s.SpecialRunKind==12&&s.CosmoFiend?.Finished==true)||(s.SpecialRunKind==7&&s.Exile?.Phase==ExileRun.PhaseCompleted)||(s.SpecialRunKind==11&&s.BlackCrow!=null));
   if(s.Prey?.Flight is {} bird && s.Phase=="Dungeon")
    bird.Leave(party,s.DungeonId,s.Prey,DateTimeOffset.UtcNow,!clearedReturn);
   if(!clearedReturn && s.Ozma is {Phase:2} retreat && retreat.Link.Team && OzmaRun.Phase2Dungeons.Contains(s.DungeonId)){
       var at=DateTimeOffset.UtcNow;
       foreach(var member in party)retreat.RetreatMember(member.Selected.Id,at);
   }
   if(!clearedReturn && s.CosmoFiend is {Link.Team:true} war && CosmoFiendWarRun.Worlds.Contains(s.DungeonId) && !CosmoFiendWarRun.Worlds.Any(war.Cleared.Contains))war.ResetPatterns();
   if(s.SpecialRunKind==8)foreach(var p in party)p.OzmaPersonal=null;
   bool resetSupport=s.Sirocco is {Phase:1,InBreak:false} pursuit &&
      (s.DungeonId==pursuit.FirstGate+7 || s.DungeonId==pursuit.FirstGate+14 || s.DungeonId==pursuit.FirstGate+15);
   if(!clearRun&&s.SpecialRunKind==11&&s.BlackCrow!=null&&s.MapId!=0){
    s.BlackCrow.LastMapId=s.MapId;
    foreach(var kv in s.KilledByMap)s.BlackCrow.SavedKills[kv.Key]=new HashSet<uint>(kv.Value);
   }
   foreach(var p in party){
    if(p.Prey?.Flight!=null){
     bool grounded=clearRun || p.Prey.Finished || p.Prey.Failed;
     p.PreDungeonTown=59;p.PreDungeonArea=grounded?2u:3u;
     p.PreDungeonX=grounded?550:1100;p.PreDungeonY=grounded?230:165;p.PreDungeonDir=5;
    }
    if(p.CosmoFiend is {Field:not null} && CosmoFiendWarRun.IsRaidMap(p.DungeonId)){
     // Resume the cleared battlefield sector. Only a retreat goes to base.
     uint area=clearRun ? 1u : clearedReturn ? CosmoFiendWarRun.RaidArea(p.DungeonId) : 2u;
     if(p.PreDungeonTown!=57 || p.PreDungeonArea!=area){
      var point=CosmoFiendWarRun.Sectors[area];
      p.PreDungeonTown=57; p.PreDungeonArea=area;
      p.PreDungeonX=area==1?500:point.X; p.PreDungeonY=area==1?230:point.Y; p.PreDungeonDir=5;
     }
    }
    if(p.SpecialRunKind is not (8 or 9 or 10 or 12)){p.PreDungeonTown=p.SpecialRunKind==6?81u:p.SpecialRunKind==7?93u:p.SpecialRunKind==11?85u:67u;p.PreDungeonArea=p.SpecialRunKind==6&&p.SpecialPartyMode==3?4u:p.SpecialRunKind==7?2u:p.SpecialRunKind==11?2u:2u;
    p.PreDungeonX=p.SpecialRunKind==6?530:p.SpecialRunKind==7?700:p.SpecialRunKind==11?500:468;p.PreDungeonY=p.SpecialRunKind==6?230:p.SpecialRunKind==7?260:p.SpecialRunKind==11?220:208;p.PreDungeonDir=5;}
    p.KnownTownActors.Clear();
    await SpecialDispatchAsync(p,remote,42,Array.Empty<byte>());
    if(p.SpecialRunKind==11&&p.PartyId!=0)await SendToSessionAsync(p,0,9,NativePartyInfo(p,refresh:true),"blackcrow-return-party9");
    p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;p.SettlementStarted=p.SettlementPublished=false;if(p.SpecialRunKind==7&&p.Exile!=null){p.Exile.ActiveDungeon=0;p.Exile.ActiveBattle=Guid.Empty;}
    // C42 already switched scenes. A second N574 recreates the V34 raid
    // window. The existing BroadcastRaidMarksAsync below sends the changes.
    if(!clearRun && (p.Prey?.Flight!=null || p.SpecialRunKind==12 && p.CosmoFiend is {Link.Team:true}))
     await SendRaidClockAsync(p,DateTimeOffset.UtcNow,force:false);
    else if(!clearRun)await SendSpecialRunningAsync(p.Stream,p);
    await SendDungeonCountsAsync(p.Stream,p);
   }
   if(clearRun)foreach(var p in party){ResetRaidCards(p);bool wasBc=p.SpecialRunKind==11;p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Evildom=null;p.Oculus=null;p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;p.Exile=null;p.BlackCrow=null;if(wasBc)await SendAsync(p.Stream,p,0,2002,BuildBlackCrowState2002(5,2),"blackcrow-state2002-clear");}
   // Do not leave the first client with the last member still occupying the lane.
   if(!clearRun && s.Ozma is {Phase:2,Finished:false,Failed:false,InBreak:false} activeRaid && activeRaid.Link.Team){
       foreach(var peer in LinkedPlayers(s)){
           await SendLinkedMapsAsync(peer,activeRaid);
           await SyncRaidMarksAsync(peer,activeRaid);
       }
   }
   if(!clearRun && s.CosmoFiend is {Link.Team:true})await BroadcastRaidMarksAsync(s);
   if(resetSupport)await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
   _log.Write($"DIAG special-retreat waiting-room party={s.PartyId} members={party.Length} clearRun={clearRun}");return true;
  }finally{_partyGate.Release();}
 }
 private async Task<bool> AbandonSpecialPartyAsync(Stream stream,GameSession s,string remote,byte[] body,ushort request=42){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);
   if(body.Length!=0||party.Length==0||(request==1735&&party[0]!=s)||party.Length!=s.SpecialRunMembers||party.Any(p=>p.SpecialRunPartyId!=s.PartyId||p.SettlementStarted)){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-denied");return true;}
   CharRow[] rows;
   if(s.SpecialRunKind is 8 or 9 or 10 or 12){
    if(!CloseRaidEntries(s,party,false)){await SendAsync(stream,s,1,request,Packets.Fail(20),"raid-abandon-save-failed");return true;}
    rows=party.Select(p=>p.Selected).ToArray();_log.Write($"DIAG special-abandon-raid-no-refund kind={s.SpecialRunKind} party={s.PartyId} members={party.Length}");}
   else if(s.SpecialRunKind==7){rows=_store.RefundExileParty(party.Select(p=>p.Selected).ToArray(),DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   else if(s.SpecialRunKind==11){rows=_store.RefundBlackCrowParty(party.Select(p=>p.Selected).ToArray(),DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   else{rows=_store.RefundSpecialParty(party.Select(p=>p.Selected).ToArray(),s.SpecialRunKind,DateTimeOffset.UtcNow);
   if(rows==null){await SendAsync(stream,s,1,request,Packets.Fail(20),"special-abandon-save-failed");return true;}}
   if(s.SpecialRunKind==8)foreach(var p in party)p.OzmaPersonal=null;
   if(request==1735)await SendAsync(stream,s,1,request,new byte[]{1},"special-abandon-ack1735");
   foreach(var p in party){
    if(p.SpecialRunKind==6){var reset=new byte[15];BitConverter.GetBytes(4u).CopyTo(reset,0);await SendAsync(p.Stream,p,0,1771,reset,"special-abandon-reset1771");}
    else if(p.SpecialRunKind==7){if(p.Exile!=null){p.Exile.Fail();await SendAsync(p.Stream,p,0,1948,p.Exile.ProgressPacket(DateTimeOffset.UtcNow),"special-abandon-reset1948");}}
    else if(p.SpecialRunKind==11){await SendAsync(p.Stream,p,0,2002,BuildBlackCrowState2002(0),"special-abandon-reset2002");}
    else if(p.SpecialRunKind is 8 or 9 or 10 or 12){/* Ozma / Prey / Sirocco / Cosmo Fiend War: no running-state reset packet; the op42 town return clears it. */}
    else {var reset=new byte[10];reset[1]=(byte)p.SpecialPartyMode;await SendAsync(p.Stream,p,0,1659,reset,"special-abandon-reset1659");}
   }
   for(int i=0;i<party.Length;i++){
    var p=party[i];p.ReturnedFromEvildom=false;ApplyTicketRow(p,rows[i]);SetChannelEntryTown(p);
    p.PreDungeonTown=p.Town;p.PreDungeonArea=p.Area;p.PreDungeonX=p.X;p.PreDungeonY=p.Y;p.PreDungeonDir=p.Dir;
    p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Evildom=null;p.Oculus=null;p.Ozma=null;p.Prey=null;p.Sirocco=null;p.CosmoFiend=null;p.Exile=null;p.BlackCrow=null;p.ChannelEntryAreaPending=true;
   }
   foreach(var p in party){await SpecialDispatchAsync(p,remote,42,body);p.DungeonId=0;p.MapId=0;p.AutoCardDue=default;p.PlayerDead=false;await SendDungeonCountsAsync(p.Stream,p);}
   _log.Write($"DIAG special-abandon refunded party={s.PartyId} members={party.Length}");return true;
  }finally{_partyGate.Release();}
 }
    // The V34 client assigns the remote spawn when FINISH_LOADING runs.
    // In linked Ozma the server already assigned every member a destination
    // under the party lock. Do not wait for the other client's C37 here.
    private async Task SendOzmaRoomBeforeFinishAsync(GameSession viewer){
        if(!viewer.OzmaRoomTransition || viewer.SpecialRunKind!=8 || viewer.Ozma==null ||
           viewer.PartyId==0 || viewer.SpecialRunPartyId!=viewer.PartyId ||
           viewer.SpecialPeerReadyMap==viewer.MapId || InOzmaPersonalRoom(viewer))return;
        await _partyGate.WaitAsync();
        try{
            var room=SpecialDungeons.Find(viewer.DungeonId)?.Rooms.FirstOrDefault(r=>r.Id==viewer.MapId);
            if(room==null)return;
            var order=_parties.Members(viewer.PartyId);
            foreach(var peer in SpecialMembers(viewer)){
                if(peer==viewer || peer.Ozma!=viewer.Ozma || peer.SpecialRunKind!=8 ||
                   peer.SpecialRunPartyId!=viewer.PartyId || peer.DungeonId!=viewer.DungeonId ||
                   peer.MapId!=viewer.MapId || InOzmaPersonalRoom(peer))continue;
                int slot=order.FindIndex(m=>m.Item2==(uint)peer.Selected.Id && m.Item1==peer.Account);
                if(slot is <0 or >=4)continue;
                var move=Packets.ResumeStoryRoom(room.X,room.Y,523124044u);
                move[^1]=(byte)slot;
                await SendToSessionAsync(viewer,0,29,move,
                    $"ozma-peer-map29 char={peer.Selected.Id} to={viewer.Selected.Id} slot={slot} map={room.Id} before30");
            }
        }finally{_partyGate.Release();}
    }

 private async Task SendSpecialDungeonPeersAsync(GameSession s){
  if(s.SpecialRunPartyId!=s.PartyId||s.PartyId==0)return;
  if(s.SpecialRunKind==5)await SendSpecialRunningAsync(s.Stream,s);
  await _partyGate.WaitAsync();try{
  bool newRoom=s.SpecialPeerReadyMap!=s.MapId;
  s.SpecialPeerReadyMap=s.MapId;
  if(newRoom && s.Sirocco is {Phase:1,InBreak:false} dawn &&
     (s.DungeonId==dawn.FirstGate+7 || ((s.DungeonId==dawn.FirstGate+14 || s.DungeonId==dawn.FirstGate+15) &&
       s.MapId==SiroccoDungeons.Find(s.DungeonId)?.Boss)))
      await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
  var party=SpecialMembers(s);
  if(party.Length<2||party.Length!=s.SpecialRunMembers){_log.Write($"DIAG special-peer-skip party={s.PartyId} map={s.MapId} members={party.Length}/{s.SpecialRunMembers}");return;}
  if(IsIndependentThrone(s)){await SendThroneRoomPeersAsync(s,party);return;}
  // DIAG fix-evildom-room-sync: the old gate also required every member's
  // SpecialPeerReadyMap==MapId, which is only set when that member's own op37
  // arrives. If one member's op37 is delayed/lost, peers were never published
  // and the party stayed invisible to each other in the same room. The room
  // data (op29) is already sent to every member by the op45 dispatch before
  // any op37, so publishing on shared DungeonId+MapId is safe.
  if(party.Any(p=>p.DungeonId!=s.DungeonId||p.MapId!=s.MapId)){_log.Write($"DIAG special-peer-desync party={s.PartyId} map={s.MapId} members=[{string.Join(",",party.Select(p=>$"{p.Selected?.Id}:{p.DungeonId}/{p.MapId}/ready={p.SpecialPeerReadyMap}"))}]");return;}
  // Track load completion per viewer. Every map resets readiness; a new
  // dungeon entry additionally resets the actor initialization lifetime.
  var pending=party.Where(p=>p.SpecialPeerReadyMap==s.MapId&&p.SpecialPeerPublishedMap!=s.MapId).ToArray();
  if(pending.Length==0)return;
  // Only the throne exhibits this transition regression. Keep the existing
  // publication behavior in the four smaller sectors and other content.
  // Preserve initialized party actors across room transitions (op45 -> op37) in all
  // special dungeons: replaying N2/N9 on every room both destroys peer actors in Room 2+
  // (e.g. Evildom Spiral Throne 5420 map 500112) and spams "已与玩家组成队伍" every room.
  bool preserveActors=true;
  var initialize=pending.Where(p=>!preserveActors||!p.SpecialPeerActorsInitialized).ToArray();
  bool firstPublish=pending.Length==party.Length;
  if(firstPublish){
  // One bounded audit per completed party map, beside the actual publication.
  foreach(var peer in party){var detail=DungeonUserInfo549For(peer);var gear=CharStore.GetEquipment(peer.Selected);int slot=_parties.Members(peer.PartyId).FindIndex(m=>m.Item2==(uint)peer.Selected.Id);
   _log.Write($"DIAG combat-actor party={peer.PartyId} map={peer.MapId} char={peer.Selected.Id} peer={peer.Peer} slot={slot} hostSlot={HostSlotFor(peer,_parties.Members(peer.PartyId))} job={peer.Selected.Job} grow={CharStore.GetGrowType(peer.Selected)} level={peer.Selected.Level} weapon={gear.FirstOrDefault(e=>e.EquipSlot==11).ItemId} stats92={Convert.ToHexString(detail.AsSpan(40,92))} detailSha256={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(detail))}");
  }
  }
  // Initial actor data includes both summary and equipment/skills/stats.
  foreach(var viewer in initialize)foreach(var peer in party.Where(p=>p!=viewer)){
   await SendToSessionAsync(viewer,0,2,DungeonUserInfo637For(peer, peer: true),"special-dungeon-peer0");
   await SendToSessionAsync(viewer,0,2,DungeonUserInfo549For(peer),"special-dungeon-peer1");
  }
  // N2 supplies actor data; N3 commits its loaded state in the native actor
  // registry (3094FF0). The ordinary C37 path only commits the local player.
  // A late loader must also become ready in viewers already published earlier.
  foreach(var viewer in party.Where(p=>p.SpecialPeerReadyMap==s.MapId&&!InOzmaPersonalRoom(p))){
   var ready=party.Where(p=>p.SpecialPeerReadyMap==s.MapId && p!=viewer&&!InOzmaPersonalRoom(p)).ToArray();
   if(ready.Length==0)continue;
   var states=new List<byte>{checked((byte)ready.Length)};
   foreach(var peer in ready){Wire.PutU16(states,checked((ushort)peer.Selected.Id));states.Add(S100LogBytes.DungeonOp3[3]);}
   await SendToSessionAsync(viewer,0,3,states.ToArray(),"special-dungeon-peer-loaded3");
  }
  // N2 can recreate actors. Prime their endpoints before N9 caches connections,
  // then restore the host after membership, exactly as on town actor restoration.
  // N29 transitions the existing party actors between rooms. Replaying full
  // N2/N9 initialization after every C37 replaces those actors and reconnects
  // the party after the client has already installed its new scene.
  if(initialize.Length>0){
   await RefreshPartyEndpointsAsync(s,includeHosts:false);
   foreach(var viewer in initialize)await SendToSessionAsync(viewer,0,9,NativePartyInfo(viewer),"special-dungeon-members9");
   foreach(var viewer in initialize){viewer.LastUdpHostSlot=byte.MaxValue;await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId));viewer.SpecialPeerActorsInitialized=true;}
  }else{
   foreach(var viewer in pending)await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId),initializeScene:true);
  }
  foreach(var viewer in pending)viewer.SpecialPeerPublishedMap=s.MapId;
  // N2 creates alive actors by default. N32(alive) plays a resurrection effect; replay only persistent deaths.
  foreach(var member in party.Where(p=>p.PlayerDead))foreach(var viewer in pending)await SendToSessionAsync(viewer,0,32,PlayerLife32(member),"special-map-life32");
  if(firstPublish)_log.Write($"DIAG special-party-attributes party={s.PartyId} dungeon={s.DungeonId} map={s.MapId} members={party.Length}");
  else _log.Write($"DIAG special-peer-ready party={s.PartyId} map={s.MapId} initialize={initialize.Length} preserveActors={preserveActors} chars=[{string.Join(",",pending.Select(p=>p.Selected?.Id))}]");
 }finally{_partyGate.Release();}
 }

 private async Task<bool> ValidateSpecialSelectionAsync(Stream stream,GameSession s,byte[] body){
  uint id=BitConverter.ToUInt32(body,0);
  // Sirocco conquest / Exile / Black Crow: their dedicated op16 gates do the real checks
  // (party size/level/counts/unlock chain/fatigue); this validator only needs to not deny.
  if(SiroccoChallengeDungeons.IsChallengeDungeon(id)||ExileRun.IsExileDungeon(id)||BlackCrowRun.IsBlackCrowDungeon(id)||CosmoFiendWarRun.IsNormalSpaceMap(id))return true;
  if(GuildDungeon.Find(id)!=null){
   if(GuildEntryAllowed(s))return true;
   await SendAsync(stream,s,1,16,Packets.Fail(20),"guild-dungeon-denied16");return false;
  }
  if(id is >=400000032 and <=400000046 && s.SpecialRunKind==0 && s.Prey==null &&
     s.SpecialRunPartyId==0 && s.PartyId==0 && s.Town==118 && s.Area==0 && s.Phase=="Town" &&
     CurrentPlayer(s) && !IsAnyRaidChannel(s) && s.Selected.Level>=95 &&
     QuestCatalog.EffectiveCompleted(s.Selected).Contains(6211u) && CharStore.GetFatigue(s.Selected)>=10)
      return true;
  var layout=SpecialDungeons.Find(id);
  if(layout==null)return true;
  byte kind=SpecialPartyKind(s);var members=_parties.Members(s.PartyId);
  // During a run the run's kind is authoritative: SpecialPartyKind is
  // channel-derived and does not know Ozma (kind 8, channel 109) yet, so
  // it would return 0 and deny the selection. Kinds 5/6/7 are unaffected
  // (their run kind is set from the channel kind at start).
  if(s.SpecialRunKind!=0)kind=s.SpecialRunKind;
  bool valid=CurrentPlayer(s)&&s.PartyId!=0&&s.SpecialRunPartyId==s.PartyId&&s.SpecialRunKind==kind&&members.Any(m=>m.Item2==(uint)s.Selected.Id)&&SpecialDungeons.Allows(kind,s.SpecialPartyMode,id)&&(kind!=5||s.Evildom?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=8||s.Ozma?.CanEnter(id,DateTimeOffset.UtcNow)==true && s.Ozma.CheckThrone(id,s.Selected.Id,DateTimeOffset.UtcNow))&&(kind!=9||s.Prey?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=10||s.Sirocco?.CanEnter(id,DateTimeOffset.UtcNow)==true)&&(kind!=12||s.CosmoFiend?.CanEnter(id,DateTimeOffset.UtcNow)==true);
  if(valid && kind==12 && s.CosmoFiend?.Field is {} soloField && _specialDispatch.Value!=s){
   byte target=CosmoFiendWarRun.RaidArea(id);
   valid=s.Town==57 && s.CosmoFiend.CanStep(s.Area,target) && (target>=30 || soloField.HasFight(target));
  }
  if(!valid){await SendAsync(stream,s,1,16,Packets.Fail(20),"special-selection-denied16");return false;}
  if(kind==12 && s.CosmoFiend?.Field is {} field && _specialDispatch.Value!=s)
   s.FiendMaze=field.Maze(CosmoFiendWarRun.RaidArea(id));
  return true;
 }
 private async Task SendSpecialRunningAsync(Stream stream,GameSession s){
  if(s.SpecialRunKind==6){
   // Native Oculus NONEGRID: U32 state/U32 result/U8 prayer/U8 total coins/
   // U8 used coins/U32 result value (15 bytes).
   if(s.Oculus!=null){await SendAsync(stream,s,0,1770,s.Oculus.GridPacket(),"oculus-grid1770");await SendOculusStateAsync(s,DateTimeOffset.UtcNow,"oculus-running1771");}
   }else if(s.SpecialRunKind is 8 or 9 or 10 or 12){
  await SendRaidClockAsync(s,DateTimeOffset.UtcNow);
  }else if(s.SpecialRunKind==7){
  // Exile campaign progress: noti 1948 (49-byte state packet).
  await SendExileProgressAsync(stream,s);
  }else if(s.SpecialRunKind==11){
  if(s.BlackCrow!=null)await SendAsync(stream,s,0,2002,BuildBlackCrowState2002(s.BlackCrow,2),"blackcrow-running2002");
  }else{
   // Native 012775A0: U8 phase/U8 result/U32 seconds/U32 count,
   // followed by count*(U32 dungeon,U8 reserved,U8 role,U8 status).
   if(s.Evildom!=null)await SendAsync(stream,s,0,1659,s.Evildom.Packet(DateTimeOffset.UtcNow),"evildom-running1659");
  }
 }
 private static byte[] PlayerLife32(GameSession s)=>new byte[]{(byte)s.Selected.Id,(byte)(s.Selected.Id>>8),s.PlayerDead?(byte)0:(byte)1,0};
 private async Task PublishPlayerLifeAsync(GameSession s){
  var peers=s.SpecialRunPartyId!=0&&s.SpecialRunPartyId==s.PartyId?SpecialMembers(s):new[]{s};
  foreach(var viewer in peers.Where(p=>p==s||p.DungeonId==s.DungeonId&&p.MapId==s.MapId))await SendToSessionAsync(viewer,0,32,PlayerLife32(s),"party-player-life32");
 }
 private async Task MarkEvildomClearAsync(GameSession s){
  if(s.SpecialRunKind!=5||s.Evildom==null||s.Evildom.Remaining(DateTimeOffset.UtcNow)==0||!s.Evildom.Roles.ContainsKey(s.DungeonId)||!s.Evildom.Cleared.Add(s.DungeonId))return;
  foreach(var member in SpecialMembers(s))await SendSpecialRunningAsync(member.Stream,member);
  _log.Write($"DIAG evildom-clear party={s.PartyId} dungeon={s.DungeonId} role={s.Evildom.Roles[s.DungeonId]} damageBuff={s.Evildom.DamageBuffPercent}");
 }

}
