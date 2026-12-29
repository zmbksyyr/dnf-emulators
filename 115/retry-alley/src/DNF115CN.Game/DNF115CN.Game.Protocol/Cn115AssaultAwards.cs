using System;
using System.IO;
using System.Linq;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AssaultAwards(AssaultRunStore runs, SqliteCharacterStore characters, SqliteInventoryStore inventory, Func<DateTimeOffset, AssaultRunStore.Period> period, Func<CharacterRecord, QuestAdventureProfile, Random, uint> clearGold)
{
	public bool Freeze(SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		AssaultRun run = runs.Find(owner, id, now);
		bool flag = run == null;
		if (!flag)
		{
			AssaultRun.RunState state = run.State;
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
		DateTimeOffset completedAt = run.SucceededAt.Value;
		Random random = new Random((int)(run.Seed ^ 0x43415244));
		AssaultRun.Card[] cards = run.Members.Select(delegate(AssaultRun.Member m)
		{
			CharacterRecord arg = characters.Find(m.Account, m.Character) ?? throw new InvalidDataException("Missing Assault reward owner");
			bool flag3 = run.Eligible(m.Character);
			QuestAdventureProfile profile = run.Encounter.Scene.Profile;
			return new AssaultRun.Card(m.Character, flag3, (flag3 && !profile.DisableCardReward && !profile.NoClearGold) ? clearGold(arg, profile, random) : 0u);
		}).ToArray();
		SpecialDungeonEconomy[] credits = run.Members.Where((AssaultRun.Member m) => run.Eligible(m.Character)).Select(delegate(AssaultRun.Member m)
		{
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(m.Account, m.Character);
			return new SpecialDungeonEconomy(specialDungeonOwner, checked((uint)inventory.Gold(specialDungeonOwner.Account, specialDungeonOwner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(runs.ClearCredit(specialDungeonOwner, run.Hidden, completedAt, run)));
		}).ToArray();
		return (object)runs.Execute(owner, id, "card-draw", "card-draw"u8.ToArray(), now, delegate(AssaultRun next)
		{
			next.FreezeCards(period(completedAt).Day, cards);
			return new AssaultRunStore.Transition(new byte[1] { 1 }, credits);
		}) != null;
	}

	public bool Claim(SpecialDungeonOwner owner, string id, DateTimeOffset now)
	{
		AssaultRun assaultRun = runs.Find(owner, id, now);
		if (assaultRun == null || !assaultRun.CardsFrozen)
		{
			return false;
		}
		if (assaultRun.Claims.Contains(owner.Character))
		{
			return true;
		}
		if (assaultRun.Closed || assaultRun.Exited.Contains(owner.Character))
		{
			return false;
		}
		uint gold = checked((uint)inventory.Gold(owner.Account, owner.Character));
		AssaultRun.Card card = assaultRun.FrozenCards.Single((AssaultRun.Card c) => c.Character == owner.Character);
		if ((ulong)((long)gold + (long)card.Gold) > 4294967295uL)
		{
			return false;
		}
		string text = "card:" + owner.Character;
		return (object)runs.Execute(owner, id, text, Encoding.UTF8.GetBytes(text), now, delegate(AssaultRun next)
		{
			if (!next.Claim(owner.Character))
			{
				throw new InvalidDataException("Assault card claim changed");
			}
			return new AssaultRunStore.Transition(new byte[1] { 1 }, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(owner, gold, 0u, card.Gold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
		}) != null;
	}

	public byte[] View(AssaultRun run, long recipient, byte[] envelope)
	{
		if (!run.CardsFrozen)
		{
			throw new InvalidDataException("Assault display requires frozen credit/cards");
		}
		AssaultRun.Member member = run.Members.Single((AssaultRun.Member m) => m.Character == recipient);
		return DungeonRewardsCn115.Cards(envelope, checked(member.MonsterExperience + member.BossExperience), member.BossExperience, 0u, run.FrozenCards.Select((AssaultRun.Card c) => new DungeonRewardsCn115.FreeCard(run.Members.Single((AssaultRun.Member m) => m.Character == c.Character).Seat, 0u, c.Gold, new byte[21])).ToArray(), Array.Empty<DungeonRewardsCn115.AdditionalCard>());
	}

	public byte[] Layout(AssaultRun run)
	{
		return DungeonCardSelectionCn115.Layout((from c in run.FrozenCards
			where c.Eligible
			select run.Members.Single((AssaultRun.Member m) => m.Character == c.Character).Seat).ToArray());
	}

	public byte[] Selection(AssaultRun run)
	{
		return DungeonCardSelectionCn115.Selection(run.Members.Select((AssaultRun.Member m) => new DungeonCardSelectionCn115.Member(m.Seat, run.Claims.Contains(m.Character), PaidClaimed: false, m.Dead, Array.Empty<DungeonCardSelectionCn115.Item>())).ToArray());
	}
}
