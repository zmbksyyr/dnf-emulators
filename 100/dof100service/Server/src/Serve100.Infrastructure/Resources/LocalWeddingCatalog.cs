using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>婚礼数值全部取自 PVF：etc/weddingsystem.etc、decoration/ 下的家具和爱情树表、云清的两个商店。</summary>
public sealed class LocalWeddingCatalog:ILocalWeddingCatalog
{
    private const uint HeartPoint=10002606,DecorationShop=1206,GoodsShop=1207;
    private sealed record Tables(ImmutableDictionary<int,LocalWeddingCeremony> Ceremonies,ImmutableArray<int> Delays,ImmutableDictionary<uint,byte> Rings,
        ImmutableDictionary<uint,int> Coupons,ImmutableDictionary<uint,ImmutableHashSet<ushort>> Positions,ImmutableDictionary<uint,uint> Seeds,
        ImmutableDictionary<uint,LocalWeddingTreeKind> Trees,ImmutableDictionary<(uint Shop,uint Item),(long Gold,int Points)> Prices);
    private readonly Lazy<Tables> _tables;
    public LocalWeddingCatalog(PvfResourceProvider provider)
    {
        var resources=new CommerceResourceTexts(provider);
        _tables=new(()=>Read(resources));
    }
    public LocalWeddingCeremony? Ceremony(int tier)=>_tables.Value.Ceremonies.GetValueOrDefault(tier);
    public int Delay(int index)=>_tables.Value.Delays[Math.Clamp(index,0,_tables.Value.Delays.Length-1)];
    public (long Gold,int Points)? Price(uint shop,uint item)=>_tables.Value.Prices.TryGetValue((shop,item),out var price)?price:null;
    public bool Decoration(uint item)=>_tables.Value.Positions.ContainsKey(item);
    public bool Fits(uint item,ushort position)=>_tables.Value.Positions.GetValueOrDefault(item)?.Contains(position)==true;
    public uint Seed(uint item)=>_tables.Value.Seeds.GetValueOrDefault(item);
    public LocalWeddingTreeKind? Tree(uint kind)=>_tables.Value.Trees.GetValueOrDefault(kind);
    public byte Ring(uint item)=>_tables.Value.Rings.GetValueOrDefault(item);
    public int Coupon(uint item)=>_tables.Value.Coupons.GetValueOrDefault(item);

    private static Tables Read(CommerceResourceTexts resources)
    {
        var system=new GiftResourceScript(resources.Text("etc/weddingsystem.etc"));
        long[] Row(string name)=>GiftResourceScript.Numbers(system.Section(name));
        // [ceremony]：档位、金币、类型、宾客数；[charged wedding ticket] 与 [wedding gift]：档位、道具、数量。
        var tickets=Row("charged wedding ticket").Chunk(3).ToDictionary(r=>r[0],r=>(Item:(uint)r[1],Count:(uint)r[2]));
        var gifts=Row("wedding gift").Chunk(3).ToDictionary(r=>r[0],r=>(Item:(uint)r[1],Count:(uint)r[2]));
        var ceremonies=Row("ceremony").Chunk(4).ToImmutableDictionary(r=>(int)r[0],r=>new LocalWeddingCeremony(r[1],
            tickets.GetValueOrDefault(r[0]).Item,tickets.GetValueOrDefault(r[0]).Count,gifts[r[0]].Item,gifts[r[0]].Count));

        var rings=ImmutableDictionary.CreateBuilder<uint,byte>();var coupons=ImmutableDictionary.CreateBuilder<uint,int>();
        foreach(var row in Row("upgrade ring ticket").Chunk(2))
            if(Action((uint)row[0],"upgrade wedding ring") is >0 and <=5 and var stage)rings[(uint)row[0]]=(byte)stage;
        foreach(var row in Row("love point item").Chunk(2))coupons[(uint)row[0]]=(int)row[1];
        long Action(uint item,string tag)
        {
            if(resources.TryResolve("stackable",item) is not {} path)return -1;
            var script=new GiftResourceScript(resources.Text(path));
            return script.Tags("action type").Contains(tag)&&GiftResourceScript.Numbers(script.Section("action type")) is [var value,..]?value:-1;
        }

        var positions=ImmutableDictionary.CreateBuilder<uint,ImmutableHashSet<ushort>>();
        var room=new GiftResourceScript(resources.Text("decoration/coupleroomiteminfo.etc"));
        // 每行：道具、可摆位置数，随后每个位置 5 个数，首个是位置编号。
        foreach(var row in Blocks(room,"coupleroom item"))
            positions[(uint)row[0]]=[..Enumerable.Range(0,(int)row[1]).Select(i=>(ushort)row[2+5*i])];

        var garden=resources.Text("decoration/coupletree.etc");
        var seeds=GiftResourceScript.Numbers(new GiftResourceScript(garden).Section("seed")).Chunk(2).ToImmutableDictionary(r=>(uint)r[0],r=>(uint)r[1]);
        var trees=ImmutableDictionary.CreateBuilder<uint,LocalWeddingTreeKind>();
        foreach(string part in garden.Split("[tree]").Skip(1))
        {
            var tree=new GiftResourceScript(part.Split("[/tree]")[0]);
            trees[(uint)tree.Scalar("index",0)]=new(checked((int)tree.Scalar("expire day",0)),checked((int)tree.Scalar("day water count",0)),
                (int)GiftResourceScript.Numbers(tree.Section("step")).Max(),
                GiftResourceScript.Numbers(tree.Section("grow point")).Chunk(2).ToImmutableDictionary(r=>(uint)r[0],r=>(int)r[1]),
                [..GiftResourceScript.Numbers(tree.Section("reward")).Chunk(3).Select(r=>new LocalWeddingReward((uint)r[0],(uint)r[1],(uint)r[2]))]);
        }

        var prices=ImmutableDictionary.CreateBuilder<(uint,uint),(long,int)>();
        foreach(uint shop in new[]{DecorationShop,GoodsShop})
            foreach(uint item in LocalPvfNpcShopCatalog.AllProducts(resources.Text(resources.Resolve("itemshop",shop)),resources))
            {
                var script=new GiftResourceScript(resources.Text(resources.Resolve("stackable",item)));
                if(GiftResourceScript.Numbers(script.Last("need material")) is [HeartPoint,>0 and var points])
                    prices[(shop,item)]=(GiftResourceScript.Numbers(script.Last("price")).FirstOrDefault(),checked((int)points));
            }
        return new(ceremonies,[..Row("minute selection").Select(v=>(int)v)],rings.ToImmutable(),coupons.ToImmutable(),positions.ToImmutable(),seeds,trees.ToImmutable(),prices.ToImmutable());
    }
    private static IEnumerable<long[]> Blocks(GiftResourceScript script,string name)
        =>script.Fields.Where(f=>f.Name==name).Select(f=>GiftResourceScript.Numbers(f.Value));
}
