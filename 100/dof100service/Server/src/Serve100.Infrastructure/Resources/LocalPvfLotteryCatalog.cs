using System.Runtime.ExceptionServices;
using System.Collections.Immutable;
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
    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
            var goldPots=_goldPots.ToBuilder();var goldUnavailable=_goldUnavailable.ToBuilder();
            foreach(var (id,(path,script)) in roots.Distinct().Where(id=>!_prepared.Contains(id)).Ahead(id=>
                _resources.TryResolve("stackable",id) is {} found?(found,new GiftResourceScript(_resources.Text(found))):((string?)null,(GiftResourceScript?)null)))
            {
                if(path is null||script is null)continue;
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
                    bool forbidScene8=script.Tags("action usable place").Contains("dont use assult");
                    uint goldCost=0;var materials=ImmutableArray<LocalGiftBoxMaterial>.Empty;
                    goldCost=script.Scalar("lottery use cost",0,int.MaxValue);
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
                    uint[] values=GiftResourceScript.Integers(script.Section("int data"));
                    if(values.Length==0||values.Length%3!=0||values.Length>32768*3)
                        throw new InvalidDataException("Lottery triple table is malformed or exceeds its bound");
                    var entries=ImmutableArray.CreateBuilder<LocalGiftBoxRandomEntry>();ulong total=0;
                    var noticeLevels=ImmutableDictionary.CreateBuilder<uint,byte>();
                    _noticeParameters??=new(_resources.OptionalText("etc/(r)serverparameter.etc")??"");
                    // 未读过的奖励先并行解析，失败的留到轮到它时再按原顺序报告。
                    var rewards=values.Where((_,at)=>at%3==0).Distinct().Where(row=>row is not (0 or uint.MaxValue)&&!templates.ContainsKey(row))
                        .Ahead(ReadReward).ToDictionary(row=>row.Source,row=>row.Result);
                    for(int at=0;at<values.Length;at+=3)
                    {
                        uint rewardId=values[at],weight=values[at+1],count=values[at+2];
                        if(rewardId is 0 or uint.MaxValue||count!=1)
                            throw new InvalidDataException("Lottery wallet or multiple-quantity reward requires its separate result contract");
                        _=_resources.Resolve("equipment",rewardId);
                        if(!templates.TryGetValue(rewardId,out var template))
                        {
                            var ready=rewards[rewardId];ready.Error?.Throw();
                            template=ready.Template!;_noticeLevels[rewardId]=ready.NoticeLevel;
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

    private (LocalItemTemplate? Template,byte? NoticeLevel,ExceptionDispatchInfo? Error) ReadReward(uint id)
    {
        try
        {
            string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
            var tokens=LocalPvfItemTemplates.HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
            return(LocalPvfGiftItemTemplates.Parse(id,true,text,_resources.Hash(path),tokens),EquipmentNoticeLevel(_noticeParameters!,new(text)),null);
        }
        catch(Exception error){return(null,null,ExceptionDispatchInfo.Capture(error));}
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
}
