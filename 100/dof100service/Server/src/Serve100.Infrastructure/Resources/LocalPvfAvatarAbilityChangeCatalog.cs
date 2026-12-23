using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Explicit source/owned-avatar roots. C451 execution reads immutable resource snapshots only.</summary>
public sealed class LocalPvfAvatarAbilityChangeCatalog : ILocalAvatarAbilityChangeCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private HashSet<uint> _attempted=[];
    private ImmutableDictionary<uint,LocalAvatarAbilityChangeDefinition> _sources=ImmutableDictionary<uint,LocalAvatarAbilityChangeDefinition>.Empty;
    private ImmutableDictionary<uint,LocalAvatarAbilityChangeTarget> _targets=ImmutableDictionary<uint,LocalAvatarAbilityChangeTarget>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private string? _abilityDatas;
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _cases;
    private ILookup<uint,string>? _caseBlocks;
    public LocalPvfAvatarAbilityChangeCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    internal LocalPvfAvatarAbilityChangeCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalPvfAvatarAbilityChangeCatalog Parse(IReadOnlyDictionary<string,string> texts,
        IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)=>new(new CommerceResourceTexts(texts,indices));
    public LocalAvatarAbilityChangeDefinition? GetSource(uint id)=>_sources.GetValueOrDefault(id);
    public LocalAvatarAbilityChangeTarget? GetTarget(uint id)=>_targets.GetValueOrDefault(id);
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_sources.Values.Select(x=>x.Source);
    public IReadOnlyDictionary<uint,string> UnavailableReasons=>_unavailable;
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var sources=_sources.ToBuilder();var targets=_targets.ToBuilder();var unavailable=_unavailable.ToBuilder();
            var attempted=new HashSet<uint>(_attempted);
            foreach(uint id in roots.Distinct())
            {
                if(id is 0 or uint.MaxValue)throw new InvalidDataException("Avatar ability preparation root is invalid");
                if(attempted.Contains(id))continue;
                if(attempted.Count>=262144)throw new InvalidDataException("Avatar ability preparation exceeds explicit root budget");
                attempted.Add(id);
                if(_resources.OptionalIndex("stackable").GetValueOrDefault((long)id) is {} source)
                {
                    string text=_resources.Text(source);
                    if(new GiftResourceScript(text).Fields.Any(f=>f.Name=="avatar select ability change"))
                        try{sources[id]=ParseSource(id,text,_resources.Hash(source));}
                        catch(InvalidDataException ex){unavailable[id]="Avatar ability source: "+ex.Message;}
                }
                if(_resources.OptionalIndex("equipment").GetValueOrDefault((long)id) is {} target)
                {
                    string text=_resources.Text(target);
                    if(CommerceResourceTexts.Section(text,"equipment type").Contains("avatar",StringComparison.Ordinal))
                        try
                        {
                            _abilityDatas??=_resources.Text("skill/abilitydatas.dat");
                            _cases??=LocalCashAvatarCatalog.ParseAbilityCases(_abilityDatas);
                            _caseBlocks??=CaseBlocks(_abilityDatas);
                            targets[id]=ParseTarget(id,text,_resources.Hash(target),_caseBlocks,_cases);
                        }
                        catch(InvalidDataException ex){unavailable[id]="Avatar ability target: "+ex.Message;}
                }
            }
            _sources=sources.ToImmutable();_targets=targets.ToImmutable();_unavailable=unavailable.ToImmutable();_attempted=attempted;
            return _sources.Count+_targets.Count;
        }
    }

    public static LocalAvatarAbilityChangeDefinition ParseSource(uint id,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        string[] allowed=["name","explain","grade","rarity","usable job","attach type","minimum level","icon","field image",
            "stackable type","move wav","avatar select ability change","impossible contents","stack limit","need material"];
        foreach(var field in script.Fields)
            if(!allowed.Contains(field.Name.TrimStart('/'),StringComparer.Ordinal)
                ||field.Name.StartsWith('/')&&field.Name is not ("/usable job" or "/impossible contents" or "/need material"))
                throw new InvalidDataException("Unverified ability source field: "+field.Name);
        foreach(string name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        foreach(string block in new[]{"usable job","impossible contents","need material"})
            if(script.Fields.Count(f=>f.Name==block)!=script.Fields.Count(f=>f.Name=="/"+block)||script.Section("/"+block).Length!=0)
                throw new InvalidDataException("Incomplete avatar ability source block");
        var tuple=Regex.Match(script.Section("avatar select ability change"),@"^`\[all\]`\s+`\[all\]`\s+([0-4])\s+([01])$",RegexOptions.CultureInvariant);
        if(!tuple.Success||script.Section("usable job")!="`[all]`"||script.Section("minimum level")!="1"
            ||script.Section("stackable type")!="`[etc]` 0"||script.Section("attach type")!="`[account]`"
            ||script.Section("impossible contents") is not ("" or "`gift`"))
            throw new InvalidDataException("Avatar ability source has unverified selection or attachment qualifiers");
        // AF044:052F1149 parses need material at resource+78;03B07EB0 copies
        // it to instance+358 and NPC purchase04A9B2A0 reads its pairs. C451
        // changes one owned avatar using one box, not another NPC acquisition.
        // Keep the complete source hash and validate the block without charging
        // its exchange price a second time when using the already-owned box.
        _=LocalPvfAvatarSourceAcquisition.RequireMetadata(script);
        var source=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        if(!LocalItemRules.ValidTemplate(source)||source.FirstBagSlot!=65||source.LastBagSlot!=120||!source.PvfGiftItem
            ||source.ResourceExpiration is not null||source.RelativeLifetimeSeconds!=0||source.DailyDeletion
            ||source.WeeklyDeletionDay is not null||source.InitialSealed||source.AccountAfterFirstTrade)
            throw new InvalidDataException("Avatar ability source acquisition proof is incomplete");
        // Period-only and template-list sources still require their own complete
        // use qualifications; NPC purchase metadata does not replace those rules.
        return new(source,byte.Parse(tuple.Groups[1].Value,CultureInfo.InvariantCulture),tuple.Groups[2].Value=="1");
    }

    public static LocalAvatarAbilityChangeTarget ParseTarget(uint id,string definition,string hash,string abilityDatas)
        =>ParseTarget(id,definition,hash,CaseBlocks(abilityDatas),LocalCashAvatarCatalog.ParseAbilityCases(abilityDatas));
    // The shared table is large and never changes; scan it once instead of once per avatar.
    private static ILookup<uint,string> CaseBlocks(string abilityDatas)
        =>Regex.Matches(abilityDatas,@"(?ims)^\[ability case\]\s*(\d+)\s+(.*?)^\[/ability case\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
            .Select(b=>(Valid:uint.TryParse(b.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id),Id:id,Text:b.Groups[2].Value))
            .Where(b=>b.Valid).ToLookup(b=>b.Id,b=>b.Text);
    private static LocalAvatarAbilityChangeTarget ParseTarget(uint id,string definition,string hash,ILookup<uint,string> caseBlocks,
        ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>> cases)
    {
        var script=new GiftResourceScript(definition);
        string[] slots=["hat avatar","hair avatar","face avatar","coat avatar","pants avatar","shoes avatar","breast avatar",
            "waist avatar","skin avatar","aurora avatar","weapon avatar","aura skin avatar"];
        string type=script.Section("equipment type");
        if(!slots.Any(slot=>type=="`["+slot+"]`"||type=="`["+slot+"]` 0")||id is 0 or uint.MaxValue
            ||hash.Length!=64||!hash.All(Uri.IsHexDigit)
            ||!byte.TryParse(script.Section("grade"),NumberStyles.None,CultureInfo.InvariantCulture,out byte grade)||grade>4)
            throw new InvalidDataException("Avatar ability target type, grade or identity is invalid");
        bool declared=script.Fields.Any(f=>f.Name is "avatar select ability" or "ability case index");
        if(!declared)throw new InvalidDataException("Avatar has no selectable ability table");
        var choices=LocalCashAvatarCatalog.ParseSelectedAbilities(definition,cases);
        string selected;
        var caseFields=script.Fields.Where(f=>f.Name=="ability case index").ToArray();
        if(caseFields.Length>0)
        {
            // ParseSelectedAbilities already rejects conflicting duplicate indices;
            // identical repetitions resolve to this same key, just as native overwrite does.
            if(!uint.TryParse(caseFields[0].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint key))
                throw new InvalidDataException("Avatar shared ability case identity is invalid");
            string[] matches=caseBlocks[key].ToArray();
            if(matches.Length!=1)throw new InvalidDataException("Avatar shared ability case is absent or repeated");
            selected=matches[0];
        }
        else selected=script.Fields.Last(f=>f.Name=="avatar select ability").Value;
        // Native0387A6CF distinguishes type43 and0387A6E8 checks the local
        // player's skill through virtual+1B38. Preserve the exact option->skill
        // mapping; Game checks prepared class / advancement availability rather
        // than allocated points. This never trains or grants a skill rank.
        var skills=ImmutableDictionary.CreateBuilder<byte,ushort>();
        foreach(Match match in Regex.Matches(selected,@"(\d+)\s+`\[SKILL_LEVEL\]`\s+`\[[^\]]+\]`\s+(-?\d+(?:\.\d+)?)\s+\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            if(!byte.TryParse(match.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte option)
                ||!ushort.TryParse(match.Groups[2].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort skill)||skill is 0 or >=512
                ||!choices.ContainsKey(option)||!skills.TryAdd(option,skill))
                throw new InvalidDataException("Avatar skill choice has an invalid option or skill identity");
        }
        return new(id,hash,grade,choices.Keys.ToImmutableHashSet()){Jobs=choices,Skills=skills.ToImmutable()};
    }
}
