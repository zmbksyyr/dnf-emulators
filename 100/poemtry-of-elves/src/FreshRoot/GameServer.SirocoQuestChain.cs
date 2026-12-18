using System;using System.IO;using System.Linq;using System.Threading.Tasks;using System.Collections.Generic;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task HandleSirocoRangeAsync(Stream stream,GameSession s,uint quest,byte[] body){
  var row=body.Length==6&&body[0]==33&&body[1]==0&&body[4]==0&&body[5]==0&&SirocoQuestChain.RangeReached(s,quest)?_store.SetWisdomReady(s.Selected,quest,true):null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"siroco-range-rejected33");return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,33,ack.ToArray(),"siroco-range33");await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,row),"siroco-range561");
 }
 private async Task<bool> HandleSirocoChainMoveAsync(Stream stream,GameSession s,byte[] body){
  var layout=SirocoQuestChain.ForQuest(s.SirocoChainQuest);if(layout==null||layout.Dungeon!=s.DungeonId)return false;
  if(!CurrentPlayer(s)||s.Phase!="Dungeon"||body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0], y=body[1];
  var here=layout.Rooms.FirstOrDefault(r=>r.Id==s.MapId);
  if(here==null)return true;
  bool changeLayer=body[10]==1;
  if(changeLayer && (here.X!=x || here.Y!=y))return true;
  bool toLayer=changeLayer && !here.Layer;
  var target=layout.Rooms.FirstOrDefault(r=>r.X==x && r.Y==y && r.Layer==toLayer);
  // Z thresholds -300 and 1000 lead down through 37054 to 37055.
  // Walking back from 53311 must restore the landing, not the cliff.
  bool landingReturn=false;
  if(layout.Quest==3600 && x==0 && y==4){
   if(changeLayer && here.Id==37055)return true;
   landingReturn=!changeLayer && s.LoadedStoryRooms.Contains(37055);
   if((changeLayer && here.Id==37054) || landingReturn)
    target=layout.Rooms.FirstOrDefault(r=>r.Id==37055);
  }
  if(target==null || target.Id==s.MapId)return true;

  // The cinematic calls CHANGE MAP twice. Recreating the base map runs
  // its entry trigger again (e.g. 3204: 53480 -> 53501 -> 53480).
  if(!landingReturn && target.Layer && s.LoadedStoryRooms.Contains(target.Id)){
   _log.Write($"DIAG story-layer-repeat quest={layout.Quest} from={here.Id} to={target.Id}");
   await SendAsync(stream,s,1,45,Packets.Fail(20),"story-layer-repeat45");
   return true;
  }
  // Strongleg: recreating the hub runs 310023.act (counter=0). Basic1.act
  // increments it once per cleared wing. Restore all three rooms on revisit.
  bool strongleg=layout.Quest==3772 && layout.Dungeon==235;
  if(strongleg && target.Id==310026 &&
     (!s.KilledByMap.TryGetValue(310024,out var left) || !left.Contains(404) ||
      !s.KilledByMap.TryGetValue(310025,out var right) || !right.Contains(405)))
  {
   await SendAsync(stream,s,1,45,Packets.Fail(20),"strongleg-locked45");
   return true;
  }
  bool restoreLeg=strongleg && !changeLayer && target.Id is 310023 or 310024 or 310025;
  // Revisiting any loaded room must keep its client state (broken buildings, entry
  // animation, player position). Only a map reused by several layout cells refreshes.
  bool uniqueRoom=layout.Rooms.Count(r=>r.Id==target.Id)<=1;
  bool resume=landingReturn || (!target.Layer && uniqueRoom && s.LoadedStoryRooms.Contains(target.Id)
      && (restoreLeg || !changeLayer || layout.Rooms.Any(r=>r.Layer && r.X==x && r.Y==y)));
  const uint seed=523124044u;
  int targetIndex=Array.IndexOf(layout.Rooms,target);
  if(targetIndex!=s.Room&&layout.Rooms.Count(r=>r.Id==target.Id)>1)s.KilledByMap.Remove(target.Id);
  s.KilledByMap.TryGetValue(target.Id,out var killed);
  var packet=resume ? Packets.ResumeStoryRoom(x,y,seed)
      : (layout.Dungeon==88 || target.Id==92416) ? Packets.GateStoryRoom(target.Id,seed,killed,s.LoadedStoryRooms.Contains(target.Id))
      : Packets.StartMap(target.Id,seed,killed,roomX:target.X,roomY:target.Y);
  // Same XY does not identify the return floor. Exit the layer (2)
  // while retaining the base room (create=0), unlike a normal walk (0).
  bool returning=here.Layer && !target.Layer && here.X==x && here.Y==y;
  packet[2]=(byte)(landingReturn ? 0 : target.Layer ? 1 : returning ? 2 : 0);
  s.MapId=target.Id;
  s.Room=targetIndex;
  s.RoomKills.Clear();
  s.Phase="DungeonSelect";
  _log.Write($"DIAG story-room quest={layout.Quest} from={here.Id} to={target.Id} layer={target.Layer} transition={packet[2]} create={packet[13]} resume={resume} bytes={packet.Length}");
  await SendAsync(stream,s,1,45,new byte[]{1},"siroco-chain-move45");
  await SendAsync(stream,s,0,29,packet,"siroco-chain-map29");
  return true;
 }
}
