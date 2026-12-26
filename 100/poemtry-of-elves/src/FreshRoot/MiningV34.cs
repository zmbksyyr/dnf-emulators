using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed partial class MineZone
    {
        public int Factory {get;set;}=1;
        public List<int> Units {get;set;}=[1,1,1,1];
        public long Since {get;set;}
        public long BoostUntil {get;set;}
        public int Stored {get;set;}
        public long SpecialSince {get;set;}
        public string SpecialDay {get;set;}="";
        internal void ResetSpecialDay(SeasonState st,long now)
        {
            if(SpecialDay==st.Day)return;
            // FatigueDay rolls at 06:00 UTC+8. Keep time earned since that boundary.
            long boundary=now-(now+7200)%86400;
            SpecialSince=Math.Max(SpecialSince,boundary);
            SpecialDay=st.Day;
        }
        internal const int SpecialPeriod=1080, DailyLimit=5;
        internal (int Ready,int Used,int Wait) Special(SeasonState st,int zone,long now)
        {
            int used=Math.Clamp(st.Counts.GetValueOrDefault("d/mine/zone/"+zone),0,DailyLimit);
            long elapsed=Math.Max(0,now-(SpecialSince>0?SpecialSince:Since>0?Since:now));
            int ready=(int)Math.Min(DailyLimit-used,elapsed/SpecialPeriod);
            return (ready,used,used+ready==DailyLimit?0:SpecialPeriod-(int)(elapsed%SpecialPeriod));
        }
        public int Remainder {get;set;}
        // V34 aiolitemining.evt: storage, hundredths of ore per second and additive buffs.
        private static readonly int[] Storage = [2880,3600,4320,10080,11520,19440,21600,31680,34560,46800,50400,64800,69120,85680,90720,109440,115200,136080,142560,165600,172800];
        private static readonly int[] Output = [10,12,14,17,20,24,30,35,42];
        internal static readonly (int Seconds, int Percent, int Price)[] Buffs = [(600,5,25),(1800,10,500),(3600,20,5000)];
        public long[] BuffEnds {get;set;} = new long[3];
        public double Fraction {get;set;}
        public int Capacity=>Storage[Math.Clamp(Factory-1,0,Storage.Length-1)];
        public float PerSecond(int zone)
        {
            float rate=0;
            foreach(int level in Units.Take(Math.Clamp(Factory+3,4,24)))
                rate+=(zone+1)*(Output[Math.Clamp(level,1,9)-1]*0.01f);
            return rate;
        }
        public int Hourly(int zone,long now)
        {
            float factor=BoostUntil>now?2f:1f;
            for(int k=0;k<3;k++)if(BuffEnds[k]>now)factor+=Buffs[k].Percent*0.01f;
            return (int)(PerSecond(zone)*factor*60f*60f);
        }
        public void Produce(long now,int zone=0)
        {
            if(Since<=0)Since=now;
            if(SpecialSince<=0)SpecialSince=Since;
            if(now<=Since)return;
            // Even the slowest valid zone fills in less than one day.
            long elapsed=Math.Min(86400,now-Since);
            long weighted=100*elapsed+100*Math.Clamp(BoostUntil-Since,0,elapsed);
            for(int k=0;k<3;k++)
                weighted+=Buffs[k].Percent*Math.Clamp(BuffEnds[k]-Since,0,elapsed);
            // Old saves keep a fraction in sixtieths. Convert it once, without repricing collected ore.
            double value=Stored+Fraction+Remainder/60d+weighted*(double)PerSecond(zone)/100d;
            Remainder=0;
            Stored=(int)Math.Min(Capacity,value);
            Fraction=Stored==Capacity?0:value-Stored;
            Since=now;
        }
    }
    public sealed class MineState
    {
        // V34 2030057 aiolitemining.evt. Save levels are one-based, packet indices zero-based.
        private static readonly int[] FactoryCost = [0,500,1000,5000,5000,10000,10000,30000,30000,50000,50000,100000,100000,150000,150000,200000,200000,300000,300000,500000,500000];
        private static readonly int[] UnitCost = [0,100,200,300,400,1000,2000,3200,4400];
        private static readonly int[] AreaCost = [0,4000,15000,37000,72000,122000,191000,282000,397000,540000];
        private static readonly int[] Yield = [1,2,2,3,3,1,2,2,3,3];
        private static readonly (int Weight,int Item)[] Furnace = [
            (20000,490023726),(15000,490023727),(15000,490023728),(5000,490023729),
            (10000,490023719),(10000,490023720),(10000,490023721),(4600,490023722),
            (10000,490023723),(300,490023724),(100,490023725)];
        public int Coal {get;set;}
        public List<MineZone> Zones {get;set;}=[];
        public bool ManualClaims {get;set;}
        public long StartedAtMs {get;set;}
        public bool Running => StartedAtMs>0;

        public void Initialize(SeasonState st)
        {
            if(Zones.Count==0){
                Zones.Add(new());
                Coal=2000;
            }
            if(ManualClaims)return;
            // Old servers paid these milestones at completion, before any claim packet.
            for(int i=0;i<29;i++){
                var m=Mission(st,i);
                if(m.Paid)st.Counts[PaidKey(i)]=1;
            }
            ManualClaims=true;
        }
        private static string PaidKey(int i)=>(i<4?"d/mine/paid/":"fest/mine-paid/")+i;
        public (byte Type,int Progress,int Goal,bool Paid) Mission(SeasonState st,int i)
        {
            int C(string key)=>st.Counts.GetValueOrDefault(key);
            bool paid=C(PaidKey(i))>0;
            if(i<4){
                string key=i switch{0=>"start",1=>"buff",2=>"collect",_=>"special"};
                int done=C("d/mine/"+key);
                return ((byte)(i switch{0=>1,1=>2,2=>6,_=>7}),i<2?done:C("d/mine/"+key+"Count"),i<2?1:3,paid||(!ManualClaims&&done>0));
            }
            if(i<9)return (3,Zones.Count,2*i-7,paid||(!ManualClaims&&i>4&&Zones.Count>=2*i-7));
            if(i<19){
                int n=i-8;
                return (4,Zones.Sum(z=>z.Units.Sum(u=>Math.Max(0,u-1))),3*n*(n+5),paid);
            }
            int goal=(i-18)*(i-18);
            return (5,Zones.Sum(z=>Math.Max(0,z.Factory-1)),goal,paid||(!ManualClaims&&C("fest/upgrades")>=goal));
        }
        public bool Claim(SeasonState st,int index)
        {
            if(index is <0 or >=29 || Zones.Count==0)return false;
            Initialize(st);
            var m=Mission(st,index);
            if(m.Paid||m.Progress<m.Goal||!st.Take(PaidKey(index)))return false;
            int qty=index switch {<3=>10,3=>20,_=>50};
            st.Grant(490023733,qty);
            Festival.Bump(st,"fest/tiger-coins",qty);
            return true;
        }

        // Only advance the active login. A channel transition keeps its running clock.
        public void Advance(SeasonState st,long now,long loginMs=0)
        {
            if(StartedAtMs<loginMs)StartedAtMs=0;
            for(int i=0;i<Zones.Count;i++){
                var z=Zones[i];
                if(Running)z.Produce(now,i);
                z.ResetSpecialDay(st,now);
            }
        }
        public static int FurnaceItem(int roll)
        {
            if(roll>=0)
                foreach(var (weight,item) in Furnace)
                    if((roll-=weight)<0)return item;
            throw new ArgumentOutOfRangeException(nameof(roll));
        }
        private void CollectOre(SeasonState st,MineZone z)
        {
            if(z.Stored<=0)return;
            Coal=checked(Coal+z.Stored);
            z.Stored=0;
            Festival.Bump(st,"d/mine/collectCount");
        }
        private void CollectSpecial(SeasonState st,int i,long now,int count)
        {
            var z=Zones[i];
            if(count<=0||count>z.Special(st,i,now).Ready||!st.Take("d/mine/zone/"+i,MineZone.DailyLimit,count))
                throw new InvalidDataException("没有可领取的特产");
            st.Grant(i<5?490023731:490023732,count*Yield[i]);
            z.SpecialSince+=count*MineZone.SpecialPeriod;
            Festival.Bump(st,"d/mine/specialCount",count);
        }
        public int Run(SeasonState st,string code,int zone,int unit,long now,long loginMs=0)
        {
            void Need(bool value){if(!value)throw new InvalidDataException("请检查晶炭、矿区等级和今天的可用次数");}
            void Spend(int price){Need(price>0&&Coal>=price);Coal-=price;}
            Need(Zones.Count>0||code=="mine-start");
            Initialize(st);
            Advance(st,now,loginMs);
            Need(zone>=0&&zone<Zones.Count);
            var z=Zones[zone];
            switch(code)
            {
                case "mine-start":
                    if(!Running){
                        StartedAtMs=Math.Max(now*1000,loginMs);
                        foreach(var a in Zones){
                            a.SpecialSince=now-(a.SpecialSince>0?Math.Clamp(a.Since-a.SpecialSince,0,MineZone.SpecialPeriod*MineZone.DailyLimit):0);
                            a.Since=now;
                            a.ResetSpecialDay(st,now);
                        }
                    }
                    st.Counts["d/mine/start"]=1;
                    break;
                case "mine-stop": StartedAtMs=0;break;
                case "mine-collect": CollectOre(st,z);break;
                case "mine-special": CollectSpecial(st,zone,Running?now:z.Since,1);break;
                case "mine-all":
                    for(int i=0;i<Zones.Count;i++){
                        var a=Zones[i];
                        CollectOre(st,a);
                        long at=Running?now:a.Since;
                        int n=a.Special(st,i,at).Ready;
                        if(n>0)CollectSpecial(st,i,at,n);
                    }
                    break;
                case "mine-up":
                    Need(z.Factory<3+2*zone);
                    Spend(FactoryCost[z.Factory]);
                    z.Factory++;
                    z.Units.Add(1);
                    break;
                case "mine-unit":
                    Need(unit>=0&&unit<z.Units.Count&&z.Units[unit]<9);
                    Spend(UnitCost[z.Units[unit]]);
                    z.Units[unit]++;
                    break;
                case "mine-unlock":
                    Need(zone==Zones.Count-1&&zone<9&&z.Factory>=3+2*zone);
                    Spend(AreaCost[zone+1]);
                    Zones.Add(new(){Since=now,SpecialSince=now,SpecialDay=st.Day});
                    break;
                case "mine-buff":
                    Need(unit is >=1 and <=3 && now>=z.BoostUntil && now>=z.BuffEnds[unit-1]);
                    var buff=MineZone.Buffs[unit-1];
                    Spend(buff.Price);
                    z.BuffEnds[unit-1]=now+buff.Seconds;
                    st.Counts["d/mine/buff"]=1;
                    break;
                case "mine-smelt":
                    Need(Coal>=1000&&st.Take("d/mine/forge",Zones.Count>=6?10:5));
                    Spend(1000);
                    int item=FurnaceItem(Random.Shared.Next(100000));
                    st.Grant(item);
                    return item;
                default:throw new InvalidDataException("无效的矿区操作");
            }
            return 0;
        }
    }
}
