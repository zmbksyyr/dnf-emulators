using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115LegacyRaidAwards(LegacyRaidRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record Member(SpecialDungeonOwner Owner, bool Eligible, RaidRules.Reward[] Cards, Cn115ContentRewards.Draw[] Items);

	public sealed record Draw(Guid Run, int Raid, RaidRules.Mode Mode, int Phase, int Chaos, string RewardRules, Member[] Members);

	public static uint ConfigurationDungeon(PvfRaidCatalog catalog, RaidRules.Mode mode, int phase)
	{
		return checked((uint)catalog.For(mode).Phases[phase].Dungeons.First((RaidRules.Dungeon d) => catalog.SelectableDungeon(mode, d.Id)).Id);
	}

	public static RaidRules.Reward[] CardRows(RaidRun run, int phase, int chaos)
	{
		bool flag = phase < 0 || phase >= run.Rules.Phases.Length;
		if (!flag)
		{
			bool flag2 = ((chaos < 0 || chaos > 3) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid legacy reward phase");
		}
		if (run.Pvf.IsPrey && phase == 0)
		{
			return Array.Empty<RaidRules.Reward>();
		}
		RaidRules.Reward[] rows = run.Rules.Phases[phase].Rewards;
		return rows.Where((RaidRules.Reward r) =>
		{
			string kind = r.Kind;
			return ((kind == "party_card" || kind == "squad_item") ? true : false) && (!run.Pvf.IsOzma || r.Index == chaos || (r.Index == -1 && !rows.Any((RaidRules.Reward x) => x.Kind == r.Kind && x.Index == chaos)));
		}).ToArray();
	}

	private Draw Resolve(RaidRun run, string week, Random random)
	{
		RaidRules.Reward[] rows = CardRows(run, run.PhaseIndex, run.Chaos);
		uint dungeon = ConfigurationDungeon(run.Pvf, run.Rules.Mode, run.PhaseIndex);
		return new Draw(run.Id, run.RaidType, run.Rules.Mode, run.PhaseIndex, run.Chaos, run.Pvf.CommonRewards.Fingerprint, run.Members.OrderBy((RaidRun.Member m) => m.Character).Select((RaidRun.Member m) =>
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
			bool flag = runs.RewardUsage(run, owner, week, run.PhaseIndex)[0].Amount != 0;
			RaidRules.Reward[] array = (flag ? PvfRaidRewardsCatalog.RollCards(rows, random) : Array.Empty<RaidRules.Reward>());
			return new Member(owner, flag, array, rewards.ResolveOwned(m.Account, m.Character, array.Select((RaidRules.Reward c) => new Cn115ContentRewards.Request(checked((uint)c.Recipe), 1u, c.Kind)).ToArray(), random, dungeon, rewards.DungeonDifficulty(dungeon)));
		}).ToArray());
	}

	public Draw Read(RaidRun run, int phase)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>((run.RewardFor(phase) ?? throw new InvalidDataException("Missing frozen legacy raid draw")).Draw) ?? throw new InvalidDataException("Invalid legacy raid draw");
		if (draw.Run != run.Id || draw.Raid != run.RaidType || draw.Mode != run.Rules.Mode || draw.Phase != phase || draw.RewardRules != run.Pvf.CommonRewards.Fingerprint || draw.Members.Length != run.Members.Count || !draw.Members.Select((Member m) => (Account: m.Owner.Account, Character: m.Owner.Character)).ToHashSet().SetEquals(run.Members.Select((RaidRun.Member m) => (Account: m.Account, Character: m.Character))))
		{
			throw new InvalidDataException("Legacy draw differs from its paid roster or reward rules");
		}
		RaidRules.Reward[] rows = CardRows(run, phase, draw.Chaos);
		Member[] members = draw.Members;
		foreach (Member member in members)
		{
			Cn115ContentRewards.Validate(member.Items);
			if ((!member.Eligible && (member.Cards.Length != 0 || member.Items.Length != 0)) || member.Cards.Any((RaidRules.Reward c) => !rows.Contains(c)) || member.Cards.Select((RaidRules.Reward c) => c.Kind).Distinct().Count() != member.Cards.Length || member.Items.Any((Cn115ContentRewards.Draw i) => !member.Cards.Any((RaidRules.Reward c) => c.Kind == i.Kind)))
			{
				throw new InvalidDataException("Invalid owned legacy cards");
			}
		}
		return draw;
	}

	public bool Complete(SpecialDungeonOwner actor, string id, DateTimeOffset now, Random random)
	{
		RaidRun raidRun = runs.Find(actor, id, now) ?? throw new InvalidDataException("Missing legacy reward owner");
		RaidRun.PhaseReward? phaseReward = raidRun.RewardFor(raidRun.PhaseIndex);
		if ((object)phaseReward != null && phaseReward.Committed)
		{
			return true;
		}
		if (raidRun.State != RaidRun.Status.PhaseResult)
		{
			return false;
		}
		int phaseIndex = raidRun.PhaseIndex;
		string week = runs.AdmissionWeek(actor, id);
		if ((object)raidRun.RewardFor(phaseIndex) == null)
		{
			byte[] drawn = JsonSerializer.SerializeToUtf8Bytes(Resolve(raidRun, week, random));
			string text = $"phase:{phaseIndex}:cards-draw";
			if ((object)runs.Execute(actor, id, text, Encoding.UTF8.GetBytes(text), now, (RaidRun next) =>
			{
				if (!next.SaveRewardDraw(drawn))
				{
					throw new InvalidDataException("Legacy reward draw changed");
				}
				return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return false;
			}
			raidRun = runs.Find(actor, id, now);
		}
		Draw draw = Read(raidRun, phaseIndex);
		List<SpecialDungeonEconomy> plans = new List<SpecialDungeonEconomy>();
		Member[] members = draw.Members;
		foreach (Member member in members)
		{
			SpecialDungeonUsage[] array = runs.RewardUsage(raidRun, member.Owner, week, phaseIndex);
			Cn115ContentRewards.Draw[] items = array[0].Amount == 0
				? Array.Empty<Cn115ContentRewards.Draw>()
				: member.Items;
			foreach (Cn115ContentRewards.Draw draw2 in items)
			{
				RaidRewardCn115.FromInstance(draw2.Item.Item, draw2.Item.Quantity, draw2.Item.State, 0);
			}
			Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(member.Owner.Account, member.Owner.Character), items, avatarLastSlot: rewards.AvatarLastSlot(member.Owner.Account, member.Owner.Character));
			uint num3 = checked((uint)storage.Gold(member.Owner.Account, member.Owner.Character));
			uint grantedGold = ((object)delivery == null) ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num3));
			CashShopDelivery[] newItems = ((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems;
			InventoryStackUpdate[] updates = ((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates;
			MailAttachment[] mailItems = ((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail;
			long num4 = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"legacy-raid-card-mail:{id}:{phaseIndex}:{member.Owner.Character}")).AsSpan(0, 16));
			plans.Add(new SpecialDungeonEconomy(member.Owner, num3, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, array)
			{
				Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "攻坚战阶段奖励", num4, checked(num4 + 2592000), mailItems))
			});
		}
		byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(plans);
		string text2 = $"phase:{phaseIndex}:cards-commit";
		return (object)runs.Execute(actor, id, text2, Encoding.UTF8.GetBytes(text2), now, (RaidRun next) =>
		{
			if (!next.CommitPhaseReward(frozen))
			{
				throw new InvalidDataException("Legacy phase reward changed");
			}
			return new LegacyRaidRunStore.Transition(new byte[1] { 1 }, plans);
		}) != null;
	}
}
