using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OrdinaryCards(PvfOrdinaryCardCatalog catalog, Cn115ContentRewards rewards, Cn115Inventory inventory)
{
	public sealed record Plan(Cn115ContentRewards.Draw[] Free, Cn115ContentRewards.Draw[] Paid, uint Cost)
	{
		public bool FreeClaimed { get; set; }

		public bool PaidClaimed { get; set; }

		public bool ContractGoldCard { get; init; }
	}

	public Cn115DevilContracts? DevilContracts { get; init; }

	public Plan Create(QuestAdventureState run, Random random, CharacterRecord? character = null)
	{
		Cn115ContentRewards.Draw[] array = rewards.ResolveSelections(catalog.Roll(run.Profile, run.Visited.Count, paid: false, random), "ordinary-free", random);
		Cn115ContentRewards.Draw[] array2 = rewards.ResolveSelections(catalog.Roll(run.Profile, run.Visited.Count, paid: true, random), "ordinary-paid", random);
		if (!run.Profile.DisableCardReward && !run.Profile.IsWeiyang)
		{
			array = rewards.ReplaceMaterials(array, rewards.GmDrops?.Snapshot.Profile(run.Profile.Id, run.Profile.Difficulty), cards: true, random, "ordinary-free", applyTrigger: false);
		}
		bool flag = array2.Length != 0 && (object)character != null && (object)DevilContracts?.PlanUse(character.AccountId, character.Id, 0) != null;
		return new Plan(array, array2, (array2.Length != 0 && !flag) ? catalog.Cost(run.Profile.BasisLevel) : 0u)
		{
			ContractGoldCard = flag
		};
	}

	public bool Claim(CharacterRecord character, QuestAdventureState run, bool paid)
	{
		Plan plan = run.Cards ?? throw new InvalidDataException("Cards are not frozen");
		if (paid && !plan.FreeClaimed)
		{
			return false;
		}
		if (paid ? plan.PaidClaimed : plan.FreeClaimed)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.Items(character);
		Cn115ContentRewards.Prepared prepared = rewards.Allocate(readOnlyList, paid ? plan.Paid : plan.Free);
		if ((object)prepared == null)
		{
			return false;
		}
		uint gold = checked(prepared.Gold + ((!paid) ? run.ClearGold.GetValueOrDefault() : 0));
		DevilContractUse devilContractUse = ((!paid || !plan.ContractGoldCard) ? null : DevilContracts?.PlanUse(character.AccountId, character.Id, 0));
		if (paid && plan.ContractGoldCard && (object)devilContractUse == null)
		{
			return false;
		}
		if (!inventory.ApplyCardReward(character, "ordinary:" + run.RunId + ":" + (paid ? "paid-card" : "free-card"), gold, paid ? plan.Cost : 0u, prepared.Inventory, readOnlyList, devilContractUse))
		{
			return false;
		}
		if (paid)
		{
			plan.PaidClaimed = true;
		}
		else
		{
			plan.FreeClaimed = true;
			run.ClearGoldClaimed = true;
		}
		return true;
	}

	public static byte[] View(QuestAdventureState run, byte[] envelope)
	{
		Plan plan = run.Cards ?? throw new InvalidDataException("Cards are not frozen");
		return DungeonRewardsCn115.Cards(envelope, run.MonsterExperience, run.BossExperience, plan.Cost, new DungeonRewardsCn115.FreeCard[1]
		{
			new DungeonRewardsCn115.FreeCard(0, 0u, run.ClearGold.GetValueOrDefault(), new byte[21])
		}.Concat(plan.Free.Select((Cn115ContentRewards.Draw d) => new DungeonRewardsCn115.FreeCard(0, d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray()))).ToArray(), Array.Empty<DungeonRewardsCn115.AdditionalCard>());
	}

	public static byte[] Selection(Plan cards, ushort? error = null)
	{
		return Selection(new (byte Seat, Plan Cards)[1] { (0, cards) }, error);
	}

	// One row per seat, as the multi-seat rewards do. A party member flips its own seat.
	public static byte[] Selection(IReadOnlyCollection<(byte Seat, Plan Cards)> members, ushort? error = null)
	{
		return DungeonCardSelectionCn115.Selection(members.Select(((byte Seat, Plan Cards) m) => new DungeonCardSelectionCn115.Member(m.Seat, m.Cards.FreeClaimed, m.Cards.PaidClaimed, Dead: false, m.Cards.Paid.Select((Cn115ContentRewards.Draw d) => new DungeonCardSelectionCn115.Item(d.Item.Item, d.Item.Quantity)).ToArray())).ToArray(), error);
	}
}
