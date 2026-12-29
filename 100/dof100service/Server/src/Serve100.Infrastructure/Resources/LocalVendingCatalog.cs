using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalVendingCatalog
{
    // C215 没有 NPC 字段。普通和高级界面对应的资源按路径绑定，机号、组号、费用、奖池均从本版读取。
    private static readonly Dictionary<string,string> Panels=new(StringComparer.OrdinalIgnoreCase)
    {
        ["pcroom.vm"]="Npc/Vendingmachine_pc.npc",
        ["pcroom4.vm"]="Npc/chn_high_class_Vendingmachine.npc"
    };
    private readonly Dictionary<uint,LocalVendingMachine> _machines=[];
    public LocalVendingMachine? Find(uint number)=>_machines.GetValueOrDefault(number);
    public IEnumerable<LocalItemTemplate> Templates=>_machines.Values.SelectMany(m=>
        m.Prizes.Select(p=>p.Template).OfType<LocalItemTemplate>().Append(m.Coin)).DistinctBy(t=>t.TemplateId);

    public LocalVendingCatalog(PvfResourceProvider resources)
    {
        var npcs=resources.ReadIndex("npc",1048576).Entries;
        var stacks=resources.ReadCommerceIndex("stackable").Entries;
        var gear=resources.ReadCommerceIndex("equipment").Entries;
        var items=new Dictionary<uint,LocalItemTemplate>();
        LocalItemTemplate Resolve(uint id)
        {
            if(items.TryGetValue(id,out var item))return item;
            var equipment=gear.TryGetValue(id,out var path);
            if(!equipment&&!stacks.TryGetValue(id,out path))throw new InvalidDataException($"售货机缺少物品 {id}");
            var template=LocalPvfGiftItemTemplates.Parse(id,equipment,resources.ReadText(path!,1048576),resources.Probe(path!).Sha256);
            if(!LocalItemRules.ValidTemplate(template)||template.AccountCommonInventory||template.PetConsumable)
                throw new InvalidDataException($"售货机道具无法放入普通背包 {id}");
            return items[id]=template;
        }
        string index=resources.ReadText("etc/vendingmachine.lst",1048576);
        foreach(Match row in Regex.Matches(index,@"(\d+)\s+`([^`]+\.vm)`"))
        {
            string file=row.Groups[2].Value;
            if(!Panels.TryGetValue(file,out var placement))continue;
            var npc=npcs.SingleOrDefault(x=>x.Value.Equals(placement,StringComparison.OrdinalIgnoreCase));
            if(npc.Key<=0||!new GiftResourceScript(resources.ReadText(npc.Value,1048576)).Tags("role").Contains("coin vending machine"))continue;
            uint number=uint.Parse(row.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            _machines.Add(number,Parse((uint)npc.Key,resources.ReadText("etc/"+file,1048576),Resolve));
        }
    }
    internal static LocalVendingMachine Parse(uint npc,string text,Func<uint,LocalItemTemplate> resolve)
    {
        var script=new GiftResourceScript(text);
        if(script.Fields.Select(f=>f.Name).SequenceEqual(["item group","group num","material","output","/output","/item group"])==false
            ||GiftResourceScript.Integers(script.Last("group num")) is not [>0 and var group]
            ||GiftResourceScript.Integers(script.Last("material")) is not [>0 and var currency,>0 and var cost])
            throw new InvalidDataException("售货机缺少完整的单组投币规则。");
        var coin=resolve(currency);
        var rows=GiftResourceScript.Integers(script.Last("output"));
        if(rows.Length%4!=0||coin.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("售货机奖池或投币类型无效。");
        var prizes=ImmutableArray.CreateBuilder<LocalVendingPrize>();
        for(int i=0;i<rows.Length;i+=4)
        {
            uint id=rows[i],weight=rows[i+1],count=rows[i+2],broadcast=rows[i+3];
            if(weight==0)continue;
            if(id is 0 or uint.MaxValue||id==currency||count==0||broadcast>1)throw new InvalidDataException("售货机奖品定义有误。");
            // 保留同名不同权重、数量、广播标志的原行。原生虚拟物品 1 通过钱包投影。
            var template=id==1?null:resolve(id);
            if(template is {Kind:not LocalItemKind.Stackable}&&count!=1)throw new InvalidDataException("售货机装备数量有误。");
            prizes.Add(new(id,count,checked((int)weight),broadcast==1,template));
        }
        if(prizes.Count==0)throw new InvalidDataException("售货机没有可抽取奖品。");
        return new(npc,group,coin,cost,prizes.ToImmutable());
    }
}
