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

public sealed class TotalWarRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfTotalWarCatalog rules)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, string Period, TotalWarRun.Checkpoint State)
	{
		public DungeonAccessSettings? RewardAccess { get; init; }
	}

	public const string Content = "special:TotalWar";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, TotalWarRun run, string period, string key, byte[] identity, byte[] response)
	{
		SpecialDungeonOwner[] array = Owners(run);
		TotalWarRun.Restore(rules, run.Capture(), run.ReadyAt, disconnect: false);
		if (run.State != TotalWarRun.RunState.Countdown || actor.Character != run.Leader || !array.Contains(actor) || string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Invalid Total War admission");
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, run.Id.ToString("N"), key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		SpecialDungeonOwner[] array2 = array;
		foreach (SpecialDungeonOwner specialDungeonOwner in array2)
		{
			int num = store.Usage(specialDungeonOwner.Account, specialDungeonOwner.Character, "special:TotalWar", period, "reward", -1);
			if (num >= Access.RewardLimit(rules.WeeklyRewards))
			{
				return null;
			}
			list.Add(new SpecialDungeonEconomy(specialDungeonOwner, checked((uint)inventory.Gold(specialDungeonOwner.Account, specialDungeonOwner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(new SpecialDungeonUsage[2]
			{
				new SpecialDungeonUsage(period, "entry", -1, 1, Access.WeeklyLimit(rules.WeeklyEntries)),
				new SpecialDungeonUsage(period, "reward", -1, 0, Access.RewardLimit(rules.WeeklyRewards), num)
				{
					CheckOnly = true
				}
			})));
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "special:TotalWar", run.RulesHash, -1L, Serialize(run, period)), array, key, identity, response, list);
	}

	public TotalWarRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "special:TotalWar"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public TotalWarRun[] RecoverOpen(DateTimeOffset now)
	{
		List<TotalWarRun> list = new List<TotalWarRun>();
		foreach (var item in store.OpenRuns("special:TotalWar"))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (TotalWarRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw new InvalidDataException("Total War recovery conflicted");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonUsage RewardAllowance(TotalWarRun run, SpecialDungeonOwner owner, string period)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Invalid Total War reward owner");
		}
		int num = store.Usage(owner.Account, owner.Character, "special:TotalWar", period, "reward", -1);
		int num2 = RewardAccess(run).RewardLimit(rules.WeeklyRewards);
		bool flag = run.RewardEligible(owner.Character) && num < num2;
		return new SpecialDungeonUsage(period, "reward", -1, flag ? 1 : 0, num2, num)
		{
			CheckOnly = (!flag && num < num2)
		};
	}

	public string Period(SpecialDungeonOwner actor, string id)
	{
		SavedSpecialDungeon? savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "special:TotalWar")
		{
			throw new InvalidDataException("Missing owned Total War run");
		}
		string text = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload)?.Period;
		if (text == null || text.Length <= 0)
		{
			throw new InvalidDataException("Missing Total War admission period");
		}
		return text;
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<TotalWarRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing Total War run");
		TotalWarRun totalWarRun = Decode(savedSpecialDungeon, now);
		if (totalWarRun.State != TotalWarRun.RunState.Fighting || !transition(totalWarRun) || totalWarRun.State != TotalWarRun.RunState.Fighting)
		{
			throw new InvalidDataException("Total War battle use is unavailable");
		}
		TotalWarRun.Restore(rules, totalWarRun.Capture(), now, disconnect: false);
		return new SpecialDungeonCheckpoint(id, "special:TotalWar", totalWarRun.RulesHash, savedSpecialDungeon.Revision, Serialize(totalWarRun, JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period));
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		string text = $"ground:{actor.Character}:{key}";
		byte[] bytes = Encoding.UTF8.GetBytes(text);
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "special:TotalWar")
		{
			return null;
		}
		TotalWarRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		TotalWarRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((TotalWarRun.GroundDrop d) => d.Key == key && d.Character == actor.Character && d.Cell == run.Position);
		if ((object)groundDrop == null)
		{
			return null;
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, text, bytes);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(2));
		uint num2 = ((num == 0) ? BinaryPrimitives.ReadUInt32LittleEndian(groundDrop.Core.AsSpan(6)) : 0u);
		if (num == 0 != ((object)grant == null) || !run.PickGround(actor.Character, attempt, key, slot, now))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		TotalWarRun.Restore(rules, run.Capture(), now, disconnect: false);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "special:TotalWar", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run, JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period)), Owners(run), text, bytes, response, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<TotalWarRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "special:TotalWar")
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
		TotalWarRun totalWarRun = Decode(savedSpecialDungeon, now);
		TotalWarRun.RunState state = totalWarRun.State;
		byte[] rewardDraw = totalWarRun.RewardDraw;
		string period = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period;
		Transition transition2 = transition(totalWarRun);
		if (state == TotalWarRun.RunState.Succeeded && totalWarRun.State == TotalWarRun.RunState.Result)
		{
			SpecialDungeonOwner[] array = Owners(totalWarRun);
			if (rewardDraw.Length == 0 || !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)totalWarRun.RewardDraw) || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)totalWarRun.FrozenReward) || transition2.Economy.Count != array.Length || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array))
			{
				throw new InvalidDataException("Total War awards require the saved draw and every paid owner");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				SpecialDungeonUsage specialDungeonUsage = RewardAllowance(totalWarRun, item.Owner, period);
				if (item.GoldCost != 0 || item.Materials.Count != 0 || item.Shared.Count != 0 || (object)item.Fatigue != null || item.Usage.Count != 1 || item.Usage[0] != specialDungeonUsage || (specialDungeonUsage.Amount == 0 && (item.GoldReward != 0 || item.Deliveries.Count != 0 || item.StackUpdates.Count != 0 || (object)item.Mail != null)))
				{
					throw new InvalidDataException("Total War award differs from its earned allowance");
				}
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw new InvalidDataException("Total War economy is outside settlement");
		}
		if (transition2.Quests.Count != 0 && (state != TotalWarRun.RunState.Fighting || totalWarRun.State != TotalWarRun.RunState.Succeeded || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !Owners(totalWarRun).Contains(q.Owner))))
		{
			throw new InvalidDataException("Total War quest progress requires an owned successful run");
		}
		TotalWarRun.Restore(rules, totalWarRun.Capture(), now, disconnect: false);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "special:TotalWar", totalWarRun.RulesHash, savedSpecialDungeon.Revision, Serialize(totalWarRun, period), totalWarRun.Closed), Owners(totalWarRun), key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	private TotalWarRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing Total War checkpoint");
		if (saved.Content != "special:TotalWar" || string.IsNullOrWhiteSpace(envelope.Period) || saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !saved.Owners.ToHashSet().SetEquals(envelope.State.Members.Select((TotalWarRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))))
		{
			throw new InvalidDataException("Total War checkpoint identity mismatch");
		}
		TotalWarRun totalWarRun = TotalWarRun.Restore(rules, envelope.State, now, envelope.Process != process);
		if (totalWarRun.Closed != saved.Closed)
		{
			throw new InvalidDataException("Total War stored closure mismatch");
		}
		return totalWarRun;
	}

	private DungeonAccessSettings RewardAccess(TotalWarRun run)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		Envelope envelope = (((object)savedSpecialDungeon == null) ? null : JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload));
		if ((object)envelope == null || envelope.State.RewardDraw.Length == 0)
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
	}

	private byte[] Serialize(TotalWarRun run, string period)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, period, run.Capture())
		{
			RewardAccess = ((run.RewardDraw.Length != 0) ? RewardAccess(run) : null)
		});
	}

	private static SpecialDungeonOwner[] Owners(TotalWarRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}
}
