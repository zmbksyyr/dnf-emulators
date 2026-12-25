using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private bool NpcQuestSession(GameSession s)=>s.Authed&&s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town";
 private async Task HandleQuestNpcAsync(Stream stream,GameSession s,ushort quest,byte[] body){
  if(quest==3509 && NpcQuestSession(s))await SyncFragmentChangesAsync(stream,s,_store.RepairDestructionFragments(s.Selected));
  var row=NpcQuestSession(s)&&WorldTreeStory.CanSpeak(s,quest)&&body[^1]==0&&(quest!=6229||IsOculusChannel(s)&&s.Town==81&&s.Area==3)?_store.MeetQuestNpc(s.Selected,quest):null;
  if(row==null){await SendAsync(stream,s,1,33,Packets.Fail(7),"npc-quest33-rejected");return;}
  // A single interaction may send a burst of C33s for the same story step.
  if(IsActiveStoryStep(s,quest) && NpcQuests.Remaining(row,quest)==0){
   long now=Environment.TickCount64;
   if(s.ReadyStoryTrigger.Character==row.Id && s.ReadyStoryTrigger.Quest==quest && now<s.ReadyStoryTrigger.Until && AwakeningDialogue.Ready(s.Selected,quest)){
    _log.Write($"DIAG npc-duplicate33 id={row.Id} quest={quest}");
    return;
   }
   s.ReadyStoryTrigger=(row.Id,quest,now+1000);
  }
  ApplyTicketRow(s,row);var ack=new List<byte>{1};Wire.PutU16(ack,quest);Wire.PutU32(ack,NpcQuests.Remaining(row,quest));
  await SendAsync(stream,s,1,33,ack.ToArray(),"npc-quest33");
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"npc-quest561");
 }
 private async Task FinishQuestNpcAsync(Stream stream,GameSession s,ushort quest,ushort rewardChoice=0xFFFF){
  var result=NpcQuestSession(s)&&WorldTreeStory.CanSpeak(s,quest)?_store.FinishQuestNpc(s.Selected,quest):(Row:(CharRow)null,Updates:new List<(int Slot,long Item,long Count)>());
  if(result.Row==null){await SendAsync(stream,s,1,34,Packets.Fail(7),"npc-quest34-rejected");return;}
  ApplyTicketRow(s,result.Row);
  foreach(var change in result.Updates)await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.Slot,change.Item,change.Count),"npc-quest-reward-or-consume14");
  bool alreadyGrantedItems=NpcQuests.Items(quest).Length==0&&result.Updates.Count>0;
  uint grantedExp=await GrantQuestRewardsAsync(stream,s,quest,rewardChoice,skipItems:alreadyGrantedItems);
  await OfferNextEpicAsync(stream,s,quest);
  await SendQuestSettlementAsync(stream,s,quest,grantedExp,"npc-quest34","npc-finish561","npc-finish342",npcTurnIn:true);
  await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.GuidanceOffers(s.Selected)),"npc-next21");
  if(quest==6229)await SendDungeonCountsAsync(stream,s);
 }
}
