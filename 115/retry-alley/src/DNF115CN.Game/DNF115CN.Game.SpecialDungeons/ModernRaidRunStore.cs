using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class ModernRaidRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfModernRaidCatalog catalog)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonActivityGrant> ActivityProgress { get; init; } = Array.Empty<SpecialDungeonActivityGrant>();

		public long ActivityNowUnix { get; init; }

		internal Func<(long Unix, IReadOnlyList<SpecialDungeonActivityGrant> Grants)>? ActivityAtCommit { get; init; }
	}

	public sealed record Envelope(string Process, ModernRaidRun.Checkpoint State)
	{
		public string Period { get; init; } = "";

		public DungeonAccessSettings? RewardAccess { get; init; }
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }
	internal Func<ModernRaidRun,SpecialDungeonOwner[],DateTimeOffset,SpecialDungeonActivityGrant[]>? JudgmentGrants {get; set;}
	public Cn115P0AActivityServices? P0AActivities { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public ModernRaidRun[] RecoverOpen(int raidId, DateTimeOffset now)
	{
		List<ModernRaidRun> list = new List<ModernRaidRun>();
		foreach (var item in store.OpenRuns(Key(raidId)))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (ModernRaidRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw new InvalidDataException("Open modern raid recovery conflicted");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, ModernRaidRun run, string entryPeriod, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission)
	{
		PvfModernRaidCatalog.Entry entry = catalog[run.RaidId];
		SpecialDungeonOwner[] array = Owners(run);
		ModernRaidRun.Restore(entry, run.Capture(), run.RuntimePhase.Now, disconnect: false);
		if (run.State != ModernRaidRun.RunState.Countdown || actor.Character != run.Leader || !array.Contains(actor) || admission.Count != array.Length || !admission.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || admission.Any((SpecialDungeonEconomy e) => e.Usage.Count != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || e.GoldReward != 0 || (object)e.Mail != null || (object)e.Fatigue != null || (object)e.CharacterBinding != null) || string.IsNullOrWhiteSpace(entryPeriod) || run.RulesHash != entry.RulesFingerprint)
		{
			throw new InvalidDataException("Invalid modern raid admission plan");
		}
		int maximum = ((!run.Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase)) ? entry.WeeklyClearCount : (entry.HardWeeklyClearCount ?? entry.WeeklyClearCount));
		maximum = Access.WeeklyLimit(maximum);
		if (Access.FreeEntryMaterials && admission.Any((SpecialDungeonEconomy e) => e.GoldCost != 0 || e.Materials.Count != 0 || e.Shared.Count != 0))
		{
			throw new InvalidDataException("Free raid admission must not consume entry costs");
		}
		Dictionary<SpecialDungeonOwner, int> used = array.ToDictionary((SpecialDungeonOwner o) => o, (SpecialDungeonOwner o) => store.Usage(o.Account, o.Character, Key(run.RaidId), entryPeriod, "clear", -1));
		if (used.Values.Any((int count) => count >= maximum))
		{
			return null;
		}
		SpecialDungeonEconomy[] array2 = admission.Select((SpecialDungeonEconomy e) => e with
		{
			Usage = new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(entryPeriod, "clear", -1, 0, maximum, used[e.Owner])
			{
				CheckOnly = true
			})
		}).ToArray();
		PvfSingleDungeonCatalog.Group obj = entry.Inae?.AccountQuota;
		if ((object)obj != null)
		{
			int num = Access.RewardLimit(obj.MaximumCharacters);
			for (int num2 = 0; num2 < array2.Length; num2++)
			{
				SpecialDungeonEconomy specialDungeonEconomy = array2[num2];
				int num3 = store.AccountUsage(specialDungeonEconomy.Owner.Account, Key(run.RaidId), entryPeriod, "inae-reservations", -1);
				int num4 = store.AccountUsage(specialDungeonEconomy.Owner.Account, Key(run.RaidId), entryPeriod, "inae-refunds", -1);
				if (num4 > num3)
				{
					throw new InvalidDataException("Inae reservation credits exceed admissions");
				}
				if (num3 - num4 >= num)
				{
					return null;
				}
				SpecialDungeonEconomy[] array3 = array2;
				int num5 = num2;
				SpecialDungeonEconomy specialDungeonEconomy2 = specialDungeonEconomy;
				SpecialDungeonEconomy specialDungeonEconomy3 = specialDungeonEconomy2;
				IReadOnlyList<SpecialDungeonUsage> usage = specialDungeonEconomy.Usage;
				int num6 = 0;
				SpecialDungeonUsage[] array4 = new SpecialDungeonUsage[2 + usage.Count];
				foreach (SpecialDungeonUsage item in usage)
				{
					array4[num6] = item;
					num6++;
				}
				array4[num6] = new SpecialDungeonUsage(entryPeriod, "inae-reservations", -1, 1, checked(num4 + num), num3)
				{
					AccountScope = true
				};
				num6++;
				array4[num6] = new SpecialDungeonUsage(entryPeriod, "inae-refunds", -1, 0, int.MaxValue, num4)
				{
					AccountScope = true,
					CheckOnly = true
				};
				specialDungeonEconomy2 = specialDungeonEconomy2 with { Usage = new global::_003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(array4) };
				array3[num5] = specialDungeonEconomy2;
			}
		}
		if (run.IsNabel)
		{
			int rewardLimit = Access.RewardLimit(entry.WeeklyRewardCount);
			Dictionary<SpecialDungeonOwner, int> rewards = array.ToDictionary((SpecialDungeonOwner o) => o, (SpecialDungeonOwner o) => store.Usage(o.Account, o.Character, Key(run.RaidId), entryPeriod, "reward", -1));
			if (rewards.Values.Any((int count) => count >= rewardLimit))
			{
				return null;
			}
			array2 = array2.Select(delegate(SpecialDungeonEconomy e)
			{
				SpecialDungeonEconomy specialDungeonEconomy4 = e;
				SpecialDungeonEconomy specialDungeonEconomy5 = specialDungeonEconomy4;
				IReadOnlyList<SpecialDungeonUsage> usage2 = e.Usage;
				int num7 = 0;
				SpecialDungeonUsage[] array5 = new SpecialDungeonUsage[1 + usage2.Count];
				foreach (SpecialDungeonUsage item2 in usage2)
				{
					array5[num7] = item2;
					num7++;
				}
				array5[num7] = new SpecialDungeonUsage(entryPeriod, "reward", -1, 0, rewardLimit, rewards[e.Owner])
				{
					CheckOnly = true
				};
				specialDungeonEconomy4 = specialDungeonEconomy4 with { Usage = new global::_003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(array5) };
				return specialDungeonEconomy4;
			}).ToArray();
		}
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(run.Id.ToString("N"), Key(run.RaidId), run.RulesHash, -1L, Serialize(run, entryPeriod));
		return inventory.CommitSpecialDungeon(actor, state, array, key, identity, response, array2);
	}

	public SpecialDungeonUsage Allowance(ModernRaidRun run, SpecialDungeonOwner owner, string period, string counter)
	{
		bool flag = !Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period);
		if (!flag)
		{
			bool flag2 = ((counter == "clear" || counter == "reward") ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid modern raid allowance");
		}
		PvfModernRaidCatalog.Entry entry = catalog[run.RaidId];
		int native = ((counter == "reward") ? entry.WeeklyRewardCount : ((!(run.Difficulty == "hard")) ? entry.WeeklyClearCount : (entry.HardWeeklyClearCount ?? entry.WeeklyClearCount)));
		DungeonAccessSettings dungeonAccessSettings = RewardAccess(run);
		native = ((counter == "reward") ? dungeonAccessSettings.RewardLimit(native) : dungeonAccessSettings.WeeklyLimit(native));
		int num = store.Usage(owner.Account, owner.Character, Key(run.RaidId), period, counter, -1);
		int num2 = ((((counter == "reward" && !run.IsNabel) ? run.RewardEligible(owner.Character) : run.Participants.Contains(owner.Character)) && num < native) ? 1 : 0);
		return new SpecialDungeonUsage(period, counter, -1, num2, native, num)
		{
			CheckOnly = (num2 == 0)
		};
	}

	public SpecialDungeonCharacterBinding? RewardBinding(ModernRaidRun run, SpecialDungeonOwner owner, string period)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Invalid raid binding owner");
		}
		if (run.IsInae)
		{
			PvfSingleDungeonCatalog.Group accountQuota = run.InaeRules.AccountQuota;
			if ((object)accountQuota != null && run.Participants.Contains(owner.Character))
			{
				return new SpecialDungeonCharacterBinding(accountQuota.Id, period, RewardAccess(run).RewardLimit(accountQuota.MaximumCharacters));
			}
		}
		return null;
	}

	public ModernRaidRun? Find(SpecialDungeonOwner actor, string? runId, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, runId);
		if ((object)savedSpecialDungeon != null)
		{
			return Decode(savedSpecialDungeon, now);
		}
		return null;
	}

	public string AdmissionPeriod(SpecialDungeonOwner actor, string id)
	{
		string text = JsonSerializer.Deserialize<Envelope>((store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned raid")).Payload)?.Period;
		if (text == null || text.Length <= 0)
		{
			throw new InvalidDataException("Missing paid raid period");
		}
		return text;
	}

	internal SpecialDungeonCommitResult? Receipt(SpecialDungeonOwner actor, string id, string key, byte[] identity)
	{
		return store.FindReceipt(actor.Account, actor.Character, id, key, identity);
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<ModernRaidRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned modern raid");
		ModernRaidRun modernRaidRun = Decode(savedSpecialDungeon, now);
		if (savedSpecialDungeon.Closed || modernRaidRun.State != ModernRaidRun.RunState.Fighting || !transition(modernRaidRun) || modernRaidRun.State != ModernRaidRun.RunState.Fighting)
		{
			throw new InvalidDataException("Modern raid battle use is not available");
		}
		ModernRaidRun.Restore(catalog[modernRaidRun.RaidId], modernRaidRun.Capture(), now, disconnect: false);
		string period = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period;
		if (string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Modern raid checkpoint is missing its admission period");
		}
		return new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(modernRaidRun, period));
	}

	internal SpecialDungeonCheckpoint PrepareAuction(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<ModernRaidRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned auction");
		ModernRaidRun modernRaidRun = Decode(savedSpecialDungeon, now);
		if (!savedSpecialDungeon.Closed && modernRaidRun.State == ModernRaidRun.RunState.Result)
		{
			RaidAuction auction = modernRaidRun.Auction;
			if (auction != null)
			{
				long revision = auction.Revision;
				if (!transition(modernRaidRun) || modernRaidRun.State != ModernRaidRun.RunState.Result || modernRaidRun.Auction.Revision != checked(revision + 1))
				{
					throw new InvalidDataException("Auction operation is stale");
				}
				ModernRaidRun.Restore(catalog[modernRaidRun.RaidId], modernRaidRun.Capture(), now, disconnect: false);
				string period = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period;
				return new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(modernRaidRun, period));
			}
		}
		throw new InvalidDataException("Auction is not available");
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string runId, string key, byte[] identity, DateTimeOffset now, Func<ModernRaidRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, runId);
		if ((object)savedSpecialDungeon == null)
		{
			return null;
		}
		ModernRaidRun run = Decode(savedSpecialDungeon, now);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, runId, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		string period = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload).Period;
		if (string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Modern raid checkpoint is missing its admission period");
		}
		ModernRaidRun.RunState state = run.State;
		byte[] rewardDraw = run.RewardDraw;
		int phase = run.PhaseIndex;
		Dictionary<long, byte> previousMistElements = run.RaidId == 11 && P0AActivities != null
			? run.Members.ToDictionary(m => m.Character, m => run.MistElement(m.Character))
			: new Dictionary<long, byte>();
		Transition transition2 = transition(run);
		bool result = state == ModernRaidRun.RunState.Succeeded && run.State == ModernRaidRun.RunState.Result;
		if (transition2.ActivityAtCommit != null && (!result || !run.IsInae || run.RaidId != 13 || run.PhaseIndex != phase
			|| key != "cards-commit" || !identity.AsSpan().SequenceEqual("cards-commit"u8)))
		{
			throw new InvalidDataException("Deferred Inae activity requires this owned terminal cards-commit");
		}
		if (result)
		{
			if (rewardDraw.Length == 0 || !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.RewardDraw) || run.FrozenReward.Length == 0 || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.FrozenReward) || transition2.Economy.Count != Owners(run).Length || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(Owners(run)))
			{
				throw new InvalidDataException("Modern raid reward requires a frozen plan");
			}
			foreach (SpecialDungeonEconomy item in transition2.Economy)
			{
				SpecialDungeonUsage specialDungeonUsage = Allowance(run, item.Owner, period, "clear");
				SpecialDungeonUsage specialDungeonUsage2 = Allowance(run, item.Owner, period, "reward");
				if (item.CharacterBinding != RewardBinding(run, item.Owner, period))
				{
					throw new InvalidDataException("Raid result differs from its account character binding");
				}
				if (item.GoldCost != 0 || item.Materials.Count != 0 || item.Shared.Count != 0 || (object)item.Fatigue != null || item.Usage.Count != 2 || !item.Usage.ToHashSet().SetEquals(new global::_003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(new SpecialDungeonUsage[2] { specialDungeonUsage, specialDungeonUsage2 })) || (specialDungeonUsage2.Amount == 0 && (item.GoldReward != 0 || item.Deliveries.Count != 0 || item.StackUpdates.Count != 0 || (object)item.Mail != null)))
				{
					throw new InvalidDataException("Modern raid reward differs from its earned allowance");
				}
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw new InvalidDataException("Modern raid awards require the result transition");
		}
		bool flag = run.IsInae;
		if (flag)
		{
			bool flag2 = ((state == ModernRaidRun.RunState.Failed || state == ModernRaidRun.RunState.Abandoned) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag;
		if (flag3)
		{
			ModernRaidRun.RunState state2 = run.State;
			bool flag2 = ((state2 == ModernRaidRun.RunState.Failed || state2 == ModernRaidRun.RunState.Abandoned) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			transition2 = transition2 with
			{
				Economy = Owners(run).Select(delegate(SpecialDungeonOwner owner)
				{
					int num = store.AccountUsage(owner.Account, Key(run.RaidId), period, "inae-reservations", -1);
					int num2 = store.AccountUsage(owner.Account, Key(run.RaidId), period, "inae-refunds", -1);
					if (num <= num2)
					{
						throw new InvalidDataException("Inae failure has no reserved account slot");
					}
					return new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(period, "inae-refunds", -1, 1, num, num2)
					{
						AccountScope = true
					}));
				}).ToArray()
			};
		}
		ModernRaidRun.Restore(catalog[run.RaidId], run.Capture(), now, disconnect: false);
		IReadOnlyList<SpecialDungeonActivityGrant> activityProgress = transition2.ActivityProgress;
		long activityNowUnix = transition2.ActivityNowUnix;
		if (P0AActivities is { } p0a && run.RaidId == 11 && previousMistElements.Count != 0)
		{
			List<SpecialDungeonActivityGrant> receipts = new List<SpecialDungeonActivityGrant>();
			foreach (ModernRaidRun.Member member in run.Members)
			{
				byte previous = previousMistElements.GetValueOrDefault(member.Character, (byte)5);
				byte current = run.MistElement(member.Character);
				if (previous > 4 && current <= 4)
				{
					receipts.Add(p0a.BuildPurifyBeastBreathReceiptGrant(
						new SpecialDungeonOwner(member.Account, member.Character), run.Id.ToString("N"),
						run.MistBeastPulseSerial, current));
				}
			}
			if (receipts.Count != 0)
			{
				activityProgress = activityProgress.Concat(receipts).ToArray();
				if (activityNowUnix <= 0) activityNowUnix = now.ToUnixTimeSeconds();
			}
		}
        if (result && run.IsJudgment)
        {
            if (phase!=0 || key!="cards-commit" || !identity.AsSpan().SequenceEqual("cards-commit"u8) || transition2.ActivityAtCommit!=null ||
                activityProgress.Count!=0 || !run.RuntimePhase.Cleared || JudgmentGrants==null)
                throw new InvalidDataException("Judgment requires the owned cards-commit transition");
            var cleared=transition2.Economy.Where(e=>run.RewardEligible(e.Owner.Character) && e.Usage.Any(a=>a.Counter=="clear" && a.Amount==1))
                .Select(e=>e.Owner).ToArray();
            activityProgress=JudgmentGrants(run,cleared,now);
            if(activityProgress.Count>0) activityNowUnix=now.ToUnixTimeSeconds();
        }
        if (result && P0AActivities is { } miracle)
        {
            var terminal = Owners(run).Where(owner => run.Participants.Contains(owner.Character))
                .OrderBy(owner => owner.Character).GroupBy(owner => owner.Account)
                .Select(group => miracle.BuildMiracleRaidClearGrant(group.First(), run.Id, run.RaidId, run.PhaseIndex, now))
                .OfType<SpecialDungeonActivityGrant>().ToArray();
            if (terminal.Length != 0)
            {
                activityProgress = activityProgress.Concat(terminal).ToArray();
                if (activityNowUnix <= 0) activityNowUnix = now.ToUnixTimeSeconds();
            }
        }
		SpecialDungeonCheckpoint state3 = new SpecialDungeonCheckpoint(runId, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(run, period), run.Closed)
		{
			ActivityAtCommit = transition2.ActivityAtCommit,
            PassClear = result && run.RaidId is 12 or 13 or 14 or 15
                ? new SpecialDungeonMissionClear(MissionDungeonKind.Raid, transition2.Economy
                    .Where(e => run.RewardEligible(e.Owner.Character) && e.Usage.Any(u => u.Counter == "clear" && u.Amount == 1))
                    .Select(e => e.Owner).ToArray()) : null,
            MissionClear = result
                ? new SpecialDungeonMissionClear(MissionDungeonKind.Raid, Owners(run).Where(o=>run.Participants.Contains(o.Character)).ToArray()) : null,
			ReleasedOwners = (from m in run.Members.Where(delegate(ModernRaidRun.Member m)
				{
					bool flag4 = m.Withdrawn;
					if (!flag4)
					{
						bool flag5 = m.Expired;
						if (flag5)
						{
							bool flag6 = run.Participants.Contains(m.Character);
							if (flag6)
							{
								ModernRaidRun.RunState state4 = run.State;
								bool flag7 = (((uint)(state4 - 1) <= 2u || state4 == ModernRaidRun.RunState.Succeeded) ? true : false);
								flag6 = flag7;
							}
							flag5 = !flag6;
						}
						flag4 = flag5;
					}
					return flag4;
				})
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		};
		return inventory.CommitSpecialDungeon(actor, state3, Owners(run), key, identity,
			transition2.Response, transition2.Economy, activityProgress: activityProgress,
			activityNowUnix: activityNowUnix);
	}

	private ModernRaidRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing modern raid state");
		ModernRaidRun.Checkpoint state = envelope.State;
		if (saved.RunId != state.Id.ToString("N") || saved.Content != Key(state.RaidId) || saved.RulesHash != state.RulesHash || !saved.Owners.ToHashSet().SetEquals(state.Members.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))) || !catalog.Entries.TryGetValue(state.RaidId, out PvfModernRaidCatalog.Entry value))
		{
			throw new InvalidDataException("Modern raid state differs from its stored identity");
		}
		ModernRaidRun modernRaidRun = ModernRaidRun.Restore(value, state, now, envelope.Process != process);
		if (saved.Closed != modernRaidRun.Closed)
		{
			throw new InvalidDataException("Modern raid closed state differs from its store");
		}
		return modernRaidRun;
	}

	private DungeonAccessSettings RewardAccess(ModernRaidRun run)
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

	private byte[] Serialize(ModernRaidRun run, string period)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture())
		{
			Period = period,
			RewardAccess = ((run.RewardDraw.Length != 0) ? RewardAccess(run) : null)
		});
	}

	private static string Key(int raidId)
	{
		return "modern-raid:" + raidId.ToString(CultureInfo.InvariantCulture);
	}

	private static SpecialDungeonOwner[] Owners(ModernRaidRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}
}
