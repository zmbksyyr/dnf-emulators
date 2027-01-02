namespace Serve100.Game;

public sealed partial class LocalSideEvents
{
    // GameServer.DestinyTown.InnEventNpc, JourneyBeads.SeriaItemRoom.
    public static bool InEventInn(LocalCharacter actor)=>(actor.Town,actor.Area) is
        (1 or 2 or 3 or 4 or 5 or 17 or 19 or 20 or 21 or 22 or 30 or 31 or 32 or 57 or 59 or 60 or 65 or 67
            or 70 or 81 or 83 or 85 or 93 or 94 or 98 or 117,0) or (18 or 38,1) or (14,3);

    // Prices, quotas, material location 45 and the product grant are owned by
    // LocalNpcPurchaseRules. Only the NPC and town unlocks are activity-specific.
    public static void RequireShop(LocalCharacter actor,LocalNpcBuyCommand request,string? doc)
    {
        var (activity,ports)=(request.Npc,request.Shop) switch
        {
            (400001218,400000158)=>(601,0),
            (400001417,400000238)=>(2637,0),
            (20325,101262)=>(2365,0),
            (400001249,400000187)=>(2557,8),
            (400001262,400000188)=>(2557,7),
            (400001263,400000189)=>(2557,0),
            _=>throw LocalUseItemRules.Refuse("该商店与所选活动商人不匹配。")
        };
        if(!LocalFestivalCalendar.Active((ushort)activity))throw LocalUseItemRules.Refuse("活动未开启。");
        if(activity==2637&&!LocalFestivalAttendanceRules.PandaOffers.Contains(request.Template))
            throw LocalUseItemRules.Refuse("该商品不属于熊猫商店。");
        if(activity==2365&&request.Template is not (490009181 or 490009182 or >=490009185 and <=490009188))
            throw LocalUseItemRules.Refuse("该商品不属于艾莉亚的商店。");
        // chn_dapharah*.npc additionally excludes [hide at town].
        if(!InEventInn(actor)||activity==2557&&actor.Town is 19 or 32 or 57 or 59 or 65 or 67 or 81 or 83 or 85 or 93 or 94 or 98)
            throw LocalUseItemRules.Refuse("请回到赛丽亚旅馆找活动商人。");
        if(ports==0)return;
        var visited=Load(doc).Air2557.Visited;
        if(SideEventCatalog.Ports.Count(p=>visited.Contains(p.Id))<ports)
            throw LocalUseItemRules.Refuse($"请先在大飞空时代解锁 {ports} 个城镇。");
    }

    public static bool IsAirSupply(uint id)=>id is 490022039 or 490022061 or >=490022553 and <=490022556;

    private void Supply(uint id,int day)
    {
        if(!LocalFestivalCalendar.Active(2557)||!IsAirSupply(id))
            throw LocalUseItemRules.Refuse("大飞空时代补给当前不可用。");
        AdvanceFlight(day);
        var f=_state.Air2557;
        if(f.Destination!=0)throw LocalUseItemRules.Refuse("正在自动航行，请等到港后再用。");
        int energy=id switch {490022039=>5,490022556=>10,_=>0};
        int silver=id switch {490022061 or 490022553=>100,490022554=>200,490022555=>300,_=>0};
        if(energy>0&&(f.Using.Length==0||f.Endurance>=f.Capacity))
            throw LocalUseItemRules.Refuse("请先编组舰队并消耗耐久度。");
        if(f.Silver>int.MaxValue-silver)throw LocalUseItemRules.Refuse("银币已到上限。");
        var next=f with {Version=checked(f.Version+1),Silver=f.Silver+silver,Endurance=Math.Min(f.Capacity,f.Endurance+energy)};
        _state=_state with {Air2557=next};
        _dirty=true;
        _messages.Add(energy>0?$"飞空艇 · 耐久度 +{next.Endurance-f.Endurance}，当前 {next.Endurance}/{next.Capacity}。"
            :$"飞空艇 · 银币 +{silver}，当前 {next.Silver}。");
        PublishSky(day,false);
    }
}
