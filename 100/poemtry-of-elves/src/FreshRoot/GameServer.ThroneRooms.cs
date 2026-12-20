using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static bool IsIndependentThrone(GameSession s)=>s.SpecialRunKind==5&&s.Evildom!=null&&s.Evildom.Roles.GetValueOrDefault(s.DungeonId,byte.MaxValue)==4;
 // Called under the command and party gates. The client PVF explicitly permits
 // individual movement here; C45 must never silently move the other members.
 private async Task RouteThroneCommandAsync(GameSession s,GameSession[] party,string remote,ushort op,byte[] body){
  if(op==45){
   if(body.Length<2||s.Phase!="Dungeon"){await SendAsync(s.Stream,s,1,45,Packets.Fail(20),"throne-move-invalid45");return;}
   var target=Packets.RoomAt(s.DungeonId,body[0],body[1]);var layout=SpecialDungeons.Find(s.DungeonId);
   var source=layout.Rooms.SingleOrDefault(r=>r.Id==s.MapId);
   if(target.Index<0||source==null||Math.Abs(source.X-body[0])+Math.Abs(source.Y-body[1])!=1){
    if(target.MapId==s.MapId){await SendAsync(s.Stream,s,1,45,new byte[]{1},"throne-move-replay45");return;}
    await SendAsync(s.Stream,s,1,45,Packets.Fail(20),"throne-move-denied45");return;
   }
   uint old=s.MapId;
   // Independent map movement is not leaving the party. N6 here destroys the
   // existing native peer/actor context and breaks its map-change handshake.
   foreach(var viewer in party.Where(p=>p!=s&&p.DungeonId==s.DungeonId&&p.MapId==old))viewer.ThroneVisibleActors.Remove(s.Selected.Id);
   s.ThroneVisibleActors.Clear();
   await SpecialDispatchAsync(s,remote,45,body);
   foreach(var viewer in party.Where(p=>p!=s&&p.Phase=="Dungeon"&&p.MapId==old))
    await SendPartyHostAsync(viewer,_parties.Members(viewer.PartyId));
   _log.Write($"DIAG throne-independent-move char={s.Selected.Id} party={s.PartyId} source={old} target={s.MapId} members=[{string.Join(",",party.Select(p=>$"{p.Selected.Id}:{p.MapId}"))}]");
   return;
  }
  if(op==39){
   if(s.Phase!="Dungeon"||body.Length<4)return;
   uint map=s.MapId;
   var present=party.Where(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==map&&p.SpecialPeerReadyMap==map).ToArray();
   foreach(var member in present)await SpecialDispatchAsync(member,remote,39,body);
   // Keep the shared room death ledger for members currently elsewhere, without
   // dispatching a death into an unrelated scene or paying another kill reward.
   if(s.KilledByMap.TryGetValue(map,out var dead))foreach(var member in party.Except(present))member.KilledByMap[map]=new HashSet<uint>(dead);
  }
 }
 // Caller holds the party gate. The wire index is the local N9 squad
 // position, never the raid-wide roster index or a character id.
 private async Task SendPeerMapAsync(GameSession viewer,GameSession peer,SpecialDungeons.Room room,string source){
  if(viewer==peer || viewer.PartyId==0 || viewer.PartyId!=peer.PartyId ||
     viewer.DungeonId!=peer.DungeonId || viewer.MapId!=room.Id || peer.MapId!=room.Id ||
     viewer.SpecialPeerReadyMap!=room.Id || peer.SpecialPeerReadyMap!=room.Id)return;
  int slot=_parties.Members(viewer.PartyId).FindIndex(m=>m.Item2==(uint)peer.Selected.Id && m.Item1==peer.Account);
  if(slot is <0 or >=4)return;
  var move=Packets.ResumeStoryRoom(room.X,room.Y,523124044u);
  move[^1]=(byte)slot;
  await SendToSessionAsync(viewer,0,29,move,
   $"{source}-peer-map29 char={peer.Selected.Id} to={viewer.Selected.Id} slot={slot} map={room.Id}");
 }
 private async Task SendThroneRoomPeersAsync(GameSession s,GameSession[] party){
  var present=party.Where(p=>p.Phase=="Dungeon"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId&&p.SpecialPeerReadyMap==s.MapId).ToArray();
  // Preserve the dungeon actor and transport across N29. Only readiness
  // and death state are room-local. A late load must update both viewers.
  bool refreshEndpoints=false;
  var members=_parties.Members(s.PartyId);
  var room=SpecialDungeons.Find(s.DungeonId).Rooms.Single(r=>r.Id==s.MapId);
  foreach(var viewer in present){
   foreach(var peer in present.Where(p=>p!=viewer&&!viewer.ThroneInitializedActors.Contains(p.Selected.Id))){
    await SendToSessionAsync(viewer,0,2,DungeonUserInfo637For(peer, peer:true),"throne-room-peer0");
    await SendToSessionAsync(viewer,0,2,DungeonUserInfo549For(peer),"throne-room-peer1");
    viewer.ThroneInitializedActors.Add(peer.Selected.Id);
    refreshEndpoints=true;
   }
  }
  foreach(var viewer in present){
   var arrived=present.Where(p=>p!=viewer&&!viewer.ThroneVisibleActors.Contains(p.Selected.Id)).ToArray();
   if(arrived.Length==0)continue;
   // Independent rooms also need a remote START_MAP. N3 only announces
   // readiness. Use the N9 roster index, never a character id or local FF.
   // Both viewers have loaded this room, so do not recreate its monsters.
   if(viewer.SpecialPeerActorsInitialized){
    foreach(var peer in arrived){
     await SendPeerMapAsync(viewer,peer,room,"throne");
    }
   }
   var states=new List<byte>{checked((byte)arrived.Length)};
   foreach(var peer in arrived){Wire.PutU16(states,checked((ushort)peer.Selected.Id));states.Add(S100LogBytes.DungeonOp3[3]);}
   await SendToSessionAsync(viewer,0,3,states.ToArray(),"throne-room-peer-loaded3");
  }
  if(refreshEndpoints)await RefreshPartyEndpointsAsync(s,includeHosts:false);

  foreach(var viewer in present){
   if(!viewer.SpecialPeerActorsInitialized&&present.Length>1){
    await SendToSessionAsync(viewer,0,9,NativePartyInfo(viewer),"throne-room-members9");
    await SendPartyHostAsync(viewer,members,initializeScene:true);
    viewer.SpecialPeerActorsInitialized=true;
   }else if(viewer.SpecialPeerPublishedMap!=s.MapId){
    await SendPartyHostAsync(viewer,members,initializeScene:true);
   }
   foreach(var peer in present.Where(p=>p!=viewer)){
    if(viewer.ThroneVisibleActors.Add(peer.Selected.Id)&&peer.PlayerDead)
     await SendToSessionAsync(viewer,0,32,PlayerLife32(peer),"throne-room-dead32");
   }
   viewer.SpecialPeerPublishedMap=s.MapId;
  }
  if(Packets.IsBossRoom(s.MapId)&&s.Evildom.Cleared.Contains(s.DungeonId)&&RoomClearedFor(s)&&!s.SettlementStarted){
   s.SettlementStarted=true;await ReviveClearedPartyAsync(s);
   await SendAsync(s.Stream,s,0,31,new byte[1],"throne-late-boss-clear31");
  }
  _log.Write($"DIAG throne-room-presence party={s.PartyId} map={s.MapId} chars=[{string.Join(",",present.Select(p=>p.Selected.Id))}]");
 }
}
