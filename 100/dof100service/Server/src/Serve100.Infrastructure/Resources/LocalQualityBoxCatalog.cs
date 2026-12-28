using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed class LocalQualityBoxCatalog:ILocalQualityBoxCatalog
{
    private readonly CommerceResourceTexts _resources;
    private ImmutableDictionary<uint,LocalItemTemplate> _sources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private sealed record TargetEntry(LocalItemTemplate Template,LocalQualityBoxTargetFacts Facts);
    private sealed record TargetDirectory(LocalPvfItemTemplates Items,LocalOculusBossEquipmentCatalog? Mythology,
        IReadOnlyDictionary<long,string> Equipment)
    {
        public ConcurrentDictionary<uint,TargetEntry> Entries {get;}=new();
    }
    private volatile TargetDirectory? _targets;
    private LocalItemTemplate? _mythologySource;
    public LocalQualityBoxCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalQualityBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    private readonly ConcurrentDictionary<uint,LocalQualityBoxScope?> _scopes=new();
    public LocalItemTemplate? Source(uint id)
    {
        if(_sources.TryGetValue(id,out var known))return known;
        if(_targets is not {} targets||Scope(id) is null)return null;
        targets.Items.PrepareGm(id);
        return targets.Items.GetGm(id);
    }
    public LocalQualityBoxScope? Scope(uint id)=>_sources.ContainsKey(id)?null:_scopes.GetOrAdd(id,key=>
        _resources.TryResolve("stackable",key) is {} path?ParseScope(_resources.Text(path)):null);
    /// <summary>从 PVF 字段识别调整箱；不是调整箱返回 null。</summary>
    public static LocalQualityBoxScope? ParseScope(string text)
    {
        if(!text.Contains("kaleido",StringComparison.Ordinal))return null;
        var script=new GiftResourceScript(text);
        string action=script.Section("action type");
        bool gold=script.Section("stackable type").StartsWith("`[gold kaleido]`",StringComparison.Ordinal)
            ||action.StartsWith("`[fixed probability kaleido]`",StringComparison.Ordinal)||action.StartsWith("`[gold kaleido box]`",StringComparison.Ordinal);
        if(!gold&&!action.StartsWith("`[kaleido]`",StringComparison.Ordinal))return null;
        var slots=ImmutableHashSet.CreateBuilder<ushort>();
        foreach(string label in script.Section("usable equip type").Split('`',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            slots.Add(label switch {"[weapon]"=>12,"[title]" or "[title name]"=>13,"[coat]"=>14,"[shoulder]"=>15,"[pants]"=>16,"[shoes]"=>17,"[waist]"=>18,
                "[amulet]"=>19,"[wrist]"=>20,"[ring]"=>21,"[support]"=>22,"[magic stone]"=>23,"[earring]"=>25,
                _=>throw new InvalidDataException("Unknown quality box equipment type: "+label)});
        byte[] Bytes(string value)=>value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
            .Select(word=>byte.Parse(word,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        byte minimum=1,maximum=byte.MaxValue;
        if(Bytes(script.Section("check usable itemlevel")) is [var low,var high]){minimum=low;maximum=high;}
        else if(action.StartsWith("`[gold kaleido box]`",StringComparison.Ordinal)&&Bytes(action["`[gold kaleido box]`".Length..]) is [var top])maximum=top;
        return new(slots.ToImmutable(),minimum,maximum,Bytes(script.Section("unused rarity")).ToImmutableHashSet(),gold);
    }
    public LocalItemTemplate? Target(uint id)=>ResolveTarget(_targets,id)?.Template;
    public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>ResolveTarget(_targets,id)?.Facts;
    private TargetEntry? ResolveTarget(TargetDirectory? directory,uint id)
    {
        if(directory is null)return null;
        if(directory.Entries.TryGetValue(id,out var ready))return ready;
        // GM and mail can register equipment after startup. Avoid caching a miss or
        // preparing arbitrary items from a client-supplied template number.
        var template=directory.Items.Get(id);
        if(template is null||template.Kind==LocalItemKind.Stackable||template.WornSlot is <12 or >25
            ||template.Kind!=LocalItemKind.Weapon&&!template.WornSlotIsNative
            ||!directory.Equipment.TryGetValue(id,out string? path))return null;
        template=directory.Mythology?.WithMythology(template)??template;
        var facts=_resources.Cached("quality-box-target",path,()=>ParseTargetFacts(_resources.Text(path),_resources.Hash(path)));
        if(facts.ResourceHash!=template.ResourceHash)throw new InvalidDataException("Quality target resource identity changed");
        // Publish the frozen EQU template and its qualifiers together.
        return directory.Entries.GetOrAdd(id,new TargetEntry(template,facts));
    }
    public LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)
        =>_targets?.Mythology?.RerollMythology(template,state,slot,seed);
    public LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)
        =>_targets?.Mythology?.RerollAllMythology(template,state,seed);
    public static readonly ImmutableArray<uint> SourceIds=[15,897,10150860,10150861,10150862,10150863,10150903,10302434,490000155,2683895,490013009,490013699];
    // 490017880 is the only PVF stackable declaring `[action type] [mythology kaleido]`.
    public const uint MythologySourceId=490017880;
    public LocalItemTemplate? MythologySource(uint id)=>id==MythologySourceId?_mythologySource:null;
    public IEnumerable<LocalItemTemplate> Templates=>_mythologySource is null?_sources.Values:_sources.Values.Append(_mythologySource);
    public int Prepare(IEnumerable<uint> roots,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology=null)
    {
        var previous=_targets;
        var sources=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in SourceIds)
        {string path=_resources.Resolve("stackable",id);sources[id]=ParseSource(id,_resources.Text(path),_resources.Hash(path));}
        _sources=sources.ToImmutable();
        string mythologyPath=_resources.Resolve("stackable",MythologySourceId);
        _mythologySource=ParseMythologySource(_resources.Text(mythologyPath),_resources.Hash(mythologyPath));
        var targets=new TargetDirectory(items,mythology??previous?.Mythology,_resources.OptionalIndex("equipment"));
        foreach(uint id in roots.Concat(previous?.Entries.Keys??[]).Distinct())
        {
            // 一件装备的资源不完整时只有它不能调整，不能让所有调整箱一起停用。
            try{ResolveTarget(targets,id);}
            catch(InvalidDataException){ }
        }
        _targets=targets;
        return targets.Entries.Count;
    }
    public static LocalQualityBoxTargetFacts ParseTargetFacts(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        // 没写 [rarity] 的装备是普通品级。
        string grade=script.Section("rarity");byte rarity=0;
        if(hash.Length!=64||hash.Any(c=>!Uri.IsHexDigit(c))||grade.Length!=0&&!byte.TryParse(grade,out rarity)||rarity>8)
            throw new InvalidDataException("Quality target rarity or resource identity is incomplete");
        string count=script.Section("custom ability count"),type=script.Section("custom ability type");
        // Native +18B2 is the byte count; +18B4 is the enum, not a creation/drop rate.
        byte customCount=0;
        if(count.Length!=0&&!byte.TryParse(count,out customCount))throw new InvalidDataException("Quality target custom ability count is invalid");
        byte customType=type switch {""=>0,"`warriors dungeon`"=>1,"`epic production`"=>2,"`new warriors dungeon`"=>3,_=>byte.MaxValue};
        return new(hash,rarity,customCount,customType);
    }
    // 需要的品级、部位和等级在使用时核对；这里只取得道具本身，改过的 PVF 同样可用。
    public static LocalItemTemplate ParseMythologySource(string text,string hash)=>ParseSource(MythologySourceId,text,hash);
    public static LocalItemTemplate ParseSource(uint id,string text,string hash)
        =>LocalPvfItemTemplates.ParseGm(id,false,text.Replace("`[gold kaleido]` 0","`[etc]` 0",StringComparison.Ordinal),hash)
            ??throw new InvalidDataException("Quality box source template is unavailable");
}
public sealed partial class LocalCommerceCatalog
{
    private LocalQualityBoxCatalog? _qualityBoxes;
    public LocalQualityBoxCatalog QualityBoxes=>_qualityBoxes??=new(_resources);
    public int PrepareQualityBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology=null)
    {int count=QualityBoxes.Prepare(roots,items,mythology);items.RegisterGiftTemplates(QualityBoxes.Templates);return count;}
}
