#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    public sealed record JudgmentRoom(int Dungeon, uint Map, int Template, int Instance, int Object, long Generation, byte Party);
    public JudgmentRoom? JudgmentBattle { get; private set; }
    public int JudgmentLastInstance { get; private set; }
    public bool IsJudgment => RaidId == 15 && Difficulty == PvfMichaelaJudgment.Mode && Phase.Judgment != null;

    private PvfMichaelaJudgment.Actor? PhysicalJudgmentActor()
    {
        if (!IsJudgment || phase.Cleared || phase.Failed || phase.Symbol("ui phase") != phase.Symbol("phase")) return null;
        var data = Phase.Judgment!;
        var target = phase.Symbol("phase") switch { 1 => data.Apostle, 2 => data.Truth, _ => null };
        if (target == null || !phase.WorldMonsters.TryGetValue(target.Location,out var name) || name != target.Type ||
            phase.Objects.GetValueOrDefault(target.Symbol) != "normal" || phase.Symbol(target.Type+" hp") < 0 ||
            phase.DungeonStates.GetValueOrDefault(target.Dungeon) != "open") return null;
        return target;
    }

    public bool CanSelectJudgment(long actor, int dungeon)
    {
        if (State != RunState.Fighting || !IsConnected(actor) || JudgmentBattle != null || activeDungeons.Count != 0 ||
            PhysicalJudgmentActor()?.Dungeon != dungeon || !members.TryGetValue(actor,out var m) || m.Expired || m.Withdrawn ||
            m.Party==0 || !parties.TryGetValue(m.Party,out var party) || party.Location!=1) return false;
        var group=ActiveMembers.Where(x=>x.Party==m.Party).OrderBy(x=>x.Seat).ToArray();
        return group.FirstOrDefault()?.Character==actor && group.All(x=>Clears(x.Character,phaseIndex)==(phase.Symbol("phase")==2 ? 1 : 0));
    }

    public bool EnterJudgment(long actor, QuestAdventureProfile profile, DateTimeOffset now, IReadOnlyCollection<long> roster)
    {
        if (!IsJudgment || !CanAct(actor,now) || !CanSelectJudgment(actor,checked((int)profile.Id)) ||
            profile.Difficulty!=PvfMichaelaJudgment.Slot || profile.Rooms.Length==0 || roster.Count==0) return false;
        var target=PhysicalJudgmentActor()!;
        byte party=members[actor].Party;
        var group=ActiveMembers.Where(m=>m.Party==party).OrderBy(m=>m.Seat).Select(m=>m.Character).ToArray();
        if (!group.SequenceEqual(roster) || group.Any(id=>!IsConnected(id) || deadMembers.Contains(id))) return false;
        var map=profile.Rooms[0].Map;
        if (map.MapId!=JudgmentMap(target) || target.Boss==null) return false;
        var boss=map.Records.Where(r=>BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(8))==target.Boss).ToArray();
        if (boss.Length!=1) return false;
        int instance=BinaryPrimitives.ReadUInt16LittleEndian(boss[0].AsSpan(6));
        long generation=phase.WorldGeneration(target.Location);
        if (generation<=0 || instance<=Math.Max(members.Keys.Max(),JudgmentLastInstance) ||
            !EnterOwnedDungeon(actor,target.Dungeon,now,group)) return false;
        JudgmentBattle=new(target.Dungeon,map.MapId,target.Boss.Value,instance,target.Index,generation,party);
        JudgmentLastInstance=instance;
        parties[party]=parties[party] with {Location=target.Location};
        return true;
    }

    private static uint JudgmentMap(PvfMichaelaJudgment.Actor target) => target.Index switch
    {
        601 => 100016918u, 701 => 100016943u, _ => throw new InvalidDataException("Virtual Judgment actor")
    };

    public bool OwnsJudgmentRoom(long actor, JudgmentRoom room)
    {
        return IsJudgment && State==RunState.Fighting && JudgmentBattle==room && IsConnected(actor) &&
            members[actor].Party==room.Party && activeDungeons.Contains(room.Dungeon) &&
            battleMembers.TryGetValue(room.Dungeon,out var team) && team.Contains(actor) &&
            PhysicalJudgmentActor() is {} current && current.Index==room.Object && current.Dungeon==room.Dungeon &&
            current.Boss==room.Template && JudgmentMap(current)==room.Map && phase.WorldGeneration(current.Location)==room.Generation;
    }

    // [SERVER_POLICY] The existing raid-object event is bound to the current server-issued scene instance.
    // For this isolated Judgment route the final integer identifies that instance, not a caller-supplied reward or phase.
    public bool DamageJudgment(long actor, JudgmentRoom room, DNF115CN.Protocol.Game.RaidObjectDamageCn115.Damage report, DateTimeOffset now)
    {
        if (!IsJudgment || report.NativePrefix!=0 || report.NativeTail!=room.Instance || report.Object!=room.Object ||
            report.Monster!=room.Template || report.Level!=145 || !CanAct(actor,now) || !OwnsJudgmentRoom(actor,room) ||
            deadMembers.Contains(actor) || PhysicalJudgmentActor() is not {} target || target.Index!=room.Object) return false;
        return phase.ReportJudgmentDamage(target,report.Total);
    }

    public bool DefeatJudgment(long actor, JudgmentRoom room, int instance, DateTimeOffset now)
    {
        if (!IsJudgment || !CanAct(actor,now) || !OwnsJudgmentRoom(actor,room) || deadMembers.Contains(actor) ||
            instance!=room.Instance || phase.JudgmentHp(room.Object)!=0) return false;
        var owners=battleMembers[room.Dungeon];
        bool final=room.Object==Phase.Judgment!.Truth.Index;
        if (owners.Any(id=>!IsConnected(id) || members[id].Party!=room.Party || !participants.Contains(id) || Clears(id,phaseIndex)!=(final ? 1 : 0)) ||
            !(final ? phase.DefeatJudgmentTruth() : phase.DefeatJudgmentApostle())) return false;
        if(final) parties[room.Party]=parties[room.Party] with {Location=1};
        foreach(long id in owners) clearCounts[id][phaseIndex]++;
        activeDungeons.Remove(room.Dungeon);battleMembers.Remove(room.Dungeon);JudgmentBattle=null;
        SynchronizePhase(now);
        return true;
    }

    public bool RetreatJudgment(long actor, JudgmentRoom room, DateTimeOffset now)
    {
        if (!IsJudgment || !CanAct(actor,now) || !OwnsJudgmentRoom(actor,room) || battleMembers[room.Dungeon][0]!=actor) return false;
        ReleaseJudgmentRoom();
        return true;
    }

    private void ReleaseJudgmentRoom()
    {
        if (JudgmentBattle is not {} room) return;
        phase.ReleaseJudgmentDamage();
        if (!phase.Cleared && !phase.Failed) phase.GiveUpDungeon(room.Dungeon);
        activeDungeons.Remove(room.Dungeon);
        battleMembers.Remove(room.Dungeon);
        parties[room.Party]=parties[room.Party] with {Location=1};
        JudgmentBattle=null;
    }

    private void RestoreJudgmentRoom(Checkpoint saved)
    {
        if (!IsJudgment)
        {
            if (saved.JudgmentBattle!=null || saved.JudgmentLastInstance!=0) throw new InvalidDataException("Wrong mode for Judgment battle");
            return;
        }
        bool defeated=saved.Phase.Judgment?.DefeatedAt>0;
        int clears=defeated ? 2 : saved.Phase.Judgment?.Preset is 0 or 20 ? 1 : 0;
        bool terminal=saved.State is RunState.PhaseResult or RunState.Succeeded or RunState.Result or RunState.Complete;
        if ((saved.JudgmentBattle==null && saved.Phase.Judgment?.Damage>0 && !defeated) ||
            (defeated && saved.JudgmentBattle!=null) || terminal!=saved.Phase.Cleared ||
            clearCounts.Values.Any(v=>v[phaseIndex]<0 || v[phaseIndex]>clears) ||
            (clears>0 && (!participants.Any(id=>Clears(id,phaseIndex)==clears) || saved.JudgmentLastInstance==0)) ||
            clearCounts.Any(c=>c.Value[phaseIndex]>0 && !participants.Contains(c.Key)))
            throw new InvalidDataException("Inconsistent Judgment clear count");
        JudgmentLastInstance=saved.JudgmentLastInstance;
        if (JudgmentLastInstance is <0 or >ushort.MaxValue || worldBattles.Count!=0 ||
            (JudgmentLastInstance!=0 && JudgmentLastInstance<=members.Keys.Max())) throw new InvalidDataException("Invalid Judgment serial");
        if (saved.JudgmentBattle is not {} room)
        {
            if (activeDungeons.Count!=0 || battleMembers.Count!=0) throw new InvalidDataException("Unbound Judgment battle");
            return;
        }
        JudgmentBattle=room;
        if (room.Party==0 || room.Instance<=0 || room.Instance!=JudgmentLastInstance || activeDungeons.Count!=1 || battleMembers.Count!=1 ||
            !battleMembers.TryGetValue(room.Dungeon,out var team) || team.Length<1 ||
            !ActiveMembers.Where(m=>m.Party==room.Party).OrderBy(m=>m.Seat).Select(m=>m.Character).SequenceEqual(team) ||
            !parties.TryGetValue(room.Party,out var party) || party.Location!=2 || team.Any(id=>!participants.Contains(id) || !OwnsJudgmentRoom(id,room)))
            throw new InvalidDataException("Invalid Judgment party, map or generation");
    }
}
