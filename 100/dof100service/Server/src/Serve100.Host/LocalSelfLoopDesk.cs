using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>一条连接看到的货架。玩家兑换、GM 上架和下架都在原版商店窗口里完成，每一页的内容都由服务端决定。</summary>
internal sealed class LocalSelfLoopDesk(SelfLoopStore shop,Func<uint,string?>? names,Func<uint,int?>? rarity)
{
    private const uint Manage=0xFFFFFFF0,Back=0xFFFFFFF1,Add=0xFFFFFFF2,Cera=0xFFFFFFF3,Gold=0xFFFFFFF4;
    // 只借图标：金币、购物券、金币袋、复活币。
    private const uint GoldIcon=867,CeraIcon=133,PageIcon=1199,BackIcon=1;
    public const uint CeraUnit=100,GoldUnit=10000;
    /// <summary>回收页的格子编号从这里开始，和商品编号分开。</summary>
    public const uint RecycleKey=0x80000000;
    private enum Page {Shop,Offers,Reward,Cost,Recycle}
    private Page page;
    private uint step;
    private LocalSelfLoopLine? reward;
    private Dictionary<uint,bool> shown=[];
    private Dictionary<uint,(LocalSelfLoopOffer Rule,ImmutableArray<LocalItemAsset> Gear)> gear=[];

    public byte[] Shop(bool manager)
    {
        page=Page.Shop;reward=null;
        var rows=new List<LocalSelfLoopRow>();
        if(manager)rows.Add(new(true,Manage,++step,PageIcon,"【管理】上架和下架"));
        foreach(var row in shop.Offers().Where(row=>row.OnSale&&row.Cost.Kind!=LocalSelfLoopKind.Gear))
            rows.Add(Priced(new(false,(uint)row.Id,row.Version,Icon(row.Reward),Text(row.Reward)+(row.Cost.Kind==LocalSelfLoopKind.Cera?$"（交 {Text(row.Cost)}）":"")
                +(row.Limit==LocalSelfLoopLimit.None?"":$"（{Limits[(int)row.Limit]}限 {row.LimitCount} 次）")),row.Cost));
        return LocalSelfLoopPackets.Shelf("自循环商店",rows);
    }
    public bool Recycling=>page==Page.Recycle;
    /// <summary>背包里能回收的装备，每件一格；同一条规则有几件时，最前面多一格全部回收。</summary>
    public (byte[] Shelf,string? Say) Recycle(LocalAssetsSnapshot assets)
    {
        page=Page.Recycle;reward=null;step++;gear=[];
        var rules=shop.Offers().Where(row=>row is {OnSale:true,Cost.Kind:LocalSelfLoopKind.Gear}).ToDictionary(row=>row.Cost.Item);
        // 指定装备的规则优先于品质。
        LocalSelfLoopOffer? Rule(LocalItemAsset row)=>rules.GetValueOrDefault(row.Template.TemplateId)
            ??(rarity?.Invoke(row.Template.TemplateId) is {} grade?rules.GetValueOrDefault((uint)grade):null);
        var found=LocalItemRules.All(assets).Where(LocalSelfLoopRules.Untouched).OrderBy(row=>row.Slot)
            .Select(row=>(Row:row,Rule:Rule(row))).Where(pair=>pair.Rule is not null).ToArray();
        var rows=new List<LocalSelfLoopRow>();
        void Cell(LocalSelfLoopOffer rule,ImmutableArray<LocalItemAsset> pieces,string head,string name)
        {
            uint key=RecycleKey+(uint)rows.Count;gear[key]=(rule,pieces);
            rows.Add(new(false,key,step,pieces[0].Template.TemplateId,$"{head}{Text(LocalSelfLoopRules.Total(rule.Reward,(uint)pieces.Length))} ← {name}"));
        }
        foreach(var group in found.GroupBy(pair=>pair.Rule!.Id).Where(group=>group.Count()>1))
            Cell(group.First().Rule!,group.Select(pair=>pair.Row).ToImmutableArray(),$"【全部 {group.Count()} 件】",group.First().Rule!.Cost.Name);
        foreach(var (row,rule) in found)Cell(rule!,[row],"",Name(row.Template.TemplateId));
        return (LocalSelfLoopPackets.Shelf("装备回收",rows),rules.Count==0?"GM 还没有设置回收。":rows.Count==0?"背包里没有可以回收的装备。":null);
    }
    /// <summary>玩家点的那一格当时对应哪条规则、哪几件装备。旧页面返回空。</summary>
    public (LocalSelfLoopOffer Rule,ImmutableArray<LocalItemAsset> Gear)? Recycled(uint key,uint version)
        =>page==Page.Recycle&&version==step&&gear.TryGetValue(key,out var hit)?hit:null;
    private string Name(uint item)=>names?.Invoke(item)??$"物品 #{item}";
    private static readonly string[] Limits=["","每天","每周","每月","总共"];
    private static LocalSelfLoopRow Priced(LocalSelfLoopRow row,LocalSelfLoopLine cost)=>cost.Kind switch
    {
        LocalSelfLoopKind.Item=>row with {Material=cost.Item,MaterialCount=cost.Count},LocalSelfLoopKind.Gold=>row with {Gold=cost.Count},_=>row
    };
    private static uint Icon(LocalSelfLoopLine line)=>line.Kind switch{LocalSelfLoopKind.Item=>line.Item,LocalSelfLoopKind.Gold=>GoldIcon,_=>CeraIcon};
    public static string Text(LocalSelfLoopLine line)=>line is {Kind:LocalSelfLoopKind.Item or LocalSelfLoopKind.Gear,Count:1}?line.Name:$"{line.Name} ×{line.Count:N0}";

    private byte[] Offers()
    {
        page=Page.Offers;reward=null;step++;shown=[];
        var rows=new List<LocalSelfLoopRow>{new(true,Back,step,BackIcon,"返回商店"),new(true,Add,step,PageIcon,"【上架新商品】")};
        foreach(var row in shop.Offers())
        {
            shown[(uint)row.Id]=row.OnSale;
            rows.Add(new(true,(uint)row.Id,step,Icon(row.Reward),$"{(row.OnSale?"[上架中]":"[已下架]")}{Text(row.Reward)}←{Text(row.Cost)}"));
        }
        return LocalSelfLoopPackets.Shelf("上架和下架",rows);
    }
    private byte[] Choices(Page next,LocalAssetsSnapshot assets)
    {
        page=next;step++;
        var rows=new List<LocalSelfLoopRow>{new(true,Back,step,BackIcon,"返回，不上架"),
            new(true,Cera,step,CeraIcon,$"点券（1 份 = {CeraUnit}）"),new(true,Gold,step,GoldIcon,"金币（1 份 = 1 万）")};
        rows.AddRange(Bag(assets).Where(row=>next==Page.Reward||row.Kind==LocalItemKind.Stackable).Select(row=>new LocalSelfLoopRow(true,row.TemplateId,step,row.TemplateId)));
        return LocalSelfLoopPackets.Shelf(next==Page.Reward?"玩家得到什么":"玩家交什么",rows);
    }
    private static IEnumerable<LocalItemTemplate> Bag(LocalAssetsSnapshot assets)=>LocalItemRules.All(assets)
        .Where(row=>row.Location==(row.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(row.Template)))
        .OrderBy(row=>row.Template.Kind==LocalItemKind.Stackable?0:1).ThenBy(row=>row.Slot).Select(row=>row.Template).DistinctBy(row=>row.TemplateId);

    /// <summary>GM 点了一格。返回要显示的下一页和一句提示。调用前必须已经确认有上架权限。</summary>
    public (byte[] Shelf,string? Say) Pick(LocalSelfLoopPick pick,LocalAssetsSnapshot assets)
    {
        // 连点或旧页面的点击不算数，重新发当前页。
        if(pick.Version!=step)return (page switch{Page.Offers=>Offers(),Page.Reward or Page.Cost=>Choices(page,assets),_=>Shop(true)},null);
        switch(page)
        {
            case Page.Shop:return pick.Key==Manage?(Offers(),"点商品的“购买”就能上架或下架。"):(Shop(true),null);
            case Page.Offers:
                if(pick.Key==Back)return (Shop(true),null);
                if(pick.Key==Add)return (Choices(Page.Reward,assets),"第 1 步：选玩家能得到什么，数量就是每次给多少。");
                if(!shown.TryGetValue(pick.Key,out bool was)||shop.Offers().FirstOrDefault(row=>row.Id==pick.Key) is not {} offer)return (Offers(),"这件商品已经删除。");
                shop.SaveOffer(offer with {OnSale=!was});
                return (Offers(),$"{(was?"已下架":"已上架")}：{Text(offer.Cost)} → {Text(offer.Reward)}");
            default:
                if(pick.Key==Back)return (Offers(),null);
                if(Line(pick,assets) is not {} line)return (Choices(page,assets),"数量不对，请重新选。");
                if(page==Page.Reward){reward=line;return (Choices(Page.Cost,assets),$"给玩家 {Text(line)}。第 2 步：选玩家要交什么，数量就是每次收多少。");}
                string say=Sell(line,reward!);
                return (Offers(),say);
        }
    }
    private LocalSelfLoopLine? Line(LocalSelfLoopPick pick,LocalAssetsSnapshot assets)
    {
        ulong count=pick.Times*(ulong)(pick.Key==Cera?CeraUnit:pick.Key==Gold?GoldUnit:1);
        if(count is 0 or >int.MaxValue)return null;
        if(pick.Key==Cera)return new(LocalSelfLoopKind.Cera,0,"点券",(uint)count);
        if(pick.Key==Gold)return new(LocalSelfLoopKind.Gold,0,"金币",(uint)count);
        if(Bag(assets).FirstOrDefault(row=>row.TemplateId==pick.Key) is not {} item)return null;
        if(item.Kind!=LocalItemKind.Stackable&&(page==Page.Cost||count>LocalSelfLoopRules.MaximumPieces))return null;
        return new(LocalSelfLoopKind.Item,item.TemplateId,Name(item.TemplateId),(uint)count);
    }
    private string Sell(LocalSelfLoopLine cost,LocalSelfLoopLine reward)
    {
        static bool Same(LocalSelfLoopLine a,LocalSelfLoopLine b)=>a.Kind==b.Kind&&a.Item==b.Item&&a.Count==b.Count;
        // 一模一样的商品只重新上架，不重复添加。
        if(shop.Offers().FirstOrDefault(row=>Same(row.Cost,cost)&&Same(row.Reward,reward)) is {} old)
        {if(old.OnSale)return "一样的商品已经在架上。";shop.SaveOffer(old with {OnSale=true});}
        else shop.SaveOffer(new(0,0,true,0,cost,reward,LocalSelfLoopLimit.None,0));
        return $"已上架：{Text(cost)} → {Text(reward)}";
    }
}
