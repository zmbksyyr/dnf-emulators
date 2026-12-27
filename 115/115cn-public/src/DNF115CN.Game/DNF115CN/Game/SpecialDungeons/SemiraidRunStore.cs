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

public sealed class SemiraidRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfSemiraidCatalog catalog)
{
	public sealed record Period(string Day, string Week);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, SemiraidRun.Checkpoint State, string? BindingRules = null);

	private readonly string process = Guid.NewGuid().ToString("N");

	public string Content
	{
		get
		{
			if (catalog.Kind != PvfSemiraidCatalog.Family.Exile)
			{
				return "semiraid:evildomwar";
			}
			return "semiraid:exile";
		}
	}

	public Cn115SingleDungeonBindings? Bindings { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public SpecialDungeonCharacterBinding? AdmissionBinding(SemiraidRun run, DateTimeOffset now)
	{
		if (run.Mode.Id != 2)
		{
			return null;
		}
		return Bindings?.Quote(run.Mode.CounterDungeon, now);
	}

	private static SpecialDungeonOwner[] Owners(SemiraidRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private byte[] Serialize(SemiraidRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture(), Bindings?.Fingerprint));
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, SemiraidRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		SemiraidRun.Restore(catalog, run.Capture(), now, disconnect: false, squadFriendly: SquadFriendly);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != SemiraidRun.RunState.Ready || run.Leader != actor.Character || !array.Contains(actor))
		{
			throw Bad("recruitment");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), Content, run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public SemiraidRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == Content))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public SemiraidRun[] RecoverOpen(DateTimeOffset now)
	{
		List<SemiraidRun> list = new List<SemiraidRun>();
		foreach (var item in store.OpenRuns(Content))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (SemiraidRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonUsage[] Allowances(SemiraidRun run, SpecialDungeonOwner owner, Period period, bool admission)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period.Day) || string.IsNullOrWhiteSpace(period.Week))
		{
			throw Bad("allowance identity");
		}
		List<SpecialDungeonUsage> result = new List<SpecialDungeonUsage>();
		bool consume = !admission && run.Participants.Contains(owner.Character);
		Add(period.Day, "daily", run.Mode.DailyLimit, consume);
		Add(period.Week, "weekly", run.Mode.WeeklyLimit, consume);
		if (!admission && run.Mode.BossRewardLimit > 0)
		{
			Add(period.Week, "boss", run.Mode.BossRewardLimit, consume, optional: true);
		}
		return result.ToArray();
		void Add(string key, string counter, int maximum, bool flag, bool optional = false)
		{
			int num = store.Usage(owner.Account, owner.Character, Content, key, counter, -1);
			if ((admission | flag) && !optional && num >= maximum)
			{
				throw Bad("exhausted " + counter + " allowance");
			}
			int num2 = ((flag && num < maximum) ? 1 : 0);
			result.Add(new SpecialDungeonUsage(key, counter, -1, num2, maximum, num)
			{
				CheckOnly = (num2 == 0)
			});
		}
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<SemiraidRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != Content)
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
		SemiraidRun semiraidRun = Decode(savedSpecialDungeon, now);
		SemiraidRun.Checkpoint checkpoint = semiraidRun.Capture();
		Transition transition2 = transition(semiraidRun);
		SpecialDungeonOwner[] array = Owners(semiraidRun);
		bool flag;
		switch (checkpoint.State)
		{
		case SemiraidRun.RunState.Ready:
		{
			SemiraidRun.RunState state = semiraidRun.State;
			bool flag2 = (((uint)state <= 1u || state == SemiraidRun.RunState.Abandoned) ? true : false);
			flag = flag2;
			break;
		}
		case SemiraidRun.RunState.Running:
		{
			SemiraidRun.RunState state = semiraidRun.State;
			bool flag2 = (((uint)(state - 1) <= 1u || state == SemiraidRun.RunState.Abandoned) ? true : false);
			flag = flag2;
			break;
		}
		case SemiraidRun.RunState.Succeeded:
		{
			SemiraidRun.RunState state = semiraidRun.State;
			bool flag2 = (uint)(state - 2) <= 1u;
			flag = flag2;
			break;
		}
		case SemiraidRun.RunState.Result:
		{
			SemiraidRun.RunState state = semiraidRun.State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = flag2;
			break;
		}
		default:
			flag = false;
			break;
		}
		if (!flag)
		{
			throw Bad("skipped durable transition");
		}
		if (checkpoint.State == SemiraidRun.RunState.Ready && semiraidRun.StartedAt.HasValue)
		{
			if (semiraidRun.State != SemiraidRun.RunState.Running || semiraidRun.Board.Attempt != 0L)
			{
				throw Bad("admission transition");
			}
			FullRoster(transition2.Economy, array);
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				if (item.GoldCost == 0 && item.GoldReward == 0 && item.Materials.Count == 0 && item.Shared.Count == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && (object)item.Mail == null)
				{
					CharacterFatigueConsumption fatigue = item.Fatigue;
					if ((object)fatigue != null && fatigue.Cost == semiraidRun.Mode.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null)
					{
						ValidateUsage(semiraidRun, item, admission: true);
						if (item.CharacterBinding != AdmissionBinding(semiraidRun, now))
						{
							throw Bad("guide character roster");
						}
						continue;
					}
				}
				throw Bad("admission economy");
			}
		}
		else if (checkpoint.State == SemiraidRun.RunState.Succeeded && semiraidRun.State == SemiraidRun.RunState.Result)
		{
			FullRoster(transition2.Economy, array);
			if (checkpoint.RewardDraw.Length == 0 || !((ReadOnlySpan<byte>)checkpoint.RewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)semiraidRun.RewardDraw) || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)semiraidRun.RewardPlan))
			{
				throw Bad("unfrozen settlement");
			}
			foreach (SpecialDungeonEconomy item2 in transition2.Economy)
			{
				if (item2.GoldCost != 0 || item2.Materials.Count != 0 || item2.Shared.Count != 0 || (object)item2.Fatigue != null || (object)item2.CharacterBinding != null || (!semiraidRun.Participants.Contains(item2.Owner.Character) && (item2.GoldReward != 0 || item2.Deliveries.Count != 0 || item2.StackUpdates.Count != 0 || (object)item2.Mail != null)))
				{
					throw Bad("unearned settlement");
				}
				ValidateUsage(semiraidRun, item2, admission: false);
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw Bad("economy outside admission/settlement");
		}
		flag = transition2.Quests.Count > 0;
		if (flag)
		{
			bool flag2 = checkpoint.State != SemiraidRun.RunState.Running || !checkpoint.Board.ActiveDungeon.HasValue;
			if (!flag2)
			{
				SemiraidRun.RunState state2 = semiraidRun.State;
				bool flag3 = (uint)(state2 - 1) <= 1u;
				flag2 = !flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("quest progression without battle");
		}
		SemiraidRun.Restore(catalog, semiraidRun.Capture(), now, disconnect: false, squadFriendly: SquadFriendly);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, Content, semiraidRun.RulesHash, savedSpecialDungeon.Revision, Serialize(semiraidRun), semiraidRun.Closed), array, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	private static void ValidateUsage(SemiraidRun run, SpecialDungeonEconomy e, bool admission)
	{
		bool flag = !admission && run.Participants.Contains(e.Owner.Character);
		Dictionary<string, int> dictionary = new Dictionary<string, int>
		{
			["daily"] = run.Mode.DailyLimit,
			["weekly"] = run.Mode.WeeklyLimit
		};
		if (!admission && run.Mode.BossRewardLimit > 0)
		{
			dictionary.Add("boss", run.Mode.BossRewardLimit);
		}
		if (e.Usage.Count != dictionary.Count || !e.Usage.Select((SpecialDungeonUsage u) => u.Counter).ToHashSet().SetEquals(dictionary.Keys))
		{
			throw Bad("missing allowance");
		}
		foreach (SpecialDungeonUsage item in e.Usage)
		{
			int num = dictionary[item.Counter];
			if (!string.IsNullOrWhiteSpace(item.Period) && !item.AccountScope && item.Stage == -1 && item.Maximum == num)
			{
				int? expectedCount = item.ExpectedCount;
				if (expectedCount.HasValue)
				{
					int valueOrDefault = expectedCount.GetValueOrDefault();
					if (valueOrDefault >= 0 && (!(admission | flag) || !(item.Counter != "boss") || valueOrDefault < num))
					{
						int num2 = ((flag && valueOrDefault < num) ? 1 : 0);
						if (item.Amount != num2 || item.CheckOnly != (num2 == 0))
						{
							throw Bad("allowance consumption");
						}
						continue;
					}
				}
			}
			throw Bad("allowance identity/limit");
		}
		if (!admission && run.Mode.BossRewardLimit > 0 && e.Usage.Single((SpecialDungeonUsage u) => u.Counter == "boss").Period != e.Usage.Single((SpecialDungeonUsage u) => u.Counter == "weekly").Period)
		{
			throw Bad("boss reward period");
		}
	}

	private static void FullRoster(IReadOnlyList<SpecialDungeonEconomy> economy, SpecialDungeonOwner[] owners)
	{
		if (economy.Count != owners.Length || !economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(owners))
		{
			throw Bad("incomplete economy roster");
		}
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<SemiraidRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != Content || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		SemiraidRun semiraidRun = Decode(savedSpecialDungeon, now);
		long attempt = semiraidRun.Board.Attempt;
		int? activeDungeon = semiraidRun.Board.ActiveDungeon;
		if (semiraidRun.State != SemiraidRun.RunState.Running || !activeDungeon.HasValue || !update(semiraidRun) || semiraidRun.State != SemiraidRun.RunState.Running || semiraidRun.Board.Attempt != attempt || semiraidRun.Board.ActiveDungeon != activeDungeon)
		{
			throw Bad("battle item transition");
		}
		SemiraidRun.Restore(catalog, semiraidRun.Capture(), now, disconnect: false, squadFriendly: SquadFriendly);
		return new SpecialDungeonCheckpoint(id, Content, semiraidRun.RulesHash, savedSpecialDungeon.Revision, Serialize(semiraidRun));
	}

	private SemiraidRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		if (envelope.BindingRules != Bindings?.Fingerprint)
		{
			throw Bad("guide roster rules changed");
		}
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !saved.Owners.ToHashSet().SetEquals(envelope.State.Members.Select((SemiraidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))))
		{
			throw Bad("checkpoint identity");
		}
		bool restartR222 = envelope.Process != process;
		SemiraidRun semiraidRun = SemiraidRun.Restore(catalog, envelope.State, now, restartR222,
			restartR222 && Cn110SemiraidRestartRecoveryR222.PreserveActiveEncounter(catalog, envelope.State), SquadFriendly); // R222
		if (saved.Closed != semiraidRun.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return semiraidRun;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid semi-raid " + reason);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != Content || savedSpecialDungeon.Closed)
		{
			return null;
		}
		SemiraidRun semiraidRun = Decode(savedSpecialDungeon, now);
		if (semiraidRun.Owns(actor.Account, actor.Character, connection) && semiraidRun.Board.Attempt == attempt)
		{
			SemiraidEncounter encounter = semiraidRun.Encounter;
			if (encounter != null)
			{
				SemiraidRun.GroundDrop groundDrop = semiraidRun.GroundDrops.SingleOrDefault((SemiraidRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Attempt == attempt && d.Dungeon == encounter.Dungeon && d.Room == encounter.Room && d.Layer == encounter.Layer);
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
				if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !semiraidRun.PickGround(actor.Character, connection, attempt, key, slot, now))
				{
					return null;
				}
				uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
				if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
				{
					return null;
				}
				SemiraidRun.Restore(catalog, semiraidRun.Capture(), now, disconnect: false, squadFriendly: SquadFriendly);
				return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, Content, semiraidRun.RulesHash, savedSpecialDungeon.Revision, Serialize(semiraidRun)), Owners(semiraidRun), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
			}
		}
		return null;
	}
}
