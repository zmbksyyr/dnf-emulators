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
            && !BladeSongConsume(inv,10312874,27,new())))return null;
        return SaveSeason(row,st,inv);
    }

    public sealed partial class MineZone
    {
        public int Factory {get;set;}=1;
        public List<int> Units {get;set;}=[1,1,1,1];
        public long Since {get;set;}
        public long BoostUntil {get;set;}
        public int Stored {get;set;}
        public int Remainder {get;set;}
        public int Capacity=>500*Factory;
        public int Rate=>Units.Sum()*4;
        public void Produce(long now)
        {
            if(Since<=0)Since=now;
            if(now<=Since)return;
            long elapsed=Math.Min(86400,now-Since);
            long bonus=Math.Clamp(BoostUntil-Since,0,elapsed);
            long value=(elapsed+bonus)*Rate+Remainder;
            Stored=(int)Math.Min(Capacity,Stored+value/60);
            Remainder=Stored==Capacity?0:(int)(value%60);
            Since=now;
        }
    }
    public sealed class MineState
    {
        public int Coal {get;set;}
        public List<MineZone> Zones {get;set;}=new();
        // V34 mission order. Older saves received daily, odd-zone and square
        // factory milestones immediately. Never reissue those on a query.
        public (byte Type,int Progress,int Goal,bool Paid) Mission(SeasonState st,int i)
        {
            int C(string key)=>st.Counts.GetValueOrDefault(key);
            bool paid=C("fest/mine-paid/"+i)>0;
            if(i<4){
                string key=i switch{0=>"start",1=>"buff",2=>"collect",_=>"special"};
                int done=C("d/mine/"+key);
                return ((byte)(i switch{0=>1,1=>2,2=>6,_=>7}),i<2?done:C("d/mine/"+key+"Count"),i<2?1:3,done>0);
            }
            if(i<9)return (3,Zones.Count,2*(i-4)+1,paid||(i>4&&Zones.Count>=2*(i-4)+1));
            if(i<19){
                int n=i-8;
                return (4,Zones.Sum(z=>z.Units.Sum(u=>Math.Max(0,u-1))),3*n*(n+5),paid);
            }
            int goal=(i-18)*(i-18);
            return (5,C("fest/upgrades"),goal,C("fest/upgrades")>=goal);
        }
        public bool Claim(SeasonState st,int index)
        {
            if(index is <4 or >=29)return false;
            var m=Mission(st,index);
            if(m.Paid||m.Progress<m.Goal||!st.Take("fest/mine-paid/"+index))return false;
            st.Grant(490023733,50);Festival.Bump(st,"fest/tiger-coins",50);
            return true;
        }
        public void Run(SeasonState st,string code,int zone,int unit,long now)
        {
            void Need(bool value){if(!value)throw new InvalidDataException("请检查晶炭、矿区等级和今天的可用次数");}
            void Spend(int price){Need(price>0&&Coal>=price);Coal-=price;}
            void Coins(int qty){st.Grant(490023733,qty);Festival.Bump(st,"fest/tiger-coins",qty);}
            void Daily(string key,int qty){if(st.Take("d/mine/"+key))Coins(qty);}
            bool created=Zones.Count==0;
            if(created){Need(code=="mine-collect");Zones.Add(new(){Since=now});}
            foreach(var area in Zones)area.Produce(now);
            Need(zone>=0 && zone<Zones.Count);
            var z=Zones[zone];
            switch(code)
            {
                case "mine-collect":
                    Daily("start",10);
                    for(int i=0;i<Zones.Count;i++)
                    {
                        var a=Zones[i]; if(a.Stored<=0)continue;
                        Coal=checked(Coal+a.Stored);
                        if(a.Stored>=60 && st.Take("d/mine/zone/"+i,5))
                        {
                            st.Grant(i<5?490023731:490023732);
                            if(Festival.Bump(st,"d/mine/specialCount")==3)Daily("special",20);
                        }
                        a.Stored=0;
                        if(Festival.Bump(st,"d/mine/collectCount")==3)Daily("collect",10);
                    }
                    break;
                case "mine-up":
                    Need(z.Factory<Math.Max(4+zone,3+2*zone));
                    Spend(200*z.Factory);z.Factory++;z.Units.Add(1);
                    int upgrades=Festival.Bump(st,"fest/upgrades");
                    if(upgrades<=100 && Math.Sqrt(upgrades)%1==0)Coins(50);
                    break;
                case "mine-unit":
                    Need(unit>=0&&unit<z.Units.Count&&z.Units[unit]<9);
                    Spend(50*z.Units[unit]);z.Units[unit]++;break;
                case "mine-unlock":
                    Need(zone==Zones.Count-1&&zone<9&&z.Factory>=4+zone);
                    Spend(500*(zone+1)); Zones.Add(new(){Since=now});
                    if(Zones.Count%2==1)Coins(50);break;
                case "mine-buff":
                    Need(now>=z.BoostUntil);Spend(100);z.BoostUntil=now+1800;Daily("buff",10);break;
                case "mine-smelt":
                    Need(st.Take("d/mine/forge",Zones.Count>=6?10:5));Spend(1000);
                    int item=new[]{490023720,490023721,490023722,490023723,490023724,490023725,0,0,0,0}[Random.Shared.Next(10)];
                    if(item==0)Coal=checked(Coal+1250);else st.Grant(item);
                    break;
                default:throw new InvalidDataException("无效的矿区操作");
            }
        }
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
