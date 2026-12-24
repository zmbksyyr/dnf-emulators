using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private async Task<bool> HandleWisdomMoveAsync(Stream stream,GameSession s,byte[] body){
  if(s.DungeonId!=100000197u)return false;
  if(s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId||!s.AcceptedQuests.Contains(12176u)||body.Length is not (64 or 100)||body[10]>1)return true;
  byte x=body[0],y=body[1],transition=0;uint target;
  if(body[10]==1){
   if(x!=2||y!=0)return true;
   if(s.MapId==100000485u){target=100000656u;transition=1;}
   else if(s.MapId==100000656u){target=100000485u;transition=2;}
   else return true;
  }else{
   if(y!=0||x>2)return true;target=100000483u+x;
   if(target==s.MapId)return true;
  }
  s.MapId=target;s.Room=x;s.RoomKills.Clear();s.Phase="DungeonSelect";
  s.KilledByMap.TryGetValue(target,out var killed);var packet=Packets.StartMap(target,523124044u,killed);packet[2]=transition;
  await SendAsync(stream,s,1,45,new byte[]{1},"wisdom-move45");
  await SendAsync(stream,s,0,29,packet,"wisdom-layer29");
  _log.Write($"DIAG wisdom-room char={s.Selected.Id} map={target} transition={transition}");return true;
 }
 private async Task HandleWisdomRangeAsync(Stream stream,GameSession s,byte[] body){
  bool reached=s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&s.AcceptedQuests.Contains(12177u)
    &&s.Town==78&&s.Area==0&&s.X>=1073&&s.X<=1173&&s.Y>=263&&s.Y<=363;
  var row=reached?_store.SetWisdomReady(s.Selected,12177,true):null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"wisdom-range-rejected33");return;}
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,12177);Wire.PutU32(ack,0);
  await SendAsync(stream,s,1,33,ack.ToArray(),"wisdom-range33");await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,row),"wisdom-range561");
 }
 private async Task FinishWisdomAsync(Stream stream,GameSession s,uint quest,ushort rewardChoice=0xFFFF) {
  var before=s.Selected;
  var row=s.Selected!=null&&s.Account==s.Selected.AccountId?_store.FinishWisdom(s.Selected,quest):null;
  if(row==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"wisdom-finish-rejected34");return;}
  ApplyTicketRow(s,row);s.AcceptedQuests.Remove(quest);
  if(quest==12483)await SendCraftChangesAsync(stream,s,before);
  uint grantedExp=await GrantQuestRewardsAsync(stream,s,quest,rewardChoice,skipItems:quest==12483);
  if(quest==2674)await SendAsync(stream,s,0,19,Packets.SkillInfoTown(AvailableSp(s,s.Selected.Level),SkillList(s),AvailableTp(s)),"practice-tp19");
  await OfferNextEpicAsync(stream,s,quest);
  if(ClassQuestRules.Stage(quest)!=0) {
   await ProjectCompletionTicketsAsync(stream,s,[],finishedQuest:(ushort)quest,earnedExp:grantedExp);
   return;
  }
  var latest=s.Selected??row;
  var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);ack.Add(0);Wire.PutU32(ack,grantedExp);ack.AddRange(new byte[3]);
  if(quest==12461 && BladeTownGuideEnabled(s))
   await SendAsync(stream,s,0,108,Wire.ZlibCompress(Activities.VisibilityPacket(s.Selected,true)),"blade-guide108",compressed:true);
  await SendAsync(stream,s,1,34,ack.ToArray(),"wisdom-finish34");
  await SendAsync(stream,s,0,342,QuestCatalog.Completed(latest),"wisdom-completed342",compressed:true);
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,latest),"wisdom-active561");
  await SendAsync(stream,s,0,21,Packets.QuestList(latest.Level,QuestCatalog.Available(latest)),"wisdom-next21");
 }
}
