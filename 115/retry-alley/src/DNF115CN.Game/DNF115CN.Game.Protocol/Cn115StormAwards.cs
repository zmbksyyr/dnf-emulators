using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StormAwards(PvfStormCatalog catalog, StormRunStore runs, SqliteCharacterStore characters, SqliteInventoryStore inventory, Cn115ContentRewards rewards)
{
	public bool Freeze(SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		StormRun run = runs.Find(owner, id, now);
		bool flag = run == null;
		if (!flag)
		{
			StormRun.RunState state = run.State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (run.CardsFrozen)
		{
			return true;
		}
		Random random = new Random((int)(run.Seed ^ 0x43415244));
		StormRun.Card[] cards = run.Members.Select(delegate(StormRun.Member m)
		{
			if ((object)characters.Find(m.Account, m.Character) == null)
			{
				throw new InvalidDataException("Missing Storm reward owner");
			}
			bool flag3 = run.Eligible(m.Character);
			List<Cn115ContentRewards.Draw> list = new List<Cn115ContentRewards.Draw>();
			if (flag3 && run.Weekly && !run.Variant.DisableClearReward)
			{
				PvfDungeonSpecialRewardCatalog.Root[] array = catalog.WeeklyRewards.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == run.Variant.Difficulty && r.Subselector == 0).ToArray();
				long num = ((IEnumerable<PvfDungeonSpecialRewardCatalog.Root>)array).Sum((Func<PvfDungeonSpecialRewardCatalog.Root, long>)((PvfDungeonSpecialRewardCatalog.Root r) => r.Weight));
				if (num <= 0)
				{
					throw new InvalidDataException("Missing Storm normal reward pool");
				}
				long num2 = random.NextInt64(num);
				PvfDungeonSpecialRewardCatalog.Root[] array2 = array;
				foreach (PvfDungeonSpecialRewardCatalog.Root root in array2)
				{
					if (num2 < root.Weight)
					{
						list.AddRange(rewards.Resolve(new global::_003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(root.Recipe, root.Count, "storm-weekly")), random, (uint)run.Variant.Dungeon, checked((byte)run.Variant.Difficulty)));
						break;
					}
					num2 -= root.Weight;
				}
			}
			return new StormRun.Card(m.Character, flag3, 0u)
			{
				Items = list.ToArray()
			};
		}).ToArray();
		SpecialDungeonEconomy[] credits = run.Members.Where((StormRun.Member m) => run.Eligible(m.Character)).Select(delegate(StormRun.Member m)
		{
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(m.Account, m.Character);
			uint expectedGold = checked((uint)inventory.Gold(specialDungeonOwner.Account, specialDungeonOwner.Character));
			EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
			EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
			CashShopDelivery[] deliveries = Array.Empty<CashShopDelivery>();
			InventoryStackUpdate[] stackUpdates = Array.Empty<InventoryStackUpdate>();
			IReadOnlyList<SpecialDungeonUsage> usage;
			if (!run.Weekly)
			{
				IReadOnlyList<SpecialDungeonUsage> readOnlyList = Array.Empty<SpecialDungeonUsage>();
				usage = readOnlyList;
			}
			else
			{
				IReadOnlyList<SpecialDungeonUsage> readOnlyList = new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(runs.ClearCredit(specialDungeonOwner, run.EntryWeek));
				usage = readOnlyList;
			}
			return new SpecialDungeonEconomy(specialDungeonOwner, expectedGold, 0u, 0u, materials, shared, deliveries, stackUpdates, usage);
		}).ToArray();
		return (object)runs.Execute(owner, id, "card-draw", "card-draw"u8.ToArray(), now, delegate(StormRun next)
		{
			next.FreezeCards(run.EntryWeek, cards);
			return new StormRunStore.Transition(new byte[1] { 1 }, credits);
		}) != null;
	}

	public bool Claim(SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		return (object)runs.Claim(owner, id, rewards, now) != null;
	}

	public byte[] View(StormRun run, long recipient, byte[] envelope)
	{
		if (!run.CardsFrozen)
		{
			throw new InvalidDataException("Storm display requires frozen credit/cards");
		}
		StormRun.Member member = run.Members.Single((StormRun.Member m) => m.Character == recipient);
		checked
		{
			if (!run.Variant.RewardCard)
			{
				return DungeonRewardsCn115.NoCardCompletion(member.MonsterExperience + member.BossExperience, member.BossExperience);
			}
			return DungeonRewardsCn115.Cards(envelope, member.MonsterExperience + member.BossExperience, member.BossExperience, 0u, run.FrozenCards.SelectMany(delegate(StormRun.Card c)
			{
				byte seat = run.Members.Single((StormRun.Member m) => m.Character == c.Character).Seat;
				return Array.Empty<DungeonRewardsCn115.FreeCard>().Concat(c.Items.Select((Cn115ContentRewards.Draw d) => new DungeonRewardsCn115.FreeCard(seat, d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray())));
			}).ToArray(), Array.Empty<DungeonRewardsCn115.AdditionalCard>());
		}
	}

	public byte[] Layout(StormRun run)
	{
		return DungeonCardSelectionCn115.Layout((from c in run.FrozenCards
			where c.Eligible
			select run.Members.Single((StormRun.Member m) => m.Character == c.Character).Seat).ToArray());
	}

	public byte[] Selection(StormRun run)
	{
		return DungeonCardSelectionCn115.Selection(run.Members.Select((StormRun.Member m) => new DungeonCardSelectionCn115.Member(m.Seat, run.Claims.Contains(m.Character), PaidClaimed: false, m.Dead, Array.Empty<DungeonCardSelectionCn115.Item>())).ToArray());
	}
}
