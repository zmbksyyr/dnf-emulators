using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AssaultRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfAssaultCatalog catalog, Func<int, PvfLegacyRaidScene> scene, int disconnectSeconds, Func<DateTimeOffset, AssaultRunStore.Period> period)
{
	public sealed record Period(string Day, int Weekday);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, AssaultRun.Checkpoint State)
	{
		public DungeonAccessSettings? EntryAccess { get; set; }
	}

	public const string Content = "assault";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	private static SpecialDungeonOwner[] Owners(AssaultRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private DungeonAccessSettings EntryAccess(AssaultRun run)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		Envelope? envelope = null;
		if ((object)savedSpecialDungeon != null)
		{
			EnsureContent(savedSpecialDungeon);
			envelope = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload);
		}
		if (!(envelope?.State.StartedAt).HasValue)
		{
			return Access;
		}
		return envelope.EntryAccess ?? new DungeonAccessSettings();
	}

	private byte[] Serialize(AssaultRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture())
		{
			EntryAccess = (run.StartedAt.HasValue ? EntryAccess(run) : null)
		});
	}

	public int Usage(SpecialDungeonOwner owner, string day, bool hidden)
	{
		return store.Usage(owner.Account, owner.Character, "assault", day, hidden ? "hidden" : "normal", catalog.HiddenRoot);
	}

	public SpecialDungeonUsage[] Allowances(SpecialDungeonOwner owner, int dungeon, DateTimeOffset now)
	{
		Period period2 = period(now);
		PvfAssaultCatalog.Mission mission = catalog.Missions[dungeon];
		bool flag = string.IsNullOrWhiteSpace(period2.Day);
		if (!flag)
		{
			int weekday = period2.Weekday;
			bool flag2 = ((weekday < 0 || weekday > 6) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("period");
		}
		int num = Usage(owner, period2.Day, hidden: false);
		int num2 = Usage(owner, period2.Day, hidden: true);
		if (!catalog.Available(period2.Weekday, mission.Root, num, num2, Access.IgnoreDailyEntryLimits).Contains(mission))
		{
			throw Bad("daily mission/quota");
		}
		return new SpecialDungeonUsage[2]
		{
			new SpecialDungeonUsage(period2.Day, "normal", catalog.HiddenRoot, 0, Access.DailyLimit(3), num)
			{
				CheckOnly = true
			},
			new SpecialDungeonUsage(period2.Day, "hidden", catalog.HiddenRoot, 0, Access.DailyLimit(1), num2)
			{
				CheckOnly = true
			}
		};
	}

	public SpecialDungeonUsage ClearCredit(SpecialDungeonOwner owner, bool hidden, DateTimeOffset now, AssaultRun? run = null)
	{
		Period period2 = period(now);
		int num = Usage(owner, period2.Day, hidden);
		int native = (hidden ? 1 : 3);
		native = ((run == null) ? Access : EntryAccess(run)).DailyLimit(native);
		if (num >= native)
		{
			throw Bad("clear quota exhausted");
		}
		return new SpecialDungeonUsage(period2.Day, hidden ? "hidden" : "normal", catalog.HiddenRoot, 1, native, num);
	}

	private void Validate(AssaultRun run, DateTimeOffset now)
	{
		if (run.DisconnectSeconds != disconnectSeconds)
		{
			throw Bad("recovery policy changed");
		}
		AssaultRun.Restore(catalog, scene(run.Mission.Dungeon), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, AssaultRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != AssaultRun.RunState.Ready || actor.Character != run.Leader || !array.Contains(actor))
		{
			throw Bad("creation owner/state");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "assault", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public AssaultRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "assault"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public AssaultRun[] RecoverOpen(DateTimeOffset now)
	{
		List<AssaultRun> list = new List<AssaultRun>();
		foreach (var item in store.OpenRuns("assault"))
		{
			string text = "recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (AssaultRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<AssaultRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "assault")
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
		AssaultRun run = Decode(savedSpecialDungeon, now);
		AssaultRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = !checkpoint.StartedAt.HasValue && run.StartedAt.HasValue;
		bool flag2 = checkpoint.State == AssaultRun.RunState.Fighting && run.Encounter.Deaths.Count == checkpoint.Encounter.Deaths.Length + 1;
		bool flag3 = checkpoint.ClearPeriod == null && run.CardsFrozen;
		long[] array = run.Claims.Except(checkpoint.Claims).ToArray();
		if (transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).Distinct().Count() != transition2.Economy.Count || transition2.Economy.Any((SpecialDungeonEconomy e) => !owners.Contains(e.Owner)) || (flag && (checkpoint.State != AssaultRun.RunState.Ready || run.State != AssaultRun.RunState.Fighting || run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.Members.Any((AssaultRun.Member m) => m.LifeGeneration != 0))) || array.Length > 1 || (array.Length != 0 && ((checkpoint.ClearPeriod == null) | flag | flag2 | flag3)) || (flag3 && ((checkpoint.State != AssaultRun.RunState.Succeeded) | flag | flag2)) || (transition2.Quests.Count > 0 && !flag2) || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !owners.Contains(q.Owner)))
		{
			throw Bad("durable transition");
		}
		if (flag)
		{
			if (transition2.Economy.Count != owners.Length)
			{
				throw Bad("incomplete admission roster");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				long num = item.Materials.Sum((EquipmentMaterialConsumption m) => m.Count) + item.Shared.Sum((EquipmentSharedConsumption m) => m.Count);
				if (item.GoldCost == 0 && !HasGrant(item) && (object)item.Experience == null && (object)item.CharacterBinding == null && (object)item.RubyCurse == null)
				{
					CharacterFatigueConsumption fatigue = item.Fatigue;
					if ((object)fatigue != null && fatigue.Cost == run.Mission.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null && num == ((!Access.FreeEntryMaterials) ? run.Mission.Cost : 0) && !item.Materials.Any((EquipmentMaterialConsumption m) => m.Item.Item != run.Mission.Ticket) && !item.Shared.Any((EquipmentSharedConsumption m) => m.Item != run.Mission.Ticket) && item.Usage.SequenceEqual(Allowances(item.Owner, run.Mission.Dungeon, now)))
					{
						continue;
					}
				}
				throw Bad("admission economics");
			}
		}
		else if (flag3)
		{
			HashSet<SpecialDungeonOwner> hashSet = (from m in run.Members
				where run.Eligible(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
			if (run.ClearPeriod != period(run.SucceededAt.Value).Day || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(hashSet))
			{
				throw Bad("clear credit roster/period");
			}
			foreach (SpecialDungeonEconomy item2 in transition2.Economy)
			{
				if (!Plain(item2) || item2.Usage.Count != 1 || item2.Usage[0] != ClearCredit(item2.Owner, run.Hidden, run.SucceededAt.Value, run))
				{
					throw Bad("clear economics");
				}
			}
		}
		else
		{
			if (array.Length == 1)
			{
				long claimant = array[0];
				AssaultRun.Card card = checkpoint.Cards.Single((AssaultRun.Card c) => c.Character == claimant);
				if (claimant == actor.Character && transition2.Economy.Count == 1)
				{
					SpecialDungeonEconomy specialDungeonEconomy = transition2.Economy[0];
					if ((object)specialDungeonEconomy != null && !(specialDungeonEconomy.Owner != actor) && Plain(specialDungeonEconomy, experience: false, gold: true) && specialDungeonEconomy.GoldReward == card.Gold && specialDungeonEconomy.Usage.Count == 0)
					{
						goto IL_06fd;
					}
				}
				throw Bad("card economics");
			}
			foreach (SpecialDungeonEconomy item3 in transition2.Economy)
			{
				if (!flag2 || !Plain(item3, experience: true) || item3.Usage.Count != 0 || (object)item3.Experience == null)
				{
					throw Bad("economics outside kill/claim");
				}
			}
		}
		goto IL_06fd;
		IL_06fd:
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "assault", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members
				where m.Expired || run.Exited.Contains(m.Character)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<AssaultRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "assault" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		AssaultRun assaultRun = Decode(savedSpecialDungeon, now);
		AssaultRun.Checkpoint checkpoint = assaultRun.Capture();
		if (assaultRun.State != AssaultRun.RunState.Fighting || !update(assaultRun) || assaultRun.State != AssaultRun.RunState.Fighting || assaultRun.Attempt != checkpoint.Attempt || assaultRun.Encounter.Room != checkpoint.Encounter.Room || assaultRun.Encounter.Layer != checkpoint.Encounter.Layers.GetValueOrDefault(checkpoint.Encounter.Room, -1) || assaultRun.Encounter.Deaths.Count != checkpoint.Encounter.Deaths.Length)
		{
			throw Bad("battle use transition");
		}
		Validate(assaultRun, now);
		return new SpecialDungeonCheckpoint(id, "assault", assaultRun.RulesHash, savedSpecialDungeon.Revision, Serialize(assaultRun));
	}

	private AssaultRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		EnsureContent(saved);
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((AssaultRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || envelope.State.DisconnectSeconds != disconnectSeconds || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		AssaultRun assaultRun = AssaultRun.Restore(catalog, scene(envelope.State.Dungeon), envelope.State, now, envelope.Process != process);
		if (assaultRun.Closed != saved.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return assaultRun;
	}

	private static void EnsureContent(SavedSpecialDungeon saved)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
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
		if (e.GoldCost == 0 && (gold || e.GoldReward == 0) && e.Materials.Count == 0 && e.Shared.Count == 0 && e.Deliveries.Count == 0 && e.StackUpdates.Count == 0 && (object)e.Mail == null && (object)e.Fatigue == null && (object)e.CharacterBinding == null && (object)e.RubyCurse == null)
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
		return new InvalidDataException("Invalid Assault storage " + detail);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "assault" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		AssaultRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		AssaultRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((AssaultRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "assault", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
