using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
namespace FreshRoot;

internal sealed record FestivalOffer(ushort Event,string Code,string Name,int Currency,int Price,int Item,int Count=1,int Limit=0,bool Weekly=false);
internal static class FestivalShop
{
    internal static readonly FestivalOffer[] Offers=[
        new(Festival.Explore,"epic","Lv100史诗自选礼盒",490024893,300,490023478,1,2),
        new(Festival.Explore,"book","纯净的黄金增幅书",490024893,250,490023484,1,1),
        new(Festival.Explore,"souls","暴戾搜捕团的灵魂 ×100",490024893,120,10313061,100,3),
        new(Festival.Mining,"stone","时间引导石 ×30",490023731,10,10312874,30),
        new(Festival.Mining,"ore","绝望矿石 ×100",490023733,100,10319615,100,2,true),
        new(Festival.Mining,"amplify","实验型增幅器礼盒",490023733,50,490023709,1,1,true),
        new(Festival.Mining,"purify","纯净的增幅书",490023733,150,490023711,1,2),
        new(Festival.Mining,"rock","希洛克回归之箱",490023732,400,490023698,1,1),
        new(Festival.Road,"thought","次元灵念 ×1",490023767,10,490023768),
        new(Festival.Road,"road-epic","Lv100史诗自选礼盒",490023768,700,490023478),
        new(Festival.Other,"essence","精炼的次元精髓",490024518,10,490024517),
        new(Festival.Other,"soul-bead","魂·异界首饰宝珠（火光）",490024517,90,490025190,1,3),
        new(Festival.Other,"ice-bead","魂·异界首饰宝珠（冰暗）",490024517,90,490025191,1,3),
        new(Festival.Autumn,"basket","金秋特别装扮自选礼盒",490709628,18,490709630,1,1),
        new(Festival.Autumn,"special","次元玄晶神秘礼袋",490709628,2,490709641),
        new(Festival.Autumn,"surprise","金秋惊喜礼盒",490709629,120,490709661),
        new(Festival.Autumn,"badge","梦想白金徽章礼盒",490709629,325,490709657,1,1),
        new(Festival.Autumn,"weapon","金秋特别武器装扮自选礼盒",490709628,4,490709689,1,2),
        new(Festival.Mining,"pet","兰迪宠物礼盒",490023733,100,490023712,1,1),
        new(Festival.Mining,"pet-bead","兰迪宠物宝珠礼盒",490023733,500,490023713,1,1),
        new(Festival.Autumn,"basket-boost","一次性增幅器礼盒 ×10",490709629,25,490709663,1,10),
        new(Festival.Autumn,"basket-stones","时间引导石 ×200",490709629,25,10312874,200,10),
        new(Festival.Dawn,"gent","诺斯匹斯的文书",490023243,1,10313056),
        new(Festival.Dawn,"soul","魂灭结晶",490023244,1,10313057),
        new(Festival.Dawn,"dark","暗魂水晶",490023245,1,10313058),
        new(Festival.Dawn,"group","暴戾搜捕团的灵魂",490023246,1,10313061),
        new(Festival.Dawn,"despair","绝望矿石",490023247,1,10319615),
        new(Festival.Dawn,"fear","恐怖之瞳",490023248,1,10319635),
        new(Festival.Dawn,"night","黑夜残息",490023251,1,10317419)
    ];
    internal static string Key(FestivalOffer x)=>(x.Weekly?"w/":"")+"fest/shop/"+x.Code;
}

public sealed partial class CharStore
{
    internal CharRow EnterRoad(CharRow row,uint id)
    {
        var st=GetSeason(row.AccountId); st.Reset(DateTimeOffset.UtcNow);
        var inv=GetInventory(row);
        if(id==400002062)
        {
            if(!st.Take("d/fest/free",10))return null;
        }
        else if(id!=400002063 || (!inv.Any(i=>i.ItemId==490023771 && i.Count>0)
            && !ConsumeWisdomStones(inv,27)))return null;
        return SaveSeason(row,st,inv);
    }
}

public sealed partial class GameServer
{
    private bool PackAllowed(uint code)
    {
        ushort key=Festival.StoreKey(code);
        return Activities.Active(key) || (code!=1999007 && !Activities.Read().Events.Any(e=>e.Id==key));
    }
}
