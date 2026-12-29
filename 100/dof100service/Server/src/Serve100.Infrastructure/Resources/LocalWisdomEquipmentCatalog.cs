using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>智慧、裂缝与终末共用 78 区装备池，终末乱入另取 120 区。</summary>
public sealed partial class LocalWisdomEquipmentCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,
    LocalOculusBossEquipmentCatalog equipment,uint wisdomEpic=LocalWisdomEquipmentCatalog.DefaultEpic,
    uint wisdomMythic=LocalWisdomEquipmentCatalog.DefaultMythic):ILocalWisdomEquipmentCatalog
{
    public const uint DefaultEpic=130_000,DefaultMythic=700;
    internal const string WatcherPath="contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc";
    public LocalWisdomBaseRates WisdomBase {get;private set;}=null!;
    public LocalWisdomBaseRates WatcherBase {get;private set;}=null!;
    internal static LocalWisdomBaseRates ParseWatcherRates(string text)
    {
        var rows=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"break in monster prob basic dungeon"));
        // 只取基础地下城的普利昂、斯宾塞。终末的 reward dungeon 是另一张表。
        var rates=rows switch
        {
            [109013261,var epic,109013271,var mythic] when epic>=0&&mythic>=0=>new LocalWisdomBaseRates((uint)epic,(uint)mythic,"pvf"),
            [109013271,var mythic,109013261,var epic] when epic>=0&&mythic>=0=>new LocalWisdomBaseRates((uint)epic,(uint)mythic,"pvf"),
            _=>throw new InvalidDataException("Invalid Watcher basic dungeon encounter weights")
        };
        rates.Validate();
        return rates;
    }
    internal static LocalWisdomBaseRates ParseWisdomRates(string support,uint epic,uint mythic)
    {
        var info=LocalGameplayResourceText.Blocks(support,"info").Single(row=>
            LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(row,"dungeon index")) is [100000151]);
        // 本版原始 [drop rate] 20 50 是辅助掉落参数。只有明确提供本服扩展段时才替代配置。
        var section=LocalGameplayResourceText.Blocks(info,"s9a1 base drop rates");
        if(section.Length!=0)
        {
            if(section.Length!=1||LocalGameplayResourceText.Integers(section[0]) is not [var e,var m]||e<0||m<0)
                throw new InvalidDataException("Invalid Wisdom base drop rates");
            epic=(uint)e;mythic=(uint)m;
        }
        var rates=new LocalWisdomBaseRates(epic,mythic,section.Length==0?"server":"pvf",LocalWisdomRules.Product);
        rates.Validate();
        return rates;
    }
    private ImmutableArray<(LocalItemTemplate Template,uint Weight)> _products;
    private string? _hash;
    private int _count;
    private LocalItemTemplate? _watcherCrystal;
    private ImmutableDictionary<uint,LocalItemTemplate> _materials=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    internal static readonly ImmutableArray<uint> MaterialIds=[10313459,10312874,10158124,10313659,10313633,490020105];
    public string Hash=>_hash??throw new InvalidOperationException("Wisdom equipment is not prepared");
    public int Prepare()
    {
        if(_hash is not null)return _count;
        int prepared=equipment.Prepare();
        string watcher=resources.ReadText(WatcherPath,1048576);
        WatcherBase=ParseWatcherRates(watcher);
        WisdomBase=ParseWisdomRates(resources.ReadText("etc/supportdropsystem.etc",1048576),wisdomEpic,wisdomMythic);
        string table=resources.ReadText("etc/helldropepicitemtable.etc",1048576);
        var area=Regex.Matches(table,@"\[drop area\]\s*(\d+)(.*?)\[/drop area\]",RegexOptions.Singleline)
            .Cast<Match>().Single(m=>m.Groups[1].Value=="78");
        var pool=LocalGameplayResourceText.Blocks(area.Groups[2].Value,"drop epic item list")
            .Select(body=>LocalGameplayResourceText.Integers(body).ToArray()).Single(row=>row[0]==1);
        if(pool.Length<3||pool.Length%2!=1)throw new InvalidDataException("Wisdom product pool is incomplete");
        var pairs=pool.Skip(1).Chunk(2).Select(row=>(Id:checked((uint)row[0]),Weight:checked((uint)row[1]))).ToArray();
        if(pairs.Any(p=>p.Id==0||p.Weight==0)||pairs.Select(p=>p.Id).Distinct().Count()!=pairs.Length)
            throw new InvalidDataException("Wisdom product pool has invalid or repeated items");
        items.Prepare(pairs.Select(p=>p.Id));
        var texts=new CommerceResourceTexts(resources);
        string independent=texts.Text("etc/independent_drop.etc");
        var direct=Regex.Matches(independent,@"(?<!\d)0\s+(109010632|109010633)\s+(\d+)\s+((?:-?\d+\s+){13}-?\d+)(?!\d)");
        if(direct.Count!=2||direct.Select(m=>m.Groups[1].Value).Distinct().Count()!=2||direct.Any(m=>
            m.Groups[2].Value!="490020105"||!LocalGameplayResourceText.Integers(m.Groups[3].Value)
                .SequenceEqual(new[]{1000000,1000000,1000000,1000000,1000000,1,2,3,4,1,1,255,-1,0})))
            throw new InvalidDataException("Wisdom direct material requires its complete PVF flag0 solo source");
        LocalItemTemplate Equipment(uint id)
        {
            var template=items.Get(id);
            if(template is null)
            {
                string path=texts.Resolve("equipment",id),script=texts.Text(path);
                template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,true,script,texts.Hash(path),texts.WeaponRequirementTokens(path));
                items.RegisterGiftTemplates([template]);
            }
            if(!LocalItemRules.ValidTemplate(template)||template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                throw new InvalidDataException("Guidance equipment cannot be acquired as a complete ordinary instance");
            return template;
        }
        _products=pairs.Select(row=>(Equipment(row.Id),row.Weight)).ToImmutableArray();
        items.Prepare([..MaterialIds,LocalWisdomRules.WatcherCrystal]);
        LocalItemTemplate Material(uint id)
        {
            var template=items.Get(id);
            if(template is null||id==490020105)
            {
                string path=texts.Resolve("stackable",id);
                template=LocalGhentSpecialRewardCatalog.ParseTemplate(id,false,texts.Text(path),texts.Hash(path),null);
                items.RegisterGiftTemplates([template]);
            }
            if(template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Wisdom material template is unsupported");
            return template;
        }
        _materials=MaterialIds.ToImmutableDictionary(id=>id,Material);_watcherCrystal=Material(LocalWisdomRules.WatcherCrystal);
        PrepareEndGuideGuests(watcher,table,Equipment,Material);
        _hash=Sha(LocalWisdomRules.Policy+"\n"+equipment.Hash+"\n"+Sha(table)+"\n"+Sha(independent)+"\n"+
            string.Join('\n',_products.Select(p=>$"{p.Template.TemplateId}:{p.Weight}:{p.Template.ResourceHash}"))+"\n"+
            string.Join('\n',_materials.OrderBy(p=>p.Key).Select(p=>$"{p.Key}:{p.Value.ResourceHash}"))+
            "\nReferenceMaterials:fragments=7,10;ticket=0,2+500000/1000000;soul=10000;remnant=1000;crystal=6000");
        return _count=prepared+_products.Length;
    }
    // 仅材料沿用智慧冒险档。晶石换成本副本的，灵界之石由独立掉落表给。
    public LocalWisdomReward PlanWatcher(uint seed,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier,uint pursuitBonus=0)
    {
        var plan=Plan(seed,null,false,buff,epicPercent,mythicPercent,epicMultiplier,
            baseRates:pursuitBonus==0?WatcherBase:WatcherBase with {Epic=checked(WatcherBase.Epic+pursuitBonus)});
        var materials=plan.AdventureMaterials.Where(row=>row.Template!.TemplateId is not (10158124 or 490020105))
            .Select(row=>row.Template!.TemplateId==10313633?row with {Template=_watcherCrystal}:row).ToImmutableArray();
        plan=plan with {PillarRewards=false,NormalMaterials=materials,AdventureMaterials=[],PursuitBonus=pursuitBonus};
        LocalWisdomRules.Validate(plan);return plan;
    }
    public LocalWisdomReward Plan(uint seed)=>Plan(seed,null);
    public LocalWisdomReward Plan(uint seed,bool doubleEpic)=>Plan(seed,null,doubleEpic);
    public LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff)=>Plan(seed,null,doubleEpic,buff);
    public LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent)
        =>Plan(seed,null,doubleEpic,buff,epicPercent,mythicPercent);
    public LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier)
        =>Plan(seed,null,doubleEpic,buff,epicPercent,mythicPercent,epicMultiplier);
    public LocalWisdomReward Plan(uint seed,bool doubleEpic,LocalWisdomBuff buff,int epicPercent,int mythicPercent,double epicMultiplier,double[]? wisdomRates)
        =>Plan(seed,null,doubleEpic,buff,epicPercent,mythicPercent,epicMultiplier,wisdomRates);
    private static Func<uint,uint> SeededDraw(string source,uint seed)
    {
        uint sequence=0;
        return bound=>
        {
            if(bound==0)throw new InvalidDataException("Wisdom draw has no candidates");
            ulong limit=(1UL<<32)/bound*bound;
            for(int attempt=0;attempt<64;attempt++)
            {
                uint value=BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(
                    source+"\n"+seed.ToString(CultureInfo.InvariantCulture)+"\n"+sequence+"\n"+attempt)));
                if(value<limit){sequence++;return value%bound;}
            }
            throw new InvalidDataException("Wisdom rejection draw exceeded its budget");
        };
    }
    internal LocalWisdomReward Plan(uint seed,Func<uint,uint>? random,bool doubleEpic=false,LocalWisdomBuff buff=default,int epicPercent=100,int mythicPercent=100,double epicMultiplier=1,double[]? wisdomRates=null,
        LocalWisdomBaseRates? baseRates=null)
    {
        baseRates??=WisdomBase;
        var drawFrom=random??SeededDraw(Hash,seed);
        uint Next(uint bound)
        {
            uint draw=drawFrom(bound);
            return draw<bound?draw:throw new InvalidDataException("Wisdom selector exceeds its bound");
        }
        uint outcome=Next(LocalWisdomRules.Denominator);byte selected=LocalWisdomRules.Pool(outcome,doubleEpic,epicPercent,mythicPercent,
            buff.Kind==LocalWisdomBuff.Mythic?buff.Value:0,epicMultiplier,wisdomRates,baseRates);
        LocalDungeonDropReward? reward=null;
        if(selected is 2 or 3)reward=Equipment(selected,selected==2?buff:default);
        LocalDungeonDropReward? Equipment(byte pool,LocalWisdomBuff limit)
        {
            // Reuse complete epic/mythology instance preparation, but consume
            // only this owner's single outcome roll. The forced selector does
            // not make a second independent equipment probability roll.
            bool first=true;
            return equipment.Plan(new Guid((int)seed,0,0,new byte[8]),402,bound=>
            {if(first){first=false;return pool==3?0U:LocalOculusBossEquipmentRules.ReferenceMythic;}return Next(bound);},
                limit).Reward;
        }
        if(selected==1)
        {
            uint draw=Next(checked((uint)_products.Sum(p=>(long)p.Weight)));
            foreach(var row in _products)
            {
                if(draw>=row.Weight){draw-=row.Weight;continue;}
                reward=new(0,row.Template,Next(999999998)+1,row.Template.MaximumDurability);break;
            }
        }
        uint extra=Next(LocalWisdomRules.Denominator)<500000?1U:0U;
        uint[] optional=[Next(LocalWisdomRules.Denominator)<10000?10158124U:0U,
            Next(LocalWisdomRules.Denominator)<1000?10313659U:0U,Next(LocalWisdomRules.Denominator)<6000?10313633U:0U];
        ImmutableArray<LocalDungeonDropReward> Materials(bool adventure)
        {
            var rows=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
            rows.Add(new(0,_materials[10313459]){StackCount=adventure?10U:7U,PvfDungeonReward=true});
            uint stones=(adventure?2U:0U)+extra;
            if(stones!=0)rows.Add(new(0,_materials[LocalWisdomRules.Ticket]){StackCount=stones,PvfDungeonReward=true});
            foreach(uint id in optional.Where(id=>id!=0))rows.Add(new(0,_materials[id]){StackCount=1,PvfDungeonReward=true});
            rows.Add(new(0,_materials[490020105]){StackCount=1,PvfDungeonReward=true});
            return rows.ToImmutable();
        }
        // 放在最后抽，其余结果和没开增益时一样。
        var extraEpic=selected==2&&buff.Kind==LocalWisdomBuff.ExtraEpic?Equipment(2,default):null;
        var plan=new LocalWisdomReward(LocalWisdomRules.Policy,Hash,outcome,selected,reward)
            {PillarRewards=true,NormalMaterials=Materials(false),AdventureMaterials=Materials(true),DoubleEpic=doubleEpic,EpicSet=buff.Kind==LocalWisdomBuff.EpicSet?buff.Value:0,
                BuffKind=buff.Kind==LocalWisdomBuff.EpicSet?(byte)0:buff.Kind,BuffValue=buff.Kind==LocalWisdomBuff.EpicSet?0:buff.Value,ExtraEpic=extraEpic,
                EpicPercent=epicPercent==100?null:epicPercent,MythicPercent=mythicPercent==100?null:mythicPercent,
                EpicRateMultiplier=epicMultiplier==1?null:epicMultiplier,WisdomRates=wisdomRates,BaseRates=baseRates};
        LocalWisdomRules.Validate(plan);return plan;
    }
    private static string Sha(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
