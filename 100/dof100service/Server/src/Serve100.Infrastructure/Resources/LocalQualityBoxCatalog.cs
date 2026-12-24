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
    // The second PVF set has different entry bytes. A match is valid only for its
    // own item and still requires the complete source declaration below.
    private static bool MatchesAlternateSource(uint id,string hash)=>id switch
    {
        15=>hash=="29D07D38D2D330F0CE34F163EF9825FA7F9D23430D75E124399F35F26865D818",
        897=>hash=="FD324E304218A6057DBD0B17C7761359E38D91CBAD8C724957E2B6D10EE228BF",
        10150860=>hash=="744481EC989EDCFC9267D19AE2A873B6532D28B2F9D7054F5F63EB584D18372F",
        10150861=>hash=="A840B1B8715848E2E137A3DBD9882C88CA5F34FEEA51206A4353DCBA9185905E",
        10150862=>hash=="C6FBE1EF3FAAE3A7F86B65982323108D208B6C7BE90107A943444F4E954A1DC6",
        10150863=>hash=="61B69F49CD3DCB154502ABE3CDE77C8AD64BEB7E88FF5B6C24353E4DE656CA72",
        10150903=>hash=="7FC449106E9BAC88E68E491F2CD8155B66D052016F84648381997C08F6978775",
        10302434=>hash=="62F07D13088F4242CFAE8BC2570B263CE76018D6D439C09E8FED399D6F1C841B",
        490000155=>hash=="3CA78490F9019FAAF93D9E4E2CB3F78C0E1C9FE1DE4D1A3FD86F83CFCAB21743",
        2683895=>hash=="B25ECCCC82B2E75D1489EC83FF16D342D9506D24A8FE48DB3CFCF856D430F7E7",
        490013009=>hash=="54303A5079EED0FC1EB3A5DB9A1DA68B5BAB60B8E1C9ECFDC8C4FC1235467F03",
        490013699=>hash=="CA593B1FF2DAFD9BA46E4A2D8483560601BF85C8BB6315025C9BE6595D18F024",
        MythologySourceId=>hash=="DAAE831C6DD1C2714A062E5386E37944DF8470A55B3E4E449F57B92CE9BF4679",
        _=>false
    };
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
        foreach(uint id in roots.Concat(previous?.Entries.Keys??[]).Distinct())ResolveTarget(targets,id);
        _targets=targets;
        return targets.Entries.Count;
    }
    public static LocalQualityBoxTargetFacts ParseTargetFacts(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        if(hash.Length!=64||hash.Any(c=>!Uri.IsHexDigit(c))||!byte.TryParse(script.Section("rarity"),out byte rarity)||rarity>8)
            throw new InvalidDataException("Quality target rarity or resource identity is incomplete");
        string count=script.Section("custom ability count"),type=script.Section("custom ability type");
        // Native +18B2 is the byte count; +18B4 is the enum, not a creation/drop rate.
        byte customCount=0;
        if(count.Length!=0&&!byte.TryParse(count,out customCount))throw new InvalidDataException("Quality target custom ability count is invalid");
        byte customType=type switch {""=>0,"`warriors dungeon`"=>1,"`epic production`"=>2,"`new warriors dungeon`"=>3,_=>byte.MaxValue};
        return new(hash,rarity,customCount,customType);
    }
    public static LocalItemTemplate ParseMythologySource(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] known=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","cool time","icon",
            "icon mark","stackable type","move wav","action type","/action type","check usable itemlevel","impossible contents","/impossible contents",
            "item category","/item category","need material","/need material"];
        foreach(var field in script.Fields)if(!known.Contains(field.Name))throw new InvalidDataException("Unknown mythology box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        // Only one stackable in this exact PVF snapshot declares `[mythology kaleido]`.
        const string expectedHash="2E4B893E5C8CDB85E82894858B6B6A6CA5CA2745BF0212B99608790A00D03BC1";
        if((!MatchesAlternateSource(MythologySourceId,hash)&&!Serve100.Game.ResourcePins.Matches(hash,expectedHash,"quality-box#"+MythologySourceId))
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("action type")!="`[mythology kaleido]`"
            ||script.Section("check usable itemlevel")!="100 100"||script.Section("usable job")!="`[all]`"
            ||script.Section("attach type")!="`[account]`"||script.Section("minimum level")!="1"||script.Section("grade")!="1"
            ||script.Section("rarity")!="3"||script.Section("impossible contents")!="`gift`"
            ||script.Section("item category")!="`event`"||script.Section("need material")!="490018223 100")
            throw new InvalidDataException("Mythology box source differs from its verified native declaration");
        // need material is NPC exchange metadata, not an extra debit.
        return LocalPvfGiftItemTemplates.Parse(MythologySourceId,false,text,hash);
    }
    public static LocalItemTemplate ParseSource(uint id,string text,string hash)
    {
        if(id is 2683895 or 490013009 or 490013699)return ParseEventSource(id,text,hash);
        var script=new GiftResourceScript(text);
        bool gold=id==490000155;
        string[] known=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level","icon",
            "field image","stackable type","move wav","need material","/need material","item category","/item category","impossible contents","/impossible contents",
            "variable need material","/variable need material","material count","materials","/materials"];
        string[] goldOnly=["icon mark","usable equip type","/usable equip type","stack limit","usable period"];
        // The native except-item vector is empty in this exact snapshot. Reject added denylist or level fields.
        foreach(var field in script.Fields)if(!known.Contains(field.Name)&&!(gold&&goldOnly.Contains(field.Name)))throw new InvalidDataException("Unknown quality box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        string expectedHash=id switch {15=>"66041BFEB6CF328C0DDA532CC1BCB37F20BD0424FF932592D9E4C1BD42F507C2",
            897=>"7C083AB545A220D1249C3B915C07B83128A7AE18B42DFCD92292EC9B9A0D57BF",
            10150860=>"CD2FB99FA3F3DC0BC150BCE509FE5CA3E577B2B966237612A80A86F26EBA5127",
            10150861=>"783D0DA28EC148F1402C5BCEE4258BA23C7B9CE989D8405B7C234C7D6EF78D7B",
            10150862=>"5B0B41C3F5FB95AF066E3FFBEE8EE719E300982CCA03344F483C75DCFFEB293C",
            10150863=>"6B302B8B11DE063263CB0ECA76DE767FEB228D7A5E0634FCC5163C2214AC5270",
            10150903=>"BDEF08AEC42A39948F8A9D7C702EC19465E8A1043075F49E511C15E0C54FA501",
            10302434=>"79EF00EFFBBAFA878FF2A2254595B744F94A332EC8E351EF6CE4AC87E752DABF",
            490000155=>"C596EBAD08B4A69D39B805997BE12145223F2E463E4FA0CED7E49844F54968A8",_=>""};
        int materialCount=id switch {10150860=>5,10150861 or 10150903=>10,10150862=>15,10150863=>20,_=>0};
        string expectedMaterials=materialCount==0?"":$"15 {materialCount} 897 {materialCount}";
        if(expectedHash.Length==0||(!MatchesAlternateSource(id,hash)&&!Serve100.Game.ResourcePins.Matches(hash,expectedHash,"quality-box#"+id))
            ||script.Section("stackable type")!=(gold?"`[gold kaleido]` 0":"`[etc]` 0")||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"
            ||script.Section("attach type")!=(id==15||gold?"`[account]`":"`[trade]`")||script.Section("grade")!="1"
            ||script.Section("rarity")!=(LocalQualityBoxRules.RequiredRarity(id)??3).ToString(System.Globalization.CultureInfo.InvariantCulture)
            ||script.Section("impossible contents")!=(id is 15 or 897||gold?"`gift`":"")||script.Section("need material")!=(id==15?"10015553 4":"")
            ||script.Section("material count")!=(materialCount==0?"":"1")||script.Section("materials")!=expectedMaterials
            ||script.Section("variable need material")!=""||script.Section("/variable need material")!=""
            ||gold&&(script.Section("usable equip type")!="`[support]` `[magic stone]`"||script.Section("stack limit")!="1"||script.Section("usable period")!="7"))
            throw new InvalidDataException("Quality box source differs from verified native source family");
        // need material is the already existing NPC exchange metadata, not an extra C81 debit.
        // Kind54 takes ordinary03B038E0; normalize only this verified source for storage, retaining its original hash/lifetime.
        var template=LocalPvfGiftItemTemplates.Parse(id,false,gold?text.Replace("`[gold kaleido]` 0","`[etc]` 0",StringComparison.Ordinal):text,hash);
        if(gold&&(template.StackLimit!=1||template.RelativeLifetimeSeconds!=7*86400||!template.PvfGiftItem))
            throw new InvalidDataException("Gold quality box acquisition lost lifetime or stack metadata");
        return template;
    }
    // 2683895/490013009/490013699 are the event kaleido family: they share the ten-byte C81
    // request but declare their own target vector and quality band. Each is verified against
    // its exact native declaration, then acquired through the same administrative template
    // the stored instance uses so the saved snapshot and the prepared source never drift.
    private static LocalItemTemplate ParseEventSource(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] known=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type",
            "minimum level","cool time","icon","icon mark","stackable type","move wav","usable equip type","/usable equip type",
            "expiration date","action type","/action type","item category","/item category","impossible contents","/impossible contents",
            "need material","/need material","purchase limit","/purchase limit"];
        foreach(var field in script.Fields)if(!known.Contains(field.Name))throw new InvalidDataException("Unknown quality box source field: "+field.Name);
        foreach(var name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        (string Hash,string Stackable,string Attach,string Rarity,string Action,string Equipment,string Expiration,string Impossible) expected=id switch
        {
            2683895=>("3B79CF7F8EB288CBFAE383468DC581FAE1FAB013351B3BD8949BE21B61DFAAF8","`[gold kaleido]` 0","`[trade]`","3","","`[weapon]`","","`gift`"),
            490013009=>("3B274B6ADFB81F20D9387986A5BC45E1048FADF389B2BDF808501B44BE033BC4","`[etc]` 0","`[account]`","3",
                "`[fixed probability kaleido]` 80 99","","`2030-09-22 06:00:00`",""),
            _=>("86395279AFB26BB84E1E34EF74DDD44D4ADDE9428ADF61AB3A6F4223E649EFE9","`[etc]` 0","`[account]`","4",
                "`[fixed probability kaleido]` 100 100",
                "`[weapon]` `[coat]` `[pants]` `[shoulder]` `[waist]` `[shoes]` `[amulet]` `[ring]` `[wrist]` `[support]` `[magic stone]` `[earring]`",
                "`2030-01-14 06:00:00`","`gift`"),
        };
        if(MatchesAlternateSource(id,hash))
        {
            expected.Hash=hash;
            expected.Expiration=id switch {490013009=>"`2020-09-22 06:00:00`",490013699=>"`2020-01-14 06:00:00`",_=>""};
        }
        if(hash!=expected.Hash||script.Section("stackable type")!=expected.Stackable||script.Section("attach type")!=expected.Attach
            ||script.Section("rarity")!=expected.Rarity||script.Section("action type")!=expected.Action
            ||script.Section("usable equip type")!=expected.Equipment||script.Section("expiration date")!=expected.Expiration
            ||script.Section("impossible contents")!=expected.Impossible||script.Section("grade")!="1"
            ||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1")
            throw new InvalidDataException("Quality box source differs from verified native source family");
        // Only the silver box carries a cooldown and exchange metadata; an added section must not
        // pass as native declaration.
        bool silver=id==490013009;
        if(silver?(script.Section("cool time")!="1000"||script.Section("need material").Length==0||script.Section("purchase limit").Length==0)
            :script.Section("cool time").Length!=0||script.Section("need material").Length!=0||script.Section("purchase limit").Length!=0)
            throw new InvalidDataException("Event quality box source metadata differs from its native declaration");
        // need material and purchase limit stay exchange metadata, not an extra C81 debit.
        var template=LocalPvfItemTemplates.ParseGm(id,false,text,hash)
            ??throw new InvalidDataException("Quality box source template is unavailable");
        if(!template.PvfGiftItem||template.ResourceHash!=expected.Hash)
            throw new InvalidDataException("Quality box acquisition lost its intact source identity");
        return template;
    }
}
public sealed partial class LocalCommerceCatalog
{
    private LocalQualityBoxCatalog? _qualityBoxes;
    public LocalQualityBoxCatalog QualityBoxes=>_qualityBoxes??=new(_resources);
    public int PrepareQualityBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates items,LocalOculusBossEquipmentCatalog? mythology=null)
    {int count=QualityBoxes.Prepare(roots,items,mythology);items.RegisterGiftTemplates(QualityBoxes.Templates);return count;}
}
