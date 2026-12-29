using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanPreAwards(PvfAsrahanPreCatalog rules, Cn115ContentRewards rewards)
{
	public AsrahanPreRun.Award[] Draw(AsrahanPreRun run)
	{
		if (run.State != AsrahanPreRun.RunState.Succeeded || run.RewardsFrozen)
		{
			throw new InvalidDataException("Asrahan reward draw timing");
		}
		Random random = new Random((int)(run.Seed ^ 0x505245));
		PvfDungeonSpecialRewardCatalog.Root[] pool = rules.Rewards.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == run.Plan.Mode && r.Subselector == 1 && r.Weight > 0).ToArray();
		long total = ((IEnumerable<PvfDungeonSpecialRewardCatalog.Root>)pool).Sum((Func<PvfDungeonSpecialRewardCatalog.Root, long>)((PvfDungeonSpecialRewardCatalog.Root r) => r.Weight));
		if (total <= 0)
		{
			throw new InvalidDataException("Missing Asrahan normal recipe pool");
		}
		return run.Members.Select((AsrahanPreRun.Member m) =>
		{
			if (!run.Eligible.Contains(m.Character))
			{
				return new AsrahanPreRun.Award(m.Character, 0u, 0, Array.Empty<Cn115ContentRewards.Draw>());
			}
			long num = random.NextInt64(total);
			PvfDungeonSpecialRewardCatalog.Root[] array = pool;
			foreach (PvfDungeonSpecialRewardCatalog.Root root in array)
			{
				if (num < root.Weight)
				{
					return new AsrahanPreRun.Award(m.Character, root.Recipe, root.NativeFlag, rewards.ResolveOwned(m.Account, m.Character, new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(root.Recipe, root.Count, "asrahan-pre-normal")), random, (uint)rules.Dungeon, checked((byte)run.Plan.Mode)));
				}
				num -= root.Weight;
			}
			throw new InvalidDataException("Invalid Asrahan weighted draw");
		}).ToArray();
	}

	public byte[] View(AsrahanPreRun run)
	{
		if (!run.RewardsFrozen || !run.SucceededAt.HasValue || !run.AdmittedAt.HasValue)
		{
			throw new InvalidDataException("Asrahan reward view timing");
		}
		return checked(AsrahanPreCn115.Rewards((uint)(run.SucceededAt.Value - run.AdmittedAt.Value).TotalMilliseconds, run.FrozenRewards.Select((AsrahanPreRun.Award a) =>
		{
			AsrahanPreCn115.Item[][] array = (from _ in Enumerable.Range(0, 6)
				select Array.Empty<AsrahanPreCn115.Item>()).ToArray();
			array[0] = a.Items.Select((Cn115ContentRewards.Draw d) => new AsrahanPreCn115.Item(d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray())).ToArray();
			return new AsrahanPreCn115.MemberReward(run.Members.Single((AsrahanPreRun.Member m) => m.Character == a.Character).Seat, (byte)a.NativeFlag, array);
		}).ToArray()));
	}
}
