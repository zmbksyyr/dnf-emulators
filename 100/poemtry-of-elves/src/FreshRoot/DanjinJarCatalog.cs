using System;
using System.Linq;
using System.Collections.Generic;

namespace FreshRoot;

// 土罐的袖珍罐 (490711015) 开罐奖励表。
// 来源：客户端 Script.pvf etc/chn_luckyboxsystem.etc（2026-12-15 导出）
//   [lucky box type random]         rare 89949 / unique 10000 / epic 50 / mythology 1
//   [lucky box result grade random] 各稀有度下 b/a/s/ss 的权重
//   [result item group]             每个等级的 [item list]：道具ID 数量 权重 标记
// 抽取顺序与客户端一致：先抽稀有度，再抽等级，最后在该等级的 item list 里按权重抽道具。
// 未实现 [treasure gage info] 的保底累计（客户端界面计数，不影响产出）。
public static class DanjinJarCatalog
{
	public const long Notebook=490711013, Key=490711014, Jar=490711015;
    public sealed record Reward(long Item, long Count, string Grade);

	private sealed record Entry(long Item, long Count, long Weight);

	private static readonly string[] GradeNames = { "b", "a", "s", "ss" };

	// [lucky box type random]：rare / unique / epic / mythology
	private static readonly long[] TypeWeights = { 89949L, 10000L, 50L, 1L };

	// [lucky box result grade random]：[稀有度][b,a,s,ss]
	private static readonly long[][] TypeGradeWeights =
	{
		new long[] { 90000L, 9990L, 9L, 1L },
		new long[] { 0L, 99900L, 91L, 9L },
		new long[] { 0L, 0L, 98000L, 2000L },
		new long[] { 0L, 0L, 0L, 100000L }
	};

	// [result item group] 的 4 个 [item list]（b / a / s / ss）
	private static readonly Entry[][] GradeItems =
	{
		new Entry[]
		{
			new Entry(490709560L, 2L, 25000L), new Entry(490709560L, 3L, 10000L),
			new Entry(490708083L, 1L, 10000L), new Entry(490708084L, 1L, 10000L),
			new Entry(490708085L, 1L, 10000L), new Entry(490708086L, 1L, 10000L),
			new Entry(490709283L, 1L, 10000L), new Entry(490708570L, 1L, 5000L),
			new Entry(490708569L, 1L, 5000L), new Entry(490708568L, 1L, 5000L)
		},
		new Entry[]
		{
			new Entry(490709560L, 20L, 20000L), new Entry(490709560L, 40L, 15000L),
			new Entry(490708124L, 1L, 5000L), new Entry(490708088L, 1L, 8000L),
			new Entry(490708089L, 1L, 9000L), new Entry(490708092L, 1L, 9000L),
			new Entry(490708094L, 1L, 3000L), new Entry(490709284L, 1L, 9000L),
			new Entry(490708559L, 1L, 5000L), new Entry(490708560L, 1L, 5000L),
			new Entry(490708561L, 1L, 2500L), new Entry(490708562L, 1L, 2500L),
			new Entry(490708563L, 1L, 1500L), new Entry(490708564L, 1L, 1500L),
			new Entry(490708565L, 1L, 1000L), new Entry(490708566L, 1L, 1000L),
			new Entry(490708090L, 1L, 300L), new Entry(490708093L, 1L, 300L),
			new Entry(490708095L, 1L, 100L), new Entry(490709285L, 1L, 300L),
			new Entry(490708567L, 1L, 1000L)
		},
		new Entry[]
		{
			new Entry(490708096L, 1L, 20000L), new Entry(490708097L, 1L, 30000L),
			new Entry(490708098L, 1L, 5000L), new Entry(490708099L, 1L, 5000L),
			new Entry(490708100L, 1L, 5000L), new Entry(490708101L, 1L, 15000L),
			new Entry(490708102L, 1L, 10000L), new Entry(490708103L, 1L, 5000L),
			new Entry(490708104L, 1L, 5000L)
		},
		new Entry[]
		{
			new Entry(490708105L, 1L, 15000L), new Entry(490708106L, 1L, 15000L),
			new Entry(490708107L, 1L, 20000L), new Entry(490708120L, 1L, 25000L),
			new Entry(490708121L, 1L, 25000L)
		}
	};

	public static Reward Roll(Random rng)
	{
		int type = WeightedIndex(TypeWeights, rng);
		int grade = WeightedIndex(TypeGradeWeights[type], rng);
		Entry[] items = GradeItems[grade];
		long total = 0;
		foreach (Entry e in items) total += e.Weight;
		long pick = (long)(rng.NextDouble() * total);
		long acc = 0;
		foreach (Entry e in items)
		{
			acc += e.Weight;
			if (pick < acc) return new Reward(e.Item, e.Count, GradeNames[grade]);
		}
		Entry last = items[items.Length - 1];
		return new Reward(last.Item, last.Count, GradeNames[grade]);
	}

	private static int WeightedIndex(long[] weights, Random rng)
	{
		long total = 0;
		foreach (long w in weights) total += w;
		if (total <= 0) return 0;
		long pick = (long)(rng.NextDouble() * total);
		long acc = 0;
		for (int i = 0; i < weights.Length; i++)
		{
			acc += weights[i];
			if (pick < acc) return i;
		}
		return weights.Length - 1;
	}
}

public sealed partial class CharStore
{
    public static List<(int Slot,long ItemId,long Count)> PlanDanjin(CharRow row,int slot,long source,Random rng)
    {
        var inv=GetInventory(row);
        if (source is not (DanjinJarCatalog.Notebook or DanjinJarCatalog.Jar)) return null;
        bool Consume(int index)
        {
            if(index<0)return false;
            var part=inv[index];
            if(part.Count==1)inv.RemoveAt(index);
            else inv[index]=(part.Slot,part.ItemId,part.Count-1);
            return true;
        }
        if(!Consume(inv.FindIndex(x=>x.Slot==slot && x.ItemId==source && x.Count>0)))return null;
        if(source==DanjinJarCatalog.Notebook && !Consume(inv.FindIndex(x=>x.ItemId==DanjinJarCatalog.Key && x.Count>0)))return null;
        var reward=source==DanjinJarCatalog.Jar ? DanjinJarCatalog.Roll(rng)
            : new DanjinJarCatalog.Reward(DanjinJarCatalog.Jar,1,"jar");
        int i=inv.FindIndex(x=>x.ItemId==reward.Item);
        if(i>=0)
        {
            var stack=inv[i];
            if(stack.Count>int.MaxValue-reward.Count)return null;
            inv[i]=(stack.Slot,stack.ItemId,stack.Count+reward.Count);
        }
        else
        {
            var range=CategoryRange(reward.Item);
            int dest=FirstFreeSlot(inv.Select(x=>x.Slot).ToHashSet(),range.Start,range.End);
            if(dest<0)return null;
            inv.Add((dest,reward.Item,reward.Count));
        }
        return inv;
    }

    internal CharRow UseDanjin(CharRow row,int slot,long source)
    {
        var inv=PlanDanjin(row,slot,source,Random.Shared);
        return inv==null ? null : CommitCharacterState(row,WithInventory(row.StateJson,inv));
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task UseDanjinAsync(System.IO.Stream stream,GameSession s,byte[] body,ushort slot,uint code,long item)
    {
        var before=s.Selected;
        var saved=CurrentPlayer(s) && s.Phase=="Town" && before.AccountId==s.Account && (code==0 || code==item)
            ? _store.UseDanjin(before,slot,item) : null;
        if(saved==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"danjin-fail44");
            return;
        }
        ApplyTicketRow(s,saved);
        var ack=new List<byte>{1};
        ack.AddRange(body[..7]);
        Wire.PutU32(ack,(uint)item);
        await SendAsync(stream,s,1,44,ack.ToArray(),"danjin-ok44");
        var old=CharStore.GetInventory(before);
        var now=CharStore.GetInventory(saved);
        foreach(int changed in old.Except(now).Concat(now.Except(old)).Select(x=>x.Slot).Distinct())
        {
            var updated=now.FirstOrDefault(x=>x.Slot==changed);
            await SendAsync(stream,s,0,14,Packets.UpdateItem14(changed,updated.Count>0?updated.ItemId:uint.MaxValue,updated.Count),"danjin-update14");
        }
    }
}
