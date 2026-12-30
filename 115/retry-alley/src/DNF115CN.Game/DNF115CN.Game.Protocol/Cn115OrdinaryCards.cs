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

		/// <summary>
		/// D4 掉落/翻牌归属：冻结这份牌面的角色 id（0 = 未知来源，按不限制处理）。
		/// 牌面只能由它的领取者领走，别人拿着同一份 run 也领不动。
		/// </summary>
		public long Owner { get; init; }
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
		// 黑钻额外翻牌：**默认关**（DFO_PREMIUM_BLACKDIAMOND + DFO_PREMIUM_CARD，两个都要 1）。
		// 本版 PVF 没有黑钻翻牌配置（premiumlist_new.etc [type] 56 只有 fatigue/exp；
		// chn_privilegeservice.etc [add dungeon premium card rate] = 0），所以这一支属于「有证据可证伪」的待验项，
		// 见 work/evidence/premium_family.md §BLOCKED。线形本身支持任意张免费牌
		// （DungeonRewardsCn115.FreeCards 按 seat 写 count，长度随张数变化），故不需要改协议。
		int extraCards = (character == null) ? 0 : Cn115BlackDiamondPremium.ExtraFreeCards(character.AccountId, DateTimeOffset.UtcNow);
		for (int i = 0; i < extraCards && !run.Profile.DisableCardReward && !run.Profile.IsWeiyang; i++)
		{
			Cn115ContentRewards.Draw[] extra = rewards.ResolveSelections(catalog.Roll(run.Profile, run.Visited.Count, paid: false, random), "ordinary-free", random);
			if (extra.Length == 0)
			{
				break;
			}
			array = array.Concat(extra).ToArray();
		}
		bool flag = array2.Length != 0 && (object)character != null && (object)DevilContracts?.PlanUse(character.AccountId, character.Id, 0) != null;
		return new Plan(array, array2, (array2.Length != 0 && !flag) ? catalog.Cost(run.Profile.BasisLevel) : 0u)
		{
			ContractGoldCard = flag,
			Owner = character?.Id ?? 0
		};
	}

	public bool Claim(CharacterRecord character, QuestAdventureState run, bool paid)
	{
		Plan plan = run.Cards ?? throw new InvalidDataException("Cards are not frozen");
		if (plan.Owner != 0 && plan.Owner != character.Id)
		{
			// D4 掉落/翻牌归属：牌面绑定在冻结它的领取者身上，换角色来领一律拒绝
			// （调用方会回 1/71 + error 4，见 Cn115QuestAdventure.cs:3996 与 Cn115DungeonEntry.Failure(4)）。
			return false;
		}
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
		// 冻结的付费牌里可能有 0 / uint.MaxValue / 数量 0 的条目，DungeonCardSelectionCn115.Selection
		// 遇到这些会抛 InvalidDataException（DungeonCardSelectionCn115.cs:35-42），
		// 调用方那条 1/71 回复就整个没了（Cn115QuestAdventure.cs:3996），客户端停在结算页。
		// 这里先归一成可编码的条目，并且永远不发「付费已领但免费未领」这种非法状态。
		List<DungeonCardSelectionCn115.Item> paid = new List<DungeonCardSelectionCn115.Item>();
		if (cards.PaidClaimed)
		{
			foreach (Cn115ContentRewards.Draw draw in cards.Paid)
			{
				if (draw.Item.Item != 0 && draw.Item.Item != uint.MaxValue && draw.Item.Quantity != 0)
				{
					paid.Add(new DungeonCardSelectionCn115.Item(draw.Item.Item, draw.Item.Quantity));
				}
			}
		}
		bool paidClaimed = cards.PaidClaimed && cards.FreeClaimed;
		return DungeonCardSelectionCn115.Selection(new global::_003C_003Ez__ReadOnlySingleElementList<DungeonCardSelectionCn115.Member>(new DungeonCardSelectionCn115.Member(0, cards.FreeClaimed, paidClaimed, Dead: false, paid.ToArray())), error);
	}
}
