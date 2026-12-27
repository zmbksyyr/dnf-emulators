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

public sealed class Cn115SeonAwards(PvfSeonCatalog catalog, SeonRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record MemberDraw(SpecialDungeonOwner Owner, byte Seat, uint Recipe, Cn115ContentRewards.Draw[] Items);

	public sealed record Draw(Guid Run, long Attempt, byte Difficulty, MemberDraw[] Members);

	private PvfSeonDungeon rules => catalog.Common;

	public Draw Resolve(SeonRun run, Random random)
	{
		if (run.State != SeonRun.RunState.Succeeded)
		{
			throw new InvalidDataException("Seon has not cleared");
		}
		return new Draw(run.Id, run.Attempt, run.Difficulty, run.Members.Select((SeonRun.Member m) =>
		{
			PvfDungeonSpecialRewardCatalog.Root root = (run.Participants.Contains(m.Character) ? rules.Rewards.RollNormal(rules.Dungeon, run.Difficulty, 0, random) : null);
			return new MemberDraw(new SpecialDungeonOwner(m.Account, m.Character), m.Seat, root?.Recipe ?? 0, ((object)root == null) ? Array.Empty<Cn115ContentRewards.Draw>() : rewards.ResolveOwned(m.Account, m.Character, new _003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Request>(new Cn115ContentRewards.Request(root.Recipe, root.Count, "normal")), random, (uint)rules.Dungeon, run.Difficulty));
		}).ToArray());
	}

	public Draw Read(SeonRun run)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>(run.RewardDraw) ?? throw new InvalidDataException("Missing seon draw");
		if (draw.Run != run.Id || draw.Attempt != run.Attempt || draw.Difficulty != run.Difficulty || draw.Members.Length != run.Members.Count || !draw.Members.Select((MemberDraw m) => (Account: m.Owner.Account, Character: m.Owner.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((SeonRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw new InvalidDataException("Seon draw roster changed");
		}
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw member in members)
		{
			Cn115ContentRewards.Validate(member.Items);
			bool flag = run.Participants.Contains(member.Owner.Character);
			if ((!flag && (member.Items.Length != 0 || member.Recipe != 0)) || (flag && !rules.Rewards.Dungeons[rules.Dungeon].Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == 0 && r.Difficulty == run.Difficulty && r.Subselector == 0 && r.Weight > 0 && r.Recipe == member.Recipe)))
			{
				throw new InvalidDataException("Invalid seon reward root");
			}
		}
		return draw;
	}

	public byte[] View(SeonRun run, byte[] envelope, uint killExperience = 0u, uint bossExperience = 0u)
	{
		return DungeonRewardsCn115.FreeCards(envelope, killExperience, bossExperience, DungeonRewardsCn115.EnsureLeadingGoldPerSeat(Read(run).Members.SelectMany((MemberDraw m) => m.Items.Select((Cn115ContentRewards.Draw d) => new DungeonRewardsCn115.FreeCard(m.Seat, (d.Item.Item != 1) ? d.Item.Item : 0u, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray()))).ToArray()));
	}

	public bool Complete(SpecialDungeonOwner owner, string id, DateTimeOffset now, Random random)
	{
		SeonRun seonRun = runs.Find(owner, id, now) ?? throw new InvalidDataException("Missing owned seon rewards");
		if ((uint)(seonRun.State - 4) <= 1u)
		{
			return true;
		}
		if (!seonRun.ResultReady(now))
		{
			return false;
		}
		if (seonRun.RewardDraw.Length == 0)
		{
			byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(Resolve(seonRun, random));
			if ((object)runs.Execute(owner, id, "reward-draw", Encoding.UTF8.GetBytes("reward-draw"), now, (SeonRun next) =>
			{
				if (!next.FreezeDraw(frozen))
				{
					throw new InvalidDataException("Seon draw changed");
				}
				return new SeonRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return false;
			}
			seonRun = runs.Find(owner, id, now);
		}
		Draw draw = Read(seonRun);
		List<SpecialDungeonEconomy> plans = new List<SpecialDungeonEconomy>();
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw memberDraw in members)
		{
			Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(storage.List(memberDraw.Owner.Account, memberDraw.Owner.Character), memberDraw.Items, rewards.AvatarLastSlot(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint num2 = checked((uint)storage.Gold(memberDraw.Owner.Account, memberDraw.Owner.Character));
			uint goldReward = (uint)(((object)delivery != null) ? Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num2)) : 0u);
			CashShopDelivery[] deliveries = (((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems);
			InventoryStackUpdate[] stackUpdates = (((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates);
			MailAttachment[] array = (((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail);
			long num3 = now.ToUnixTimeSeconds();
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"seon-mail:{id}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
			plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num2, 0u, goldReward, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), deliveries, stackUpdates, Array.Empty<SpecialDungeonUsage>())
			{
				Mail = ((array.Length == 0) ? null : new SpecialDungeonMail(request, (catalog.Dusk != null) ? "贵族机要：暮色奖励" : ((catalog.WhiteCloud != null) ? "白云溪谷奖励" : "索利达里斯奖励"), num3, checked(num3 + 2592000), array))
			});
		}
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(plans);
		return (object)runs.Execute(owner, id, "reward-commit", Encoding.UTF8.GetBytes("reward-commit"), now, (SeonRun next) =>
		{
			if (!next.CommitReward(payload, now))
			{
				throw new InvalidDataException("Seon result changed");
			}
			return new SeonRunStore.Transition(new byte[1] { 1 }, plans);
		}) != null;
	}
}
