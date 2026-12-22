using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer {
 private sealed record RaidInvite(GameSession From,GameSession To,AntonRaid Raid,bool Application,DateTime Expires);
 private readonly Dictionary<int,RaidInvite> _raidInvites=new();
 private GameSession[] RaidSessions(GameSession s)=>_online.Values.Where(p=>p.GamePort==s.GamePort&&p.Anton==s.Anton&&p.Selected!=null&&p.Stream!=null).OrderBy(p=>p.Selected.Id==s.Anton.CharacterId?0:1).ThenBy(p=>p.Selected.Id).ToArray();
 private GameSession[] RaidStartMembers(GameSession s)=>s.Anton!=null?RaidSessions(s):SpecialMembers(s);
 private byte[] ModernRaidEntryCosts(GameSession s){
  long ticket=IsSpecialChannel(s,115)?CosmoFiendWarRun.EntryCostItem:IsSpecialChannel(s,114)?PreyRun.EntryCostItem:IsSpecialChannel(s,113)?SiroccoDungeons.EntryCostItem:OzmaRun.EntryCostItem;
  var rows=RaidSessions(s);var b=new List<byte>();Wire.PutU32(b,(uint)rows.Length);
  foreach(var member in rows){Wire.PutU16(b,(ushort)member.Selected.Id);b.Add(s.Anton.State==AntonState.Recruiting?(byte)0:(byte)1);Wire.PutU16(b,(ushort)Math.Clamp(CharStore.RaidTicket(ticket)
       ? RaidAdmission.CountFor(member.Selected,RaidAdmission.KindOf(ticket),ActiveAdmission(member)?.Paid??0)
       : CharStore.GetInventory(member.Selected).Where(i=>i.ItemId==ticket).Sum(i=>i.Count),0,ushort.MaxValue));}
  return b.ToArray();
 }
 private byte[] RaidWaitingPacket(GameSession s){
  var rows=_online.Values.Where(p=>p.GamePort==s.GamePort&&CurrentPlayer(p)&&p.Phase=="Town"&&p.RaidWaiting&&p.Anton==null).OrderBy(p=>p.Selected.Id).ToArray();
  var b=new List<byte>();Wire.PutU16(b,(ushort)rows.Length);
  foreach(var p in rows){Wire.PutU16(b,(ushort)p.Selected.Id);b.Add(IsSpecialChannel(p,115)?(byte)2:IsSpecialChannel(p,114)?(byte)3:IsSpecialChannel(p,113)?(byte)6:(byte)7);b.Add((byte)p.Selected.Job);b.Add((byte)CharStore.GetGrowType(p.Selected));b.Add((byte)p.Selected.Level);}
  return b.ToArray();
 }
 private async Task LeaveRecruitingRaidAsync(GameSession s){
  await _partyGate.WaitAsync();try{
   var raid=s.Anton;if(raid==null)return;
   var affected=s.Selected.Id==raid.CharacterId?RaidSessions(s):new[]{s};
   foreach(var member in affected){
    member.Anton=null;member.RaidWaiting=false;member.AntonVisitToken=Guid.Empty;
    var old=member.PartyId;if(old!=0){var remaining=_parties.Leave(old,member.Account);member.PartyId=0;await SendToSessionAsync(member,0,9,NativePartyRemoval(member,old),"raid-left-squad9");foreach(var entry in remaining)if(_online.TryGetValue((int)entry.Item2,out var other))await SendToSessionAsync(other,0,9,NativePartyInfo(other),"raid-remaining-squad9");}
    await SendToSessionAsync(member,0,578,AntonPackets.ModifyRemove(raid.Id),"raid-removed578");
   }
   foreach(var key in _raidInvites.Where(x=>x.Value.Raid==raid).Select(x=>x.Key).ToArray())_raidInvites.Remove(key);
   foreach(var peer in _online.Values.Where(p=>p.GamePort==s.GamePort&&p.Stream!=null)){
    if(peer.Anton==raid)await AntonProjectAsync(peer.Stream,peer,create:true);
    await SendToSessionAsync(peer,0,577,AntonPackets.Directory(ChannelRaidsFor(s)),"raid-left-directory577");
   }
  }finally{_partyGate.Release();}
 }
 private int RaidCapacity(GameSession s)=>IsSpecialChannel(s,115)?8:IsSpecialChannel(s,113)?16:12;
 private async Task HandleRaidInviteAsync(GameSession from,byte[] body){
  await _partyGate.WaitAsync();try{
   if(body.Length!=13||body[2]!=10||!CurrentPlayer(from)||from.Phase!="Town"||!IsModernRaidChannel(from)||!_online.TryGetValue(BitConverter.ToUInt16(body,0),out var to)||!CurrentPlayer(to)||from==to||!SharesTown(from,to)||from.Account==to.Account)return;
   bool application=from.Anton==null&&to.Anton!=null;
   var raid=application?to.Anton:from.Anton;
   if(raid==null||raid.State!=AntonState.Recruiting)return;
   if(application){if(!_online.TryGetValue(raid.CharacterId,out to))return;}
   else if(from.Selected.Id!=raid.CharacterId||to.Anton!=null)return;
   if(RaidRoster(application?to:from).Length>=RaidCapacity(from))return;
   foreach(var key in _raidInvites.Where(x=>x.Value.Expires<=DateTime.UtcNow).Select(x=>x.Key).ToArray())_raidInvites.Remove(key);
   if(_raidInvites.TryGetValue(to.Selected.Id,out var pending)&&pending.From!=from)return;
   _raidInvites[to.Selected.Id]=new(from,to,raid,application,DateTime.UtcNow.AddSeconds(60));
   if(!to.KnownTownActors.ContainsKey(from.Selected.Id))await SendTownPeerInfoAsync(to,from);
   var p=new List<byte>();Wire.PutU16(p,(ushort)from.Selected.Id);p.Add(10);Wire.PutU32(p,0);Wire.PutU16(p,(ushort)CharStore.GetFatigue(from.Selected));Wire.PutU16(p,156);Wire.PutU16(p,(ushort)from.Selected.Level);Wire.PutU16(p,0);p.AddRange(new byte[3]);
   await SendToSessionAsync(to,0,7,p.ToArray(),"raid-invite7");
   _log.Write($"DIAG raid-invite from={from.Selected.Id} to={to.Selected.Id} raid={raid.Id} application={application}");
  }finally{_partyGate.Release();}
 }
 private async Task HandleRaidReplyAsync(Stream stream,GameSession to,byte[] body){
  await _partyGate.WaitAsync();try{
   if(body.Length!=7||body[2]!=10||!CurrentPlayer(to)||!_raidInvites.TryGetValue(to.Selected.Id,out var invitation))return;
   var from=invitation.From;uint choice=BitConverter.ToUInt32(body,3);
   if(invitation.Expires<=DateTime.UtcNow||!CurrentPlayer(from)||!SharesTown(from,to)||BitConverter.ToUInt16(body,0)!=from.Selected.Id)return;
   _raidInvites.Remove(to.Selected.Id);
   if(choice!=0){var denied=new List<byte>();Wire.PutU16(denied,(ushort)to.Selected.Id);denied.Add(10);Wire.PutU32(denied,choice);await SendToSessionAsync(from,0,8,denied.ToArray(),"raid-invite-declined8");return;}
   var leader=invitation.Application?to:from;var applicant=invitation.Application?from:to;var raid=invitation.Raid;
   if(leader.Anton!=raid||raid.CharacterId!=leader.Selected.Id||raid.State!=AntonState.Recruiting||applicant.Anton!=null||applicant.PartyId!=0||RaidRoster(leader).Length>=RaidCapacity(leader))return;
   // A raid owns independent four-player combat squads; never send >4 actors in N9.
   if(leader.PartyId==0)leader.PartyId=_parties.Join(0,leader.Account,(uint)leader.Selected.Id).PartyId;
   var squad=_online.Values.Where(p=>p.Anton==raid&&p.PartyId!=0).Select(p=>p.PartyId).Distinct().FirstOrDefault(id=>_parties.Members(id).Count<4);
   if(squad==0){var formed=_parties.Join(0,applicant.Account,(uint)applicant.Selected.Id);applicant.PartyId=formed.PartyId;}
   else applicant.PartyId=_parties.Join(squad,applicant.Account,(uint)applicant.Selected.Id).PartyId;
   applicant.Anton=raid;applicant.RaidWaiting=false;applicant.SpecialPartyMode=leader.SpecialPartyMode;
   var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)from.Selected.Id);ack.Add(10);await SendAsync(stream,to,1,11,ack.ToArray(),"raid-accepted11");
   await RefreshPartyEndpointsAsync(applicant,includeHosts:false);
   foreach(var m in SpecialMembers(applicant)) {await SendToSessionAsync(m,0,9,NativePartyInfo(m),"raid-squad9");await SendPartyHostAsync(m,_parties.Members(m.PartyId));}
   foreach(var member in _online.Values.Where(p=>p.Anton==raid))await AntonProjectAsync(member.Stream,member,create:true);
   _log.Write($"DIAG raid-joined char={applicant.Selected.Id} raid={raid.Id} squad={applicant.PartyId} members={RaidRoster(leader).Length}");
  }finally{_partyGate.Release();}
 }
}
