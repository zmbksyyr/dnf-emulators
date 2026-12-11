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
  byte x=body[0],y=body[1],transition=0;SirocoQuestChain.Room target;
  if(body[10]==1){var here=layout.Rooms.SingleOrDefault(r=>r.Id==s.MapId);if(here==null||here.X!=x||here.Y!=y)return true;target=layout.Rooms.FirstOrDefault(r=>r.X==x&&r.Y==y&&r.Layer!=here.Layer);if(target==null)return true;transition=(byte)(target.Layer?1:2);}
  else target=layout.Rooms.FirstOrDefault(r=>r.X==x&&r.Y==y&&!r.Layer);
  if(target==null||target.Id==s.MapId)return true;
  s.MapId=target.Id;s.Room=Array.FindIndex(layout.Rooms,r=>r.Id==target.Id);s.RoomKills.Clear();s.Phase="DungeonSelect";s.KilledByMap.TryGetValue(target.Id,out var killed);
  var packet=Packets.StartMap(target.Id,523124044u,killed);packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"siroco-chain-move45");await SendAsync(stream,s,0,29,packet,"siroco-chain-map29");return true;
 }
}
