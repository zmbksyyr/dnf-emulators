using System;
using System.Collections.Generic;

namespace FreshRoot;

// Separate from Arad Adventure 2520. Only authoritative server events can update this state.
// Native event 802. State is part of the account season transaction.
public sealed class BladePass2021
{
    public enum Fact { RankS, GoldCard, Fatigue, RecommendedClear, RecommendedKill, Shop, Attendance }
    public string Owner { get; set; } = "";
    public int Character { get; set; }
    public int Experience { get; set; }
    public int Day { get; set; } = -1;
    public int Week { get; set; } = -1;
    public int ShopDay { get; set; } = -1;
    public int LoginDay { get; set; } = -1;
    public int[] Progress { get; set; } = new int[8];
    public int ConfirmedMissions { get; set; }
    // Only new target crossings set a pending bit. Old saves already received
    // their XP on completion and can still confirm the row without a second grant.
    public int PendingMissionXp { get; set; }
    // Designation starts at Lv.1. V34 subtracts the current level threshold from
    // cumulative XP, whereas Experience in the save contains earned XP only.
    private const int LevelStep=600, MaxEarned=39*LevelStep;
    private int CumulativeXp=>Character>0?LevelStep+Math.Clamp(Experience,0,MaxEarned):0;
    public int Level=>CumulativeXp/LevelStep;
    public const int PremiumVoucher=490709322;
    // Report figs. 9 and 10 show this rotation. The random pool is not inferred.
    private static readonly (Fact Action,int Target,int Xp)[] Tasks=[
        (Fact.RankS,2,100),(Fact.GoldCard,1,100),(Fact.Fatigue,10,100),
        (Fact.Attendance,5,2000),(Fact.RecommendedClear,10,700),(Fact.RecommendedKill,150,700),
        (Fact.GoldCard,3,700),(Fact.Shop,3,700)];
    private static readonly (int Item,int Qty)[] PremiumRewards=[(490709320,1),
        (490709307,1),
        (2660671,50),
        (490709306,1),
        (490709323,1),
        (15,5),
        (490709313,5),
        (490709308,1),
        (490709313,5),
        (490709312,1),
        (15,5),
        (490709313,5),
        (490709311,1),
        (490709307,1),
        (490709316,1),
        (100380060,1),
        (490709310,2),
        (490709311,1),
        (490709309,1),
        (490709314,1),
        (10319615,330),
        (10316031,30),
        (10317419,50),
        (490709317,2),
        (490709315,1),
        (10319615,330),
        (10316031,40),
        (10317419,50),
        (10319635,5),
        (490709318,3),
        (10319615,330),
        (10316031,40),
        (10317419,50),
        (10319635,5),
        (490709319,1),
        (10319615,330),
        (10316031,40),
        (10317419,50),
        (10319635,5),
        (490709321,1)];
    public bool Designate(string account,CharRow row){
        if(Character!=0 || row==null || row.Id<=0 || string.IsNullOrEmpty(account) || row.AccountId!=account ||
           row.Job!=11 || (CharStore.GetGrowType(row)&15)!=5)return false;
        Owner=account;Character=row.Id;return true;
    }
    public bool Matches(CharRow row)=>Character>0 && row!=null && row.Id==Character && row.AccountId==Owner;
    public bool RefreshPeriod(DateTimeOffset clock)
    {
        if(Character<=0)return false;
        var date=DateOnly.FromDateTime(clock.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
        int day=date.DayNumber, week=day-((int)date.DayOfWeek+3)%7;
        if(day<Day)return false;
        if(day!=Day){Array.Clear(Progress,0,3);ConfirmedMissions&=~7;PendingMissionXp&=~7;Day=day;}
        if(week!=Week){Array.Clear(Progress,3,5);ConfirmedMissions&=7;PendingMissionXp&=7;Week=week;}
        return true;
    }
    public int Record(CharRow row,DateTimeOffset clock,Fact action,int amount=1)
    {
        if(!Matches(row)||amount<=0||!RefreshPeriod(clock))return 0;
        int day=Day;
        if(action==Fact.Shop){if(ShopDay==day)return 0;ShopDay=day;amount=1;}
        if(action==Fact.Attendance){if(LoginDay==day)return 0;LoginDay=day;amount=1;}
        for(int i=0;i<Tasks.Length;i++){
            var t=Tasks[i];
            if(t.Action!=action||Progress[i]>=t.Target)continue;
            Progress[i]+=Math.Min(amount,t.Target-Progress[i]);
            if(Progress[i]==t.Target)PendingMissionXp|=1<<i;
        }
        return 0; // No XP until C681 confirms the completed task.
    }
    // The transaction owner must check entitlement and persist this key with the inventory grant.
    public (string Key,int Item,int Count)? Reward(CharRow row,int level,bool premium,bool entitled,ISet<string> receipts)
    {
        if(!Matches(row)||level<1||level>Level||(premium&&!entitled))return null;
        string key="bladepass21/"+(premium?"premium/":"free/")+level;
        if(receipts.Contains(key))return null;
        (int item,int count)=premium?PremiumRewards[level-1]:(level%5==0?490709305:490709304,1);
        return (key,item,count);
    }
    public record Parcel(int Item,int Count);
    public Dictionary<string,Parcel> Outbox {get;set;}=new();
    public bool Premium {get;set;}
    public HashSet<string> Receipts {get;set;}=new();
    private static readonly int[] MissionIds=[2,6,11,1,4,5,7,20];
    public bool ConfirmMission(CharRow row,DateTimeOffset now,int page,int id){
        if(!Matches(row)||page is not (0 or 1)||!RefreshPeriod(now))return false;
        int slot=Array.IndexOf(MissionIds,id,page==0?0:3,page==0?3:5);
        if(slot<0||Progress[slot]<Tasks[slot].Target)return false;
        int bit=1<<slot;
        if((ConfirmedMissions&bit)!=0)return true;
        if((PendingMissionXp&bit)!=0 && Experience<MaxEarned)
            Experience=Math.Min(MaxEarned,Experience+Tasks[slot].Xp);
        PendingMissionXp&=~bit;
        ConfirmedMissions|=bit;
        return true;
    }
    public int Claim(CharRow row,int mode,int level,CharStore.SeasonState st){
        if(st.BladePass!=this||st.AccountId!=Owner||!Matches(row)||mode is <0 or >2||level<0||level>Level)return 0;
        int n=0;
        for(int i=1;i<=Level;i++){
            if(level!=0&&i!=level)continue;
            for(int tier=0;tier<=1;tier++){
                if((mode==0?0:1)!=tier)continue;
                var g=Reward(row,i,tier==1,Premium,Receipts);
                if(g is {} grant&&Receipts.Add(grant.Key)){Outbox.Add(grant.Key,new(grant.Item,grant.Count));n++;}
            }
        }
        return n;
    }
    public byte[] Packet(int index,CharRow row){
        var data=new byte[357];
        void Put(int pos,int v)=>BitConverter.GetBytes(v).CopyTo(data,pos);
        data[0]=(byte)(Premium?1:0);
        BitConverter.GetBytes((ushort)Math.Max(1,Level)).CopyTo(data,1);
        Put(3,CumulativeXp);Put(23,index);
        data[27]=(byte)(Matches(row)?1:0);
        data[28]=(byte)(index>=0?1:0);
        for(int i=0;i<8;i++){
            int off=29+i*16;
            Put(off,MissionIds[i]);Put(off+4,Progress[i]);
            // V34 counts state 1 as actionable and excludes state 2 from remaining tasks.
            Put(off+8,Progress[i]<Tasks[i].Target?0:(ConfirmedMissions&(1<<i))==0?1:2);
        }
        // V34 N2089 has two 100-byte tables indexed by level. Slot 0 is unused.
        const int freeBase=157, premiumBase=freeBase+100;
        for(int level=1;level<=40;level++){
            if(Receipts.Contains("bladepass21/free/"+level))data[freeBase+level]=1;
            if(Receipts.Contains("bladepass21/premium/"+level))data[premiumBase+level]=1;
        }
        return data;
    }
}
