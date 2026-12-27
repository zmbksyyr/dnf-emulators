using System;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task<bool> HandleExtendedQuestMoveAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId is not (100000196u or 100000163u or 100000164u or 100000165u or 400000186u))return false;
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0],y=body[1],transition=0;uint target;int index;
  if(body[10]==1){
   if(s.DungeonId==100000196u){if(x!=1||y!=0)return true;if(s.MapId==100000487u){target=100000488u;transition=1;}else if(s.MapId==100000488u){target=100000487u;transition=2;}else return true;index=1;}else{
   if(s.DungeonId!=400000186u||x!=6||y!=1)return true;
   if(s.MapId==400000709u){target=400000708u;transition=1;}else if(s.MapId==400000708u){target=400000709u;transition=2;}else return true;index=8;}
  }else{(target,index)=Packets.RoomAt(s.DungeonId,x,y);if(index<0||target==s.MapId)return true;}
  s.MapId=target;s.Room=index;s.RoomKills.Clear();s.Phase="DungeonSelect";s.KilledByMap.TryGetValue(target,out var killed);
  var packet=transition==0 && Packets.CanResumeLoadedRoom(s.DungeonId,target,s.LoadedStoryRooms)
      ? Packets.ResumeStoryRoom(x,y,523124044u) : Packets.StartMap(target,523124044u,killed);
  packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"extended-move45");await SendAsync(stream,s,0,29,packet,"extended-map29");
  _log.Write($"DIAG extended-room char={s.Selected.Id} dungeon={s.DungeonId} map={target} transition={transition}");return true;
 }
}
