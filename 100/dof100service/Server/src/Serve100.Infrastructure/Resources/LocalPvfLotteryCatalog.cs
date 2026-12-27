using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfLotteryCatalog:ILocalLotteryCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly HashSet<uint> _prepared=[];
    private GiftResourceScript? _noticeParameters;
    private readonly Dictionary<uint,byte?> _noticeLevels=[];
    private ImmutableDictionary<uint,LocalLotteryDefinition> _definitions=ImmutableDictionary<uint,LocalLotteryDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private ImmutableDictionary<uint,LocalGoldPotDefinition> _goldPots=ImmutableDictionary<uint,LocalGoldPotDefinition>.Empty;
    private ImmutableDictionary<uint,string> _goldUnavailable=ImmutableDictionary<uint,string>.Empty;
    public LocalPvfLotteryCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)){}
    internal LocalPvfLotteryCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public LocalLotteryDefinition? FindLottery(uint template)=>_definitions.GetValueOrDefault(template);
    public LocalGoldPotDefinition? FindGoldPot(uint template)=>_goldPots.GetValueOrDefault(template);
    public IReadOnlyDictionary<uint,LocalLotteryDefinition> Definitions=>_definitions;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;
    public IReadOnlyDictionary<uint,string> GoldPotUnavailable=>_goldUnavailable;
    public IEnumerable<LocalItemTemplate> Templates=>_templates.Values;
    internal bool Prepared(uint id){lock(_gate)return _prepared.Contains(id);}
    internal IEnumerable<LocalItemTemplate> Dependencies(uint id)
    {
        if(FindLottery(id) is not {} lottery)yield break;
        yield return lottery.Gift.Template;
        foreach(var material in lottery.Gift.Materials)yield return _templates[material.TemplateId];
        foreach(var pool in lottery.Gift.RandomPools)
            foreach(var entry in pool.Entries)yield return entry.Reward.Template!;
    }
    private static readonly HashSet<string> SourceFields=new(StringComparer.Ordinal)
    {"name","name2","explain","flavor text","grade","attach type","rarity","weight","value","usable job","minimum level",
        "icon","icon mark","field image","stackable type","price","move wav","int data","stack limit","expiration date","usable period",
        "need material","lottery use cost","lottery use need item","fix upgrade","broadcast type","daily delete item","weekly delete item","action usable place","item category"};
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
            var goldPots=_goldPots.ToBuilder();var goldUnavailable=_goldUnavailable.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(_prepared.Contains(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                var script=new GiftResourceScript(_resources.Text(path));
                bool gold=script.Fields.Any(f=>f.Name=="stackable type"&&f.Value=="`[upgradable legacy]` 0");
                if(!gold&&!script.Fields.Any(f=>f.Name=="stackable type"&&f.Value=="`[upgradable legacy]` 1"))continue;
                if(_prepared.Count>=262144)throw new InvalidDataException("Lottery source preparation exceeds its bounded root snapshot");
                _prepared.Add(id);
                if(gold)
                {
                    try{goldPots[id]=ParseGoldPot(id,path,script);}
                    catch(Exception ex) when(ex is InvalidDataException or OverflowException){goldUnavailable[id]=ex.Message;}
                    continue;
                }
                try
                {
                    var source=LocalPvfGiftItemTemplates.Parse(id,false,_resources.Text(path),_resources.Hash(path),lotteryCatalogSource:true);templates[id]=source;
                    foreach(var field in script.Fields.Where(f=>!f.Name.StartsWith('/')))
                        if(!SourceFields.Contains(field.Name))throw new InvalidDataException("Lottery source requires an additional verified rule: "+field.Name);
                    RequireAcquisitionMaterials(script);
                    RequireDefaultFixedUpgrade(script);
                    RequireDefaultBroadcast(script);
                    RequireDeletionCalendar(script);
                    bool forbidScene8=RequireTownPlaces(script);
                    RequireEventCategory(script);
                    uint goldCost=0;var materials=ImmutableArray<LocalGiftBoxMaterial>.Empty;
                    var costFields=script.Fields.Where(x=>x.Name=="lottery use cost").ToArray();
                    if(costFields.Length!=0)
                    {
                        uint[] cost=GiftResourceScript.Integers(script.Section("lottery use cost"));
                        if(costFields.Length!=1||cost.Length!=1||cost[0]>int.MaxValue)
                            throw new InvalidDataException("Lottery use gold must be one nonnegative signed-I32 value");
                        goldCost=cost[0];
                    }
                    var materialFields=script.Fields.Where(x=>x.Name=="lottery use need item").ToArray();
                    if(materialFields.Length!=0)
                    {
                        uint[] pair=GiftResourceScript.Integers(script.Section("lottery use need item"));
                        if(materialFields.Length!=1||pair.Length!=2||pair.Any(x=>x is 0 or >int.MaxValue))
                            throw new InvalidDataException("Lottery use material requires one positive item/count pair");
                        string materialPath=_resources.Resolve("stackable",pair[0]);
                        var material=LocalPvfGiftItemTemplates.Parse(pair[0],false,_resources.Text(materialPath),_resources.Hash(materialPath));
                        if(material.Kind!=LocalItemKind.Stackable||material.PetConsumable)
                            throw new InvalidDataException("Lottery use material has no supported ordinary inventory owner");
                        templates[pair[0]]=material;materials=[new(pair[0],pair[1])];
                    }
                    if(script.Fields.Count(f=>f.Name=="int data")!=1)
                        throw new InvalidDataException("Lottery requires one complete int data pool");
                    uint[] values=GiftResourceScript.Integers(script.Section("int data"));
                    if(values.Length==0||values.Length%3!=0||values.Length>32768*3)
                        throw new InvalidDataException("Lottery triple table is malformed or exceeds its bound");
                    var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();ulong total=0;
                    var noticeLevels=ImmutableDictionary.CreateBuilder<uint,byte>();
                    _noticeParameters??=new(_resources.OptionalText("etc/(r)serverparameter.etc")??"");
                    for(int at=0;at<values.Length;at+=3)
                    {
                        uint rewardId=values[at],weight=values[at+1],count=values[at+2];
                        if(rewardId is 0 or uint.MaxValue||count!=1)
                            throw new InvalidDataException("Lottery wallet or multiple-quantity reward requires its separate result contract");
                        string rewardPath=_resources.Resolve("equipment",rewardId);
                        if(!templates.TryGetValue(rewardId,out var template))
                        {
                            var text=_resources.Text(rewardPath);
                            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(rewardPath):null;
                            template=LocalPvfGiftItemTemplates.Parse(rewardId,true,text,_resources.Hash(rewardPath),tokens);
                            _noticeLevels[rewardId]=EquipmentNoticeLevel(_noticeParameters,new(text));
                        }
                        if(template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                            throw new InvalidDataException("Lottery reward requires an unsupported complete instance owner");
                        // Native equipment types0..11 have an additional ACK27 tail. Those
                        // avatar instances do not enter this ordinary equipment parser.
                        templates[rewardId]=template;total=checked(total+weight);
                        if(_noticeLevels.GetValueOrDefault(rewardId) is {} level)noticeLevels[rewardId]=level;
                        entries.Add(new(weight,new(rewardId,1,template)));
                    }
                    if(total==0)throw new InvalidDataException("Lottery pool has no positive weight");
                    definitions[id]=new(new(source,-1,[]){RandomUse=true,RandomPools=[new(1,entries.ToImmutable())],Materials=materials},goldCost)
                        {ForbidScene8=forbidScene8,NoticeLevels=noticeLevels.ToImmutable()};
                }
                catch(Exception ex) when(ex is InvalidDataException or OverflowException)
                {unavailable[id]=ex.Message;}
            }
            _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();
            _goldPots=goldPots.ToImmutable();_goldUnavailable=goldUnavailable.ToImmutable();
            return _definitions.Count;
        }
    }

    internal static byte? EquipmentNoticeLevel(GiftResourceScript parameters,GiftResourceScript equipment)
    {
        // ImportEquipmentScript sets IsRandomOption from tag presence. Its integer is a separate field.
        if(equipment.Fields.Any(field=>field.Name=="random option"))return null;
        if(byte.TryParse(parameters.Section("notice legacy with rarity"),out byte threshold)
            && byte.TryParse(equipment.Section("rarity"),out byte rarity) && rarity>=threshold)return 0;
        return byte.TryParse(parameters.Section("notice legacy with upgrade"),out byte level)?level:null;
    }

    private LocalGoldPotDefinition ParseGoldPot(uint id,string path,GiftResourceScript script)
    {
        if(script.Fields.Count(f=>f.Name=="int data")!=1)
            throw new InvalidDataException("Gold pot requires one complete int data pool");
        uint[] values=GiftResourceScript.Integers(script.Section("int data"));
        if(values.Length==0||values.Length%3!=0||values.Length>32768*3)
            throw new InvalidDataException("Gold pot triple table is malformed or exceeds its bound");
        var entries=ImmutableArray.CreateBuilder<LocalGoldPotEntry>();ulong total=0;
        for(int at=0;at<values.Length;at+=3)
        {
            uint kind=values[at],weight=values[at+1],gold=values[at+2];
            // Same triple order as the equipment pool: kind, weight, amount.
            // kind0 is the wallet/gold branch; count is the payout itself.
            if(kind!=0||weight==0||gold==0)
                throw new InvalidDataException("Gold pot requires zero-kind, positive-weight, positive-gold triples");
            total=checked(total+weight);
            entries.Add(new(weight,gold));
        }
        if(total==0)throw new InvalidDataException("Gold pot pool has no positive weight");
        return new(id,_resources.Hash(path),entries.ToImmutable(),total){NoticeThreshold=GoldNoticeThreshold(script)};
    }

    internal static int GoldNoticeThreshold(GiftResourceScript script)
    {
        // [chat notice gold] 的第二项是本次提取金额的下限。第一项仅由脚本读取，不参与比较。
        if(!script.Fields.Any(f=>f.Name=="chat notice gold"))return 0;
        var fields=script.Section("chat notice gold").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length!=2||!int.TryParse(fields[0],out _)||!int.TryParse(fields[1],out int minimum))
            throw new InvalidDataException("Gold pot chat notice gold requires two signed integers");
        return minimum;
    }

    internal static void RequireDefaultFixedUpgrade(GiftResourceScript script)
    {
        var fields=script.Fields.Where(x=>x.Name is "fix upgrade" or "/fix upgrade").ToArray();
        if(fields.Length==0)return;
        // Native052F420E writes resource+10. Reset052C1510 calls052C0AD0,
        // whose052C0B47 zeros that same field. Explicit0 is the native default;
        // this does not infer any nonzero upgrade/quality/reinforcement meaning.
        if(fields.Length!=1||fields[0].Name!="fix upgrade"
            ||GiftResourceScript.Integers(fields[0].Value) is not [0u])
            throw new InvalidDataException("Nondefault lottery fix upgrade requires its verified result contract");
    }

    internal static void RequireDefaultBroadcast(GiftResourceScript script)
    {
        var fields=script.Fields.Where(x=>x.Name is "broadcast type" or "/broadcast type").ToArray();
        if(fields.Length==0)return;
        // Native052C2478 defaults resource+1880 to1;052DF318 overwrites
        // that same I32. This accepts equality with the existing default,
        // not a guessed client/server notification contract for another value.
        if(fields.Length!=1||fields[0].Name!="broadcast type"
            ||GiftResourceScript.Integers(fields[0].Value) is not [1u])
            throw new InvalidDataException("Nondefault lottery broadcast type requires its verified effect contract");
    }

    internal static void RequireDeletionCalendar(GiftResourceScript script)
    {
        // Acquisition already preserves these fields through GiftItemTemplates and
        // Grant. C27 delegates to GiftBoxRules, which checks the saved instance
        // deadline before drawing; opening never grants a new lifetime to the source.
        bool daily=false,weekly=false;
        foreach(string name in new[]{"daily delete item","weekly delete item"})
        {
            var fields=script.Fields.Where(x=>x.Name==name||x.Name=="/"+name).ToArray();
            if(fields.Length==0)continue;
            if(fields.Length!=1||fields[0].Name!=name)
                throw new InvalidDataException("Lottery deletion calendar must be one unclosed scalar field");
            if(name=="daily delete item")
            {
                if(fields[0].Value!="1")throw new InvalidDataException("Lottery daily deletion mode is unsupported");
                daily=true;
            }
            else {LocalPvfDeletionCalendar.Weekly(fields[0].Value);weekly=true;}
        }
        if(daily&&weekly)throw new InvalidDataException("Lottery combines daily and weekly deletion calendars");
    }

    internal static void RequireEventCategory(GiftResourceScript script)
    {
        var fields=script.Fields.ToArray();var categories=fields.Where(x=>x.Name is "item category" or "/item category").ToArray();
        if(categories.Length==0)return;
        // Same admitted category as the existing experience/fatigue sources.
        // Other categories can encode eligibility (for example PC-bang use),
        // so an arbitrary category is never reduced to a presentation label.
        if(categories.Length!=2||categories[0].Name!="item category"||categories[1].Name!="/item category"
            ||categories[1].Value.Length!=0||Array.IndexOf(fields,categories[1])!=Array.IndexOf(fields,categories[0])+1
            ||categories[0].Value.Trim() is not ("" or "`event`"))
            throw new InvalidDataException("Lottery source requires an additional native category qualification");
    }

    internal static bool RequireTownPlaces(GiftResourceScript script)
    {
        var fields=script.Fields.ToArray();var placeFields=fields.Where(x=>x.Name is "action usable place" or "/action usable place").ToArray();
        if(placeFields.Length==0)return false;
        if(placeFields.Length!=2||placeFields[0].Name!="action usable place"||placeFields[1].Name!="/action usable place"
            ||placeFields[1].Value.Length!=0||Array.IndexOf(fields,placeFields[1])!=Array.IndexOf(fields,placeFields[0])+1)
            throw new InvalidDataException("Lottery usable-place block must be complete and unique");
        string text=placeFields[0].Value.Trim();var matches=Regex.Matches(text,@"\G\s*`(\[[^\]]+\])`\s*",RegexOptions.CultureInvariant);
        var tags=matches.Select(x=>x.Groups[1].Value).ToArray();
        if(matches.Count==0||matches[^1].Index+matches[^1].Length!=text.Length||tags.Distinct().Count()!=tags.Length
            ||!tags.Contains("[village]")||!tags.Contains("[seria room]")
            ||tags.Any(x=>x is not ("[village]" or "[seria room]" or "[dont use assult]")))
            throw new InvalidDataException("Lottery source requires a separate native place owner");
        return tags.Contains("[dont use assult]");
    }

    private static void RequireAcquisitionMaterials(GiftResourceScript script)
    {
        // Same native ordinary base: resource+78 -> instance+358 -> NPC04A9B2A0.
        // Actual lottery use fields are distinct resource+1150/+1178/+117C.
        // Validate the complete exchange price without charging it again on use.
        var fields=script.Fields.ToArray();var materials=fields.Where(x=>x.Name is "need material" or "/need material").ToArray();
        if(materials.Length==0)return;
        if(materials.Length!=2||materials[0].Name!="need material"||materials[1].Name!="/need material"
            ||materials[1].Value.Length!=0||Array.IndexOf(fields,materials[1])!=Array.IndexOf(fields,materials[0])+1)
            throw new InvalidDataException("Lottery acquisition material block is incomplete");
        uint[] pairs=GiftResourceScript.Integers(materials[0].Value);
        if(pairs.Length==0||pairs.Length%2!=0||pairs.Any(x=>x is 0 or >int.MaxValue)
            ||Enumerable.Range(0,pairs.Length/2).Select(x=>pairs[x*2]).Distinct().Count()!=pairs.Length/2)
            throw new InvalidDataException("Lottery acquisition material pairs are invalid");
    }
}
