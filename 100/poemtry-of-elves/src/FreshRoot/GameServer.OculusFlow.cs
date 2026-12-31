using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
public static partial class Packets {
 public static (ushort,uint,byte,byte,byte,byte)[] BaseRoomMonsters(uint map)=>TryGetRoom(map,out var room)?room.Item3:Array.Empty<(ushort,uint,byte,byte,byte,byte)>();
}
public sealed partial class GameServer {
 private (ushort,uint,byte,byte,byte,byte)[] RoomMonstersFor(GameSession s)=>s.Season is {} season && season.Dungeon.Id==s.DungeonId ? season.Monsters : s.MiangRun!=null&&s.MiangRun.RoomMonsters.TryGetValue((uint)s.Room,out var mm)?mm:s.SpecialRunKind==6&&s.Oculus!=null?s.Oculus.Monsters(s.MapId):s.FiendSharedRoom(s.MapId)??Packets.BaseRoomMonsters(s.MapId);
 private bool TryGetRoomMonsterFor(GameSession s,ushort actor,out uint code,out byte level,out byte special){
  foreach(var m in RoomMonstersFor(s))if(m.Item1==actor){code=m.Item2;level=m.Item3;special=m.Item5;return true;}code=0;level=special=0;return false;
 }
 private bool RoomClearedFor(GameSession s){
     s.KilledByMap.TryGetValue(s.MapId,out var dead);
     if(Packets.BladeClearActors(s.MapId) is {} targets)return dead!=null && targets.All(dead.Contains);
     return RoomMonstersFor(s).Where(m=>m.Item5!=1&&!Packets.IsExtendedFriend(s.MapId,m.Item1)
     && !(s.SpecialRunKind==11 && s.BlackCrow!=null && m.Item2==BlackCrowRun.Trigger)).All(m=>dead?.Contains(m.Item1)==true);}
 private byte[] StartMapFor(GameSession s,uint map,HashSet<uint>? dead,byte wisdomType=0){if(s.SpecialRunKind==6)s.Oculus?.PrepareRoom(map);if(dead==null)s.KilledByMap.TryGetValue(map,out dead);(ushort,uint,byte,byte,byte,byte)[]? custom=s.MiangRun!=null&&s.MiangRun.RoomMonsters.TryGetValue((uint)s.Room,out var mm)?mm:s.SpecialRunKind==6&&s.Oculus!=null?s.Oculus.Monsters(map):s.FiendSharedRoom(map);if(GuildDungeon.Find(s.DungeonId)!=null&&GuildDungeon.Catalog.Value.Rooms.ContainsKey(map))
    custom=GuildDungeon.Placements(map,s.Selected.Level);
  // Miang event monsters have no story map team entry. Team 100 is hostile.
  if(s.Season is {} run && s.DungeonId==run.Dungeon.Id && map==run.Current.Id)
  {
    var room=Packets.StartMap(map,523124044u,dead,0,run.Monsters,100u);
    room[0]=run.Current.X;room[1]=run.Current.Y;
    return room;
  }
    // N29 must use the same cell as the C45 lookup. A Storm map can
    // appear at different coordinates in each dedicated route.
    if(Packets.StormRoute(s.DungeonId) is {} storm && (uint)s.Room < (uint)storm.Length &&
        storm[s.Room] is [var x,var y,var id] && id==map)
        return Packets.StartMap(map,523124044u,dead,wisdomType,custom,roomX:(byte)x,roomY:(byte)y);
    var pkt=Packets.StartMap(map,523124044u,dead,wisdomType,custom,spawnTeam:s.MiangRun!=null ? 100u : null);if(s.MiangRun!=null){var r=s.MiangRun.Template.Rooms[s.Room];if(r!=null&&pkt.Length>=2){pkt[0]=(byte)r.X;pkt[1]=(byte)r.Y;}}else if(s.SirocoChainQuest!=0&&SirocoQuestChain.ForQuest(s.SirocoChainQuest) is {} sgl){var sroom=s.Room>=0&&s.Room<sgl.Rooms.Length&&sgl.Rooms[s.Room].Id==map?sgl.Rooms[s.Room]:Array.Find(sgl.Rooms,r=>r.Id==map);if(sroom!=null){pkt[0]=sroom.X;pkt[1]=sroom.Y;}}else if(AutogenDungeons.TryGeneric(s.DungeonId,out _)&&AutogenDungeons.TryRoomCoords(s.DungeonId,s.Room,out byte agx,out byte agy)){pkt[0]=agx;pkt[1]=agy;}return pkt;}
 private async Task RecordOculusDeathAsync(GameSession s,uint actor){
  if(s.SpecialRunKind!=6||s.Oculus==null||!s.Oculus.RecordDeath(s.MapId,actor,DateTimeOffset.UtcNow))return;
  if(RoomClearedFor(s))s.Oculus.ClearedRooms.Add(s.MapId);
  foreach(var member in SpecialMembers(s))await SendSpecialRunningAsync(member.Stream,member);
  _log.Write($"DIAG oculus-kill map={s.MapId} actor={actor} floor={s.Oculus.CurrentFloor} prayer={s.Oculus.Prayer(DateTimeOffset.UtcNow)} coinLimit={s.Oculus.CoinLimit} namedKilled={s.Oculus.NamedDefeatedCount} nativeBaseDamageBonus={s.Oculus.NativeBaseDamageBonusPercent} soryunEncounter={s.Oculus.SoryunEncounterCode}");
 }
 private async Task MaybePublishOculusAsync(GameSession s,DateTimeOffset now){
  if(s.SpecialRunKind!=6||s.Oculus==null||s.Selected==null)return;
  bool owns=!_testCommandContext.Value;if(owns){await _testCommandGate.WaitAsync();_testCommandContext.Value=true;}
  try{var run=s.Oculus;if(run==null)return;
   // Native floor setup (23d1380 -> 23ce410) rebuilds icon records from PVF.
   // Restore the shared event projection after map initialization, once per load.
   foreach(var member in SpecialMembers(s))if(member.OculusGridReplayDue!=default&&now>=member.OculusGridReplayDue&&member.Phase=="Dungeon"&&member.MapId==member.OculusGridReplayMap){member.OculusGridReplayDue=default;await SendAsync(member.Stream,member,0,1770,run.GridPacket(),"oculus-loaded-grid1770");}
   int prayer=run.Prayer(now),state=run.Completed?3:run.Expired(now)?4:2;if(run.LastPrayer==prayer&&run.LastState==state)return;run.LastPrayer=prayer;run.LastState=state;
   foreach(var member in SpecialMembers(s))await SendOculusStateAsync(member,now,"oculus-progress1771");
  }finally{if(owns){_testCommandContext.Value=false;_testCommandGate.Release();}}
 }
 // Native state3 plays the completion movie; state5/result1 opens the native reward window (UI112).
 private async Task SendOculusStateAsync(GameSession s,DateTimeOffset now,string tag){
  if(s.Oculus==null)return;var body=s.Oculus.Packet(now);int state=s.Oculus.Completed?(s.OculusMovieDone?5:3):s.Oculus.Expired(now)?4:2;
  if(state!=2&&s.OculusNotifyState==state)return;
  BitConverter.GetBytes((uint)state).CopyTo(body,0);s.OculusNotifyState=state;
  await SendAsync(s.Stream,s,0,1771,body,tag);
 }
 private async Task<bool> HandleOculusMovieAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  if(s.SpecialRunKind!=6||s.Oculus?.Completed!=true)return false;
  if(op==46&&!s.OculusMovieDone){await SendAsync(stream,s,1,46,new byte[]{1},"oculus-result-waits-movie46");return true;}
  if(op!=1645)return false;
  if(body.Length!=1||body[0]!=1)return true;
  await SendAsync(stream,s,1,1645,new byte[]{1},"oculus-movie-finished1645");
  if(s.OculusMovieDone)return true;s.OculusMovieDone=true;
  await SpecialDispatchAsync(s,remote,46,Array.Empty<byte>());
  // Refresh the same party reward list for earlier finishers when another member is ready.
  var members=SpecialMembers(s);var rewards=members.Select((p,i)=>(i,p.OculusRewards)).ToDictionary(x=>x.i,x=>x.OculusRewards);
  foreach(var viewer in members.Where(p=>p.SettlementPublished))await SendAsync(viewer.Stream,viewer,0,35,Packets.ClearReward(0,0,CardMemberSlot(viewer),viewer.CardRound?.Rewards,rewards,kills:viewer.KillSummary),"oculus-party-rewards35");
  await SendOculusStateAsync(s,DateTimeOffset.UtcNow,"oculus-reward-state1771");return true;
 }
 private async Task<bool> FinishOculusPartyAsync(Stream stream,GameSession s,string remote,ushort op,byte[] body){
  await _partyGate.WaitAsync();try{
   var party=SpecialMembers(s);bool shape=op==72?body.Length is 2 or 3&&body[0] is 1 or 2&&body[1] is 1 or 2&&(body[0]!=2||body.Length==3&&body[2]==1):body.Length==0;
   if(!shape||party.Length==0||party[0]!=s||party.Length!=s.SpecialRunMembers||party.Any(p=>!ReferenceEquals(p.Oculus,s.Oculus)||!p.SettlementStarted)){
    await SendAsync(stream,s,1,op,Packets.Fail(20),"oculus-complete-return-denied");return true;
   }
   if(op==72&&body[0]==2){await SendAsync(stream,s,1,72,new byte[]{1,2,body[1]},"oculus-complete-preview72");return true;}
   if(!await FinishEvildomRewardsAsync(party)){await SendAsync(stream,s,1,op,Packets.Fail(22),"oculus-complete-reward-full");return true;}
   if(op==1735)await SendAsync(stream,s,1,op,new byte[]{1},"oculus-complete-finish1735");
   foreach(var p in party){
    if(op==72)await SendAsync(p.Stream,p,1,72,new byte[]{1,1,body[1]},"oculus-complete-return72");
    SetChannelEntryTown(p);p.PreDungeonTown=p.Town;p.PreDungeonArea=p.Area;p.PreDungeonX=p.X;p.PreDungeonY=p.Y;p.PreDungeonDir=p.Dir;
    p.SpecialRunPartyId=0;p.SpecialRunKind=0;p.SpecialRunMembers=0;p.Oculus=null;p.Evildom=null;p.PlayerDead=false;p.ChannelEntryAreaPending=true;
    await SpecialDispatchAsync(p,remote,42,Array.Empty<byte>());p.DungeonId=p.MapId=0;p.AutoCardDue=default;p.SettlementStarted=p.SettlementPublished=false;
    await SendDungeonCountsAsync(p.Stream,p);
   }
   _log.Write($"DIAG oculus-complete-return party={s.PartyId} members={party.Length} quota-preserved");return true;
  }finally{_partyGate.Release();}
 }

}
