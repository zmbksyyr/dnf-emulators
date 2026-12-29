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

public sealed class Cn115TotalWarAwards(PvfTotalWarCatalog rules, TotalWarRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record MemberDraw(SpecialDungeonOwner Owner, byte Seat, SpecialDungeonUsage Allowance, uint Recipe, Cn115ContentRewards.Draw[] Items);

	public sealed record Draw(Guid Run, long Attempt, MemberDraw[] Members);

	public Draw Resolve(TotalWarRun run, string period, Random random)
	{
		return new Draw(run.Id, run.Attempt, run.Members.Select((TotalWarRun.Member m) =>
		{
			SpecialDungeonOwner owner = new SpecialDungeonOwner(m.Account, m.Character);
			SpecialDungeonUsage specialDungeonUsage = runs.RewardAllowance(run, owner, period);
			PvfDungeonSpecialRewardCatalog.Root root = ((specialDungeonUsage.Amount == 0) ? null : rules.Rewards.RollNormal(rules.Dungeon, 0, 1, random));
			return new MemberDraw(owner, m.Seat, specialDungeonUsage, root?.Recipe ?? 0, ((object)root == null) ? Array.Empty<Cn115ContentRewards.Draw>() : rewards.ResolveOwned(m.Account, m.Character, new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(root.Recipe, root.Count, "normal")), random, (uint)rules.Dungeon, 0));
		}).ToArray());
	}

	public static Draw Read(TotalWarRun run)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>(run.RewardDraw) ?? throw new InvalidDataException("Missing Total War draw");
		if (draw.Run != run.Id || draw.Attempt != run.Attempt || draw.Members.Length != run.Members.Count || !draw.Members.Select((MemberDraw m) => (Account: m.Owner.Account, Character: m.Owner.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((TotalWarRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw new InvalidDataException("Total War draw roster changed");
		}
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw memberDraw in members)
		{
			Cn115ContentRewards.Validate(memberDraw.Items);
			bool flag = memberDraw.Allowance.Stage != -1 || memberDraw.Allowance.Counter != "reward";
			if (!flag)
			{
				int amount = memberDraw.Allowance.Amount;
				bool flag2 = ((amount < 0 || amount > 1) ? true : false);
				flag = flag2;
			}
			if (flag || (memberDraw.Allowance.Amount == 0 && (memberDraw.Items.Length != 0 || memberDraw.Recipe != 0)) || (memberDraw.Allowance.Amount == 1 && memberDraw.Recipe == 0))
			{
				throw new InvalidDataException("Invalid Total War allowance");
			}
		}
		return draw;
	}

	public byte[] View(TotalWarRun run)
	{
		return TotalWarCn115.Rewards(run.ElapsedMilliseconds, new _003C_003Ez__ReadOnlySingleElementList<TotalWarCn115.RewardGroup>(new TotalWarCn115.RewardGroup(0, 0, Read(run).Members.SelectMany((MemberDraw m) => m.Items.Select((Cn115ContentRewards.Draw d) => new TotalWarCn115.Reward(m.Seat, Cn115ContentRewards.Compact(d, 0)))).ToArray())));
	}

	public bool Complete(SpecialDungeonOwner owner, string id, DateTimeOffset now, Random random)
	{
		TotalWarRun totalWarRun = runs.Find(owner, id, now) ?? throw new InvalidDataException("Missing owned Total War rewards");
		TotalWarRun.RunState state = totalWarRun.State;
		if ((uint)(state - 4) <= 1u)
		{
			return true;
		}
		if (!totalWarRun.ResultReady(now))
		{
			return false;
		}
		if (totalWarRun.RewardDraw.Length == 0)
		{
			byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(Resolve(totalWarRun, runs.Period(owner, id), random));
			if ((object)runs.Execute(owner, id, "reward-draw", Encoding.UTF8.GetBytes("reward-draw"), now, (TotalWarRun next) =>
			{
				if (!next.FreezeDraw(frozen))
				{
					throw new InvalidDataException("Total War draw changed");
				}
				return new TotalWarRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return false;
			}
			totalWarRun = runs.Find(owner, id, now);
		}
		Draw draw = Read(totalWarRun);
		View(totalWarRun);
		List<SpecialDungeonEconomy> plans = new List<SpecialDungeonEconomy>();
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw memberDraw in members)
		{
			Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), memberDraw.Items, avatarLastSlot: rewards.AvatarLastSlot(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint num2 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint grantedGold = ((object)delivery == null) ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num2));
			CashShopDelivery[] newItems = ((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems;
			InventoryStackUpdate[] updates = ((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates;
			MailAttachment[] mailItems = ((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail;
			long num3 = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"total-war-mail:{id}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
			plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num2, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(memberDraw.Allowance))
			{
				Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "机械崛起奖励", num3, checked(num3 + 2592000), mailItems))
			});
		}
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(plans);
		return (object)runs.Execute(owner, id, "reward-commit", Encoding.UTF8.GetBytes("reward-commit"), now, (TotalWarRun next) =>
		{
			if (!next.CommitReward(payload, now))
			{
				throw new InvalidDataException("Total War result changed");
			}
			return new TotalWarRunStore.Transition(new byte[1] { 1 }, plans);
		}) != null;
	}
}
