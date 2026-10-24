using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalAwakeningMaterialResourceRow(byte IndexKey,uint Item,uint RawValue,ImmutableArray<uint> Columns);
public sealed record LocalAwakeningMaterialResource(string Hash,ImmutableArray<LocalAwakeningMaterialResourceRow> Rows)
{
    public ImmutableArray<LocalAwakeningMaterialResourceRow> AllRows {get;init;}=[];
}

// User-authorized A21 algorithm port over this version's unchanged PVF.
// Each actor has a replayable local stream, not A21's entire random stream.
public sealed partial class LocalAwakeningMaterialDropCatalog : ILocalAwakeningMaterialDropCatalog
{
    private sealed record Snapshot(string Hash,ImmutableDictionary<uint,LocalItemTemplate> Templates,
        ImmutableHashSet<LocalDungeonDefinition> Definitions,LocalAwakeningMaterialResource World,
        LocalAwakeningIndependentResource Independent,FrozenOculus Oculus);
    private sealed record FrozenOculus(ImmutableArray<LocalOculusModeDefinition> Modes):ILocalOculusCatalog
    {public LocalOculusModeDefinition? Get(ushort mode)=>Modes.SingleOrDefault(value=>value.Mode==mode);}
    private readonly PvfResourceProvider? _provider;
    private readonly LocalPvfItemTemplates? _items;
    private readonly object _gate=new();
    private Snapshot? _snapshot;
    public static ImmutableArray<uint> PrepareIds {get;}=[3051,3052];
    public LocalAwakeningMaterialDropCatalog(PvfResourceProvider provider,LocalPvfItemTemplates items)
    {_provider=provider;_items=items;}
    private LocalAwakeningMaterialDropCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    private Snapshot Current=>_snapshot??throw new InvalidOperationException("Awakening material drops must be prepared before listening");
    public string Hash=>Current.Hash;
    /// <summary>Number of valid stackable templates admitted from worlddrop.etc.</summary>
    public int PreparedItemCount=>Current.Templates.Count;

    public void Prepare(IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus=null)
    {
        lock(_gate)
        {
            if(_snapshot is not null)return;
            if(_provider is null||_items is null)throw new InvalidOperationException("Synthetic material drops are already prepared");
            var resource=Parse(_provider.ReadText("etc/worlddrop.etc",1024*1024));
            var independent=ParseIndependent(_provider.ReadText("etc/independent_drop.etc",1024*1024));
            ValidatePinnedIndependent(independent);
            var ids=WorldItemIds(resource);
            _items.Prepare(ids);
            var templates=ids.Select(id=>_items.Get(id))
                .Where(template=>template is not null)
                .Select(template=>template!)
                .Where(LocalAwakeningMaterialDropRules.IsMaterialTemplate)
                .ToArray();
            _snapshot=Create(resource,independent,templates,definitions,oculus);
        }
    }
    public static LocalAwakeningMaterialDropCatalog Parse(string source,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions)=>Parse(source,"[independent drop]\n[/independent drop]",templates,definitions);
    public static LocalAwakeningMaterialDropCatalog Parse(string world,string independent,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus=null)
        =>new(Create(Parse(world),ParseIndependent(independent),templates,definitions,oculus));
    private static Snapshot Create(LocalAwakeningMaterialResource resource,LocalAwakeningIndependentResource independent,IEnumerable<LocalItemTemplate> templates,
        IEnumerable<LocalDungeonDefinition> definitions,IEnumerable<LocalOculusModeDefinition>? oculus)
    {
        var items=templates.ToImmutableDictionary(item=>item.TemplateId);
        if(PrepareIds.Any(id=>!items.TryGetValue(id,out var item)
                ||!LocalAwakeningMaterialDropRules.IsMaterialTemplate(item)
                ||!LocalAwakeningMaterialDropRules.IsSealReward(new(0,item))))
            throw new InvalidDataException("Awakening seal templates are not exact supported material cores");
        var inputs=definitions.Take(4097).ToArray();var sources=inputs.ToImmutableHashSet();
        if(sources.IsEmpty||inputs.Length>4096||sources.Any(d=>d.ResourceHash.Length!=64||!d.ResourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Awakening material dungeon sources are missing or exceed capacity");
        string text=LocalAwakeningMaterialDropRules.Policy+"\n"+resource.Hash+"\n"+independent.Hash+"\n"
            // Keep the historical hash identity limited to the two sealed
            // awakening templates. The complete world-drop source hash above
            // still fences PVF changes, while old seal receipts remain cold
            // readable after adding the other valid world-drop templates.
            +JsonSerializer.Serialize(PrepareIds.Select(id=>items[id]))+"\n"
            +JsonSerializer.Serialize(sources.Select(d=>new {d.Id,d.MazeIndex,d.ResourceHash}).Distinct().OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ThenBy(d=>d.ResourceHash));
        var modes=(oculus??[]).Take(4).OrderBy(mode=>mode.Mode).ToImmutableArray();
        if(modes.Length>3||modes.Select(mode=>mode.Mode).Distinct().Count()!=modes.Length
            ||modes.Any(mode=>mode.Mode is not (0 or 2 or 6)||!LocalOculusRewardRules.Supported(mode.Dungeon.Id)
                ||mode.SourceHash.Length!=64||!mode.SourceHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Awakening material Oculus sources are invalid");
        if(!modes.IsEmpty)text+="\nOculus\n"+JsonSerializer.Serialize(modes);
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),items,sources,resource,independent,new(modes));
    }
    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        var snapshot=Current;
        if(run.RunId==Guid.Empty||run.Definition is not {} definition
            ||!(snapshot.Definitions.Contains(definition)
                ||definition.Id==LocalWisdomRules.Dungeon&&snapshot.Definitions.Any(row=>row.MatchesPreparedVariant(definition))
                ||definition.ChallengeStages.Contains(definition.ChallengeStage)&&snapshot.Definitions.Contains(definition with {ChallengeStage=0})
                ||definition.Difficulty!=0&&definition.SelectableDifficulties.Contains(definition.Difficulty)
                &&snapshot.Definitions.Contains(definition with {Difficulty=0})))
            throw new InvalidDataException("Material drop source is not a frozen dungeon definition");
        return SampleRun(snapshot,run,actor,monster);
    }
    public ImmutableArray<LocalDungeonDropReward> RollOculus(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        var snapshot=Current;
        var mode=LocalOculusLayoutRules.Resolve(snapshot.Oculus,party)
            ??throw new InvalidDataException("Material drop has no prepared Oculus mode");
        // Validate the complete run-specific layout and retained-scene history,
        // not just a matching dungeon ID or caller-supplied resource hash.
        LocalOculusSceneRules.Validate(account,assets,party,mode,run);
        return SampleRun(snapshot,run,actor,monster);
    }
    private static ImmutableArray<LocalDungeonDropReward> SampleRun(Snapshot snapshot,LocalDungeonState run,
        ushort actor,LocalDungeonMonster monster)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {} definition)
            throw new InvalidDataException("Material drop requires a current dungeon run");
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Material drop actor does not match the current room");
        if(!LocalAwakeningMaterialDropRules.Eligible(run,monster))return [];
        Span<byte> source=stackalloc byte[60];
        BinaryPrimitives.WriteUInt32LittleEndian(source,run.Seed);run.RunId.TryWriteBytes(source[4..20]);
        BinaryPrimitives.WriteUInt16LittleEndian(source[20..],actor);
        BinaryPrimitives.WriteUInt32LittleEndian(source[22..],monster.Code);source[26]=monster.Level;source[27]=definition.Difficulty;
        Convert.FromHexString(snapshot.Hash).CopyTo(source[28..]);
        uint seed=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(source));
        return Sample(snapshot.World,snapshot.Independent,snapshot.Templates,monster.Code,monster.Level,definition.Difficulty,seed)
            .Select(id=>new LocalDungeonDropReward(0,snapshot.Templates[id])).ToImmutableArray();
    }

    private static ImmutableArray<uint> WorldItemIds(LocalAwakeningMaterialResource resource)
        =>resource.AllRows.SelectMany(row=>row.Columns.Skip(2).Where((_,index)=>(index&1)==0))
            .Where(id=>id>0).Distinct().Order().ToImmutableArray();

    internal static LocalAwakeningMaterialResource Parse(string source)
    {
        if(source.Length>1024*1024)throw new InvalidDataException("World-drop resource exceeds its bounded parser");
        var block=Regex.Match(source,@"\A\s*\[world drop\]\s*(.*?)\s*\[/world drop\]\s*\z",
            RegexOptions.Singleline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!block.Success)throw new InvalidDataException("World-drop resource requires one complete block");
        string[] tokens=block.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        const int width=224;
        if(tokens.Length!=200*(width+1))throw new InvalidDataException("World-drop row width or count changed");
        var rows=ImmutableArray.CreateBuilder<LocalAwakeningMaterialResourceRow>(170);
        var all=ImmutableArray.CreateBuilder<LocalAwakeningMaterialResourceRow>(200);
        for(int level=1;level<=200;level++)
        {
            int start=(level-1)*(width+1);
            if(tokens[start+width]!="-1")throw new InvalidDataException("World-drop row terminator changed");
            var columns=ImmutableArray.CreateBuilder<uint>(width);
            for(int column=0;column<width;column++)
            {
                if(!uint.TryParse(tokens[start+column],NumberStyles.None,CultureInfo.InvariantCulture,out uint value))
                    throw new InvalidDataException("World-drop row contains an invalid integer");
                columns.Add(value);
            }
            if(columns[0]!=level||columns[1]!=0||columns.Skip(width-6).Any(value=>value!=0))
                throw new InvalidDataException("World-drop key, parameter or reserved tail changed");
            var matches=new List<(uint Item,uint Value)>();
            for(int column=2;column<width;column+=2)
                if(columns[column] is 3051 or 3052)matches.Add((columns[column],columns[column+1]));
            uint expected=level<31?0U:level<=40?3051U:3052U;
            if(expected==0?matches.Count!=0:matches.Count!=1||matches[0]!=(expected,1000U))
                throw new InvalidDataException("Awakening seal world-drop entry changed");
            var row=new LocalAwakeningMaterialResourceRow((byte)level,expected,expected==0?0U:1000U,columns.MoveToImmutable());
            long total=0;for(int column=2;column<width;column+=2)
                if(row.Columns[column]>0)total+=row.Columns[column+1];
            if(total>int.MaxValue)throw new InvalidDataException("World-drop cumulative weight exceeds A21 integer range");
            all.Add(row);if(level>=31)rows.Add(row);
        }
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))),rows.MoveToImmutable()){AllRows=all.MoveToImmutable()};
    }
}
