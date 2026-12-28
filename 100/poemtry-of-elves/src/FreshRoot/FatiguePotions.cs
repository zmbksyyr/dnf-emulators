using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Match the existing N528 packet. Entries are uses, not remaining charges.
    private byte[] DailyPotionUses(CharRow row)
    {
        var season=_store.GetSeason(row.AccountId);
        if(season.Day!=CharStore.FatigueDay(DateTimeOffset.UtcNow))return [0,0,0];
        var result=new List<byte>{0};
        foreach(var id in CharStore.LimitedFatigueIds)
        {
            int count=season.Counts.GetValueOrDefault($"d/pass21/potion/{row.Id}/{id}");
            if(count<=0)continue;
            result[0]++;
            Wire.PutU32(result,(uint)id);
            result.Add((byte)Math.Min(255,count));
        }
        result.AddRange(new byte[]{0,0});
        return result.ToArray();
    }
    private async Task ProjectFatiguePotionAsync(Stream stream, GameSession s, long itemId)
    {
        if (CharStore.FatiguePotionAmount(itemId) > 0)
            await SendAsync(stream, s, 0, 36, FatiguePacketFor(s), "use-fatigue36");
        if(s.Selected!=null && Array.IndexOf(CharStore.LimitedFatigueIds,itemId)>=0)
            await SendAsync(stream,s,0,528,DailyPotionUses(s.Selected),"daily-potion528");
    }
}

public sealed partial class CharStore
{
    // V34 [add fatigue], [total usable count] and strict "不足" threshold.
    private static readonly Dictionary<long,(int Points,int Limit,bool Strict)> LimitedFatigue=new(){
        [416]=(50,3,false),
        [2680786]=(5,1,false),
        [2682613]=(1,3,false),
        [2682615]=(30,3,false),
        [2683400]=(50,3,false),
        [2749834]=(1,3,false),
        [2749835]=(5,3,false),
        [2749836]=(10,3,false),
        [2749837]=(20,3,false),
        [10000541]=(30,1,false),
        [10007405]=(50,3,true),
        [10007701]=(30,1,true),
        [10007904]=(50,3,true),
        [10007979]=(30,1,true),
        [10007980]=(50,1,true),
        [10008144]=(20,1,true),
        [10008145]=(50,1,true),
        [10008429]=(30,1,true),
        [10008473]=(30,1,false),
        [10099892]=(30,1,false),
        [10147585]=(30,1,false),
        [10162920]=(30,1,false),
        [10162921]=(60,1,false),
        [10162922]=(90,1,false),
        [10164964]=(100,1,false),
        [10164968]=(30,1,false),
        [10314841]=(50,1,false),
        [10318285]=(30,1,false),
        [10318287]=(50,1,false),
        [10318288]=(100,1,false),
        [10318289]=(156,1,false),
        [490000031]=(156,1,false),
        [490000108]=(156,1,false),
        [490000121]=(156,1,false),
        [490001383]=(10,1,true),
        [490001458]=(1,1,false),
        [490001937]=(10,3,false),
        [490001940]=(50,3,false),
        [490001941]=(20,3,false),
        [490001942]=(5,3,false),
        [490002419]=(30,1,false),
        [490002849]=(1,1,false),
        [490003268]=(30,1,false),
        [490005775]=(1,1,false),
        [490006918]=(1,1,false),
        [490016156]=(30,1,false),
        [490016985]=(30,1,false),
        [490023683]=(30,1,false),
        [490025830]=(30,1,false),
        [490700065]=(30,1,false),
        [490700163]=(30,1,false),
        [490700192]=(30,1,true),
        [490700193]=(50,1,true),
        [490701704]=(10,1,false),
        [490709304]=(30,1,true),
        [490709305]=(50,1,true),
    };
    internal static readonly long[] LimitedFatigueIds=LimitedFatigue.Keys.OrderBy(id=>id).ToArray();
    internal static int FatiguePotionAmount(long itemId) => itemId switch
    {
        490706432 => 10,
        490706433 => 30,
        490023683 or 490025830 => 30, // 成长加速作战 抗疲劳秘药 (30点)
        490709073 or 490709305 or 490007909 => 50,
        490709304 => 30,
        _ => LimitedFatigue.GetValueOrDefault(itemId).Points
    };

    private static (int Level,int Delay,string Key) PotionUsage(long item)
    {
        // V34 fallback for installations using the embedded item snapshot.
        int level=item switch {490016985=>85, 490701704 or 490007909=>50, _=>1};
        int delay=item switch
        {
            490007909=>0,490000108=>86400000,
            10000541 or 10099892 or 10147585 or 10162920 or 10162921 or 10162922 or 10164964 or 10164968
                or 10314841 or 10318285 or 10318287 or 10318288 or 10318289 or 490000031 or 490000121
                or 490001458 or 490002849 or 490003268 or 490005775 or 490006918 or 490016156=>10000,
            _=>1000
        };
        int group=0;
        if(PvfResources.TryReadByListId("list/stackable.lst",(uint)item,out _,out var script))
        {
            level=PvfParse.Int(script,"minimum level",level);
            delay=PvfParse.Int(script,"cool time",delay);
            group=PvfParse.Int(script,"cooltime group");
        }
        return (level,delay,group>0?$"group/{group}":item.ToString());
    }

    // 扣减 + 加疲劳，同一事务提交；超出上限或已满返回 null 由调用方回失败 ACK。
    internal CharRow? UseFatiguePotion(CharRow row, int slot, long itemId)
    {
        var inv = GetInventory(row);
        int i = inv.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (i < 0) return null;
        var now=DateTimeOffset.UtcNow;
        var rule=PotionUsage(itemId);
        if(row.Level<rule.Level || !GearSlotsOpen(row,slot))return null;
        long timestamp=now.ToUnixTimeMilliseconds();
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(rule.Delay>0)
        {
            const string field="fatigue_potion_cooldowns";
            if(root[field]==null)root[field]=new JsonObject();
            var timers=root[field].AsObject();
            if(timers[rule.Key]?.GetValue<long>()>timestamp)return null;
            foreach(var key in timers.Where(x=>x.Value?.GetValue<long>()<=timestamp).Select(x=>x.Key).ToArray())
                timers.Remove(key);
            timers[rule.Key]=timestamp+rule.Delay;
        }
        var item = inv[i];
        inv.RemoveAt(i);
        if (item.Count > 1) inv.Add((slot, itemId, item.Count - 1));
        string state = WithInventory(root.ToJsonString(), inv);
        int amount = FatiguePotionAmount(itemId);
        int fatigue = GetFatigue(row);
        // PVF 要求当前疲劳严格低于 146 / 126 / 106，且不能超出角色上限。
        var limited=LimitedFatigue.GetValueOrDefault(itemId);
        if(amount<=0 || ((limited.Limit==0||limited.Strict) && fatigue+amount>=156)
            || fatigue+amount>GetFatigueLimit(row))return null;
        if(limited.Limit>0){
            var st=GetSeason(row.AccountId);st.Reset(now);
            if(!st.Take($"d/pass21/potion/{row.Id}/{itemId}",limited.Limit))return null;
            return CommitSeasonState(row,st,row with{StateJson=WithFatigue(state,fatigue+amount)},0);
        }
        return CommitCharacterState(row, WithFatigue(state, fatigue + amount));
    }
}