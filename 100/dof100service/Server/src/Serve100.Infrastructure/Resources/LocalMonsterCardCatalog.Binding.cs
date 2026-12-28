using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalMonsterCardCatalog
{
    private sealed record BindingTables(Dictionary<(bool,byte),LocalCardBindingPool> Pools,
        ImmutableDictionary<int,int> TowerUpgrade);
    private readonly Lazy<Dictionary<uint,LocalCardBinder>> _binders;
    private readonly Lazy<BindingTables> _binding;

    public LocalCardBinder? Binder(uint id)=>_binders.Value.GetValueOrDefault(id);
    public LocalCardBindingPool Pool(bool tower,byte rarity)=>_binding.Value.Pools.GetValueOrDefault((tower,rarity))
        ??throw new InvalidDataException("卡片合成品级无效。");
    public IReadOnlyDictionary<int,int> TowerUpgrade=>_binding.Value.TowerUpgrade;

    private Dictionary<uint,LocalCardBinder> ReadBinders()
    {
        var expert=new GiftResourceScript(_provider.ReadText("character/expertjob/enchanter.exj",1048576));
        var fields=GiftResourceScript.Numbers(expert.Section("monstercard bind info"));
        if(fields.Length!=24)throw new InvalidDataException("卡片合成器类型表不完整。");
        var rules=new Dictionary<byte,LocalCardBinder>();
        foreach(var cells in fields.Chunk(4))
        {
            if(cells[0] is <0 or >5||cells[1] is <0 or >int.MaxValue||cells[2] is < -1 or >2||cells[3] is <0 or >1
                ||(cells[0]>=3)!=(cells[3]==1)||cells[2]!=(cells[3]==1?cells[0]-3:-1)
                ||!rules.TryAdd((byte)cells[0],new((byte)cells[0],(int)cells[1],(int)cells[2],cells[3]==1,0)))
                throw new InvalidDataException("卡片合成器品级限制无效。");
        }
        var tools=new Dictionary<uint,LocalCardBinder>();
        // 只放行核过的两套普通工具与三种塔工具。由各自的脚本关联附魔师表，不按物品编号推算类型。
        uint[] ids=[2600479,2600480,2600481,2682573,2682574,2682575,10307439,10307440,10307441];
        foreach(uint id in ids)
        {
            if(!_index.Value.TryGetValue(id,out var path))throw new InvalidDataException("缺失卡片合成器脚本。");
            var tool=new GiftResourceScript(_provider.ReadText(path,1048576));
            if(!byte.TryParse(tool.Section("monstercard bind"),out var kind)||!rules.TryGetValue(kind,out var rule)
                ||!byte.TryParse(tool.Section("minimum level"),out var level)||tool.Section("expert type")!="`[enchanter]`"
                ||tool.Section("stackable type")!=(rule.Tower?"`[etc]` 0":"`[expert town potion]` 0"))
                throw new InvalidDataException("卡片合成器类型不匹配。");
            tools.Add(id,rule with {MinimumLevel=level});
        }
        return tools;
    }

    private BindingTables ReadBinding(GiftResourceScript tables,LocalPvfItemTemplates items)
    {
        // PVF 的标签原文是 shpere。按两组的边界读取，避免同品级的两个池互相覆盖。
        var parsed=new Dictionary<(bool Tower,byte Rarity),(float Coefficient,int Limit,uint[] Cells)>();
        bool? tower=null;
        foreach(var field in tables.Fields)
        {
            switch(field.Name)
            {
                case "bind result infos":tower=false;break;
                case "bind shpere result infos":tower=true;break;
                case "/bind result infos":case "/bind shpere result infos":tower=null;break;
                case "bind result info":
                    var values=field.Value.Split((char[]?)null,4,StringSplitOptions.RemoveEmptyEntries);
                    if(tower is null||values.Length!=4||!byte.TryParse(values[0],out var grade)||grade>3
                        ||!float.TryParse(values[1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var coefficient)
                        ||!float.IsFinite(coefficient)||coefficient is <0 or >100
                        ||!int.TryParse(values[2],out var limit)||limit is <2 or >5)
                        throw new InvalidDataException("卡片合成表头错误。");
                    var cells=GiftResourceScript.Integers(values[3]);
                    if(cells.Length%2!=0||!parsed.TryAdd((tower.Value,grade),(coefficient,limit,cells)))
                        throw new InvalidDataException("卡片合成结果缺项或重复。");
                    break;
            }
        }
        if(parsed.Count!=8)throw new InvalidDataException("卡片合成池不完整。");
        items.Prepare(parsed.Values.SelectMany(row=>row.Cells.Where((_,index)=>index%2==0)).Distinct());
        var pools=new Dictionary<(bool,byte),LocalCardBindingPool>();
        foreach(var (key,row) in parsed)
        {
            var entries=ImmutableArray.CreateBuilder<LocalCardBindingEntry>(row.Cells.Length/2);
            int total=0;
            for(int i=0;i<row.Cells.Length;i+=2)
            {
                uint id=row.Cells[i],weight=row.Cells[i+1];
                if(weight==0||weight>int.MaxValue-total||Card(id) is not {CanBind:true} card||card.Rarity!=key.Rarity
                    ||items.Get(id) is not {Kind:LocalItemKind.Stackable,MonsterCard:true,FirstBagSlot:233,LastBagSlot:288} template
                    ||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException($"合成卡片 {id} 的品级、模板或权重错误。");
                total+=(int)weight;
                entries.Add(new(template,(int)weight));
            }
            pools.Add(key,new(key.Tower,key.Rarity,row.Coefficient,row.Limit,entries.MoveToImmutable(),total));
        }
        // 仅保留原始配置。不能从数值 200 推断产物升阶概率及目标阶数。
        var upgrade=GiftResourceScript.Integers(tables.Section("bind shpere upgrade info"));
        var raw=ImmutableDictionary.CreateBuilder<int,int>();
        if(upgrade.Length%2!=0)throw new InvalidDataException("塔合成升级表不完整。");
        for(int i=0;i<upgrade.Length;i+=2)
            if(upgrade[i]>int.MaxValue||upgrade[i+1]>int.MaxValue||!raw.TryAdd((int)upgrade[i],(int)upgrade[i+1]))
                throw new InvalidDataException("塔合成升级表配置无效。");
        return new(pools,raw.ToImmutable());
    }
}
