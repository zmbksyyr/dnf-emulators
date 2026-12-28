using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog
{
    private UpgradeRules? _reinforcementRules;
    private UpgradeRules? _amplificationRules;
    private ForgeRules? _forgeRules;
    private RemodelRules? _remodelRules;
    private ImmutableArray<ushort> _amplificationBonuses=[];

    // One bounded startup snapshot; request handlers only consult these immutable rules.
    private void PrepareUpgradeRules()
    {
        if(_reinforcementRules is not null)return;
        const string normal="etc/upgrade.etc",amplify="etc/amplifyupgrade.etc",forge="etc/upgrade_separate.etc",remodel="etc/upgrade_remodel.etc";
        var reinforcement=ParseUpgradeRules(_resources.Text(normal),"normal",_resources.Hash(normal));
        var amplification=ParseUpgradeRules(_resources.Text(amplify),"amplify",_resources.Hash(amplify),true);
        var forging=ParseForgeRules(_resources.Text(forge),_resources.Hash(forge));
        var remodelling=ParseRemodelRules(_resources.Text(remodel),_resources.Hash(remodel));
        var bonuses=CraftNumbers(CraftField(new GiftResourceScript(_resources.Text(amplify)),"amplification const"));
        if(bonuses.Length<32*4 || bonuses.Length>256*4 || bonuses.Length%4!=0)
            throw new InvalidDataException("Amplification constants require four columns for each supported level");
        var bonusValues=bonuses.Select(v=>checked((ushort)CraftInt(v,ushort.MaxValue))).ToImmutableArray();
        _reinforcementRules=reinforcement;_amplificationRules=amplification;_forgeRules=forging;_remodelRules=remodelling;_amplificationBonuses=bonusValues;
    }

    public ImmutableArray<uint> UpgradeResourceItems
    {
        get
        {
            var normal=_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared");
            var amplify=_amplificationRules!;var forge=_forgeRules!;var remodel=_remodelRules!;
            var remodelItems=new List<uint>();
            foreach(var rows in remodel.Groups.Values)foreach(var item in rows)remodelItems.Add(item.MaterialId);
            foreach(var reward in remodel.BreakRewards.Values)remodelItems.Add(reward.ItemId);
            return normal.Rows.Select(r=>r.MaterialId).Concat(amplify.Rows.Select(r=>r.MaterialId))
                .Concat(forge.ByGrade.Values.Select(r=>r.ItemId)).Concat(forge.ByMinimumLevel.Values.Select(r=>r.ItemId))
                .Concat(remodelItems)
                .Append(normal.BonusId).Append(amplify.BonusId).Where(id=>id!=0).Distinct().Order().ToImmutableArray();
        }
    }

    public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
    {
        if(method==LocalEquipmentCraftMethod.Remodel)
            return (_remodelRules??throw new InvalidOperationException("Craft rules are not prepared")).Quote(equipment,currentLevel);
        if(method is not (LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify))
            throw new InvalidDataException("Unsupported equipment upgrade method");
        var normal=_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared");
        var rules=method==LocalEquipmentCraftMethod.Amplify?_amplificationRules!:normal;
        var quote=rules.Quote(equipment,currentLevel);
        if(method==LocalEquipmentCraftMethod.Amplify)
        {
            var rewards=quote.DestroyRewards.ToBuilder();
            foreach(var reward in normal.DestroyRewards(equipment,currentLevel+1))
                rewards[reward.Key]=checked(rewards.GetValueOrDefault(reward.Key)+reward.Value);
            quote=quote with{DestroyRewards=rewards.ToImmutable(),ResourceHash=CraftHash(rules.ResourceHash,normal.ResourceHash)};
        }
        return quote;
    }

    public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)
        =>(_forgeRules??throw new InvalidOperationException("Craft rules are not prepared")).Quote(equipment,currentLevel);

    // The core's AmplificationValue remains its original identified base value.
    // The extra stat supplied by the upgrade level is a separate resource value.
    public ushort AmplificationBonus(byte level,byte amplificationType)
    {
        if(level>31 || amplificationType is <1 or >4 || _amplificationBonuses.Length<32*4)
            throw new InvalidDataException("Unsupported amplification bonus level or attribute");
        return _amplificationBonuses[level*4+amplificationType-1];
    }

    public int UpgradeNoticeLevel(LocalEquipmentCraftMethod method)=>method switch
    {
        LocalEquipmentCraftMethod.Reinforce=>(_reinforcementRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        LocalEquipmentCraftMethod.Amplify=>(_amplificationRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        LocalEquipmentCraftMethod.Remodel=>(_remodelRules??throw new InvalidOperationException("Craft rules are not prepared")).NoticeLevel,
        _=>throw new InvalidDataException("Unsupported upgrade notice method")
    };

    internal sealed record UpgradeRow(int WeaponFailure,int OtherFailure,int WeaponPenalty,int WeaponLoss,
        int OtherPenalty,int OtherLoss,uint MaterialId,uint MaterialCount,int WeaponCompensation=0);

    internal sealed record UpgradeRules(ImmutableArray<UpgradeRow> Rows,ImmutableArray<float> Type,
        ImmutableArray<float> Rarity,ImmutableArray<float> Rarity100,ImmutableArray<float> Cost,ImmutableArray<float> Cost100,
        ImmutableDictionary<int,(float Weapon,float Other)> LevelCost,ImmutableDictionary<int,int> DestroyLevels,
        uint BonusId,int BonusLevel,int MinimumGrade,ImmutableDictionary<int,float> BonusWeight,
        ImmutableDictionary<int,int> GradeCorrection,int NoticeLevel,string ResourceHash)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel);
            if(currentLevel>=Rows.Length)throw new InvalidDataException("Equipment upgrade row is unavailable");
            var row=Rows[currentLevel];bool weapon=equipment.TargetEquipmentSlot==12;
            int penalty=weapon?row.WeaponPenalty:row.OtherPenalty;
            if(DestroyLevels.TryGetValue(equipment.Rarity,out int destroyLevel) && currentLevel>=destroyLevel)penalty=3;
            int typeIndex=equipment.TargetEquipmentSlot==24?0:
                equipment.TargetEquipmentSlot-(equipment.TargetEquipmentSlot>24?13:12);
            bool level100=equipment.MinimumLevel>=96;
            var cost=level100?Cost100:Cost;int costIndex=level100?equipment.MinimumLevel-96:equipment.Grade;
            if((uint)costIndex>=cost.Length || (uint)typeIndex>=Type.Length)
                throw new InvalidDataException("Equipment upgrade price row is unavailable");
            // Native100 rounds after each float32 multiplication, rather than after one double product.
            int gold=CraftRound(cost[costIndex]*Type[typeIndex]);
            gold=CraftRound(gold*(level100?Rarity100:Rarity)[equipment.Rarity]);
            if(LevelCost.TryGetValue(Math.Min(currentLevel,18),out var weight))gold=CraftRound(gold*(weapon?weight.Weapon:weight.Other));
            return new(gold,row.MaterialId,row.MaterialCount,weapon?row.WeaponFailure:row.OtherFailure,
                penalty,weapon?row.WeaponLoss:row.OtherLoss,DestroyRewards(equipment,currentLevel+1))
                {ResourceHash=ResourceHash,CompensationStep=weapon?row.WeaponCompensation:0};
        }

        internal ImmutableDictionary<uint,uint> DestroyRewards(LocalEquipmentCraftEquipmentDefinition equipment,int attemptedLevel)
        {
            if(BonusId==0 || attemptedLevel<=BonusLevel || equipment.Grade-GradeCorrection.GetValueOrDefault(equipment.Rarity)<MinimumGrade ||
                !BonusWeight.TryGetValue(equipment.Rarity,out float weight))return ImmutableDictionary<uint,uint>.Empty;
            float value=(attemptedLevel-BonusLevel)*(attemptedLevel-BonusLevel)*weight;
            if(!float.IsFinite(value) || value<0 || value>=int.MaxValue)throw new InvalidDataException("Equipment destruction reward overflows");
            uint count=(uint)value;
            return count==0?ImmutableDictionary<uint,uint>.Empty:ImmutableDictionary<uint,uint>.Empty.Add(BonusId,count);
        }
    }

    internal sealed record ForgeStage(int DungeonValue,int PvpValue,int SuccessWeight,float MaterialWeight);
    internal sealed record ForgeRules(int MaximumLevel,ImmutableArray<ForgeStage> Stages,
        ImmutableDictionary<int,(uint ItemId,uint BaseCount)> ByGrade,ImmutableDictionary<int,(uint ItemId,uint BaseCount)> ByMinimumLevel,
        ImmutableArray<float> Rarity,ImmutableArray<float> Rarity100,string ResourceHash)
    {
        internal LocalEquipmentCraftQuote Quote(LocalEquipmentCraftEquipmentDefinition equipment,int currentLevel)
        {
            CraftEquipment(equipment,currentLevel);
            if(equipment.TargetEquipmentSlot!=12 || equipment.Grade>=108 || currentLevel>=MaximumLevel)
                throw new InvalidDataException("Unsupported forging equipment or maximum level");
            bool level100=equipment.MinimumLevel>=96;
            if(!(level100?ByMinimumLevel:ByGrade).TryGetValue(level100?equipment.MinimumLevel:equipment.Grade,out var material))
                throw new InvalidDataException("Equipment forging material row is unavailable");
            var stage=Stages[currentLevel];
            float factor=(level100?Rarity100:Rarity)[equipment.Rarity]*stage.MaterialWeight+0.0000001f;
            float count=material.BaseCount*factor;
            if(!float.IsFinite(count) || count<0 || count>=int.MaxValue)throw new InvalidDataException("Forging material cost overflows");
            return new(0,material.ItemId,Math.Max(1u,(uint)count),checked((10000-stage.SuccessWeight)*10),1,0,
                ImmutableDictionary<uint,uint>.Empty){ResourceHash=ResourceHash};
        }
    }

    internal static UpgradeRules ParseUpgradeRules(string text,string tableName,string resourceHash,bool levelCostOptional=false)
    {
        var script=CraftScript(text);
        var tables=script.Fields.Where(f=>f.Name=="table type").Select(f=>CraftTokens(f.Value))
            .Where(t=>t.Length>0 && t[0]=="`"+tableName+"`").ToArray();
        if(tables.Length!=1 || tables[0].Length<25 || (tables[0].Length-1)%24!=0 || (tables[0].Length-1)/24>255)
            throw new InvalidDataException("Equipment upgrade table requires one named table with 24 operands per row");
        string[] values=tables[0];var rows=ImmutableArray.CreateBuilder<UpgradeRow>((values.Length-1)/24);
        for(int at=1;at<values.Length;at+=24)
        {
            for(int j=0;j<24;j++)CraftFloat(values[at+j]);
            int failure=CraftInt(values[at+8],100000),otherFailure=CraftInt(values[at+9],100000);
            int penalty=CraftInt(values[at+10],3),loss=CraftInt(values[at+11],31);
            int otherPenalty=CraftInt(values[at+12],3),otherLoss=CraftInt(values[at+13],31);
            if(penalty<1 || otherPenalty<1)throw new InvalidDataException("Equipment upgrade penalty is unsupported");
            uint material=(uint)CraftInt(values[at+14],int.MaxValue),count=(uint)CraftInt(values[at+15],int.MaxValue);
            if(material==0)throw new InvalidDataException("Equipment upgrade material is absent");
            rows.Add(new(failure,otherFailure,penalty,loss,otherPenalty,otherLoss,material,count));
        }
        // [compensate value] 按目标等级索引，后两列分别是武器、其他装备的补正权重。
        if(tableName=="normal")
        {
            var compensation=CraftTokens(CraftField(script,"compensate value",true));
            if(compensation.Length%3!=0)throw new InvalidDataException("Invalid reinforcement compensation table");
            for(int at=0;at<compensation.Length;at+=3)
            {
                int target=CraftInt(compensation[at],rows.Count);
                int step=CraftInt(compensation[at+1],100000);
                if(target is not (11 or 12)||rows[target-1].WeaponCompensation!=0||CraftInt(compensation[at+2],100000)!=0)
                    throw new InvalidDataException("Unsupported reinforcement compensation stage");
                rows[target-1]=rows[target-1] with {WeaponCompensation=step};
            }
        }
        var levelCost=ImmutableDictionary.CreateBuilder<int,(float Weapon,float Other)>();
        var costs=CraftTokens(CraftField(script,"cost weight by upgrade level",levelCostOptional));
        if(costs.Length%3!=0)throw new InvalidDataException("Equipment level cost weights require triples");
        for(int at=0;at<costs.Length;at+=3)
            if(!levelCost.TryAdd(CraftInt(costs[at],31),(CraftFloat(costs[at+1]),CraftFloat(costs[at+2]))))
                throw new InvalidDataException("Duplicate equipment upgrade cost level");
        int notice=CraftScalar(script,"notice",31);
        return new(rows.MoveToImmutable(),CraftFloatArray(script,"type",13),CraftFloatArray(script,"cost weights by rarity",8),
            CraftFloatArray(script,"cost weights by rarity 100lv",8),CraftFloatArray(script,"cost",null),CraftFloatArray(script,"cost 100lv",5),
            levelCost.ToImmutable(),CraftNamedInts(script,"destroy level by rarity"),
            (uint)CraftScalar(script,"disjoint bonus item",int.MaxValue),CraftScalar(script,"upgrade const for bonus item count",255),
            CraftScalar(script,"equip level const",512),CraftNamedFloats(script,"upgrade failed bonus weight by rarity"),
            CraftNamedInts(script,"correction grade by rarity"),notice,resourceHash);
    }

    internal static ForgeRules ParseForgeRules(string text,string resourceHash)
    {
        var script=CraftScript(text);int maximum=CraftScalar(script,"separate upgrade max",8);
        CraftScalar(script,"level",255);var values=CraftTokens(CraftField(script,"table"));
        if(maximum<1 || values.Length==0 || values.Length%4!=0 || values.Length/4<maximum || values.Length/4>255)
            throw new InvalidDataException("Invalid forging table dimensions");
        var stages=ImmutableArray.CreateBuilder<ForgeStage>(values.Length/4);
        for(int at=0;at<values.Length;at+=4)
        {
            float weight=CraftFloat(values[at+3]);if(weight<=0)throw new InvalidDataException("Forging material weight must be positive");
            stages.Add(new(CraftInt(values[at],int.MaxValue),CraftInt(values[at+1],int.MaxValue),CraftInt(values[at+2],10000),weight));
        }
        return new(maximum,stages.MoveToImmutable(),CraftMaterials(script,"item weights by grade"),CraftMaterials(script,"item weights by grade 100lv"),
            CraftFloatArray(script,"item weights by rarity",8),CraftFloatArray(script,"item weights by rarity 100lv",8),resourceHash);
    }

    private static void CraftEquipment(LocalEquipmentCraftEquipmentDefinition equipment,int level)
    {
        if(equipment is null || equipment.TemplateId==0 || string.IsNullOrWhiteSpace(equipment.ResourceHash) ||
            equipment.TargetEquipmentSlot is <12 or >25 or 13 || equipment.MinimumLevel is <1 or >100 || equipment.Grade is <0 or >255 ||
            equipment.Rarity is <0 or >7 || level is <0 or >30)
            throw new InvalidDataException("Unsupported equipment crafting definition or level");
    }

    private static readonly string[] CraftRarities=["common","uncommon","rare","unique","epic","chronicle","legendary","mythology"];
    private static GiftResourceScript CraftScript(string text)
    {
        if(text.Length>1024*1024)throw new InvalidDataException("Equipment crafting text exceeds parsing budget");
        return new(text);
    }
    private static string CraftField(GiftResourceScript script,string tag,bool optional=false)
    {
        var fields=script.Fields.Where(f=>f.Name==tag).ToArray();
        return fields.Length switch{1=>fields[0].Value,0 when optional=>"",_=>throw new InvalidDataException("Missing or duplicate equipment crafting field: "+tag)};
    }
    private static string[] CraftTokens(string value)
    {
        var matches=Regex.Matches(value,@"`[^`]*`|[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int at=0;var result=new string[matches.Count];
        for(int i=0;i<matches.Count;i++)
        {
            var match=matches[i];if(i>0 && match.Index==at || !value.AsSpan(at,match.Index-at).Trim().IsEmpty)throw new InvalidDataException("Malformed equipment crafting operand");
            result[i]=match.Value;at=match.Index+match.Length;
        }
        if(!value.AsSpan(at).Trim().IsEmpty)throw new InvalidDataException("Malformed equipment crafting operand tail");
        return result;
    }
    private static string[] CraftNumbers(string value)
    {
        var tokens=CraftTokens(value);foreach(string token in tokens)CraftFloat(token);return tokens;
    }
    private static int CraftInt(string value,int maximum)
        =>int.TryParse(value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int number) && number>=0 && number<=maximum
            ?number:throw new InvalidDataException("Equipment crafting integer is out of range");
    private static float CraftFloat(string value)
        =>float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float number) && float.IsFinite(number) && number>=0
            ?number:throw new InvalidDataException("Equipment crafting number is out of range");
    private static int CraftScalar(GiftResourceScript script,string tag,int maximum)
    {
        var values=CraftTokens(CraftField(script,tag));
        return values.Length==1?CraftInt(values[0],maximum):throw new InvalidDataException("Equipment crafting scalar requires one operand: "+tag);
    }
    private static ImmutableArray<float> CraftFloatArray(GiftResourceScript script,string tag,int? length)
    {
        var values=CraftNumbers(CraftField(script,tag));
        if(values.Length==0 || values.Length>4096 || length is {} expected && values.Length!=expected)
            throw new InvalidDataException("Invalid equipment crafting array length: "+tag);
        return values.Select(CraftFloat).ToImmutableArray();
    }
    private static ImmutableDictionary<int,float> CraftNamedFloats(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length%2!=0)throw new InvalidDataException("Equipment rarity weights require pairs");
        var result=ImmutableDictionary.CreateBuilder<int,float>();
        for(int at=0;at<values.Length;at+=2)
        {
            int rarity=Array.IndexOf(CraftRarities,values[at].Trim('`'));
            if(rarity<0 || values[at]!="`"+CraftRarities[rarity]+"`" || !result.TryAdd(rarity,CraftFloat(values[at+1])))
                throw new InvalidDataException("Unknown or duplicate equipment crafting rarity");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<int,int> CraftNamedInts(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length%2!=0)throw new InvalidDataException("Equipment rarity values require pairs");
        var result=ImmutableDictionary.CreateBuilder<int,int>();
        for(int at=0;at<values.Length;at+=2)
        {
            int rarity=Array.IndexOf(CraftRarities,values[at].Trim('`'));
            if(rarity<0 || values[at]!="`"+CraftRarities[rarity]+"`" || !result.TryAdd(rarity,CraftInt(values[at+1],512)))
                throw new InvalidDataException("Unknown or duplicate equipment crafting rarity");
        }
        return result.ToImmutable();
    }
    private static ImmutableDictionary<int,(uint ItemId,uint BaseCount)> CraftMaterials(GiftResourceScript script,string tag)
    {
        var values=CraftTokens(CraftField(script,tag));if(values.Length==0 || values.Length%3!=0 || values.Length>4096)
            throw new InvalidDataException("Forging materials require bounded integer triples");
        var result=ImmutableDictionary.CreateBuilder<int,(uint ItemId,uint BaseCount)>();
        for(int at=0;at<values.Length;at+=3)
        {
            int grade=CraftInt(values[at],512);uint id=(uint)CraftInt(values[at+1],int.MaxValue),count=(uint)CraftInt(values[at+2],int.MaxValue);
            if(id==0 || !result.TryAdd(grade,(id,count)))throw new InvalidDataException("Missing material or duplicate forging grade");
        }
        return result.ToImmutable();
    }
    private static int CraftRound(float value)
        =>float.IsFinite(value) && value>=0 && value<2147483648f?checked((int)(value+0.5f)):
            throw new InvalidDataException("Equipment upgrade cost overflows");
    private static string CraftHash(params string[] hashes)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",hashes))));
}
