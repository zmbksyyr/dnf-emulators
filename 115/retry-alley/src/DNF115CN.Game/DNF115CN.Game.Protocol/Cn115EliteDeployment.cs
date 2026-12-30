#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

/// <summary>Only the regular account squad catalog. Rescue NPCs, robots, event and trinity APCs are unrelated.</summary>
public sealed class Cn115EliteDeployment
{
    public sealed record Fighter(int Slot,long Character,byte Job,byte Growth,byte Awakening,byte Level);
    public sealed record Lineup(int Group,long Account,long Leader,string Day,Fighter[] Fighters);
    public sealed record Target(int Slot, ushort Actor, uint Monster);
    public sealed record Order(int Group,long Leader,long Companion,int Dungeon,int Room,int Layer,uint Map,int EnemySlot,uint Monster);
    private readonly HashSet<int> eligible;
    private readonly Cn115EliteCompanionStore roster;
    private readonly ICharacterStore characters;
    private readonly SqliteSpecialDungeonStore dungeons;
    private readonly Cn115Fatigue calendar;
    private const int Group=2;
    private const string TeamKey="elite:formation:2";
    private static readonly byte[] TeamIdentity=Encoding.UTF8.GetBytes(TeamKey);

    public Cn115EliteDeployment(SqliteConnectionFactory database,ICharacterStore characters,Cn115Fatigue calendar,PvfGameContent content)
    {
        eligible=ReadCatalog(content).ToHashSet();
        roster=new(database);dungeons=new(database);this.characters=characters;this.calendar=calendar;
    }

    public static int[] ReadCatalog(PvfGameContent content)
    {
        var fields=content.Source.Read("etc/mycharactersapc/mycharacters_apc_contents.etc").ToArray();
        var keys=Enumerable.Range(0,fields.Length).Where(i=>fields[i].Text=="[contents key]").ToArray();
        if(keys.Length!=1 || keys[0]+1>=fields.Length || !fields[keys[0]+1].IsInteger || fields[keys[0]+1].Bits!=Group)
            throw new InvalidDataException("Expected one regular elite group");
        int start=Array.FindIndex(fields,keys[0]+2,t=>t.Text=="[dungeons]");
        int end=Array.FindIndex(fields,keys[0]+2,t=>t.Text=="[/dungeons]");
        int stop=Array.FindIndex(fields,keys[0]+2,t=>t.Text=="[/contents]");
        if(start<0 || end<=start+1 || end>=stop)throw new InvalidDataException("Incomplete regular elite contents");
        var result=new SortedSet<int>();
        for(int i=start+1;i<end;i++)
            if(!fields[i].IsInteger || fields[i].Bits<=0 || !result.Add(checked((int)fields[i].Bits)))
                throw new InvalidDataException("Invalid regular elite dungeon");
        return result.ToArray();
    }

    public bool Supports(int dungeon)=>eligible.Contains(dungeon);

    // Formation is editable for low-level characters. Deployment, unlike editing, requires their actual eligibility.
    internal static Fighter[] Select(SpecialDungeonOwner owner,IEnumerable<EliteCompanionCn115> assigned,
        Func<long,CharacterRecord?> find,Func<long,bool> busy)
    {
        if(owner.Account<=0 || owner.Character<=0)throw new ArgumentOutOfRangeException(nameof(owner));
        var result=new List<Fighter>(3);var professions=new HashSet<(byte,byte)>();
        foreach(var row in assigned.OrderBy(x=>x.Slot))
        {
            if(row.Character!=owner.Character || row.Slot is <0 or >2 || row.Companion<=0 || row.Companion==owner.Character ||
                result.Any(x=>x.Slot==row.Slot || x.Character==row.Companion))continue;
            var member=find(row.Companion);
            if(member is not { Level:>=100, Awakening:>=2, Growth:>0 } || member.Id!=row.Companion ||
                member.AccountId!=owner.Account || busy(member.Id) || !professions.Add((member.Job,member.Growth)))continue;
            result.Add(new(row.Slot,member.Id,member.Job,member.Growth,member.Awakening,member.Level));
        }
        return result.ToArray();
    }

    // [SERVER_POLICY] The only authored group is key 2. Freeze that roster per paid run, never as extra paying members.
    public Lineup? Bind(SpecialDungeonOwner owner,string id,int dungeon,DateTimeOffset now,
        Func<string,byte[],byte[],SpecialDungeonCommitResult?> commit)
    {
        if(!Supports(dungeon))return null;
        var proof=dungeons.FindReceipt(owner.Account,owner.Character,id,TeamKey,TeamIdentity);
        if(proof==null)
        {
            var chosen=Select(owner,roster.Roster(owner.Character),c=>characters.Find(owner.Account,c),
                c=>dungeons.Find(owner.Account,c)!=null);
            var plan=new Lineup(Group,owner.Account,owner.Character,calendar.Day(now),chosen);
            proof=commit(TeamKey,TeamIdentity,JsonSerializer.SerializeToUtf8Bytes(plan));
            if(proof==null)return null;
        }
        return Validate(proof,owner.Account,owner.Character);
    }

    private static Lineup Validate(SpecialDungeonCommitResult proof,long account,long leader)
    {
        var frozen=JsonSerializer.Deserialize<Lineup>(proof.Response);
        if(frozen==null || frozen.Group!=Group || frozen.Account!=account || frozen.Leader!=leader ||
            frozen.Fighters is not {Length:<=3} || frozen.Fighters.Any(x=>x.Character==leader || x.Character<=0 || x.Slot is <0 or >2) ||
            frozen.Fighters.Any(x=>x.Level<100 || x.Awakening<2 || x.Growth==0) ||
            frozen.Fighters.DistinctBy(x=>x.Slot).Count()!=frozen.Fighters.Length ||
            frozen.Fighters.DistinctBy(x=>x.Character).Count()!=frozen.Fighters.Length || frozen.Fighters.DistinctBy(x=>(x.Job,x.Growth)).Count()!=frozen.Fighters.Length)
            throw new InvalidDataException("Invalid frozen elite deployment");
        return frozen;
    }

    // Membership in a catalog is not evidence of deployment. Inspect the active paid fight and its own frozen receipt.
    public static Lineup? Active(SqliteSpecialDungeonStore store,long account,long leader,int dungeon)
    {
        var saved=store.Find(account,leader);
        if(saved is not { Closed:false, Owners.Length:1 } || saved.Owners[0]!=new SpecialDungeonOwner(account,leader))return null;
        if(saved.Content.StartsWith("legacy-raid:",StringComparison.Ordinal))
        {
            var fight=JsonSerializer.Deserialize<LegacyRaidRunStore.Envelope>(saved.Payload)?.State;
            if(fight is not { Paid:true, Mode:RaidRules.Mode.Squad, State:RaidRun.Status.Fighting, Members.Length:1 } ||
                fight.Leader!=leader || !fight.Battles.ContainsValue(dungeon))return null;
        }
        else if(saved.Content==BlackPurgatoryRunStore.Content && dungeon==100000527)
        {
            var fight=JsonSerializer.Deserialize<BlackPurgatoryRunStore.Envelope>(saved.Payload)?.State;
            if(fight is not { Mode:5, State:BlackPurgatoryRun.RunState.Fighting, Members.Length:1 } || fight.Leader!=leader)return null;
        }
        else return null;
        var proof=store.FindReceipt(account,leader,saved.RunId,TeamKey,TeamIdentity);
        if(proof==null)return null;
        var team=Validate(proof,account,leader);
        return team.Fighters.Length>0 ? team : null;
    }

    // [SERVER_POLICY] A support action can defeat one ordinary target per eligible companion and room.
    // Never choose the last enemy, a boss, an interactive object, a clear signal, or an actor already down.
    internal static Target[] Targets(byte[][] records,IReadOnlySet<ushort> ignore,IReadOnlySet<ushort> signals,
        IReadOnlySet<ushort> defeated,int count)
    {
        if(count is <1 or >3)return [];
        var candidates=new List<Target>();int alive=0;var actors=new HashSet<ushort>();
        for(int i=0;i<records.Length;i++)
        {
            var row=records[i];if(row.Length<14)throw new InvalidDataException("Missing elite target fields");
            ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
            if(actor==0 || ignore.Contains(actor) || signals.Contains(actor) || defeated.Contains(actor))continue;
            if(!actors.Add(actor))throw new InvalidDataException("Duplicate elite actor");
            alive++;uint monster=BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
            if(row[13]==0 && monster!=0)candidates.Add(new(i,actor,monster));
        }
        return candidates.Take(Math.Min(Math.Max(0,alive-1),count)).ToArray();
    }

    // The actor id is local to a projection. Freeze the authored enemy slot and monster, not that temporary id.
    // Orders are intentions, not proof of a kill. Only the existing raid/Black Purgatory transition can grant the result.
    public (Order Action,ushort Actor)[] Plan(SpecialDungeonOwner owner,string id,QuestAdventureState state,
        DateTimeOffset now, Func<string,byte[],byte[],SpecialDungeonCommitResult?> commit)
    {
        int dungeon=checked((int)state.Profile.Id);
        if(!state.Loaded || state.Life is {Dead:true} || !Supports(dungeon))return [];
        var team=Bind(owner,id,dungeon,now,commit);
        if(team is not {Fighters.Length:>0})return [];
        var current=state.CurrentRoom;var room=state.Room;var layer=state.Layer;uint map=current.Map.MapId;
        string key=FormattableString.Invariant($"elite:order:{dungeon}:{room}:{layer}:{map}");
        byte[] identity=Encoding.UTF8.GetBytes(key);
        var saved=dungeons.FindReceipt(owner.Account,owner.Character,id,key,identity);
        if(saved==null)
        {
            var hits=Targets(current.Map.Records,current.NonBlockingEntities.ToHashSet(),current.ClearSignalEntities.ToHashSet(),state.Dead,team.Fighters.Length);
            if(hits.Length==0)return [];
            var orders=hits.Select((hit,i)=>new Order(Group,owner.Character,team.Fighters[i].Character,dungeon,room,layer,map,hit.Slot,hit.Monster)).ToArray();
            saved=commit(key,identity,JsonSerializer.SerializeToUtf8Bytes(orders));
            if(saved==null)return [];
        }
        var pending=JsonSerializer.Deserialize<Order[]>(saved.Response);
        if(pending is not {Length:>0 and <=3} || pending.Length>team.Fighters.Length ||
            pending.DistinctBy(x=>x.EnemySlot).Count()!=pending.Length || pending.DistinctBy(x=>x.Companion).Count()!=pending.Length)
            throw new InvalidDataException("Invalid elite action record");
        var actors=new List<(Order,ushort)>();
        foreach(var action in pending)
        {
            if(action.Group!=Group || action.Leader!=owner.Character || action.Dungeon!=dungeon || action.Map!=map ||
                action.Room!=room || action.Layer!=layer || action.EnemySlot<0 || action.EnemySlot>=current.Map.Records.Length ||
                !team.Fighters.Any(x=>x.Character==action.Companion))throw new InvalidDataException("Mismatched elite deployment");
            var row=current.Map.Records[action.EnemySlot];
            if(row.Length<14 || row[13]!=0 || BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8))!=action.Monster)
                throw new InvalidDataException("Elite target has changed");
            ushort actor=BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
            if(actor==0 || current.NonBlockingEntities.Contains(actor) || current.ClearSignalEntities.Contains(actor) || state.Dead.Contains(actor))continue;
            actors.Add((action,actor));
        }
        return actors.ToArray();
    }

    // Internal result under the actual kill key, committed with the existing checkpoint and drops.
    public static byte[] Result(Order? support)=>support==null ? [1] : JsonSerializer.SerializeToUtf8Bytes(support);
}
