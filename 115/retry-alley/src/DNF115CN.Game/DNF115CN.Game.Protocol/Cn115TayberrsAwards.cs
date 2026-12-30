using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115TayberrsAwards(PvfTayberrsCatalog catalog, TayberrsRunStore runs, SqliteCharacterStore characters, SqliteInventoryStore storage, Cn115ContentRewards rewards, Func<CharacterRecord, QuestAdventureProfile, Random, uint> clearGold)
{
	private readonly Cn115TayberrsRewards pool = new Cn115TayberrsRewards(catalog, rewards);

	public TayberrsRun.Cards[] Resolve(TayberrsRun run, Random random)
	{
		if (run.State != TayberrsRun.RunState.Succeeded)
		{
			throw new InvalidDataException("Tayberrs cards require a final boss clear");
		}
		if (run.CardsFrozen)
		{
			return run.FrozenCards;
		}
		return run.Members.Select(delegate(TayberrsRun.Member m)
		{
			CharacterRecord characterRecord = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing Tayberrs reward owner");
			bool flag = run.Eligible(m.Character);
			List<Cn115ContentRewards.Draw> list = (flag ? pool.RollFree(run.Mode.Dungeon, m.Dead, random).ToList() : new List<Cn115ContentRewards.Draw>());
			Cn115ContentRewards.Draw[] array = (flag ? pool.RollPaid(characterRecord.Level, random, run.Mode.Dungeon) : Array.Empty<Cn115ContentRewards.Draw>());
			if (flag && !run.Encounter.Scene.Profile.DisableCardReward)
			{
				uint num = clearGold(characterRecord, run.Encounter.Scene.Profile, random);
				if (num != 0)
				{
					list.AddRange(rewards.ResolveSelections(new global::_003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(1u, num, null)), "ordinary-card", random));
				}
			}
			return new TayberrsRun.Cards(m.Character, characterRecord.Level, flag, list.ToArray(), array, (array.Length != 0) ? checked((uint)catalog.PaidCost(characterRecord.Level)) : 0u);
		}).ToArray();
	}

	public bool Freeze(SpecialDungeonOwner owner, string id, DateTimeOffset now, Random random)
	{
		TayberrsRun tayberrsRun = runs.Find(owner, id, now);
		bool flag = tayberrsRun == null;
		if (!flag)
		{
			TayberrsRun.RunState state = tayberrsRun.State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		if (tayberrsRun.CardsFrozen)
		{
			return true;
		}
		TayberrsRun.Cards[] cards = Resolve(tayberrsRun, random);
		return (object)runs.Execute(owner, id, "card-draw", "card-draw"u8.ToArray(), now, delegate(TayberrsRun next)
		{
			next.FreezeCards(cards);
			return new TayberrsRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
		}) != null;
	}

	public bool Claim(SpecialDungeonOwner owner, string id, bool paid, DateTimeOffset now)
	{
		TayberrsRun tayberrsRun = runs.Find(owner, id, now);
		if (tayberrsRun == null || !tayberrsRun.CardsFrozen)
		{
			return false;
		}
		if ((paid ? tayberrsRun.PaidClaims : tayberrsRun.FreeClaims).Contains(owner.Character))
		{
			return true;
		}
		if (tayberrsRun.Closed || tayberrsRun.Exited.Contains(owner.Character) || (paid && !tayberrsRun.FreeClaims.Contains(owner.Character)))
		{
			return false;
		}
		TayberrsRun.Cards cards = tayberrsRun.FrozenCards.Single((TayberrsRun.Cards c) => c.Character == owner.Character);
		if (paid && cards.Paid.Length == 0)
		{
			return false;
		}
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(owner.Account, owner.Character), paid ? cards.Paid : cards.Free);
		if ((object)delivery == null)
		{
			return false;
		}
		uint num = checked((uint)storage.Gold(owner.Account, owner.Character));
		uint num2 = (paid ? cards.Price : 0u);
		if (num < num2 || (ulong)((long)num - (long)num2 + delivery.Direct.Gold) > 4294967295uL)
		{
			return false;
		}
		string text = $"card:{owner.Character}:{(paid ? "paid" : "free")}";
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("tayberrs-mail:" + id + ":" + text)).AsSpan(0, 16));
		long num3 = now.ToUnixTimeSeconds();
		SpecialDungeonEconomy grant = new SpecialDungeonEconomy(owner, num, num2, delivery.Direct.Gold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), delivery.Direct.Inventory.NewItems, delivery.Direct.Inventory.Updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((delivery.Mail.Length == 0) ? null : new SpecialDungeonMail(request, "泰波尔斯奖励", num3, checked(num3 + 2592000), delivery.Mail))
		};
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(TayberrsRun next)
		{
			if (!next.Claim(owner.Character, paid))
			{
				throw new InvalidDataException("Tayberrs card claim changed");
			}
			return new TayberrsRunStore.Transition(new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(grant));
		}) != null;
	}

	public byte[] View(TayberrsRun run, long recipient, byte[] envelope, uint kills = 0u, uint boss = 0u)
	{
		if (!run.CardsFrozen)
		{
			throw new InvalidDataException("Tayberrs display requires frozen cards");
		}
		TayberrsRun.Cards[] frozenCards = run.FrozenCards;
		TayberrsRun.Member member = run.Members.Single((TayberrsRun.Member m) => m.Character == recipient);
		kills = member.MonsterExperience;
		boss = member.BossExperience;
		HashSet<uint> equipment = run.Mode.Equipment.Select((PvfTayberrsCatalog.ItemRow e) => (uint)e.Item).ToHashSet();
		return DungeonRewardsCn115.Cards(envelope, kills, boss, frozenCards.Single((TayberrsRun.Cards c) => c.Character == recipient).Price, frozenCards.SelectMany(delegate(TayberrsRun.Cards c)
		{
			byte seat = run.Members.Single((TayberrsRun.Member m) => m.Character == c.Character).Seat;
			return new DungeonRewardsCn115.FreeCard[1]
			{
				new DungeonRewardsCn115.FreeCard(seat, 0u, checked((uint)c.Free.Where((Cn115ContentRewards.Draw d) => d.Item.Item == 1).Sum((Cn115ContentRewards.Draw d) => d.Item.Quantity)), new byte[21])
			}.Concat(from d in c.Free
				where d.Item.Item != 1
				orderby (!equipment.Contains(d.Item.Item)) ? 1 : 0
				select new DungeonRewardsCn115.FreeCard(seat, d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray()));
		}).ToArray(), Array.Empty<DungeonRewardsCn115.AdditionalCard>());
	}

	public byte[] Layout(TayberrsRun run)
	{
		return DungeonCardSelectionCn115.Layout((from c in run.FrozenCards
			where c.Eligible
			select run.Members.Single((TayberrsRun.Member m) => m.Character == c.Character).Seat).ToArray());
	}

	public byte[] Selection(TayberrsRun run, ushort? error = null)
	{
		if (!run.CardsFrozen)
		{
			throw new InvalidDataException("Tayberrs selection requires frozen cards");
		}
		return DungeonCardSelectionCn115.Selection(run.Members.Select((TayberrsRun.Member m) => new DungeonCardSelectionCn115.Member(m.Seat, run.FreeClaims.Contains(m.Character), run.PaidClaims.Contains(m.Character), m.Dead, run.FrozenCards.Single((TayberrsRun.Cards c) => c.Character == m.Character).Paid.Select((Cn115ContentRewards.Draw d) => new DungeonCardSelectionCn115.Item(d.Item.Item, d.Item.Quantity)).ToArray())).ToArray(), error);
	}
}
