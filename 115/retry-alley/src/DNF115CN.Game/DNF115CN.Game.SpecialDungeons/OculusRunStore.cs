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

public sealed class OculusRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfOculusCatalog catalog, Func<int, PvfOculusTemplate> template)
{
	public sealed record Period(string Day, string Week);

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, OculusRun.Checkpoint State, string? BindingRules = null)
	{
		public DungeonAccessSettings? EntryAccess { get; init; }

		public DungeonAccessSettings? RewardAccess { get; init; }
	}

	public const string Content = "oculus";

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public Cn115SingleDungeonBindings? Bindings { get; init; }

    // Verify the binding independently against the same owner-scoped accounting day as the quote.
    // This never moves the battle's start time, timeout or recovery clock.
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset RosterTime(SpecialDungeonOwner owner,int memberCount,DateTimeOffset now)
        => memberCount == 1 ? IsolatedFixtureUtc?.Invoke(owner.Account,owner.Character) ?? now : now;

	private static SpecialDungeonOwner[] Owners(OculusRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	private Envelope? Previous(OculusRun run)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		if ((object)savedSpecialDungeon != null)
		{
			return JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload);
		}
		return null;
	}

	private DungeonAccessSettings EntryAccess(OculusRun run)
	{
		Envelope envelope = Previous(run);
		bool flag = (object)envelope != null;
		if (flag)
		{
			OculusRun.RunState state = envelope.State.State;
			bool flag2 = (uint)state <= 1u;
			flag = !flag2;
		}
		if (!flag)
		{
			return Access;
		}
		return envelope.EntryAccess ?? new DungeonAccessSettings();
	}

	private DungeonAccessSettings RewardAccess(OculusRun run)
	{
		Envelope envelope = Previous(run);
		if ((object)envelope == null || envelope.State.RewardDraw.Length == 0)
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
	}

	private byte[] Serialize(OculusRun run)
	{
		Envelope envelope = new Envelope(process, run.Capture(), Bindings?.Fingerprint);
		Envelope envelope2 = envelope;
		OculusRun.RunState state = run.State;
		bool flag = (uint)state <= 1u;
		envelope = envelope with { EntryAccess = ((!flag) ? EntryAccess(run) : null) };
		envelope = envelope with { RewardAccess = ((run.RewardDraw.Length != 0) ? RewardAccess(run) : null) };
		return JsonSerializer.SerializeToUtf8Bytes(envelope);
	}

	private void Validate(OculusRun run, DateTimeOffset now)
	{
		OculusRun.Restore(catalog, template(run.Mode.Id), run.Capture(), now, disconnect: false);
	}

	public SpecialDungeonCommitResult? Create(SpecialDungeonOwner actor, OculusRun run, string key, byte[] identity, byte[] response, DateTimeOffset now)
	{
		Validate(run, now);
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != OculusRun.RunState.Ready || run.Leader != actor.Character || !array.Contains(actor))
		{
			throw Bad("recruitment");
		}
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(run.Id.ToString("N"), "oculus", run.RulesHash, -1L, Serialize(run)), array, key, identity, response, Array.Empty<SpecialDungeonEconomy>());
	}

	public OculusRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (!(savedSpecialDungeon?.Content == "oculus"))
		{
			return null;
		}
		return Decode(savedSpecialDungeon, now);
	}

	public OculusRun[] RecoverOpen(DateTimeOffset now)
	{
		List<OculusRun> list = new List<OculusRun>();
		foreach (var item in store.OpenRuns("oculus"))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (OculusRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw Bad("recovery conflict");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	private Dictionary<string, int> Limits(OculusRun run, bool admission)
	{
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		DungeonAccessSettings dungeonAccessSettings = (admission ? Access : EntryAccess(run));
		if (run.Mode.DailyLimit >= 0)
		{
			dictionary.Add("daily", dungeonAccessSettings.DailyLimit(run.Mode.DailyLimit));
		}
		if (run.Mode.WeeklyLimit >= 0)
		{
			dictionary.Add("weekly", dungeonAccessSettings.WeeklyLimit(run.Mode.WeeklyLimit));
		}
		if (!admission)
		{
			DungeonAccessSettings dungeonAccessSettings2 = RewardAccess(run);
			if (run.Mode.WeeklyBossLimit >= 0)
			{
				dictionary.Add("boss", dungeonAccessSettings2.RewardLimit(run.Mode.WeeklyBossLimit));
			}
			if (catalog.Rewards.Dungeons[run.Mode.Dungeon].Limit >= 0)
			{
				dictionary.Add("special", dungeonAccessSettings2.RewardLimit(catalog.Rewards.Dungeons[run.Mode.Dungeon].Limit));
			}
		}
		return dictionary;
	}

	public SpecialDungeonUsage[] Allowances(OculusRun run, SpecialDungeonOwner owner, Period period, bool admission)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period.Day) || string.IsNullOrWhiteSpace(period.Week))
		{
			throw Bad("allowance owner/period");
		}
		bool earned = !admission && run.Participants.Contains(owner.Character);
		return Limits(run, admission).Select<KeyValuePair<string, int>, SpecialDungeonUsage>(delegate(KeyValuePair<string, int> p)
		{
			string key = p.Key;
			bool flag = ((key == "daily" || key == "special") ? true : false);
			string period2 = (flag ? period.Day : period.Week);
			int num = store.Usage(owner.Account, owner.Character, "oculus", period2, p.Key, run.Mode.CounterDungeon);
			flag = admission | earned;
			if (flag)
			{
				key = p.Key;
				bool flag2 = ((key == "daily" || key == "weekly") ? true : false);
				flag = flag2;
			}
			if (flag && num >= p.Value)
			{
				throw Bad("exhausted " + p.Key);
			}
			int num2 = ((earned && num < p.Value) ? 1 : 0);
			return new SpecialDungeonUsage(period2, p.Key, run.Mode.CounterDungeon, num2, p.Value, num)
			{
				CheckOnly = (num2 == 0)
			};
		}).ToArray();
	}

	private void ValidateUsage(OculusRun run, SpecialDungeonEconomy economy, bool admission)
	{
		Dictionary<string, int> dictionary = Limits(run, admission);
		bool flag = !admission && run.Participants.Contains(economy.Owner.Character);
		if (economy.Usage.Count != dictionary.Count || !economy.Usage.Select((SpecialDungeonUsage u) => u.Counter).ToHashSet().SetEquals(dictionary.Keys))
		{
			throw Bad("missing allowance");
		}
		int valueOrDefault = default(int);
		foreach (SpecialDungeonUsage item in economy.Usage)
		{
			int num = dictionary[item.Counter];
			int num2;
			if (!string.IsNullOrWhiteSpace(item.Period) && !item.AccountScope && item.Stage == run.Mode.CounterDungeon && item.Maximum == num)
			{
				int? expectedCount = item.ExpectedCount;
				if (expectedCount.HasValue)
				{
					valueOrDefault = expectedCount.GetValueOrDefault();
					num2 = ((valueOrDefault < 0) ? 1 : 0);
					goto IL_00fa;
				}
			}
			num2 = 1;
			goto IL_00fa;
			IL_00fa:
			bool flag2 = (byte)num2 != 0;
			if (!flag2)
			{
				bool flag3 = admission | flag;
				if (flag3)
				{
					string counter = item.Counter;
					bool flag4 = ((counter == "daily" || counter == "weekly") ? true : false);
					flag3 = flag4;
				}
				flag2 = flag3 && valueOrDefault >= num;
			}
			if (flag2)
			{
				throw Bad("allowance identity/limit");
			}
			int num3 = ((flag && valueOrDefault < num) ? 1 : 0);
			if (item.Amount != num3 || item.CheckOnly != (num3 == 0))
			{
				throw Bad("allowance consumption");
			}
		}
		(string, string)[] array = new(string, string)[2]
		{
			("daily", "special"),
			("weekly", "boss")
		};
		for (int num4 = 0; num4 < array.Length; num4++)
		{
			(string, string) pair = array[num4];
			SpecialDungeonUsage specialDungeonUsage = economy.Usage.SingleOrDefault((SpecialDungeonUsage u) => u.Counter == pair.Item1);
			if ((object)specialDungeonUsage != null)
			{
				SpecialDungeonUsage specialDungeonUsage2 = economy.Usage.SingleOrDefault((SpecialDungeonUsage u) => u.Counter == pair.Item2);
				if ((object)specialDungeonUsage2 != null && specialDungeonUsage.Period != specialDungeonUsage2.Period)
				{
					throw Bad("counter period");
				}
			}
		}
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<OculusRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "oculus")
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
		OculusRun run = Decode(savedSpecialDungeon, now);
		OculusRun.Checkpoint checkpoint = run.Capture();
		Transition transition2 = transition(run);
		SpecialDungeonOwner[] owners = Owners(run);
		bool flag = checkpoint.State == OculusRun.RunState.Ready && run.State == OculusRun.RunState.Countdown;
		bool flag2 = checkpoint.State == OculusRun.RunState.Countdown && run.State == OculusRun.RunState.Fighting;
		bool flag3 = checkpoint.State == OculusRun.RunState.Succeeded && run.State == OculusRun.RunState.Result;
		bool flag4 = checkpoint.State == OculusRun.RunState.Fighting && run.Encounter.Deaths.Count == checkpoint.Encounter.Combat.Deaths.Length + 1;
		bool flag5 = (!checkpoint.StartedAt.HasValue && run.StartedAt.HasValue && !flag) || (checkpoint.RewardPlan.Length == 0 && run.RewardPlan.Length != 0 && !flag3);
		if (!flag5)
		{
			bool flag6 = checkpoint.State == OculusRun.RunState.Ready;
			if (flag6)
			{
				OculusRun.RunState state = run.State;
				bool flag7 = (((uint)state <= 1u || state == OculusRun.RunState.Abandoned) ? true : false);
				flag6 = !flag7;
			}
			flag5 = flag6;
		}
		bool flag8 = flag5;
		if (!flag8)
		{
			bool flag6 = checkpoint.State == OculusRun.RunState.Countdown;
			if (flag6)
			{
				OculusRun.RunState state = run.State;
				bool flag7 = (((uint)(state - 1) <= 1u || state == OculusRun.RunState.Abandoned) ? true : false);
				flag6 = !flag7;
			}
			flag8 = flag6;
		}
		if (flag8 || (flag2 && (run.Attempt != 1 || run.Encounter.Deaths.Count != 0 || run.Encounter.Room != 0 || run.CoinsUsed != 0 || run.Members.Any((OculusRun.Member m) => m.LifeGeneration != 0))))
		{
			throw Bad("skipped durable transition");
		}
		if (flag2 | flag3)
		{
			if (transition2.Economy.Count != owners.Length || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(owners))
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
					if (!flag2)
					{
						goto IL_0421;
					}
					if (item.GoldReward == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && (object)item.Mail == null && (object)item.Experience == null)
					{
						CharacterFatigueConsumption fatigue = item.Fatigue;
						if ((object)fatigue != null && fatigue.Cost == run.Mode.Fatigue && (object)SqliteFatigueStore.Project(fatigue) != null)
						{
							goto IL_0421;
						}
					}
				}
				goto IL_0483;
				IL_0421:
				if (!flag3 || ((object)item.Fatigue == null && (run.Participants.Contains(item.Owner.Character) || (item.GoldReward == 0 && item.Deliveries.Count == 0 && item.StackUpdates.Count == 0 && (object)item.Mail == null && (object)item.Experience == null))))
				{
					ValidateUsage(run, item, flag2);
					if (item.CharacterBinding != ((!flag2) ? null : Bindings?.Quote(run.Mode.Dungeon, RosterTime(item.Owner, owners.Length, now))))
					{
						throw Bad("guide character roster");
					}
					continue;
				}
				goto IL_0483;
				IL_0483:
				throw Bad("economy ownership");
			}
		}
		else if (transition2.Economy.Count != 0 && (!flag4 || transition2.Economy.Any((SpecialDungeonEconomy e) => !owners.Contains(e.Owner) || (object)e.Experience == null || e.GoldCost != 0 || e.GoldReward != 0 || e.Materials.Count != 0 || e.Shared.Count != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || e.Usage.Count != 0 || (object)e.Mail != null || (object)e.Fatigue != null || (object)e.CharacterBinding != null)))
		{
			throw Bad("economy outside admission/settlement/death");
		}
		SpecialDungeonOwner[] array = owners;
		foreach (SpecialDungeonOwner owner in array)
		{
			OculusRun.ExperienceTotal experienceTotal = checkpoint.Experience.SingleOrDefault((OculusRun.ExperienceTotal e) => e.Character == owner.Character) ?? new OculusRun.ExperienceTotal(owner.Character, 0u, 0u, 0u);
			OculusRun.ExperienceTotal experienceTotal2 = run.Experience(owner.Character);
			SpecialDungeonExperience specialDungeonExperience = transition2.Economy.SingleOrDefault((SpecialDungeonEconomy e) => e.Owner == owner)?.Experience;
			if (experienceTotal2.Kills < experienceTotal.Kills || experienceTotal2.Boss < experienceTotal.Boss || experienceTotal2.Clear < experienceTotal.Clear || experienceTotal2.Boss - experienceTotal.Boss > experienceTotal2.Kills - experienceTotal.Kills || (experienceTotal2.Kills != experienceTotal.Kills && !flag4) || (experienceTotal2.Clear != experienceTotal.Clear && !flag3) || (long)experienceTotal2.Kills - (long)experienceTotal.Kills + experienceTotal2.Clear - experienceTotal.Clear != (specialDungeonExperience?.Amount ?? 0) || ((object)specialDungeonExperience != null && run.Encounter.Scene.Profile.DisableExperience))
			{
				throw Bad("experience without its atomic event");
			}
		}
		if (transition2.Quests.Count > 0 && (checkpoint.State != OculusRun.RunState.Fighting || run.Encounter.Deaths.Count <= checkpoint.Encounter.Combat.Deaths.Length))
		{
			throw Bad("quests without death");
		}
		Validate(run, now);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "oculus", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
            Weekly96Content = flag3 ? run.Members.Where(m=>run.Participants.Contains(m.Character))
                .Select(m=>new Weekly96CompletedContent(new SpecialDungeonOwner(m.Account,m.Character),
                    $"oculus-clear:{run.Id:N}:{run.Attempt}","oculus",run.Mode.Id,checked((uint)run.Mode.Dungeon))).ToArray()
                : Array.Empty<Weekly96CompletedContent>(),
			ReleasedOwners = (from m in run.Members.Where(delegate(OculusRun.Member m)
				{
					bool flag9 = m.Expired;
					if (flag9)
					{
						bool flag10 = !run.Participants.Contains(m.Character);
						if (!flag10)
						{
							OculusRun.RunState state2 = run.State;
							bool flag11 = (uint)(state2 - 5) <= 1u;
							flag10 = flag11;
						}
						flag9 = flag10;
					}
					return flag9;
				})
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		}, owners, key, identity, transition2.Response, transition2.Economy, transition2.Quests);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<OculusRun, bool> update)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "oculus" || savedSpecialDungeon.Closed)
		{
			throw Bad("missing battle");
		}
		OculusRun oculusRun = Decode(savedSpecialDungeon, now);
		long attempt = oculusRun.Attempt;
		if (oculusRun.State != OculusRun.RunState.Fighting || !update(oculusRun) || oculusRun.State != OculusRun.RunState.Fighting || oculusRun.Attempt != attempt)
		{
			throw Bad("battle item transition");
		}
		Validate(oculusRun, now);
		return new SpecialDungeonCheckpoint(id, "oculus", oculusRun.RulesHash, savedSpecialDungeon.Revision, Serialize(oculusRun));
	}

	private OculusRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw Bad("missing checkpoint");
		if (envelope.BindingRules != Bindings?.Fingerprint)
		{
			throw Bad("guide roster rules changed");
		}
		HashSet<SpecialDungeonOwner> hashSet = envelope.State.Members.Select((OculusRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character)).ToHashSet();
		if (saved.RunId != envelope.State.Id.ToString("N") || saved.RulesHash != envelope.State.RulesHash || !(saved.Closed ? saved.Owners.ToHashSet().IsSubsetOf(hashSet) : saved.Owners.ToHashSet().SetEquals(hashSet)))
		{
			throw Bad("checkpoint identity");
		}
		OculusRun oculusRun = OculusRun.Restore(catalog, template(envelope.State.Mode), envelope.State, now, envelope.Process != process);
		if (saved.Closed != oculusRun.Closed)
		{
			throw Bad("checkpoint closure");
		}
		return oculusRun;
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid Oculus storage " + why);
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, long attempt, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if (savedSpecialDungeon?.Content != "oculus" || savedSpecialDungeon.Closed)
		{
			return null;
		}
		OculusRun run = Decode(savedSpecialDungeon, now);
		if (!run.Owns(actor.Account, actor.Character, connection) || run.Attempt != attempt)
		{
			return null;
		}
		OculusRun.GroundDrop groundDrop = run.GroundDrops.SingleOrDefault((OculusRun.GroundDrop d) => d.Character == actor.Character && d.Key == key && d.Room == run.Encounter.Room);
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
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, "oculus", run.RulesHash, savedSpecialDungeon.Revision, Serialize(run)), Owners(run), text, bytes, response, new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
