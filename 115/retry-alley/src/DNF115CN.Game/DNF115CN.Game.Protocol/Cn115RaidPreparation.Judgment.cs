#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private Func<int, QuestAdventureProfile>? judgmentScene;
    private readonly Dictionary<long,(string Run,int Dungeon,long Character)> judgmentMenus = new();
    public void AttachJudgment(Func<int, QuestAdventureProfile> scene) => judgmentScene = scene;

    private Cn115SpecEvents? judgmentEvents;
    private Func<long,long,CharacterRecord?>? judgmentOwner;
    public void AttachJudgmentEvents(Cn115SpecEvents events,Func<long,long,CharacterRecord?> find,Func<CharacterRecord,uint> fame)
    {
        judgmentEvents=events;judgmentOwner=find;events.JudgmentFame=fame;
        runs.JudgmentGrants = (run, cleared, now) =>
        {
            var grants = events.JudgmentGrants(run, cleared, find, now);
            if (PassActivities is not { } pass || cleared.Length == 0) return grants;
            var boost = pass.BoostUpJudgmentClearGrants(run.RaidId, run.Id, run.PhaseIndex, run.RulesHash, cleared, now);
            return boost.Length == 0 ? grants : grants.Concat(boost).ToArray();
        };
    }

    // [SERVER_POLICY] In the isolated heroes route 801 already consumed the authored result movie.
    // Publish the shared raid result and the committed inventory / DPL lists. Do not synthesize
    // a Michaela-specific native card overlay or interpret the packet as a client acknowledgement.
    private async Task PublishJudgmentResult(ModernRaidRun run,CancellationToken ct)
    {
        if (Awards==null || judgmentEvents==null || judgmentOwner==null || run.HasAuction)
            throw new InvalidDataException("Judgment settlement unavailable");
        string id=run.Id.ToString("N");
        var first=run.Members.First();var actor=new SpecialDungeonOwner(first.Account,first.Character);
        await RetryRooms(ct);
        if (run.State==ModernRaidRun.RunState.Succeeded)
        {
            if (!Awards.Complete(actor,id,Clock.GetUtcNow(),Random.Shared)) return;
            run=runs.Find(actor,id,Clock.GetUtcNow()) ?? throw new InvalidDataException("Missing committed Judgment result");
        }
        if (run.State!=ModernRaidRun.RunState.Result) return;
        var raid=raids.SynchronizeRun(run);
        var snapshot=run.Capture();
        long end=snapshot.Phase.Judgment!.CompletedAt;
        uint elapsed=checked((uint)((end-snapshot.PhaseStartedAt!.Value.ToUnixTimeMilliseconds())/1000));
        var report=projection.Result(true,checked((sbyte)run.PhaseIndex),elapsed);
        foreach(var member in raid.Members.Where(Current))
        {
            var c=member.Connection!;
            if (!run.Owns(member.Account,member.Character,c.ConnectionId)) continue;
            var key=(id,c.ConnectionId);
            if (!delivery.TryGetValue(key,out var progress)) delivery[key]=progress=new Delivery();
            if (progress.Cards) continue;
            try
            {
                if (!progress.Result.AsSpan().SequenceEqual(report))
                {
                    if (!await TrySend(c,0,588,report,ct)) continue;
                    progress.Result=report;
                }
                if (!progress.RewardInventory)
                {
                    await projection.RewardInventory(c,ct);
                    progress.RewardInventory=true;
                }
                var person=judgmentOwner(member.Account,member.Character) ?? throw new InvalidDataException("Missing Judgment owner");
                await judgmentEvents.SendJudgmentProgressAsync(c,person,ct);
                if (!await TrySend(c,0,574,RaidCommandCn115.EncodeState(0,-1),ct)) continue;
                progress.Cards=true;
            }
            catch(IOException ex) { log.Write(ProtocolLogLevel.Warn,"JUDGMENT","Result replay retained: "+ex.Message,c.ConnectionId); }
        }
        if (run.Members.Any(m=>run.Participants.Contains(m.Character) && !m.Expired &&
            (m.Connection<=0 || !delivery.TryGetValue((id,m.Connection),out var sent) || !sent.Cards))) return;
        if (runs.Execute(actor,id,"judgment-result-delivered",[1],Clock.GetUtcNow(),next=>
        {
            if (!next.IsJudgment || next.State!=ModernRaidRun.RunState.Result || !next.RuntimePhase.Cleared)
                throw new InvalidDataException("Unexpected Judgment result state");
            foreach (long id in next.Participants)
                if(!next.Members.Single(x=>x.Character==id).Expired) next.Acknowledge(id);
            if(!next.FinishResultDelivery()) throw new InvalidDataException("Judgment result not delivered");
            return new ModernRaidRunStore.Transition([1],Array.Empty<SpecialDungeonEconomy>());
        })==null) return;
        var finished=runs.Find(actor,id,Clock.GetUtcNow());
        if(finished?.Closed!=true) return;
        var recruitment=raids.ReturnToRecruitment(finished);
        active.Remove(id);
        if (recruitment!=null)
            foreach (var member in recruitment.Members.Where(Current))
                await TrySend(member.Connection!,0,578,RaidRosterCn115.EncodeFull(projection.Record(recruitment)),ct);
    }

    private ModernRaidRun OwnedJudgment(GameConnectionState c, string id)
    {
        var owner = new SpecialDungeonOwner(c.Session.AccountId!.Value,c.Session.SelectedCharacterId!.Value);
        var run = runs.Find(owner,id,Clock.GetUtcNow());
        if (run == null || !run.IsJudgment || run.Closed || !run.Owns(owner.Account,owner.Character,c.ConnectionId))
            throw new InvalidDataException("Missing Judgment ownership");
        return run;
    }

    // [SERVER_POLICY] In the isolated client harness Judgment uses the existing raid menu + selected-DGN flow.
    // A scene is installed only after the current owner, complete party, authored target and encounter commit agree.
    private async Task<bool> HandleJudgmentBattleAsync(GameConnectionState c, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (opcode is not (15 or 16 or 37 or 39 or 42 or 45 or 46 or 69 or 70 or 71 or 72 or 132 or 654 or 2062 or 2070 or 2188 or RaidObjectDamageCn115.ObjectDamage)) return false;
        var raid=raids.Find(c);
        if (raid?.RunId is not string id || raid.Options.Raid!=15 || PvfMichaelaJudgment.Select(raid.Options.NativeOptions)!=PvfMichaelaJudgment.Mode) return false;
        if (c.Session.SelectedCharacterId is not long actor || c.Session.AccountId is not long account || c.Cn115KeyMaterial is not {Length:334} keys ||
            frame.Length<13 || adventure==null || judgmentScene==null || OperationGate==null) return true;
        var owner=new SpecialDungeonOwner(account,actor);
        try
        {
            var run=OwnedJudgment(c,id);
            if (run.State!=ModernRaidRun.RunState.Fighting) return true;
            var body=Cn115PacketCipher.Transform(keys,opcode,frame.Span.Slice(13),encrypt:false);
            var sequence=BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            if (opcode==132 && c.QuestAdventure==null && judgmentMenus.Remove(c.ConnectionId))
            {
                await adventure.CancelLegacyRaidMenuAsync(c,ct);
                return true;
            }
            if (opcode==15)
            {
                judgmentMenus.Remove(c.ConnectionId);
                if (body.Length!=8 || body.AsSpan(4).IndexOfAnyExcept((byte)0)>=0 || c.QuestAdventure!=null) return true;
                int dungeon=BinaryPrimitives.ReadInt32LittleEndian(body);
                if (!run.CanSelectJudgment(actor,dungeon)) return true;
                var scene=judgmentScene(dungeon);
                foreach (var member in OwnedParty(raid,run,actor))
                {
                    if (member.Connection!.QuestAdventure!=null) throw new InvalidDataException("Occupied Judgment member");
                    adventure.ValidateLegacyRaidMember(member.Connection,scene);
                }
                judgmentMenus[c.ConnectionId]=(id,dungeon,actor);
                c.QuestDungeonMenu=true;
                return true;
            }
            if (opcode==16)
            {
                var key=$"judgment-entry:{process}:{c.ConnectionId}:{sequence}";
                if (runs.Receipt(owner,id,key,body)!=null) return true;
                if (Cn115DungeonEntry.Parse(body) is not { Quest:0, Mode:0, Difficulty:PvfMichaelaJudgment.Slot } request ||
                    request.Dungeon>int.MaxValue || !c.QuestDungeonMenu || c.QuestAdventure!=null ||
                    !judgmentMenus.Remove(c.ConnectionId,out var menu) || menu!=(id,(int)request.Dungeon,actor) || !run.CanSelectJudgment(actor,menu.Dungeon))
                    throw new InvalidDataException("No matching Judgment selection");
                var group=OwnedParty(raid,run,actor);
                var profile=judgmentScene(menu.Dungeon);
                foreach (var member in group)
                {
                    if (member.Connection!.QuestAdventure!=null) throw new InvalidDataException("Occupied Judgment party");
                    adventure.ValidateLegacyRaidMember(member.Connection,profile);
                }
                var battle=adventure.PrepareRaid(group,profile,id,group[0].Party,checked((int)Math.Max(run.Members.Max(m=>m.Character),run.JudgmentLastInstance)+1));
                var now=Clock.GetUtcNow();
                var committed=runs.Execute(owner,id,key,body,now,next=>
                {
                    if (!next.EnterJudgment(actor,battle.Profile,now,group.Select(m=>m.Character).ToArray())) throw new InvalidDataException("Judgment entry conflict");
                    return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
                });
                if (committed==null) throw new InvalidDataException("Judgment actor ownership changed");
                rooms[(id,battle.Party,menu.Dungeon)]=battle;
                Cn115QuestAdventure.BindRaid(battle,0,Array.Empty<byte>());
                foreach (var member in battle.Members) await adventure.EnterLegacyRaidAsync(member,ct);
                return true;
            }
            if (run.JudgmentBattle is not {} room || !run.OwnsJudgmentRoom(actor,room) || c.QuestAdventure is not {} state ||
                state.Raid is not {} activeRoom || activeRoom.RunId!=id || activeRoom.Party!=room.Party || state.Profile.Id!=room.Dungeon ||
                state.Profile.Difficulty!=PvfMichaelaJudgment.Slot || state.Room!=0 || state.CurrentRoom.Map.MapId!=room.Map ||
                !rooms.TryGetValue((id,room.Party,room.Dungeon),out var expected) || expected!=activeRoom ||
                !state.CurrentRoom.Map.Records.Any(r=>BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))==room.Instance && BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(8))==room.Template)) return true;
            var self=activeRoom.Members.SingleOrDefault(m=>m.Connection==c && m.Character==actor && m.State==state);
            if (self is not {EntrySent:true,RoomSent:true}) return true;
            if (opcode==37 && body.Length==16)
            {
                await adventure.LoadRaidAsync(self,ct,sendDeaths:false,spawnActors:false);
                return true;
            }
            if (!state.Loaded) return true;
            if (opcode==2188 && body.Length==0)
            {
                await TrySend(c,1,2188,Convert.FromHexString(state.Profile.LoadingAckHex),ct);
                return true;
            }
            if (opcode==RaidObjectDamageCn115.ObjectDamage)
            {
                var damage=RaidObjectDamageCn115.ParseDamage(body);
                bool ok=false;
                if (body.Length==32 && body.AsSpan(25).IndexOfAnyExcept((byte)0)<0)
                {
                    var now=Clock.GetUtcNow();
                    var key=$"judgment-damage:{room.Generation}:{room.Instance}:{process}:{c.ConnectionId}:{sequence}";
                    try
                    {
                        var result=runs.Execute(owner,id,key,body,now,next=>
                        {
                            if (!next.DamageJudgment(actor,room,damage,now)) throw new InvalidDataException("Unowned Judgment damage or crossed HP lock");
                            return new ModernRaidRunStore.Transition([1],Array.Empty<SpecialDungeonEconomy>());
                        });
                        ok=result!=null;
                    }
                    catch(InvalidDataException ex) {log.Write(ProtocolLogLevel.Warn,"JUDGMENT",ex.Message,c.ConnectionId);}
                }
                await TrySend(c,1,opcode,ok ? new byte[]{1} : Cn115DungeonEntry.Failure(),ct);
                return true;
            }
            if (opcode==39 && body.Length==88)
            {
                ushort instance=BinaryPrimitives.ReadUInt16LittleEndian(body);
                if (instance!=room.Instance || (room.Object==701 && (Awards==null || judgmentEvents==null || run.HasAuction)) || activeRoom.Members.Any(m=>!m.State.Loaded || !m.RoomSent || m.Connection.QuestAdventure!=m.State ||
                    !run.Owns(m.Account,m.Character,m.Connection.ConnectionId))) return true;
                var now=Clock.GetUtcNow();
                if (runs.Execute(owner,id,$"judgment-kill:{room.Object}:{room.Generation}:{room.Instance}",body,now,next=>
                {
                    if (!next.DefeatJudgment(actor,room,instance,now)) throw new InvalidDataException("Judgment death before owned HP zero");
                    return new ModernRaidRunStore.Transition([1],Array.Empty<SpecialDungeonEconomy>());
                })==null) return true;
                rooms.Remove((id,room.Party,room.Dungeon));
                foreach (var member in activeRoom.Members)
                {
                    member.State.Dead.Add(instance);member.State.Clear=true;
                    roomReturns[(id,member.Character)]=member;
                }
                foreach (var member in activeRoom.Members) await adventure.LegionDeathAsync(member.Connection,instance,ct);
                await RetryRooms(ct);
                return true;
            }
            if ((opcode==42 && body.Length==0) || (opcode==72 && body.Length==16 && body[0]==1 && body[1]==2 && body[2]==1 && body.AsSpan(3).IndexOfAnyExcept((byte)0)<0))
            {
                if (OwnedParty(raid,run,actor).Any(m=>m.Connection!.QuestAdventure?.Raid!=activeRoom)) return true;
                var now=Clock.GetUtcNow();
                if (runs.Execute(owner,id,$"judgment-retreat:{process}:{c.ConnectionId}:{opcode}:{sequence}",body.Length==0 ? [42,0] : body,now,next=>
                {
                    if (!next.RetreatJudgment(actor,room,now)) throw new InvalidDataException("Lost Judgment battle ownership");
                    return new ModernRaidRunStore.Transition([1],Array.Empty<SpecialDungeonEconomy>());
                })==null) return true;
                foreach (var member in activeRoom.Members)
                {
                    var k=(id,member.Character);
                    roomReturns[k]=member;
                    if (opcode==72) mistRetreatAcknowledgements[k]=null; else roomReturnAcknowledgements.Add(k);
                }
                rooms.Remove((id,room.Party,room.Dungeon));
                await RetryRooms(ct);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException or ArgumentException)
        {
            log.Write(ProtocolLogLevel.Warn,"JUDGMENT",ex.Message,c.ConnectionId);
            if (opcode==16 && c.QuestAdventure==null)
            {
                judgmentMenus.Remove(c.ConnectionId);
                c.QuestDungeonMenu=false;
                await TrySend(c,1,16,Cn115DungeonEntry.Failure(),ct);
            }
        }
        return true;
    }

    private void ReconcileJudgmentRooms(ModernRaidRun run)
    {
        string id=run.Id.ToString("N");
        foreach (var pair in rooms.Where(x=>x.Key.Run==id).ToArray())
        {
            if (run.JudgmentBattle is {} current && current.Party==pair.Key.Party && current.Dungeon==pair.Key.Dungeon &&
                pair.Value.Members.All(m=>run.Owns(m.Account,m.Character,m.Connection.ConnectionId))) continue;
            foreach (var m in pair.Value.Members.Where(m=>m.Connection.QuestAdventure==m.State && !m.Connection.Disconnected.IsCancellationRequested))
                roomReturns[(id,m.Character)]=m;
            rooms.Remove(pair.Key);
        }
        foreach (var pair in judgmentMenus.Where(x=>x.Value.Run==id).ToArray())
            if (run.State!=ModernRaidRun.RunState.Fighting || !run.ActiveMembers.Any(m=>m.Character==pair.Value.Character && m.Connection==pair.Key)) judgmentMenus.Remove(pair.Key);
    }
}
