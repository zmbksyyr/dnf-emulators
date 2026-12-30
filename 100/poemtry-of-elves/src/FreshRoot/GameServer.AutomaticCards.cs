using System;using System.IO;using System.Linq;using System.Collections.Generic;using System.Threading.Tasks;
namespace FreshRoot;
// fix-card-shared-round: 翻牌是全队共享一套牌，不是每人各翻各的。
// 一个队伍共用一个 SettlementCardRound（成员、每人奖励、谁翻了哪张、截止时间）。
// 某人翻了一张牌（手动 op71 / 超时自动翻 / 离开结算时补翻），都要立刻把“谁翻了哪张”
// 发给全队其他人（op71 SendCardOwnersAsync），让他们的界面当时就更新，不是等到最后汇总。
public sealed class SettlementCardRound {
 public readonly GameSession[] Members;
 internal readonly Dictionary<int,uint> HopeCounts=new();
    public readonly Dictionary<int,uint> Rewards;
 public readonly Dictionary<int,uint> Gold;
 public const int PaidCost=4000;
 public readonly Dictionary<int,uint> PaidRewards;
 public readonly Dictionary<int,int> FreeOwners=new(),PaidOwners=new();
 public readonly Dictionary<GameSession,HashSet<int>> PublishedFree=new(),PublishedPaid=new();
 public DateTimeOffset Deadline;
 internal readonly Dictionary<GameSession,DateTimeOffset> OptionsDue=new();
 internal static uint RollGold(int level)=>(uint)Random.Shared.Next(Math.Max(1,level)*170,Math.Max(1,level)*230+1);
 public SettlementCardRound(GameSession[] members){Members=members;PaidRewards=members.Select((p,i)=>(i,Item:DungeonRewards.Card(p.Selected.Level))).ToDictionary(x=>x.i,x=>x.Item);Gold=members.Select((p,i)=>(i,Amount:p.RaidFinalGold>0?p.RaidFinalGold:RollGold(p.Selected.Level))).ToDictionary(x=>x.i,x=>x.Amount);Rewards=members.Select((p,i)=>(i,p.CardEquipment)).ToDictionary(x=>x.i,x=>x.CardEquipment);}
}
public sealed partial class GameServer {
 private void EnsureCardRound(GameSession s){
  if(s.CardRound!=null)return;
  var members=CardMembers(s);
  foreach(var p in members)if(p.CardEquipment==0&&p.SpecialRunKind is not (6 or 7 or 8 or 9 or 10 or 12)&&!CosmoFiendWarRun.IsNormalSpaceMap(p.DungeonId)&&p.BlackCrowRewards.Length==0)p.CardEquipment=DungeonRewards.Card(p.Selected.Level);
  var round=new SettlementCardRound(members);
  if(Packets.IsStorm(s.DungeonId))
  {
   var drops=Drops.Read();
   for(int i=0;i<members.Length;i++)round.Gold[i]=StormMaterials.RollClearGold(drops,members[i].Selected.Level);
  }
  foreach(var p in members)p.CardRound=round;
 }
 private async Task ReviveClearedPartyAsync(GameSession s){
  if(!s.SettlementStarted)return;
  foreach(var member in CardMembers(s).Where(p=>p.PlayerDead&&p.CardRound==s.CardRound&&p.Phase=="Dungeon"&&p.MapId==s.MapId&&p.DungeonId==s.DungeonId)){
   member.PlayerDead=false;
   // In Evildom N32(alive) consumes one client-side room use per actor.
   // End the fight via N31. Town/next sector builds living actors normally.
   if(s.SpecialRunKind==5 && s.Evildom!=null){
    _log.Write($"DIAG evildom-clear-life char={member.Selected.Id} dungeon={s.DungeonId} coins=unchanged");
    continue;
   }
   foreach(var viewer in CardMembers(s).Where(p=>p.Stream!=null&&p.Phase=="Dungeon"&&p.MapId==s.MapId))
    await SendToSessionAsync(viewer,0,32,PlayerLife32(member),"settlement-free-revive32");
   _log.Write($"DIAG settlement-free-revive char={member.Selected.Id} dungeon={s.DungeonId} coins=unchanged");
  }
 }

 private GameSession[] CardMembers(GameSession s){
  if(s.CardRound!=null)return s.CardRound.Members;
  if(s.PartyId!=0){var members=SpecialMembers(s);if(members.Length>0&&members.All(p=>p.Phase is "Dungeon" or "DungeonSelect"&&p.DungeonId==s.DungeonId&&p.MapId==s.MapId))return members;}
  return new[]{s};
 }
 private int CardMemberSlot(GameSession s)=>Array.IndexOf(CardMembers(s),s);
 private byte[] BuildCardLayout(GameSession s){var party=CardMembers(s);var b=new List<byte>{1};for(int i=0;i<8;i++)Wire.PutU16(b,i<party.Length?(ushort)CharStore.GetFatigue(party[i].Selected):ushort.MaxValue);return b.ToArray();}
 private byte[] BuildCardOwners(GameSession s)=>EncodeCardOwners(s,null);
 private byte[] EncodeCardOwners(GameSession s,GameSession? viewer){
  var party=CardMembers(s);var b=new List<byte>{1};
  for(int card=0;card<8;card++){
   int free=s.CardRound?.FreeOwners.GetValueOrDefault(card,-1)??Array.FindIndex(party,p=>p.FreeCardClaimed&&p.FreeCardIndex==card);
   int paid=s.CardRound?.PaidOwners.GetValueOrDefault(card,-1)??Array.FindIndex(party,p=>p.PaidCardRevealed&&p.PaidCardIndex==card);
   // FF means no new selection. Repeating an owner restarts native animations.
   if(viewer!=null&&s.CardRound!=null){
    if(s.CardRound.PublishedFree.TryGetValue(viewer,out var pf)&&pf.Contains(card))free=-1;
    if(s.CardRound.PublishedPaid.TryGetValue(viewer,out var pp)&&pp.Contains(card))paid=-1;
   }
   b.Add(free<0?(byte)255:(byte)free);b.Add(paid<0?(byte)255:(byte)paid);
   // Native kind-3 uses the same gold-first reward layout as N35.
   b.Add(paid<0?(byte)0:(byte)2);
   if(paid>=0){Wire.PutU32(b,0);Wire.PutU32(b,0);Wire.PutU32(b,s.CardRound!.PaidRewards[paid]);Wire.PutU32(b,1);}
   b.Add(0);
  }return b.ToArray();
 }
 private async Task SendCardOwnersAsync(Stream stream,GameSession s){
  var round=s.CardRound;if(round==null)return;
  foreach(var viewer in CardMembers(s).Where(p=>p.CardLayoutReady&&p.Phase=="Dungeon"&&p.CardRound==round)){
   if(!round.PublishedFree.TryGetValue(viewer,out var free))round.PublishedFree[viewer]=free=new();
   if(!round.PublishedPaid.TryGetValue(viewer,out var paid))round.PublishedPaid[viewer]=paid=new();
   bool changed=!round.FreeOwners.Keys.All(free.Contains)||!round.PaidOwners.Keys.All(paid.Contains);
   if(viewer!=s&&!changed)continue;
   await SendToSessionAsync(viewer,1,71,EncodeCardOwners(s,viewer),"settle-party-card71");
   free.UnionWith(round.FreeOwners.Keys);paid.UnionWith(round.PaidOwners.Keys);
   // Only a new reveal starts the native animation. A repeated C71 must
   // not keep pushing the refresh back. A late C70 reopens just one panel.
   if(changed && viewer.SpecialRunKind==5 && round.FreeOwners.Count==round.Members.Length)
    round.OptionsDue[viewer]=DateTimeOffset.UtcNow.AddSeconds(2);
  }
 }
 private async Task RefreshEvildomOptionsAsync(GameSession s,DateTimeOffset now){
  var round=s.CardRound;
  if(round==null || round.OptionsDue.Count==0 || !round.OptionsDue.Values.Any(due=>now>=due) ||
     s.Evildom==null || s.SpecialRunPartyId!=s.PartyId || s.PartyId==0 ||
     !await _partyGate.WaitAsync(0))return;
  try{
   var team=SpecialMembers(s);
   if(!EvildomPartyCleared(s,team) || team.Any(p=>p.CardRound!=round || !p.SettlementPublished ||
      !p.FreeCardClaimed || p.SpecialRunPartyId!=s.PartyId))return;
   foreach(var p in team){
    if(!p.CardLayoutReady || !round.OptionsDue.TryGetValue(p,out var due) || now<due)continue;
    await SendToSessionAsync(p,0,261,new byte[]{SettlementOptions(p)},"evildom-postcard-options261");
    round.OptionsDue.Remove(p);
   }
   _log.Write($"DIAG evildom-return-ready party={s.PartyId} dungeon={s.DungeonId} members={team.Length} final={s.Evildom.Completed}");
  }finally{_partyGate.Release();}
 }
 private async Task SelectSettlementCardAsync(Stream stream,GameSession s,byte[] body){
  if(!s.CardLayoutReady||!s.SettlementPublished||s.Phase!="Dungeon"||s.Selected==null||s.Account!=s.Selected.AccountId)return;
  bool shape=body.Length==1&&body[0]<4||body.Length==2&&body[0]<=1&&body[1]<4;
  if(!shape){await SendAsync(stream,s,1,71,Packets.Fail(20),"card-invalid71");return;}
  EnsureCardRound(s);
  bool paid=body.Length==2&&body[0]==1;int card=body[^1];
  if(paid){if(!await ClaimPaidCardAsync(stream,s,card)){await SendAsync(stream,s,1,71,Packets.Fail(22),"card-paid-unavailable71");return;}}
  else if(!await ClaimFreeCardAsync(stream,s,"manual",card)){await SendAsync(stream,s,1,71,Packets.Fail(22),"card-unavailable71");return;}
  await SendCardOwnersAsync(stream,s);
 }
 private async Task<bool> ClaimPaidCardAsync(Stream stream,GameSession s,int card){
  if(s.PaidCardRevealed)return s.PaidCardIndex==card;
  if(!s.Authed||s.CardRound==null||s.CardRound.PaidOwners.ContainsKey(card))return false;
  int slot=CardMemberSlot(s);uint reward=s.CardRound.PaidRewards[slot];
  var before=CharStore.GetInventory(s.Selected);
  var row=_store.GrantDungeonLoot(s.Selected,$"paid-card:{s.DungeonEnteredAt.UtcTicks}",new List<(long,long)>{(reward,1)},goldCost:SettlementCardRound.PaidCost);
  if(row==null)return false;
  ApplyTicketRow(s,row);s.PaidCardIndex=card;s.PaidCardRevealed=true;s.CardRound.PaidOwners[card]=slot;
  await Pass21Fact(stream,s,BladePass2021.Fact.GoldCard);
  var item=CharStore.GetInventory(row).First(i=>i.ItemId==reward&&!before.Contains(i));
  await SendAsync(stream,s,0,14,Packets.UpdateItem14(item.Slot,item.ItemId,item.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"settle-paid-reward14");
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"settle-paid-cost14");
  _log.Write($"DIAG paid-card-claimed char={row.Id} card={card} item={reward} cost={SettlementCardRound.PaidCost}");return true;
 }
 private static int PickRandomFreeCard(SettlementCardRound round){
  var available=Enumerable.Range(0,4).Where(i=>!round.FreeOwners.ContainsKey(i)).ToArray();
  return available.Length==0?-1:available[Random.Shared.Next(available.Length)];
 }
 private async Task<bool> ClaimFreeCardAsync(Stream stream,GameSession s,string reason,int requested=-1,bool unopenedTimeout=false){
if(s.Hope!=null)return await ClaimHopeFlipAsync(stream,s,requested);
  if(s.FreeCardClaimed){
   // Dedicated rewards can be granted before card selection (Oculus/Wisdom).
   // Reveal them once without granting again or moving an already chosen card.
   if(s.FreeCardIndex>=0)return requested<0||requested==s.FreeCardIndex;
   EnsureCardRound(s);
   int reveal=requested<0?PickRandomFreeCard(s.CardRound):requested;
   if(reveal<0||reveal>3||s.CardRound.FreeOwners.ContainsKey(reveal))return false;
   var goldRow=_store.GrantDungeonLoot(s.Selected,$"card:{s.DungeonEnteredAt.UtcTicks}",new List<(long,long)>(),checked((int)s.CardRound.Gold[CardMemberSlot(s)]));
   if(goldRow==null)return false;ApplyTicketRow(s,goldRow);await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(goldRow)),"settle-card-gold14");
   s.FreeCardIndex=reveal;s.CardRound.FreeOwners[reveal]=CardMemberSlot(s);s.AutoCardDue=default;
   return true;
  }
  if(!s.Authed||s.Phase!="Dungeon"||!s.SettlementPublished||(!s.CardLayoutReady&&!unopenedTimeout)||s.Selected==null||s.Account!=s.Selected.AccountId||(s.CardEquipment==0&&s.ExileRewards.Length==0&&s.BlackCrowRewards.Length==0&&s.SiroccoRewards.Length==0&&s.OzmaRewards.Length==0&&s.PreyRewards.Length==0&&s.CosmoFiendRewards.Length==0))return false;
  EnsureCardRound(s);var used=s.CardRound!.FreeOwners.Keys.ToHashSet();
  int card=requested<0?PickRandomFreeCard(s.CardRound!):requested;
  if(card<0||card>3||used.Contains(card))return false;
  var grantList=s.ExileRewards.Length>0?s.ExileRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.BlackCrowRewards.Length>0?s.BlackCrowRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.SiroccoRewards.Length>0?s.SiroccoRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.OzmaRewards.Length>0?s.OzmaRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.PreyRewards.Length>0?s.PreyRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():s.CosmoFiendRewards.Length>0?s.CosmoFiendRewards.Select(r=>((long)r.Item,(long)r.Count)).ToList():new List<(long,long)>{(s.CardEquipment,1)};
  var before=CharStore.GetInventory(s.Selected);var row=_store.GrantDungeonLoot(s.Selected,s.RaidFinalKey ?? $"card:{s.DungeonEnteredAt.UtcTicks}",grantList,checked((int)s.CardRound.Gold[CardMemberSlot(s)]));
  if(row==null){s.AutoCardDue=DateTimeOffset.UtcNow.AddSeconds(5);_log.Write($"DIAG card-claim-deferred char={s.Selected.Id} reason=inventory-full");return false;}
  ApplyTicketRow(s,row);s.FreeCardIndex=card;s.FreeCardClaimed=true;s.AutoCardDue=default;s.CardRound!.FreeOwners[card]=CardMemberSlot(s);
  var afterInv=CharStore.GetInventory(row);
  foreach(var changed in afterInv.Where(i=>!before.Contains(i)))
   await SendAsync(stream,s,0,14,Packets.UpdateItem14(changed.Slot,changed.ItemId,changed.Count,CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"settle-free-reward14");
  await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"settle-card-gold14");
  _log.Write($"DIAG card-claimed char={row.Id} slot={CardMemberSlot(s)} card={card} items={grantList.Count} reason={reason} ids={string.Join(",",grantList.Select(x=>x.Item1))}");return true;
 }
 private async Task MaybeAutomaticCardAsync(Stream stream,GameSession s,DateTimeOffset now){
  // Idle socket ticks must use the same serialization as incoming card requests.
  bool owns=!_testCommandContext.Value;
  if(owns){await _testCommandGate.WaitAsync();_testCommandContext.Value=true;}
  try{
   await AutomaticCardsCoreAsync(stream,s,now);
   if(_specialDispatch.Value==null && s.SpecialRunKind==5 && s.Phase=="Dungeon" && s.FreeCardClaimed)
    await RefreshEvildomOptionsAsync(s,now);
  }
  finally{if(owns){_testCommandContext.Value=false;_testCommandGate.Release();}}
 }
 private async Task AutomaticCardsCoreAsync(Stream stream,GameSession s,DateTimeOffset now){
    if(s.Prey is {Flight:not null,Finished:false} prey && _specialDispatch.Value==null)
        await TickPreyFlightAsync(s,prey,now);
    if(s.CosmoFiend is {Field:not null,Finished:false} war && _specialDispatch.Value==null)
        await TickFiendFieldAsync(s,war,now);
    if(s.OzmaPersonal!=null)await TickOzmaPersonalAsync(s,now);
    if(s.Phase=="Town" && CurrentPlayer(s))await AttendanceProgressAsync(stream,s,false,idle:true);
    if(s.Phase=="Town" && CurrentPlayer(s) && Activities.Active(2615) &&
        (s.WeeklyView is not {} shown || shown.Day!=AdventureLedger.Day(now) || shown.Revision!=Activities.Read().Revision))
        await WeeklyProgressAsync(stream,s,WeeklyEvent.Login);
    if(s.ExpeditionView!=null)await ExpeditionClockAsync(stream,s);
    if(s.Land!=null)await LandClockAsync(stream,s);
  if(s.RaidDraw is {} draw && draw.Has(s) && !draw.Done)await AdvanceRaidDrawAsync(draw,now);
  var due=s.CardRound?.Deadline??s.AutoCardDue;
  if(due==default||now<due||s.Phase!="Dungeon"||!s.SettlementPublished||!s.CardLayoutReady)return;
  bool changed=false;var round=s.CardRound;
  foreach(var member in CardMembers(s)){
   if(member.CardRound!=round || member.FreeCardIndex>=0 || member.Phase!="Dungeon" || now<member.AutoCardDue)continue;
   // One C70 starts the shared deadline. If another client has received
   // its result but has not opened the panel, roll its free card at that
   // same deadline. Keep its actual layout flag false until C70 arrives.
   bool unopened=!member.CardLayoutReady && round!=null && s.SpecialRunKind==5 &&
    s.Evildom!=null && s.Evildom.Cleared.Contains(s.DungeonId) && member.Evildom==s.Evildom &&
    member.SpecialRunKind==5 && member.PartyId==s.PartyId && member.DungeonId==s.DungeonId &&
    member.SettlementPublished && CurrentPlayer(member);
   if(!unopened && (!member.CardLayoutReady || member.AutoCardDue==default))continue;
   if(member.Stream is {} live)changed|=await ClaimFreeCardAsync(live,member,"timeout",unopenedTimeout:unopened);
  }
  if(changed)await SendCardOwnersAsync(stream,s);
 }
 // fix-card-autoflip-exit: 离开结算界面（op42 回城，或 op16 进新图）时，没翻的免费牌不能丢。
 // 10 秒超时自动翻只在玩家一直停在结算界面时才生效；玩家一回城，Phase 变成 Town，
 // 超时自动翻的守卫（Phase=="Dungeon"）就再也不会触发，免费牌就丢了。
 // 所以在结算状态被清掉之前先补翻。只翻未翻的牌（FreeCardClaimed 的 ClaimFreeCardAsync
 // 自己会跳过），奖励走现有翻牌逻辑，翻完立刻把“谁翻了哪张”同步给全队（op71）。
 private async Task ClaimFreeCardOnExitAsync(Stream stream,GameSession s,string reason){
  if(s.FreeCardIndex>=0||!s.SettlementPublished||s.Phase!="Dungeon"||s.Selected==null||(s.CardEquipment==0&&s.ExileRewards.Length==0&&s.BlackCrowRewards.Length==0&&s.SiroccoRewards.Length==0&&s.OzmaRewards.Length==0&&s.PreyRewards.Length==0&&s.CosmoFiendRewards.Length==0))return;
  s.CardLayoutReady=true;
  if(await ClaimFreeCardAsync(stream,s,reason))await SendCardOwnersAsync(stream,s);
 }
}
