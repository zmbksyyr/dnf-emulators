using System;using System.IO;using System.Linq;using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task BeginTutorialIfPendingAsync(Stream stream,GameSession s){
  if(s.Selected==null||s.Account!=s.Selected.AccountId||(s.Phase!="Selected"&&s.Phase!="Town")||CharStore.IsTutorialFinished(s.Selected))return;
  var route=TutorialCatalog.For(s.Selected);
  s.Phase="TutorialStarting";
  _log.Write($"DIAG tutorial-bootstrap char={s.Selected.Id} job={s.Selected.Job} grow={CharStore.GetGrowType(s.Selected)} dungeon={route.Dungeon}");
  await SendAsync(stream,s,1,15,new byte[]{1,1,0},"tutorial-selector15");
  await SendAsync(stream,s,0,27,new byte[47],"tutorial-selector27");
  s.Phase="Town";
  var request=new byte[21];BitConverter.GetBytes(route.Dungeon).CopyTo(request,0);
  await DispatchAsync(stream,s,"tutorial-bootstrap",16,request);
 }
 private async Task CompleteNativeTutorialRoomAsync(Stream stream,GameSession s){
  if(s.Selected==null||s.DungeonId==7115||!TutorialCatalog.IsTutorial(s.DungeonId)||!TutorialCatalog.IsBoss(s.MapId)||s.Op31Sent)return;
  var room=TutorialCatalog.Map(s.MapId);if(room==null)return;
  bool allEnemiesDead=room.Enemies.All(a=>s.RoomKills.Contains((uint)a));
  var bossActors=room.Monsters.Where(m=>m.Length>3&&(m[3]==3||m[3]==8)).Select(m=>(uint)m[0]).ToArray();
  bool allBossesDead=bossActors.Length>0&&bossActors.All(a=>s.RoomKills.Contains(a));
  if(!allEnemiesDead&&!allBossesDead)return;
  s.Op31Sent=true;s.SettlementStarted=true;MarkTutorialFinished(s);
  await SendAsync(stream,s,0,31,new byte[1],"tutorial-clear31");
 }
}
