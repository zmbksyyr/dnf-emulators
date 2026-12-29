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

public sealed class BlackPurgatoryRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfBlackPurgatoryCatalog catalog, Func<int, int, PvfLegacyRaidScene> template)
{
	public sealed record Period(string Day, string Week);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, BlackPurgatoryRun.Checkpoint State, string? BindingRules = null)
	{
		public DungeonAccessSettings? RewardAccess { get; set; }
	}

	public const string Content = "black-purgatory";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public Cn115SingleDungeonBindings? Bindings { get; set; }

	private static SpecialDungeonOwner[] Owners(BlackPurgatoryRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private DungeonAccessSettings RewardAccess(BlackPurgatoryRun run)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		Envelope? envelope = null;
		if ((object)savedSpecialDungeon != null)
		{
			EnsureContent(savedSpecialDungeon);
			envelope = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload);
		}
		if ((object)envelope == null || envelope.State.RewardDraw.Length == 0)
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
	}

	private byte[] Serialize(BlackPurgatoryRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture(), Bindings?.Fingerprint)
		{
			RewardAccess = ((run.RewardDraw.Length != 0) ? RewardAccess(run) : null)
		});
	}

	private void Validate(BlackPurgatoryRun run, DateTimeOffset now)
	{
		BlackPurgatoryRun.Restore(catalog, template(run.Mode.Id, run.Encounter.Layout.Maze), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, BlackPurgatoryRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != BlackPurgatoryRun.RunState.Ready || run.Leader != actor.Character || !array.Contains(actor))
		{
			throw Bad("recruitment");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "black-purgatory", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public BlackPurgatoryRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "black-purgatory"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public BlackPurgatoryRun[] RecoverOpen(DateTimeOffset now)
	{
		List<BlackPurgatoryRun> list = new List<BlackPurgatoryRun>();
		foreach (var item in store.OpenRuns("black-purgatory"))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (BlackPurgatoryRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	private Dictionary<string, int> Limits(BlackPurgatoryRun run, bool admission)
	{
		if (!admission)
		{
			return new Dictionary<string, int> { ["special"] = RewardAccess(run).RewardLimit(catalog.Rewards.Dungeons[run.Mode.Dungeon].Limit) };
		}
		return new Dictionary<string, int>
		{
			["daily"] = Access.DailyLimit(catalog.Entry.Daily),
			["weekly"] = Access.WeeklyLimit(catalog.Entry.Weekly)
		};
	}

	public SpecialDungeonUsage[] Allowances(BlackPurgatoryRun run, SpecialDungeonOwner owner, Period period, bool admission)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period.Day) || string.IsNullOrWhiteSpace(period.Week))
		{
			throw Bad("allowance owner/period");
		}
		bool earned = run.Participants.Contains(owner.Character);
		return Limits(run, admission).Select((KeyValuePair<string, int> p) =>
		{
			string period2 = ((p.Key == "weekly") ? period.Week : period.Day);
			int num = store.Usage(owner.Account, owner.Character, "black-purgatory", period2, p.Key, run.Mode.CounterDungeon);
			if (admission && num >= p.Value)
			{
				throw Bad("exhausted " + p.Key);
			}
			int num2 = ((admission || (earned && num < p.Value)) ? 1 : 0);
			return new SpecialDungeonUsage(period2, p.Key, run.Mode.CounterDungeon, num2, p.Value, num)
			{
				CheckOnly = (num2 == 0)
			};
		}).ToArray();
	}

	private void ValidateUsage(BlackPurgatoryRun run, SpecialDungeonEconomy economy, bool admission)
	{
		Dictionary<string, int> dictionary = Limits(run, admission);
		bool flag = run.Participants.Contains(economy.Owner.Character);
		if (economy.Usage.Count != dictionary.Count || !economy.Usage.Select((SpecialDungeonUsage u) => u.Counter).ToHashSet().SetEquals(dictionary.Keys))
		{
			throw Bad("missing allowance");
		}
		foreach (SpecialDungeonUsage item in economy.Usage)
		{
			int num = dictionary[item.Counter];
			if (!string.IsNullOrWhiteSpace(item.Period) && !item.AccountScope && item.Stage == run.Mode.CounterDungeon && item.Maximum == num)
			{
				int? expectedCount = item.ExpectedCount;
				if (expectedCount.HasValue)
				{
					int valueOrDefault = expectedCount.GetValueOrDefault();
					if (valueOrDefault >= 0 && (!admission || valueOrDefault < num))
					{
						int num2 = ((admission || (flag && valueOrDefault < num)) ? 1 : 0);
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
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<BlackPurgatoryRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "black-purgatory")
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
		BlackPurgatoryRun run = Decode(savedSpecialDungeon, now);
		BlackPurgatoryRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		Cn110ChallengeAdmission.ValidateUnchanged(checkpoint.AdmissionCommitted, run.AdmissionCommitted);
		bool admission = Cn110ChallengeAdmission.RequiresPayment(checkpoint.AdmissionCommitted, (int)checkpoint.State, (int)run.State);
		SpecialDungeonOwner[] array = Owners(run);
		bool flag = checkpoint.State == BlackPurgatoryRun.RunState.Ready && run.State == BlackPurgatoryRun.RunState.Countdown;
		bool flag2 = checkpoint.State == BlackPurgatoryRun.RunState.Countdown && run.State == BlackPurgatoryRun.RunState.Fighting;
		bool flag3 = checkpoint.State == BlackPurgatoryRun.RunState.Succeeded && run.State == BlackPurgatoryRun.RunState.Result;
		bool flag4 = (!checkpoint.StartedAt.HasValue && run.StartedAt.HasValue && !flag) || (checkpoint.RewardPlan.Length == 0 && run.RewardPlan.Length != 0 && !flag3);
		if (!flag4)
		{
			bool flag5 = checkpoint.State == BlackPurgatoryRun.RunState.Ready;
			if (flag5)
			{
				BlackPurgatoryRun.RunState state = run.State;
				bool flag6 = (((uint)state <= 1u || state == BlackPurgatoryRun.RunState.Abandoned) ? true : false);
				flag5 = !flag6;
			}
			flag4 = flag5;
		}
		bool flag7 = flag4;
		if (!flag7)
		{
			bool flag5 = checkpoint.State == BlackPurgatoryRun.RunState.Countdown;
			if (flag5)
			{
				BlackPurgatoryRun.RunState state = run.State;
				bool flag6 = (((uint)(state - 1) <= 1u || state == BlackPurgatoryRun.RunState.Abandoned) ? true : false);
				flag5 = !flag6;
			}
			flag7 = flag5;
		}
		if (flag7 || (flag2 && (run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.CoinsUsed != 0 || run.Members.Any((BlackPurgatoryRun.Member m) => m.LifeGeneration != 0))))
		{
			throw Bad("skipped durable transition");
		}
		if (admission | flag3)
		{
			if (transition2.Economy.Count != array.Length || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array))
			{
				throw Bad("incomplete economy roster");
			}
			if (flag3 && (checkpoint.RewardDraw.Length == 0 || !((ReadOnlySpan<byte>)checkpoint.RewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.RewardDraw) || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.RewardPlan)))
			{
				throw Bad("unfrozen settlement");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				if (item.GoldCost == 0 && item.Materials.Count == 0 && item.Shared.Count == 0)
				{
					if (!admission)
					{
						goto IL_03dc;
					}
					if (item.GoldReward == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && (object)item.Mail == null && (object)item.Experience == null)
					{
						CharacterFatigueConsumption fatigue = item.Fatigue;
						if ((object)fatigue != null && fatigue.Cost == run.Mode.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null)
						{
							goto IL_03dc;
						}
					}
				}
				goto IL_0447;
				IL_03dc:
				if (!flag3 || ((object)item.Fatigue == null && (object)item.Experience == null && (run.Participants.Contains(item.Owner.Character) || (item.GoldReward == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && (object)item.Mail == null && (object)item.Experience == null))))
				{
					ValidateUsage(run, item, admission);
					if (item.CharacterBinding != ((!admission) ? null : Bindings?.Quote(run.Mode.Dungeon, now)))
					{
						throw Bad("guide character roster");
					}
					continue;
				}
				goto IL_0447;
				IL_0447:
				throw Bad("economy ownership");
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw Bad("economy outside admission/settlement");
		}
		if (transition2.Quests.Count > 0 && (checkpoint.State != BlackPurgatoryRun.RunState.Fighting || run.Encounter.Deaths.Count <= checkpoint.Encounter.Combat.Deaths.Length))
		{
			throw Bad("quests without death");
		}
		if (admission) run.CommitAdmission();
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "black-purgatory", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members.Where((BlackPurgatoryRun.Member m) =>
				{
					bool flag8 = m.Expired;
					if (flag8)
					{
						bool flag9 = !run.Participants.Contains(m.Character);
						if (!flag9)
						{
							BlackPurgatoryRun.RunState state2 = run.State;
							bool flag10 = (uint)(state2 - 5) <= 1u;
							flag9 = flag10;
						}
						flag8 = flag9;
					}
					return flag8;
				})
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, array, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<BlackPurgatoryRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "black-purgatory" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		BlackPurgatoryRun blackPurgatoryRun = Decode(savedSpecialDungeon, now);
		long attempt = blackPurgatoryRun.Attempt;
		if (blackPurgatoryRun.State != BlackPurgatoryRun.RunState.Fighting || !update(blackPurgatoryRun) || blackPurgatoryRun.State != BlackPurgatoryRun.RunState.Fighting || blackPurgatoryRun.Attempt != attempt)
		{
			throw Bad("battle item transition");
		}
		Validate(blackPurgatoryRun, now);
		return new SpecialDungeonCheckpoint(id, "black-purgatory", blackPurgatoryRun.RulesHash, savedSpecialDungeon.Revision, Serialize(blackPurgatoryRun));
	}

	private BlackPurgatoryRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		EnsureContent(saved);
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		if (envelope.BindingRules != Bindings?.Fingerprint)
		{
			throw Bad("guide roster rules changed");
		}
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((BlackPurgatoryRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		BlackPurgatoryRun blackPurgatoryRun = BlackPurgatoryRun.Restore(catalog, template(envelope.State.Mode, envelope.State.Encounter.Layout.Maze), envelope.State, now, envelope.Process != process);
		if (saved.Closed != blackPurgatoryRun.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return blackPurgatoryRun;
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid BlackPurgatory storage " + why);
	}

	private static void EnsureContent(SavedSpecialDungeon saved)
	{
		if (saved.Content != Content)
		{
			throw new InvalidDataException("Another special run owns this character");
		}
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "black-purgatory" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		BlackPurgatoryRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		BlackPurgatoryRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((BlackPurgatoryRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room && d.Layer == run.Encounter.Layer);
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
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !run.PickGround(actor.Character, connection, attempt, key, slot, now))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "black-purgatory", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
