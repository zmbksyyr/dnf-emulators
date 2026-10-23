using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Server-side snapshot of <c>etc/independent_drop.etc</c>.
///
/// The 100-version probability policy used here is intentionally explicit:
/// inline/list records (flag 1) use a 1,000,000-point roll, external/direct
/// records (flag 2) use a 100,000,000-point roll, and a matching flag 5 record
/// replaces flag 1 records for the same monster and dungeon.  The PVF remains
/// the source of rows, quantities, conditions and list weights; these
/// denominators and the replacement rule are the user-authorized server policy
/// for this recovery build.
/// </summary>
public sealed class LocalIndependentDropCatalog
{
    public const uint InlineProbabilityDenominator=1_000_000;
    public const uint ExternalProbabilityDenominator=100_000_000;
    public const string Policy="PVFIndependentDrops/flag1-million;flag2-hundred-million;flag5-challenge-replaces-flag1/v1";

    private sealed record Candidate(uint Item,uint Weight);
    private sealed record Entry(uint Monster,uint DirectItem,
        ImmutableArray<uint> Probabilities,ImmutableArray<uint> Quantities,
        byte LevelMin,byte LevelMax,sbyte Difficulty,byte Flag,
        ImmutableArray<Candidate> Main,ImmutableHashSet<uint> DungeonConditions,
        ImmutableArray<Candidate> Replacement);
    private sealed record Resource(string Hash,int RecordCount,ImmutableArray<Entry> Entries);

    private readonly ImmutableDictionary<uint,ImmutableArray<Entry>> _entries;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    public string Hash {get;}
    public int RecordCount {get;}
    public int TemplateCount=>_templates.Count;
    public int SupportedRecordCount=>_entries.Values.Sum(rows=>rows.Length);
    /// <summary>
    /// Returns whether the frozen PVF snapshot contains at least one supported
    /// independent row for this monster.  Boss-specific equipment rows use the
    /// same source table; the caller uses this bit to avoid running a second
    /// compatibility pool for a row that is already represented here.
    /// </summary>
    public bool HasSupportedEntries(uint monster)=>_entries.ContainsKey(monster);

    private LocalIndependentDropCatalog(string hash,Resource resource,
        ImmutableDictionary<uint,ImmutableArray<Entry>> entries,
        ImmutableDictionary<uint,LocalItemTemplate> templates)
    {
        Hash=hash;RecordCount=resource.RecordCount;_entries=entries;_templates=templates;
    }

    public static LocalIndependentDropCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        string source=resources.ReadText("etc/independent_drop.etc",1024*1024);
        var resource=Read(source);
        var ids=resource.Entries.SelectMany(entry=>entry.Main.Concat(entry.Replacement).Select(row=>row.Item))
            .Concat(resource.Entries.Where(entry=>entry.Flag==2&&entry.Main.IsEmpty).Select(entry=>entry.DirectItem))
            .Where(id=>id>0).Distinct().Order().ToArray();
        items.Prepare(ids);
        var templates=ids.Where(id=>items.Get(id) is not null)
            .ToImmutableDictionary(id=>id,id=>items.Get(id)!);
        return Create(resource,templates,strict:false);
    }

    public static LocalIndependentDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates)
    {
        var resource=Read(source);
        var catalog=templates.ToImmutableDictionary(template=>template.TemplateId);
        var ids=resource.Entries.SelectMany(entry=>entry.Main.Concat(entry.Replacement).Select(row=>row.Item))
            .Concat(resource.Entries.Where(entry=>entry.Flag==2&&entry.Main.IsEmpty).Select(entry=>entry.DirectItem))
            .Where(id=>id>0).Distinct().ToHashSet();
        if(ids.Count!=catalog.Count||ids.Any(id=>!catalog.ContainsKey(id)))
            throw new InvalidDataException("Independent-drop templates do not cover the complete selected source");
        return Create(resource,catalog,strict:true);
    }

    private static LocalIndependentDropCatalog Create(Resource resource,
        ImmutableDictionary<uint,LocalItemTemplate> templates,bool strict)
    {
        if(templates.Any(pair=>!LocalItemRules.ValidTemplate(pair.Value)))
            throw new InvalidDataException("Independent-drop template is invalid");
        var supported=resource.Entries.Select(entry=>entry with
        {
            Main=entry.Main.Where(row=>templates.ContainsKey(row.Item)).ToImmutableArray(),
            Replacement=entry.Replacement.Where(row=>templates.ContainsKey(row.Item)).ToImmutableArray()
        }).Where(entry=>entry.Flag==2&&entry.Main.IsEmpty
            ?templates.ContainsKey(entry.DirectItem)
            :!entry.Main.IsEmpty||!entry.Replacement.IsEmpty).ToArray();
        if(strict && supported.Length!=resource.Entries.Length)
            throw new InvalidDataException("Independent-drop source contains unsupported item templates");
        var byMonster=supported.GroupBy(entry=>entry.Monster)
            .ToImmutableDictionary(group=>group.Key,group=>group.ToImmutableArray());
        string identity=Policy+"\n"+resource.Hash+"\n"
            +JsonSerializer.Serialize(supported.OrderBy(entry=>entry.Monster).ThenBy(entry=>entry.Flag))+"\n"
            +JsonSerializer.Serialize(templates.OrderBy(pair=>pair.Key));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),resource,
            byMonster,templates);
    }

    private static Resource Read(string source)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("Independent-drop resource exceeds its bounded parser");
        var matches=Regex.Matches(source,@"\G\s*(\[[^\]\r\n]+\]|-?\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=matches.Count==0?0:matches[^1].Index+matches[^1].Length;
        if(!string.IsNullOrWhiteSpace(source[consumed..]))throw new InvalidDataException("Independent-drop token is malformed");
        string[] tokens=matches.Select(match=>match.Groups[1].Value).ToArray();int cursor=0,records=0;
        string Peek()=>cursor<tokens.Length?tokens[cursor]:throw new InvalidDataException("Independent-drop resource is truncated");
        void Tag(string expected){if(Peek()!=expected)throw new InvalidDataException("Independent-drop tag mismatch: "+expected);cursor++;}
        int Number()
        {
            if(!int.TryParse(Peek(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int value))
                throw new InvalidDataException("Independent-drop integer is malformed");
            cursor++;return value;
        }
        int rowMonster=0,rowItem=0,rowFlag=0;
        ImmutableArray<Candidate> Pool(string close)
        {
            var rows=ImmutableArray.CreateBuilder<Candidate>();
            while(Peek()!=close)
            {
                int id=Number(),weight=Number();
                // PVF lists retain zero-weight placeholder candidates.  They
                // are not selectable and should be ignored while preserving
                // the remaining weighted candidates in the same list.
                if(id<=0||weight<=0)continue;
                if(rows.Count>=4096)
                    throw new InvalidDataException($"Independent-drop list is invalid (monster={rowMonster}, item={rowItem}, flag={rowFlag}, id={id}, weight={weight})");
                rows.Add(new((uint)id,(uint)weight));
            }
            Tag(close);if(rows.Count==0)throw new InvalidDataException("Independent-drop list is empty");
            return rows.ToImmutable();
        }
        Tag("[independent drop]");var rows=new List<Entry>();
        while(Peek()!="[/independent drop]")
        {
            if(++records>4096)throw new InvalidDataException("Independent-drop record capacity exceeded");
            int[] header=new int[17];for(int index=0;index<header.Length;index++)header[index]=Number();
            rowMonster=header[1];rowItem=header[2];rowFlag=header[16];
            byte flag=header[16] is 1 or 2 or 5?(byte)header[16]:(byte)0;
            if(header[0] is not (0 or 1)||header[1]<=0||header.Skip(3).Take(10).Any(value=>value<0)
                ||header[2]<0||header[13] is <0 or >255||header[14] is <0 or >255
                ||header[15] is <-1 or >4||header[16] is not (0 or 1 or 2 or 5))
                throw new InvalidDataException("Independent-drop header is unsupported");
            // The PVF keeps disabled/placeholder rows in the same section
            // with flag 0.  Their probability and quantity columns are
            // allowed to be zero because the row is never selectable; they
            // carry no list and must not prevent the native table from being
            // prepared.  Only the supported flag 1/2/5 rows below enter the
            // server-side snapshot.
            if(flag==0)continue;
            // A few legacy PVF rows use a scale larger than the recovered
            // flag denominator.  Keep parsing their complete payload so the
            // following records remain aligned, then omit those rows from
            // the supported snapshot instead of making the whole server
            // unable to start.  The native-compatible rows retain their PVF
            // probabilities and quantities unchanged.
            bool probabilitySupported=!header[3..8].Any(value=>value>(flag==2?ExternalProbabilityDenominator:InlineProbabilityDenominator));
            bool quantitySupported=!header[8..13].Any(value=>value<=0||value>ushort.MaxValue);
            var main=ImmutableArray<Candidate>.Empty;var replacement=ImmutableArray<Candidate>.Empty;
            if(header[16] is 1 or 5)
            {Tag("[list]");main=Pool("[/list]");}
            else if(header[16]==2 && Peek()=="[list]")
            {Tag("[list]");main=Pool("[/list]");}
            var conditions=ImmutableHashSet<uint>.Empty;
            if(header[16]==5)
            {
                Tag("[replace list]");Tag("[dungeon condition]");
                int count=Number();if(count is <1 or >256)throw new InvalidDataException("Independent-drop replacement condition count is invalid");
                var ids=ImmutableHashSet.CreateBuilder<uint>();
                for(int index=0;index<count;index++){int id=Number();if(id<=0)throw new InvalidDataException("Independent-drop replacement dungeon is invalid");ids.Add((uint)id);}
                if(Number()!=1||Number()!=2)throw new InvalidDataException("Independent-drop replacement condition mode changed");
                replacement=Pool("[/replace list]");conditions=ids.ToImmutable();
            }
            if(!probabilitySupported||!quantitySupported)continue;
            if(header[16] is 1 or 2 or 5)
            {
                if(header[16]==2&&main.IsEmpty&&header[2]==0)throw new InvalidDataException("Independent-drop external entry has no item or list");
                rows.Add(new((uint)header[1],(uint)header[2],header.Skip(3).Take(5).Select(value=>(uint)value).ToImmutableArray(),
                    header.Skip(8).Take(5).Select(value=>(uint)value).ToImmutableArray(),(byte)header[13],(byte)header[14],(sbyte)header[15],flag,
                    main,conditions,replacement));
            }
        }
        Tag("[/independent drop]");if(cursor!=tokens.Length)throw new InvalidDataException("Independent-drop trailing data");
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))),records,rows.ToImmutableArray());
    }

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(!_entries.TryGetValue(monster.Code,out var entries))return [];
        var definition=run.Definition??throw new InvalidDataException("Independent-drop roll requires a dungeon definition");
        var room=run.Room??definition.Start;int offset=actor-LocalDungeonNavigation.ActorBase(run);
        if(run.RunId==Guid.Empty||offset<0||offset>=room.Monsters.Length||room.Monsters[offset]!=monster)
            throw new InvalidDataException("Independent-drop actor does not match the current generated room");
        bool replacement=definition.Difficulty==4
            &&entries.Any(entry=>entry.Flag==5&&entry.DungeonConditions.Contains(definition.Id));
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
        var random=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var entry in entries)
        {
            if(entry.Flag==1&&replacement)continue;
            if(entry.Flag==5&&(!replacement||!entry.DungeonConditions.Contains(definition.Id)))continue;
            if(entry.LevelMin!=0&&(monster.Level<entry.LevelMin||entry.LevelMax!=0&&monster.Level>entry.LevelMax))continue;
            if(entry.Difficulty>=0&&entry.Difficulty!=definition.Difficulty)continue;
            uint probability=entry.Probabilities[difficulty],quantity=entry.Quantities[difficulty];
            if(probability==0||quantity==0)continue;
            uint denominator=entry.Flag==2?ExternalProbabilityDenominator:InlineProbabilityDenominator;
            if(random.Next(denominator)>=probability)continue;
            var pool=entry.Flag==5&&entry.Replacement.Length>0?entry.Replacement:entry.Main;
            if(pool.IsEmpty&&entry.DirectItem!=0)pool=[new(entry.DirectItem,1)];
            if(pool.IsEmpty)continue;
            ulong total=0;foreach(var candidate in pool)total=checked(total+candidate.Weight);
            ulong draw=random.Next(total);uint selected=0;
            foreach(var candidate in pool)
            {if(draw<candidate.Weight){selected=candidate.Item;break;}draw-=candidate.Weight;}
            if(selected==0||!_templates.TryGetValue(selected,out var template))continue;
            if(template.Kind==LocalItemKind.Stackable)
            {result.Add(new(0,template){StackCount=quantity});continue;}
            for(uint count=0;count<quantity;count++)
                result.Add(new(0,template,checked((uint)random.Next(999999998)+1),template.MaximumDurability));
        }
        return result.ToImmutable();
    }
}
