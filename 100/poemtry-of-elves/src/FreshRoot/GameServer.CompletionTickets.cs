using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private static void ApplyTicketRow(GameSession s,CharRow row) {
  s.Selected=row;int index=s.Roster.FindIndex(c=>c.Id==row.Id);if(index>=0)s.Roster[index]=row;
  s.AcceptedQuests.Clear();s.AcceptedQuests.AddRange(CharStore.GetAcceptedQuests(row));
 }
 private async Task ProjectCompletionTicketsAsync(Stream stream,GameSession s,IReadOnlyList<uint> completedEvents,bool awakeningCompleted=false,ushort finishedQuest=0,uint earnedExp=0) {
  // Mode1 does not contain the career/awakening byte: Mode0 must precede it.
  await SendAsync(stream,s,0,2,UserInfo637For(s,2),"ticket-state-summary2");
  await SendSelfActorAsync(stream, s, TownUserInfo549For(s),"ticket-state-details2");
  foreach(var wt in CharStore.GetWornTalismans(s.Selected))
   await SendAsync(stream,s,0,14,TalismanWorn14(wt),"ticket-talisman-worn14");
  await SendAsync(stream,s,0,19,SkillInfoFor(s,true,AvailableSp(s,s.Selected.Level),CharStore.AvailableTp(s.Selected)),"ticket-state-skills19");
  // Native ACK34 kind2 activates awakening state in the player's skill UI.
  // Mode0 only refreshing the actor and a generic completion ACK are insufficient.
  int stage=CharStore.GetGrowType(s.Selected)>>4;
  var awakening=AwakeningProfiles.Get(s.Selected.Job,CharStore.GetGrowType(s.Selected)&15,stage);
  if(awakeningCompleted&&awakening!=null&&stage is >=1 and <=3&&awakening.Quests.Length>0) {
   var skills=SkillList(s);var ack=new List<byte>{1};Wire.PutU16(ack,finishedQuest==0?(ushort)awakening.Quests.Last():finishedQuest);ack.Add(0);Wire.PutU32(ack,earnedExp);ack.Add(0);ack.Add(2);ack.Add((byte)stage);
   for(int preset=0;preset<2;preset++){ack.Add((byte)skills.Count);foreach(var skill in skills.OrderBy(x=>x.Skill)){ack.Add((byte)skill.Slot);Wire.PutU16(ack,(ushort)skill.Skill);ack.Add((byte)skill.Level);}}
   await SendAsync(stream,s,1,34,ack.ToArray(),"ticket-awakening-skill-state34");
  }
  await SendAsync(stream,s,0,342,QuestCatalog.Completed(s.Selected),"ticket-state-completed342",compressed:true);
  foreach(uint quest in completedEvents.Distinct().Where(q=>CharStore.GetCompletedQuests(s.Selected).Contains(q))) {
   var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)quest);ack.Add(0);Wire.PutU32(ack,0);ack.AddRange(new byte[3]);
   await SendAsync(stream,s,1,34,ack.ToArray(),"ticket-state-quest-clear34");
  }
  await SendAsync(stream,s,0,561,Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"ticket-state-active561");
  await SendAsync(stream,s,0,21,Packets.QuestList(s.Selected.Level,QuestCatalog.Available(s.Selected)),"ticket-state-available21");
  s.TicketProjectionCharacter=s.Selected.Id;
 }
 // Main-line completion tickets:
 //   171 [gm quest clear]      -> mark every job-eligible epic quest with Min<=90
 //   182 [lv clear] 90         -> the same epic range + title-book general quests
 //                                and the general title set (title book)
 //   181 [epic quest clear] 90 -> epic range only
 // No exp/gold/items, no level/job/skill/equipment change. Completion state is
 // published via 342/561/21 and the title book via five 344 packets.
 private async Task HandleMainLineTicketAsync(Stream stream, GameSession s, ushort slot, uint action, long ticketItemId, int charId, CharRow row,
  CompletionTicketCatalog.MainLineTicketKind kind, int maxLevel)
 {
  int minLevel = kind switch { CompletionTicketCatalog.MainLineTicketKind.Gm => 90, CompletionTicketCatalog.MainLineTicketKind.EpicClear => 90, _ => 1 };
  if (row.Level < minLevel)
  {
   _log.Write($"DIAG ticket507-mainline-lowlevel id={charId} kind={kind} ticket={ticketItemId} level={row.Level} need={minLevel}");
   await SendTicket507FailAsync(stream, s, slot, action);
   return;
  }
  var completed = CharStore.GetCompletedQuests(row).ToHashSet();
  var mainIds = QuestCatalog.MainLineCandidates(row, maxLevel);
  var questSet = new List<uint>(mainIds);
  var titles = new List<(int Category, int Index, long Item)>();
  if (kind == CompletionTicketCatalog.MainLineTicketKind.LevelClear)
  {
   var book = CharStore.GetTitleBook(row);
   foreach (var t in CompletionTicketCatalog.GeneralTitleQuests)
   {
    if (t.MinLevel > maxLevel || completed.Contains(t.QuestId) || !QuestCatalog.Exists(t.QuestId) || !QuestCatalog.CharacterEligible(row, t.QuestId)) continue;
    questSet.Add(t.QuestId);
    if (CharStore.OwnsTitle(row, t.TitleItemId)) continue;
    if (!TitleBookCatalog.TryFindItem(t.TitleItemId, out int category, out int index) || category != 0) continue;
    if (book.Any(e => e.Category == category && e.Index == index)) continue;
    if (titles.Any(x => x.Category == category && x.Index == index)) continue;
    titles.Add((category, index, t.TitleItemId));
   }
  }
  questSet = questSet.Distinct().Where(q => !completed.Contains(q)).ToList();
  if (questSet.Count == 0 && titles.Count == 0)
  {
   _log.Write($"DIAG ticket507-mainline-empty id={charId} kind={kind} ticket={ticketItemId} level={row.Level}");
   await SendTicket507FailAsync(stream, s, slot, action);
   return;
  }
  var committed = _store.CommitMainLineTicket(row, slot, ticketItemId, questSet.ToArray(), titles);
  if (committed.Row == null)
  {
   _log.Write($"DIAG ticket507-mainline-persist-fail id={charId} kind={kind} ticket={ticketItemId} slot={slot}");
   await SendTicket507FailAsync(stream, s, slot, action);
   return;
  }
  ApplyTicketRow(s, committed.Row);
  // op507 ACK 8B mirrors the native request action (171/182/181/...).
  byte[] ack = new byte[8];
  ack[0] = 1;
  BitConverter.GetBytes(slot).CopyTo(ack, 1);
  BitConverter.GetBytes(action).CopyTo(ack, 4);
  await SendAsync(stream, s, 1, 507, ack, "ack-ticket507-mainline");
  await SendAsync(stream, s, 0, 14, committed.Remaining > 0
   ? Packets.UpdateItem14(slot, ticketItemId, committed.Remaining)
   : Packets.UpdateItem14(slot, 0xFFFFFFFF, 0), "ticket507-mainline-item14");
  await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(s.Selected), "ticket507-mainline-completed342", compressed: true);
  await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "ticket507-mainline-active561");
  await SendAsync(stream, s, 0, 21, Packets.QuestList(s.Selected.Level, QuestCatalog.Available(s.Selected)), "ticket507-mainline-available21");
  if (titles.Count > 0) await SendTitleBookAsync(stream, s, "ticket507-mainline-titlebook344");
  _log.Write($"DIAG ticket507-mainline-ok id={charId} kind={kind} ticket={ticketItemId} slot={slot} action={action} level={row.Level} completed={questSet.Count} titles={titles.Count} remaining={committed.Remaining}");
 }

 private async Task ReconcileTicketProjectionAsync(Stream stream,GameSession s,ushort op) {
  if(op is not (1715 or 485 or 29 or 31) || s.Phase!="Town" || s.Selected==null || s.Account!=s.Selected.AccountId || s.TicketProjectionCharacter==s.Selected.Id)return;
  var before=_store.FindCharacter(s.Selected.Id);if(before==null)return;
  var complete=CharStore.GetCompletedQuests(before);
  var events=AwakeningProfiles.SlotChains.Where(c=>complete.Contains(c[1])).SelectMany(c=>c).ToArray();
  if((CharStore.GetGrowType(before)>>4)==0&&events.Length==0){s.TicketProjectionCharacter=before.Id;return;}
  var updated=_store.ReconcileCompletionTickets(before);if(updated==null)return;
  ApplyTicketRow(s,updated);await ProjectCompletionTicketsAsync(stream,s,events,awakeningCompleted:false);
 }
}
