using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed class LocalQualityBoxCatalog:ILocalQualityBoxCatalog
{
    private readonly CommerceResourceTexts _resources;
    private ImmutableDictionary<uint,LocalItemTemplate> _sources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _targets=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,LocalQualityBoxTargetFacts> _facts=ImmutableDictionary<uint,LocalQualityBoxTargetFacts>.Empty;
    public LocalQualityBoxCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalQualityBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalItemTemplate? Source(uint id)=>_sources.GetValueOrDefault(id);
    public LocalItemTemplate? Target(uint id)=>_targets.GetValueOrDefault(id);
    public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>_facts.GetValueOrDefault(id);
    public static readonly ImmutableArray<uint> SourceIds=[15,897,10150860,10150861,10150862,10150863,10150903,10302434,490000155];
    public IEnumerable<LocalItemTemplate> Templates=>_sources.Values;
    public int Prepare(IEnumerable<uint> roots,LocalPvfItemTemplates items)
    {
        var sources=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in SourceIds)
        {string path=_resources.Resolve("stackable",id);sources[id]=ParseSource(id,_resources.Text(path),_resources.Hash(path));}
        _sources=sources.ToImmutable();
        var targets=_targets.ToBuilder();var facts=_facts.ToBuilder();
        foreach(uint id in roots.Distinct())
        {
            var template=items.Get(id);
            if(template is not null&&template.Kind!=LocalItemKind.Stackable&&template.WornSlot is >=12 and <=25
                &&(template.Kind==LocalItemKind.Weapon||template.WornSlotIsNative))
            {
                targets[id]=template;
                string path=_resources.Resolve("equipment",id),hash=_resources.Hash(path);
                if(hash!=template.ResourceHash)throw new InvalidDataException("Quality target resource identity changed");
                facts[id]=ParseTargetFacts(_resources.Text(path),hash);
            }
        }
        _targets=targets.ToImmutable();_facts=facts.ToImmutable();return _targets.Count;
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
    public static LocalItemTemplate ParseSource(uint id,string text,string hash)
    {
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
        if(expectedHash.Length==0||hash!=expectedHash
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
}
public sealed partial class LocalCommerceCatalog
{
    private LocalQualityBoxCatalog? _qualityBoxes;
    public LocalQualityBoxCatalog QualityBoxes=>_qualityBoxes??=new(_resources);
    public int PrepareQualityBoxes(IEnumerable<uint> roots,LocalPvfItemTemplates items)
    {int count=QualityBoxes.Prepare(roots,items);items.RegisterGiftTemplates(QualityBoxes.Templates);return count;}
}
