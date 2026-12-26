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
    private ushort jobs=ushort.MaxValue;
    private Dictionary<uint,bool> shown=[];
    private Dictionary<uint,(LocalSelfLoopOffer Rule,ImmutableArray<LocalItemAsset> Gear,uint Sets)> gear=[];

    public byte[] Shop(bool manager)
    {
        page=Page.Shop;reward=null;
        var rows=new List<LocalSelfLoopRow>();
        if(manager)rows.Add(new(true,Manage,++step,PageIcon,"【管理】上架和下架"));
        var tags=shop.Tags();
        foreach(var row in shop.Offers().Where(row=>row is {OnSale:true,Recipe:false}))
            rows.Add(Priced(new(false,(uint)row.Id,row.Version,Icon(row.Reward),Text(row.Reward)+(row.Cost.Kind==LocalSelfLoopKind.Cera?$"（交 {Text(row.Cost)}）":"")
                +(row.Limit==LocalSelfLoopLimit.None?"":$"（{Limits[(int)row.Limit]}限 {row.LimitCount} 次）"))
                {Tag=(byte)(Array.FindIndex(tags,tag=>tag.Id==row.Tag)+1),Jobs=row.Jobs},row.Cost));
        // 有分职业的商品才列职业，否则下拉里选什么都一样。
        return LocalSelfLoopPackets.Shelf("自循环商店",rows,tags.Select(tag=>tag.Name).ToArray(),
            rows.Any(row=>row.Jobs!=ushort.MaxValue)?GmWebService.JobNames:null);
    }
    public bool Recycling=>page==Page.Recycle;
    /// <summary>每条配方一格。要交装备的，背包里每凑齐一份就有一格，几份时最前面多一格全部回收。</summary>
    public (byte[] Shelf,string? Say) Recycle(LocalAssetsSnapshot assets)
    {
        page=Page.Recycle;reward=null;step++;gear=[];
        var rules=shop.Offers().Where(row=>row is {OnSale:true,Recipe:true}).ToArray();
        var pieces=LocalItemRules.All(assets).Where(LocalSelfLoopRules.Untouched).OrderBy(row=>row.Slot).ToArray();
        // 单独给一件装备定了价，就不再按品质收。
        var priced=rules.Where(row=>row.Extra.IsEmpty&&row.Cost.Kind==LocalSelfLoopKind.Gear).Select(row=>row.Cost.Item).ToHashSet();
        var rows=new List<LocalSelfLoopRow>();
        void Cell(LocalSelfLoopOffer rule,ImmutableArray<LocalItemAsset> gives,uint sets,string head="")
        {
            uint key=RecycleKey+(uint)rows.Count;gear[key]=(rule,gives,sets);
            LocalSelfLoopLine Whole(LocalSelfLoopLine line)=>LocalSelfLoopRules.Total(line,sets);
            // 第一种材料和金币用原版价格栏显示，其余写在名字里。
            var material=rule.Costs.FirstOrDefault(row=>row.Kind==LocalSelfLoopKind.Item);var coins=rule.Costs.FirstOrDefault(row=>row.Kind==LocalSelfLoopKind.Gold);
            string from=string.Join('+',rule.Costs.Where(row=>row!=material&&row!=coins)
                .Select(row=>row.Kind==LocalSelfLoopKind.Gear&&row.Item<LocalSelfLoopRules.Grades.Length&&sets==1?Name(gives[0].Template.TemplateId):Text(Whole(row))));
            rows.Add(new(false,key,step,gives.IsEmpty?Icon(rule.Reward):gives[0].Template.TemplateId,
                $"{head}{Text(Whole(rule.Reward))}{(rule.Chance<LocalSelfLoopRules.Certain?$"（{rule.Chance/100m:0.##}%）":"")}{(from==""?"":" ← "+from)}",
                coins is null?0:Whole(coins).Count,material?.Item??0,material is null?0:Whole(material).Count));
        }
        foreach(var rule in rules)
        {
            var wanted=rule.Costs.Where(row=>row.Kind==LocalSelfLoopKind.Gear).ToArray();
            if(wanted.Length==0){Cell(rule,[],1);continue;}
            bool grade=wanted[0].Item<LocalSelfLoopRules.Grades.Length;
            var match=wanted.Select(need=>pieces.Where(row=>grade?rarity?.Invoke(row.Template.TemplateId)==(int)need.Item&&!priced.Contains(row.Template.TemplateId)
                :row.Template.TemplateId==need.Item).ToArray()).ToArray();
            int sets=wanted.Select((need,n)=>match[n].Length/(int)need.Count).Min();
            ImmutableArray<LocalItemAsset> Part(int from,int many)=>wanted.SelectMany((need,n)=>match[n].Skip(from*(int)need.Count).Take(many*(int)need.Count)).ToImmutableArray();
            if(sets>1)Cell(rule,Part(0,sets),(uint)sets,$"【全部 {sets} {(rule.Extra.IsEmpty&&wanted[0].Count==1?"件":"份")}】");
            for(int n=0;n<sets;n++)Cell(rule,Part(n,1),1);
            // 指定装备没凑齐也列出来，让玩家知道要攒什么。
            if(sets==0&&!grade)Cell(rule,[],1);
        }
        return (LocalSelfLoopPackets.Shelf("装备回收",rows),rules.Length==0?"GM 还没有设置回收。":rows.Count==0?"背包里没有可以回收的装备。":null);
    }
    /// <summary>玩家点的那一格当时对应哪条规则、哪几件装备、几份。旧页面返回空。</summary>
    public (LocalSelfLoopOffer Rule,ImmutableArray<LocalItemAsset> Gear,uint Sets)? Recycled(uint key,uint version)
        =>page==Page.Recycle&&version==step&&gear.TryGetValue(key,out var hit)?hit:null;
    private string Name(uint item)=>names?.Invoke(item)??$"物品 #{item}";
    private static readonly string[] Limits=["","每天","每周","每月","总共"];
    private static LocalSelfLoopRow Priced(LocalSelfLoopRow row,LocalSelfLoopLine cost)=>cost.Kind switch
    {
        LocalSelfLoopKind.Item=>row with {Material=cost.Item,MaterialCount=cost.Count},LocalSelfLoopKind.Gold=>row with {Gold=cost.Count},_=>row
    };
    private static uint Icon(LocalSelfLoopLine line)=>line.Kind switch{LocalSelfLoopKind.Item=>line.Item,LocalSelfLoopKind.Gold=>GoldIcon,_=>CeraIcon};
    private static string Text(LocalSelfLoopLine line)=>LocalSelfLoopRules.Text(line);

    private byte[] Offers()
    {
        page=Page.Offers;reward=null;step++;shown=[];
        var rows=new List<LocalSelfLoopRow>{new(true,Back,step,BackIcon,"返回商店"),new(true,Add,step,PageIcon,"【上架新商品】")};
        foreach(var row in shop.Offers())
        {
            shown[(uint)row.Id]=row.OnSale;
            rows.Add(new(true,(uint)row.Id,step,Icon(row.Reward),$"{(row.OnSale?"[上架中]":"[已下架]")}{Text(row.Reward)}←{LocalSelfLoopRules.Text(row.Costs)}"));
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
                return (Offers(),$"{(was?"已下架":"已上架")}：{LocalSelfLoopRules.Text(offer.Costs)} → {Text(offer.Reward)}");
            default:
                if(pick.Key==Back)return (Offers(),null);
                if(Line(pick,assets) is not {} line)return (Choices(page,assets),"数量不对，请重新选。");
                if(page==Page.Reward)
                {
                    reward=line;jobs=Bag(assets).FirstOrDefault(row=>line.Kind==LocalSelfLoopKind.Item&&row.TemplateId==line.Item)?.UsableJobs??ushort.MaxValue;
                    return (Choices(Page.Cost,assets),$"给玩家 {Text(line)}。第 2 步：选玩家要交什么，数量就是每次收多少。");
                }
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
        if(shop.Offers().FirstOrDefault(row=>!row.Recipe&&Same(row.Cost,cost)&&Same(row.Reward,reward)) is {} old)
        {if(old.OnSale)return "一样的商品已经在架上。";shop.SaveOffer(old with {OnSale=true});}
        else shop.SaveOffer(new(0,0,true,0,cost,reward,LocalSelfLoopLimit.None,0){Jobs=jobs});
        return $"已上架：{Text(cost)} → {Text(reward)}";
    }
}
