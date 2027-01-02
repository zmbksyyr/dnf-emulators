namespace Serve100.Game;

public static partial class LocalElfFestival
{
    public const uint Bhan=400001420,BhanShop=400000239,Mark=490026303;
    public static bool SanctuaryDungeon(uint id)=>id is >=400002112 and <=400002117;
    // 典藏 1.7 Sanctuary.CanEnter，普通关须已交剧情任务。这里不替副本执行器决定入场与扣次。
    public static bool SanctuaryEligible(uint dungeon,byte difficulty,int level,long fame,int week,
        Func<ushort,bool> done,Func<ushort,bool> accepted)
    {
        if(!SanctuaryDungeon(dungeon)||level<100||!done(17000)||week is <0 or >2)return false;
        bool story=dungeon<400002115;
        int stage=(int)dungeon-(story?400002112:400002115);
        ushort quest=(ushort)(17001+stage);
        if(stage>week||done(quest)==story)return false;
        if(story)return difficulty==0&&accepted(quest);
        return difficulty<=2&&fame>=(difficulty switch {0=>5000,1=>10000,_=>13000});
    }
    // 只验证终点事件，不把剧情退场或隐藏房普通怪当作击杀。
    public static bool SanctuaryBoss(uint dungeon,byte maze,uint map,uint monster)
    {
        if(!SanctuaryDungeon(dungeon)||maze>1||maze==1&&dungeon<400002115)return false;
        uint finish=maze==0?400006471+(dungeon-400002112)*6:400006507+(dungeon-400002115)*6;
        uint boss=maze==1?109013890u:dungeon switch
        {
            400002112=>109014009u,400002113=>407004419u,400002114=>109013885u,
            400002115=>109013881u,400002116=>109014572u,_=>407004417u
        };
        return map==finish&&monster==boss;
    }
    private sealed partial record Festival
    {
        public Dictionary<uint,ShopCount> SanctuaryPurchases { get; init; }=new();
    }

    // 典藏 1.7 ActivityControl.MayPeriod 将圣域设为第 14 天，最后阶段开放三道门。
    // 仅客户端开放日期，剧情和普通关的切换取角色真实交付记录。
    public static byte[] SanctuaryDoors(Func<int,bool> done,int week=2)
    {
        var data=new byte[36];
        for(int i=0;i<3;i++)
        {
            int dungeon=(done(17001+i)?400002115:400002112)+i;
            BitConverter.GetBytes(dungeon).CopyTo(data,4*i);
            BitConverter.GetBytes(week>=i&&week<=2?1:0).CopyTo(data,12+4*i);
        }
        return data;
    }

    private static Festival BuySanctuary(Festival s,uint item,int quantity,int day,List<(uint Item,int Count)> costs)
    {
        // 1.7 的 SanctuaryRelease 没有封装自选盒对应的完整装备包，不能只凭 STK 扣 600 枚。
        int price=item switch {490026352=>3,490026420=>120,
            490026540=>throw Invalid("当前缺少圣域自选盒装备资源，未扣除圣域之痕。"),_=>throw Invalid()};
        if(quantity<=0||quantity>int.MaxValue/price)throw Invalid();
        if(item==490026420)
        {
            int week=(day-3)/7;
            if(quantity!=1||s.SanctuaryPurchases.GetValueOrDefault(item)?.Period>=week)
                throw Invalid("该商品每周只能兑换一件。");
            s=s with {SanctuaryPurchases=new(s.SanctuaryPurchases){[item]=new(week,1)}};
        }
        costs.Add((Mark,price*quantity));
        return s;
    }
}
