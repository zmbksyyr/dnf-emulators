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

public sealed class Cn115OculusAwards(PvfOculusCatalog catalog, OculusRunStore runs, SqliteInventoryStore storage, Cn115ContentRewards rewards)
{
	public sealed record MemberDraw(SpecialDungeonOwner Owner, byte Seat, bool Special, PvfDungeonSpecialRewardCatalog.Root[] Roots, Cn115ContentRewards.Draw[] Items, SpecialDungeonUsage[] Usage);

	public sealed record Draw(Guid Run, long Attempt, int Mode, OculusRunStore.Period Period, MemberDraw[] Members);

	public Func<QuestAdventureProfile, SpecialDungeonOwner, Random, uint>? OrdinaryClearGold { get; set; }

	public Func<QuestAdventureProfile, SpecialDungeonOwner, SpecialDungeonExperience?>? ClearExperience { get; set; }

	public Draw Resolve(OculusRun run, OculusRunStore.Period period, Random random, Func<SpecialDungeonOwner, int, bool> condition)
	{
		if (run.State != OculusRun.RunState.Succeeded)
		{
			throw Bad("before success");
		}
		PvfDungeonSpecialRewardCatalog.Dungeon table = catalog.Rewards.Dungeons[run.Mode.Dungeon];
		PvfDungeonSpecialRewardCatalog.Root[] pool = table.Roots.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Difficulty == run.Mode.Difficulty && r.Subselector == 0 && r.Weight > 0).ToArray();
		return new Draw(run.Id, run.Attempt, run.Mode.Id, period, run.Members.Select((OculusRun.Member m) =>
		{
			SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(m.Account, m.Character);
			SpecialDungeonUsage[] array = runs.Allowances(run, specialDungeonOwner, period, admission: false);
			bool flag = run.Participants.Contains(m.Character);
			bool special = flag && (table.Limit < 0 || array.Single((SpecialDungeonUsage u) => u.Counter == "special").Amount == 1);
			List<PvfDungeonSpecialRewardCatalog.Root> list = new List<PvfDungeonSpecialRewardCatalog.Root>();
			if (flag)
			{
				PvfDungeonSpecialRewardCatalog.Root root = Roll(pool.Where((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == ((!special) ? 2 : 0)).ToArray(), random);
				if ((object)root != null)
				{
					list.Add(root);
				}
				if (special)
				{
					foreach (IGrouping<int, PvfDungeonSpecialRewardCatalog.Root> item in from r in pool
						where r.Kind == 1
						group r by r.Condition.Value)
					{
						if (condition(specialDungeonOwner, item.Key))
						{
							PvfDungeonSpecialRewardCatalog.Root root2 = Roll(item.ToArray(), random);
							if ((object)root2 != null)
							{
								list.Add(root2);
							}
						}
					}
				}
			}
			List<Cn115ContentRewards.Draw> list2 = rewards.ResolveOwned(m.Account, m.Character, list.Select((PvfDungeonSpecialRewardCatalog.Root r) => new Cn115ContentRewards.Request(r.Recipe, r.Count, Kind(r))).ToArray(), random, (uint)run.Mode.Dungeon, run.Mode.Difficulty).ToList();
			if (flag && !run.Encounter.Scene.Profile.DisableCardReward)
			{
				uint? num = OrdinaryClearGold?.Invoke(run.Encounter.Scene.Profile, specialDungeonOwner, random);
				if (num.HasValue)
				{
					uint valueOrDefault = num.GetValueOrDefault();
					if (valueOrDefault != 0)
					{
						list2.AddRange(rewards.ResolveSelections(new _003C_003Ez__ReadOnlySingleElementList<PvfContentRewardRecipe.Selection>(new PvfContentRewardRecipe.Selection(1u, valueOrDefault, null)), "ordinary-card", random));
					}
				}
			}
			return new MemberDraw(specialDungeonOwner, m.Seat, special, list.ToArray(), list2.ToArray(), array);
		}).ToArray());
	}

	private static string Kind(PvfDungeonSpecialRewardCatalog.Root root)
	{
		if (root.Kind != 1)
		{
			if (root.Kind != 0)
			{
				return "repeat";
			}
			return "special";
		}
		return "condition:" + root.Condition;
	}

	private static PvfDungeonSpecialRewardCatalog.Root? Roll(PvfDungeonSpecialRewardCatalog.Root[] roots, Random random)
	{
		if (roots.Length == 0)
		{
			return null;
		}
		long choice = random.NextInt64(((IEnumerable<PvfDungeonSpecialRewardCatalog.Root>)roots).Sum((Func<PvfDungeonSpecialRewardCatalog.Root, long>)((PvfDungeonSpecialRewardCatalog.Root r) => r.Weight)));
		return roots.First((PvfDungeonSpecialRewardCatalog.Root r) => (choice -= r.Weight) < 0);
	}

	public Draw Read(OculusRun run)
	{
		Draw draw = JsonSerializer.Deserialize<Draw>(run.RewardDraw) ?? throw Bad("missing draw");
		if (draw.Run != run.Id || draw.Attempt != run.Attempt || draw.Mode != run.Mode.Id || string.IsNullOrWhiteSpace(draw.Period.Day) || string.IsNullOrWhiteSpace(draw.Period.Week) || draw.Members.Length != run.Members.Count || !draw.Members.Select((MemberDraw m) => (Account: m.Owner.Account, Character: m.Owner.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((OculusRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw Bad("draw identity");
		}
		PvfDungeonSpecialRewardCatalog.Dungeon table = catalog.Rewards.Dungeons[run.Mode.Dungeon];
		MemberDraw[] members = draw.Members;
		foreach (MemberDraw member in members)
		{
			Cn115ContentRewards.Validate(member.Items);
			bool earned = run.Participants.Contains(member.Owner.Character);
			SpecialDungeonUsage specialDungeonUsage = member.Usage.SingleOrDefault((SpecialDungeonUsage u) => u.Counter == "special");
			bool flag = earned && table.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind == ((!member.Special) ? 2 : 0) && r.Difficulty == run.Mode.Difficulty && r.Subselector == 0 && r.Weight > 0);
			if ((!earned && (member.Roots.Length != 0 || member.Items.Length != 0 || member.Special)) || member.Roots.Count((PvfDungeonSpecialRewardCatalog.Root r) => r.Kind != 1) != (flag ? 1 : 0) || member.Special != (earned && (table.Limit < 0 || ((object)specialDungeonUsage != null && specialDungeonUsage.Amount == 1))) || member.Usage.Any((SpecialDungeonUsage u) =>
			{
				string period = u.Period;
				string counter = u.Counter;
				bool flag2 = ((counter == "daily" || counter == "special") ? true : false);
				return period != (flag2 ? draw.Period.Day : draw.Period.Week);
			}) || member.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => !table.Roots.Contains(r) || r.Weight <= 0 || r.Difficulty != run.Mode.Difficulty || r.Subselector != 0 || (r.Kind != ((!member.Special) ? 2 : 0) && (!member.Special || r.Kind != 1))) || member.Roots.GroupBy(Kind).Any((IGrouping<string, PvfDungeonSpecialRewardCatalog.Root> g) => g.Count() != 1) || member.Items.Any((Cn115ContentRewards.Draw i) =>
			{
				if (!(i.Kind == "ordinary-card"))
				{
					return !member.Roots.Any((PvfDungeonSpecialRewardCatalog.Root r) => Kind(r) == i.Kind);
				}
				return !earned || run.Encounter.Scene.Profile.DisableCardReward || i.Item.Item != 1;
			}) || member.Items.Count((Cn115ContentRewards.Draw i) => i.Kind == "ordinary-card") > 1)
			{
				throw Bad("draw eligibility");
			}
		}
		return draw;
	}

	public bool Complete(SpecialDungeonOwner owner, string id, OculusRunStore.Period period, DateTimeOffset now, Random random, Func<SpecialDungeonOwner, int, bool> condition)
	{
		OculusRun oculusRun = runs.Find(owner, id, now) ?? throw Bad("missing owner");
		OculusRun.RunState state = oculusRun.State;
		if ((uint)(state - 5) <= 1u)
		{
			return true;
		}
		if (oculusRun.State != OculusRun.RunState.Succeeded)
		{
			return false;
		}
		if (oculusRun.RewardDraw.Length == 0)
		{
			byte[] frozen = JsonSerializer.SerializeToUtf8Bytes(Resolve(oculusRun, period, random, condition));
			if ((object)runs.Execute(owner, id, "reward-draw", "reward-draw"u8.ToArray(), now, (OculusRun next) =>
			{
				next.FreezeDraw(frozen);
				return new OculusRunStore.Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>());
			}) == null)
			{
				return false;
			}
			oculusRun = runs.Find(owner, id, now);
		}
		Draw draw = Read(oculusRun);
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
			Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"oculus-mail:{id}:{memberDraw.Owner.Character}")).AsSpan(0, 16));
			plans.Add(new SpecialDungeonEconomy(memberDraw.Owner, num2, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, memberDraw.Usage)
			{
				Experience = (oculusRun.Participants.Contains(memberDraw.Owner.Character) ? ClearExperience?.Invoke(oculusRun.Encounter.Scene.Profile, memberDraw.Owner) : null),
				Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "洞察之眼奖励", num3, checked(num3 + 2592000), mailItems))
			});
		}
		byte[] payload = JsonSerializer.SerializeToUtf8Bytes(plans);
		return (object)runs.Execute(owner, id, "reward-commit", "reward-commit"u8.ToArray(), now, (OculusRun next) =>
		{
			foreach (SpecialDungeonEconomy item in plans)
			{
				SpecialDungeonExperience experience = item.Experience;
				if ((object)experience != null)
				{
					next.AddExperience(item.Owner.Character, experience.Amount, boss: false, clear: true);
				}
			}
			next.CommitReward(payload);
			return new OculusRunStore.Transition(new byte[1] { 1 }, plans);
		}) != null;
	}

	public byte[] View(OculusRun run, byte[] envelope, uint killExperience = 0u, uint bossExperience = 0u)
	{
		return DungeonRewardsCn115.FreeCards(envelope, killExperience, bossExperience, Read(run).Members.SelectMany((MemberDraw m) => new DungeonRewardsCn115.FreeCard[1]
		{
			new DungeonRewardsCn115.FreeCard(m.Seat, 0u, checked((uint)m.Items.Where((Cn115ContentRewards.Draw d) => d.Item.Item == 1).Sum((Cn115ContentRewards.Draw d) => d.Item.Quantity)), new byte[21])
		}.Concat(from d in m.Items
			where d.Item.Item != 1
			select new DungeonRewardsCn115.FreeCard(m.Seat, d.Item.Item, d.Item.Quantity, d.Item.State.AsSpan(154, 21).ToArray()))).ToArray());
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid Oculus award " + why);
	}
}
