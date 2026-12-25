using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public static class LocalMercenaryCatalog
{
    public static LocalMercenaryRules Load(PvfResourceProvider resources)
    {
        string Read(string path)=>resources.ReadText(path,1024*1024);
        static int Positive(string text,string tag)
        {
            int n=Scalar(text,tag,0);
            return n>0?n:throw new InvalidDataException("Invalid adventure resource: "+tag);
        }
        static ImmutableArray<int> Four(string text,string tag)
        {
            var values=Integers(Section(text,tag));
            if(values.Length!=4 || values.Any(n=>n<0))throw new InvalidDataException("Invalid mercenary table: "+tag);
            return values;
        }
        string data=Read("aradadventure/aradadvinfo.evt");
        string mercenary=Section(data,"mercenary");
        var weights=Four(mercenary,"grade rate");
        if(weights.Sum(n=>(long)n)!=10000)throw new InvalidDataException("Invalid mercenary grade rates");
        var costs=Section(mercenary,"pick info").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        int Price(string key,int draws)
        {
            for(int i=0;i+2<costs.Length;i+=3)
                if(Tag(costs[i])==key && costs[i+1]==draws.ToString(CultureInfo.InvariantCulture)
                    && int.TryParse(costs[i+2],NumberStyles.None,CultureInfo.InvariantCulture,out int price) && price>0)
                    return price;
            throw new InvalidDataException("Missing mercenary cost for "+key);
        }
        var items=Section(mercenary,"pick item").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        foreach(string key in new[]{"ruby_1","ruby_10"})
            if(items.Length%3!=0 || !items.Chunk(3).Any(row=>Tag(row[0])==key && row[1]=="10316361" && row[2]=="1"))
                throw new InvalidDataException("Adventure ruby is not eligible for "+key);

        var pool=ImmutableArray.CreateBuilder<LocalMercenaryTemplate>();
        var scripts=LocalGameplayResourceText.List(Read("aradadventure/activescript.lst"),"aradadventure");
        foreach(var (id,path) in scripts.OrderBy(p=>p.Key))
        {
            if(!path.StartsWith("aradadventure/activeobject/character/normal/",StringComparison.OrdinalIgnoreCase))continue;
            var grow=Integers(Section(Read(path),"grow type"));
            if(id is <0 or >=1000 || grow.Length!=2 || grow[0] is <0 or >255 || grow[1] is <1 or >255)
                throw new InvalidDataException("Invalid mercenary character");
            pool.Add(new(id,(byte)grow[0],(byte)grow[1]));
        }
        if(pool.Count==0)throw new InvalidDataException("Empty mercenary pool");
        string thresholds=Read("aradadventure/etc/exp_table.etc");
        var experience=new[]{"one star","two star","three star","special"}
            .Select(tag=>Integers(Section(thresholds,tag))).ToImmutableArray();
        if(experience.Any(row=>row.IsEmpty || row[0]<=0 || row.Zip(row.Skip(1)).Any(pair=>pair.First>=pair.Second)))
            throw new InvalidDataException("Invalid mercenary experience thresholds");
        int levelPower=Positive(data,"level antievil");
        var power=Four(mercenary,"antievil");
        if((long)power.Max()+(long)levelPower*(1+experience.Max(row=>row.Length))>int.MaxValue)
            throw new InvalidDataException("Mercenary power exceeds the protocol limit");

        string shops=Read("etc/adventurersystem/adventurersystem2018.etc");
        var matches=Blocks(Section(shops,"adventurer shop list"),"shop").Where(row=>Scalar(row,"index",-1)==3).ToArray();
        if(matches.Length!=1)throw new InvalidDataException("Missing adventure token shop");
        var products=Integers(Section(matches[0],"adventurer shop purchase info"));
        var ruby=products.Chunk(5).Where(row=>row[0]==10316361).ToArray();
        if(products.Length%5!=0 || ruby.Length!=1 || ruby[0][1]!=1 || ruby[0][2]<=0 || ruby[0][3]<=0 || ruby[0][4]!=3)
            throw new InvalidDataException("Invalid adventure ruby shop entry");
        var inventory=new LocalPvfItemTemplates(resources);
        inventory.Prepare([10316361]);
        // 冒险团商店货架：0 骁勇结晶、1 荣耀结晶、3 冒险硬币（2 号店为空）。每行“模板 冒险团等级 价格 每月限购 类型”。
        // 佣兵红宝石另走佣兵逻辑；模板缺失或不能作为普通道具发放的行跳过。
        var rows=new List<(byte Shop,int[] Row)>();
        foreach(var block in Blocks(Section(shops,"adventurer shop list"),"shop"))
        {
            int index=Scalar(block,"index",-1);
            if(index is not (0 or 1 or 3))continue;
            var info=Integers(Section(block,"adventurer shop purchase info"));
            if(info.Length%5!=0)throw new InvalidDataException("Invalid adventure shop row width");
            foreach(var row in info.Chunk(5))
                if(row[0]>0&&row[0]!=10316361&&row[1]>=1&&row[2]>0&&row[3]>0)rows.Add(((byte)index,row));
        }
        // 升级券、冒险礼盒等不在普通背包目录里，用 GM 发放目录（覆盖全部可发放道具）。
        var granted=new LocalPvfItemTemplates(resources);
        // 个别道具定义本服解析不了时只跳过该行，不能连累佣兵目录整体加载失败。
        foreach(uint id in rows.Select(r=>(uint)r.Row[0]).Distinct())
            try{granted.PrepareGm(id);}catch(InvalidDataException){}
        var shelf=ImmutableArray.CreateBuilder<LocalAdventureShopItem>();
        foreach(var (index,row) in rows)
            if(granted.GetGm((uint)row[0]) is {} item&&LocalItemRules.ValidTemplate(item))
                shelf.Add(new(index,(uint)row[0],row[1],row[2],row[3],item));
        if(inventory.Get(10316361) is not {Kind:LocalItemKind.Stackable,AccountCommonInventory:false,FateCollection:false} template
            || Scalar(Read(resources.ReadCommerceIndex("stackable").Entries[10316361]),"stack in account inventory",0)!=1)
            throw new InvalidDataException("Invalid account adventure ruby template");
        // 加百利商店的礼盒模板：典藏普通池 13 个模板号。取不到的忽略，购买时按缺失拒绝。
        var gabriel=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in LocalGabrielRules.Pool.Select(p=>p.Item))
        {
            try{granted.PrepareGm(id);}catch(InvalidDataException){}
            if(granted.GetGm(id) is {} box&&LocalItemRules.ValidTemplate(box))gabriel[id]=box;
        }
        return new(pool.ToImmutable(),weights,Four(mercenary,"duplicate to grow capsule"),power,experience,
            levelPower,Positive(Section(data,"grow capsule"),"max stackable"),Positive(mercenary,"weekly gold pick count"),
            Price("gold_10",11),Price("ruby_1",1),Price("ruby_10",11),
            Positive(Section(data,"adventure token reward"),"connect"),Positive(matches[0],"max shop point"),ruby[0][2],ruby[0][3])
            {Ruby=template,Shop=shelf.ToImmutable(),GabrielItems=gabriel.ToImmutable()};
    }
}
