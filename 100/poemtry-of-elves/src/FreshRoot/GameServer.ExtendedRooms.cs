using System;using System.IO;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task<bool> HandleBladeLayerAsync(Stream stream,GameSession s,byte[] body)
 {
    if(body.Length<2 || s.DungeonId is not (100002463 or 100002465 or 100002469))return false;
    foreach(var layer in BladeSongDungeons.Layers)
    {
        if(layer.Dungeon!=s.DungeonId || layer.X!=body[0] || layer.Y!=body[1] ||
           s.MapId!=layer.Main && s.MapId!=layer.Layer)continue;
        if(!CurrentPlayer(s)||s.Phase!="Dungeon"||s.PlayerDead||s.SettlementStarted||
           !s.LoadedStoryRooms.Contains(s.MapId)||body.Length is not (64 or 100)||body[10]>1)
        {
            await SendAsync(stream,s,1,45,Packets.Fail(20),"blade-layer-denied45");
            return true;
        }
        bool entering=s.MapId==layer.Main;
        uint target=entering ? layer.Layer : layer.Main;
        s.KilledByMap.TryGetValue(target,out var killed);
        // A visited layer still exists on the client. Recreating its scene
        // replays ON START MAP and brings back the cinematic actors.
        bool resume=s.LoadedStoryRooms.Contains(target);
        var packet=resume ? Packets.ResumeStoryRoom(layer.X,layer.Y,523124044u)
            : BladeSongDungeons.ApplyMonsterLevel(Packets.StartMap(target,523124044u,killed,
                placements:Packets.BaseRoomMonsters(target),roomX:layer.X,roomY:layer.Y),s.DungeonId);
        packet[2]=entering?(byte)1:(byte)2;
        s.MapId=target;
        s.RoomKills.Clear();
        s.Phase="DungeonSelect";
        await SendAsync(stream,s,1,45,Packets.Ack(),"blade-layer45");
        await SendAsync(stream,s,0,29,packet,"blade-layer29");
        _log.Write($"DIAG blade-layer char={s.Selected.Id} dungeon={s.DungeonId} map={target} xy={layer.X},{layer.Y} transition={packet[2]} resume={resume}");
        return true;
    }
    return false;
 }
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
