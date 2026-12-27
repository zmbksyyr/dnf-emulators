using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanPreRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfAsrahanPreCatalog rules, Func<AsrahanPrePlan, PvfLegacyRaidScene> scene, Func<DateTimeOffset, string> period)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, AsrahanPreRun.Checkpoint State);

	public const string Content = "asrahan-pre";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	private DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public int RemainingEntries(SpecialDungeonOwner owner, string week)
	{
		if (!Access.IgnoreWeeklyEntryLimits)
		{
			return Math.Clamp(rules.WeeklyEntries - UsedEntries(owner, week), 0, rules.WeeklyEntries);
		}
		return rules.WeeklyEntries;
	}

	public int DisplayedRewards(SpecialDungeonOwner owner, string week)
	{
		if (!Access.IgnoreRewardLimits)
		{
			return UsedRewards(owner, week);
		}
		return 0;
	}

	private static SpecialDungeonOwner[] Owners(AsrahanPreRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(AsrahanPreRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public int Usage(SpecialDungeonOwner owner, string week, string counter)
	{
		return store.Usage(owner.Account, owner.Character, "asrahan-pre", week, counter, rules.Dungeon);
	}

	public int UsedEntries(SpecialDungeonOwner owner, string week)
	{
		return checked(Usage(owner, week, "entry") - Usage(owner, week, "refund"));
	}

	public int UsedRewards(SpecialDungeonOwner owner, string week)
	{
		return checked(Usage(owner, week, "reward") - Usage(owner, week, "reward-refund"));
	}

	public SpecialDungeonUsage[] Admission(SpecialDungeonOwner owner, string week)
	{
		int num = Usage(owner, week, "entry");
		int num2 = Usage(owner, week, "refund");
		int num3 = Usage(owner, week, "reward");
		int num4 = Usage(owner, week, "reward-refund");
		DungeonAccessSettings access = Access;
		if (num2 > num || num >= access.WeeklyLimit(rules.WeeklyEntries, num2) || num4 > num3 || num3 >= access.RewardLimit(rules.WeeklyRewards, num4))
		{
			throw Bad("weekly allowance exhausted");
		}
		return new SpecialDungeonUsage[4]
		{
			new SpecialDungeonUsage(week, "entry", rules.Dungeon, 1, access.WeeklyLimit(rules.WeeklyEntries, num2), num),
			new SpecialDungeonUsage(week, "refund", rules.Dungeon, 0, num, num2)
			{
				CheckOnly = true
			},
			new SpecialDungeonUsage(week, "reward", rules.Dungeon, 0, access.RewardLimit(rules.WeeklyRewards, num4), num3)
			{
				CheckOnly = true
			},
			new SpecialDungeonUsage(week, "reward-refund", rules.Dungeon, 0, num3, num4)
			{
				CheckOnly = true
			}
		};
	}

	public SpecialDungeonUsage Credit(SpecialDungeonOwner owner, string week)
	{
		int num = Usage(owner, week, "reward");
		int num2 = Usage(owner, week, "reward-refund");
		int num3 = Access.RewardLimit(rules.WeeklyRewards, num2);
		if (num2 > num || num >= num3)
		{
			throw Bad("reward quota exhausted");
		}
		return new SpecialDungeonUsage(week, "reward", rules.Dungeon, 1, num3, num);
	}

	private void Validate(AsrahanPreRun run, DateTimeOffset now)
	{
		AsrahanPreRun.Restore(rules, scene(run.Plan), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, AsrahanPreRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.EntryWeek != period(now) || run.State != AsrahanPreRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation identity");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "asrahan-pre", rules.Fingerprint, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public AsrahanPreRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "asrahan-pre"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public AsrahanPreRun[] RecoverOpen(DateTimeOffset now)
	{
		List<AsrahanPreRun> list = new List<AsrahanPreRun>();
		foreach (var item in store.OpenRuns("asrahan-pre"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (AsrahanPreRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<AsrahanPreRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-pre")
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanPreRun run = Decode(savedSpecialDungeon, now);
		AsrahanPreRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !checkpoint.AdmittedAt.HasValue && run.AdmittedAt.HasValue;
		bool flag2 = checkpoint.State == AsrahanPreRun.RunState.Fighting && run.Encounter.Deaths.Count == checkpoint.Encounter.Deaths.Length + 1;
		bool flag3 = checkpoint.State == AsrahanPreRun.RunState.Fighting && run.State == AsrahanPreRun.RunState.Succeeded;
		bool flag4 = checkpoint.Rewards.Length == 0 && run.RewardsFrozen;
		if (transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy e) => !owners.Contains(e.Owner)) || run.Encounter.Deaths.Count < checkpoint.Encounter.Deaths.Length || run.Encounter.Deaths.Count > checkpoint.Encounter.Deaths.Length + 1 || !run.Claims.SetEquals(checkpoint.Claims) || flag4 != flag3 || (flag3 && !flag2) || (!flag4 && !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(run.FrozenRewards).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(checkpoint.Rewards))) || (flag && (((checkpoint.State != AsrahanPreRun.RunState.Countdown || run.State != AsrahanPreRun.RunState.Selecting) | flag2) || run.Published || run.EntryWeek != period(now))) || (transition2.Quests.Count != 0 && !flag2) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !owners.Contains(q.Owner)))
		{
			throw Bad("transition kind");
		}
		if (flag)
		{
			if (!transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(owners))
			{
				throw Bad("incomplete admission roster");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				if (!Plain(item) || !item.Usage.SequenceEqual(Admission(item.Owner, run.EntryWeek)))
				{
					throw Bad("admission economics");
				}
			}
		}
		else if (flag3)
		{
			HashSet<SpecialDungeonOwner> hashSet = owners.Where((SpecialDungeonOwner o) => run.Eligible.Contains(o.Character)).ToHashSet();
			if (!transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(hashSet))
			{
				throw Bad("incomplete clear roster");
			}
			foreach (SpecialDungeonEconomy item2 in transition2.Economy)
			{
				if (!Plain(item2) || !item2.Usage.SequenceEqual(new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(Credit(item2.Owner, run.EntryWeek))))
				{
					throw Bad("clear economics");
				}
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw Bad("economic change outside admission/final death");
		}
		IReadOnlyList<SpecialDungeonEconomy> readOnlyList = transition2.Economy;
		if (run.State == AsrahanPreRun.RunState.Abandoned && run.AdmittedAt.HasValue && !run.Published && !run.Refunded)
		{
			if (readOnlyList.Count != 0 || transition2.Quests.Count != 0)
			{
				throw Bad("mixed unpublished refund");
			}
			readOnlyList = owners.Select((SpecialDungeonOwner o) =>
			{
				int num = Usage(o, run.EntryWeek, "entry");
				int num2 = Usage(o, run.EntryWeek, "refund");
				if (num <= num2)
				{
					throw Bad("missing refundable entry");
				}
				return new SpecialDungeonEconomy(o, checked((uint)inventory.Gold(o.Account, o.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(run.EntryWeek, "refund", rules.Dungeon, 1, num, num2)));
			}).ToArray();
			run.RecordUnpublishedRefund();
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "asrahan-pre", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members
				where m.Expired || run.Exited.Contains(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, owners, key, identity, transition2.Response, readOnlyList, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<AsrahanPreRun, bool> change)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-pre" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		AsrahanPreRun asrahanPreRun = Decode(savedSpecialDungeon, now);
		AsrahanPreRun.Checkpoint checkpoint = asrahanPreRun.Capture();
		if (asrahanPreRun.State != AsrahanPreRun.RunState.Fighting || !change(asrahanPreRun) || asrahanPreRun.State != checkpoint.State || asrahanPreRun.Attempt != checkpoint.Attempt || asrahanPreRun.Encounter.Room != checkpoint.Encounter.Room || asrahanPreRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(asrahanPreRun, now);
		return new SpecialDungeonCheckpoint(id, "asrahan-pre", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanPreRun));
	}

	public SpecialDungeonCommitResult? Claim(SpecialDungeonOwner actor, string id, Cn115ContentRewards rewards, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-pre")
		{
			return null;
		}
		string text = "reward:" + actor.Character;
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanPreRun asrahanPreRun = Decode(savedSpecialDungeon, now);
		AsrahanPreRun.Award award = asrahanPreRun.FrozenRewards.SingleOrDefault((AsrahanPreRun.Award a) => a.Character == actor.Character);
		if ((object)award == null || !asrahanPreRun.Claim(actor.Character))
		{
			return null;
		}
		Cn115ContentRewards.Delivery delivery = rewards.AllocateWithMail(inventory.List(actor.Account, actor.Character), award.Items);
		uint num = checked((uint)inventory.Gold(actor.Account, actor.Character));
		uint grantedGold = ((object)delivery == null) ? 0u : (uint)Math.Min((ulong)delivery.Direct.Gold, (ulong)(uint.MaxValue - num));
		CashShopDelivery[] newItems = ((object)delivery == null) ? Array.Empty<CashShopDelivery>() : delivery.Direct.Inventory.NewItems;
		InventoryStackUpdate[] updates = ((object)delivery == null) ? Array.Empty<InventoryStackUpdate>() : delivery.Direct.Inventory.Updates;
		MailAttachment[] mailItems = ((object)delivery == null) ? Array.Empty<MailAttachment>() : delivery.Mail;
		long num2 = now.ToUnixTimeSeconds();
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"asrahan-pre:{id}:{actor.Character}")).AsSpan(0, 16));
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, num, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "雾隐之地奖励", num2, checked(num2 + 2592000), mailItems))
		};
		Validate(asrahanPreRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "asrahan-pre", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(asrahanPreRun)), Owners(asrahanPreRun), text, bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	private AsrahanPreRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing state");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((AsrahanPreRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.Plan.RulesHash || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		AsrahanPrePlan arg = AsrahanPrePlan.Restore(rules, envelope.State.Plan);
		AsrahanPreRun asrahanPreRun = AsrahanPreRun.Restore(rules, scene(arg), envelope.State, now, envelope.Process != process);
		if (asrahanPreRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return asrahanPreRun;
	}

	private static bool Plain(SpecialDungeonEconomy e)
	{
		if (e.GoldCost == 0 && e.GoldReward == 0 && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (object)e.Experience == null && (object)e.CharacterBinding == null && (object)e.RubyCurse == null && (object)e.WatcherGauge == null && (object)e.ArbitratorProgress == null)
		{
			return (object)e.Dazzlement == null;
		}
		return false;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Asrahan Pre storage: " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "asrahan-pre" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		AsrahanPreRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		AsrahanPreRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AsrahanPreRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
		if ((object)groundDrop == null)
		{
			return null;
		}
		string text = $"ground:{actor.Character}:{key}";
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint num2 = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !run.PickGround(actor.Character, connection, attempt, key, slot))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "asrahan-pre", rules.Fingerprint, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
