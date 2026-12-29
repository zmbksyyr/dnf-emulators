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

public sealed class StormRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfStormCatalog catalog, Func<int, int, PvfLegacyRaidScene> scene, int disconnectSeconds, Func<DateTimeOffset, string> period)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, StormRun.Checkpoint State);

	public const string Content = "storm";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public int CharacterLimit => Access.WeeklyLimit(catalog.CharacterLimit);

	public SpecialDungeonCommitResult? Claim(SpecialDungeonOwner actor, string id, Cn115ContentRewards rewards, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "storm")
		{
			return null;
		}
		string text = "card:" + actor.Character;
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
		StormRun stormRun = Decode(savedSpecialDungeon, now);
		StormRun.Card card = stormRun.FrozenCards.SingleOrDefault((StormRun.Card c) => c.Character == actor.Character);
		if ((object)card == null || !stormRun.Claim(actor.Character))
		{
			return null;
		}
		Cn115ContentRewards.Delivery? delivery = rewards.AllocateWithMail(inventory.List(actor.Account, actor.Character), card.Items);
		if ((object)delivery == null)
		{
			return null;
		}
		uint num = checked((uint)inventory.Gold(actor.Account, actor.Character));
		ulong num2 = (ulong)delivery.Direct.Gold + (ulong)card.Gold;
		if (num2 > (ulong)(uint.MaxValue - num))
		{
			return null;
		}
		uint grantedGold = (uint)num2;
		CashShopDelivery[] newItems = delivery.Direct.Inventory.NewItems;
		InventoryStackUpdate[] updates = delivery.Direct.Inventory.Updates;
		MailAttachment[] mailItems = delivery.Mail;
		long num3 = now.ToUnixTimeSeconds();
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"storm-mail:{id}:{actor.Character}")).AsSpan(0, 16));
		SpecialDungeonEconomy item = new SpecialDungeonEconomy(actor, num, 0u, grantedGold, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), newItems, updates, Array.Empty<SpecialDungeonUsage>())
		{
			Mail = ((mailItems.Length == 0) ? null : new SpecialDungeonMail(request, "风暴奖励", num3, checked(num3 + 2592000), mailItems))
		};
		Validate(stormRun, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "storm", stormRun.RulesHash, savedSpecialDungeon.Revision, Serialize(stormRun)), Owners(stormRun), text, bytes, new byte[1] { 1 }, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(item));
	}

	public int DisplayedRewards(SpecialDungeonOwner owner, string week)
	{
		if (!Access.IgnoreRewardLimits)
		{
			return Math.Min(catalog.RewardLimit, Usage(owner, week, "reward"));
		}
		return 0;
	}

	private static SpecialDungeonOwner[] Owners(StormRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(StormRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture()));
	}

	public int Usage(SpecialDungeonOwner owner, string week, string counter)
	{
		return store.Usage(owner.Account, owner.Character, "storm", week, counter, catalog.WeeklyRoot);
	}

	public SpecialDungeonUsage[] Allowances(SpecialDungeonOwner owner, StormRun run)
	{
		if (!run.Weekly)
		{
			return Array.Empty<SpecialDungeonUsage>();
		}
		int num = Usage(owner, run.EntryWeek, "fatigue");
		int num2 = Usage(owner, run.EntryWeek, "reward");
		int num3 = Access.RewardLimit(catalog.RewardLimit);
		bool flag = ((num < 0 || num > 1) ? true : false);
		if (flag || num2 < 0 || num2 >= num3)
		{
			throw Bad("weekly allowance");
		}
		return new SpecialDungeonUsage[2]
		{
			new SpecialDungeonUsage(run.EntryWeek, "fatigue", catalog.WeeklyRoot, (num == 0) ? 1 : 0, 1, num)
			{
				CheckOnly = (num != 0)
			},
			new SpecialDungeonUsage(run.EntryWeek, "reward", catalog.WeeklyRoot, 0, num3, num2)
			{
				CheckOnly = true
			}
		};
	}

	public SpecialDungeonUsage ClearCredit(SpecialDungeonOwner owner, string week)
	{
		int num = Usage(owner, week, "reward");
		int num2 = Access.RewardLimit(catalog.RewardLimit);
		if (num >= num2)
		{
			throw Bad("clear quota exhausted");
		}
		return new SpecialDungeonUsage(week, "reward", catalog.WeeklyRoot, 1, num2, num);
	}

	private void Validate(StormRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		StormRun.Restore(catalog, scene(run.Variant.Dungeon, run.Maze), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, StormRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.EntryWeek != period(now) || run.State != StormRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "storm", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public StormRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "storm"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public StormRun[] RecoverOpen(DateTimeOffset now)
	{
		List<StormRun> list = new List<StormRun>();
		foreach (var item in store.OpenRuns("storm"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (StormRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<StormRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "storm")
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
		StormRun run = Decode(savedSpecialDungeon, now);
		StormRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !checkpoint.StartedAt.HasValue && run.StartedAt.HasValue;
		bool flag2 = checkpoint.State == StormRun.RunState.Fighting && run.Encounter.Deaths.Count == checkpoint.Encounter.Deaths.Length + 1;
		bool flag3 = checkpoint.ClearPeriod == null && run.CardsFrozen;
		long[] array = run.Claims.Except(checkpoint.Claims).ToArray();
		if (transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy e) => !owners.Contains(e.Owner)) || (flag && (checkpoint.State != StormRun.RunState.Ready || run.State != StormRun.RunState.Fighting || run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.Members.Any((StormRun.Member m) => m.LifeGeneration != 0))) || array.Length > 1 || (array.Length != 0 && ((checkpoint.ClearPeriod == null) | flag | flag2 | flag3)) || (flag3 && ((checkpoint.State != StormRun.RunState.Succeeded) | flag | flag2)) || (transition2.Quests.Count > 0 && !flag2) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !owners.Contains(q.Owner)))
		{
			throw Bad("durable transition");
		}
		if (flag)
		{
			if (transition2.Economy.Count != owners.Length)
			{
				throw Bad("incomplete admission roster");
			}
			if (run.EntryWeek != period(now))
			{
				throw Bad("admission crossed reset");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				SpecialDungeonUsage[] array2 = Allowances(item.Owner, run);
				int num = ((!run.Weekly || !array2.Single((SpecialDungeonUsage u) => u.Counter == "fatigue").CheckOnly) ? run.Variant.Fatigue : 0);
				SpecialDungeonCharacterBinding specialDungeonCharacterBinding = ((run.Weekly && num != 0) ? new SpecialDungeonCharacterBinding(catalog.WeeklyRoot, run.EntryWeek, CharacterLimit) : null);
				if (item.GoldCost == 0 && !HasGrant(item) && (object)item.Experience == null && !(item.CharacterBinding != specialDungeonCharacterBinding) && (object)item.RubyCurse == null && (object)item.WatcherGauge == null)
				{
					bool num2;
					if (num != 0)
					{
						if ((object)item.Fatigue == null)
						{
							goto IL_042d;
						}
						num2 = (object)SqliteFatigueStore.Project(item.Fatigue) == null;
					}
					else
					{
						num2 = (object)item.Fatigue != null;
					}
					if (!num2 && item.Usage.SequenceEqual(array2))
					{
						CharacterFatigueConsumption fatigue = item.Fatigue;
						int num3 = fatigue?.Available ?? 0;
						int num4 = ((num != 0) ? (run.Variant.MinimumFatigue ?? (num - (fatigue?.Discount ?? 0))) : 0);
						int num5 = (run.Variant.MinimumFatigue.HasValue ? Math.Min(num, num3) : num);
						if (num3 < num4 || ((object)fatigue != null && fatigue.Cost != num5) || item.Materials.Sum((EquipmentMaterialConsumption m) => m.Count) + item.Shared.Sum((EquipmentSharedConsumption m) => m.Count) != ((!Access.FreeEntryMaterials) ? run.Variant.StoneCost : 0) || item.Materials.Any((EquipmentMaterialConsumption m) => !catalog.Stones.Contains(checked((int)m.Item.Item))) || item.Shared.Any((EquipmentSharedConsumption m) => !catalog.Stones.Contains(checked((int)m.Item))))
						{
							throw Bad("fatigue/stone quote");
						}
						continue;
					}
				}
				goto IL_042d;
				IL_042d:
				throw Bad("admission economics");
			}
		}
		else if (flag3)
		{
			HashSet<SpecialDungeonOwner> hashSet = (from m in run.Members
				where run.Eligible(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
			if (run.ClearPeriod != run.EntryWeek || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(hashSet))
			{
				throw Bad("clear credit roster/period");
			}
			foreach (SpecialDungeonEconomy item2 in transition2.Economy)
			{
				if (!Plain(item2) || !item2.Usage.SequenceEqual((!run.Weekly) ? Array.Empty<SpecialDungeonUsage>() : new SpecialDungeonUsage[1] { ClearCredit(item2.Owner, run.EntryWeek) }))
				{
					throw Bad("clear economics");
				}
			}
		}
		else
		{
			if (array.Length != 0)
			{
				throw Bad("Claims require frozen-instance allocation");
			}
			foreach (SpecialDungeonEconomy item3 in transition2.Economy)
			{
				if (!flag2 || !Plain(item3, experience: true) || item3.Usage.Count != 0 || (object)item3.Experience == null)
				{
					throw Bad("economics outside kill/claim");
				}
			}
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "storm", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members
				where m.Expired || run.Exited.Contains(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<StormRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "storm" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		StormRun stormRun = Decode(savedSpecialDungeon, now);
		StormRun.Checkpoint checkpoint = stormRun.Capture();
		if (stormRun.State != StormRun.RunState.Fighting || !update(stormRun) || stormRun.State != StormRun.RunState.Fighting || stormRun.Attempt != checkpoint.Attempt || stormRun.Encounter.Room != checkpoint.Encounter.Room || stormRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || stormRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(stormRun, now);
		return new SpecialDungeonCheckpoint(id, "storm", stormRun.RulesHash, savedSpecialDungeon.Revision, Serialize(stormRun));
	}

	private StormRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((StormRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || envelope.State.DisconnectSeconds != disconnectSeconds || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		StormRun stormRun = StormRun.Restore(catalog, scene(envelope.State.Dungeon, envelope.State.Maze), envelope.State, now, envelope.Process != process);
		if (stormRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return stormRun;
	}

	private static bool HasGrant(SpecialDungeonEconomy e)
	{
		if (e.GoldReward == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0)
		{
			return (object)e.Mail != null;
		}
		return true;
	}

	private static bool Plain(SpecialDungeonEconomy e, bool experience = false, bool gold = false)
	{
		if (e.GoldCost == 0 && (gold || e.GoldReward == 0) && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (object)e.CharacterBinding == null && (object)e.RubyCurse == null && (object)e.WatcherGauge == null)
		{
			if (!experience)
			{
				return (object)e.Experience == null;
			}
			return true;
		}
		return false;
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Storm storage " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "storm" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		StormRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		StormRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((StormRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "storm", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
