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
	internal Cn115QuestAdventure? AdmissionEngine { get; set; }

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
    {
        public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = [];
    }

	public sealed record Envelope(string Process, ModernRaidRun.Checkpoint State)
	{
		public string Period { get; set; } = "";

		public DungeonAccessSettings? RewardAccess { get; set; }

		public string AdmissionIdentityR183 { get; set; } = "";
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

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

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, ModernRaidRun run, string entryPeriod, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission, DateTimeOffset? admissionTime = null)
	{
		PvfModernRaidCatalog.Entry entry = catalog[run.RaidId];
		SpecialDungeonOwner[] array = Owners(run);
		ModernRaidRun.Restore(entry, run.Capture(), run.RuntimePhase.Now, disconnect: false, SquadFriendly);
		if (run.State != ModernRaidRun.RunState.Countdown || actor.Character != run.Leader || !array.Contains(actor) || admission.Count != array.Length || !admission.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || admission.Any((SpecialDungeonEconomy e) => e.Usage.Count != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || e.GoldReward != 0 || (object)e.Mail != null || (object)e.Fatigue != null || (object)e.CharacterBinding != null) || string.IsNullOrWhiteSpace(entryPeriod) || run.RulesHash != entry.RulesFingerprint)
		{
			throw new InvalidDataException("Invalid modern raid admission plan");
		}
		int maximum = ((!run.Difficulty.Equals("hard", StringComparison.OrdinalIgnoreCase) || entry.HardWeeklyClearCount is not > 0) ? entry.WeeklyClearCount : entry.HardWeeklyClearCount.Value);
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
			Usage = new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(entryPeriod, "clear", -1, 0, maximum, used[e.Owner])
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
				SpecialDungeonEconomy specialDungeonEconomy2 = specialDungeonEconomy with { };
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
				specialDungeonEconomy2 = specialDungeonEconomy2 with { Usage = new _003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(array4) };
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
			array2 = array2.Select((SpecialDungeonEconomy e) =>
			{
				SpecialDungeonEconomy specialDungeonEconomy4 = e with { };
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
				specialDungeonEconomy4 = specialDungeonEconomy4 with { Usage = new _003C_003Ez__ReadOnlyArray<SpecialDungeonUsage>(array5) };
				return specialDungeonEconomy4;
			}).ToArray();
		}
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(run.Id.ToString("N"), Key(run.RaidId), run.RulesHash, -1L, Serialize(run, entryPeriod));
		return Cn115QuestAdventure.CommitRaidEntry(admissionTime.HasValue ? AdmissionEngine : null, admissionTime.GetValueOrDefault(), plan =>
			inventory.CommitSpecialDungeonDetailed(actor, state, array, key, identity, response, array2, orphanReleases: plan));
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
		int native;
		if (counter == "reward")
		{
			native = entry.WeeklyRewardCount;
		}
		else
		{
			native = ((!(run.Difficulty == "hard") || entry.HardWeeklyClearCount is not > 0) ? entry.WeeklyClearCount : entry.HardWeeklyClearCount.Value);
		}
		DungeonAccessSettings dungeonAccessSettings = RewardAccess(run);
		native = ((counter == "reward") ? dungeonAccessSettings.RewardLimit(native) : dungeonAccessSettings.WeeklyLimit(native));
		int num = store.Usage(owner.Account, owner.Character, Key(run.RaidId), period, counter, -1);
		int num2 = ((((counter == "reward" && !run.IsNabel) ? run.RewardEligible(owner.Character) : run.Participants.Contains(owner.Character)) && num < native) ? 1 : 0);
		return new SpecialDungeonUsage(period, counter, -1, num2, native, num)
		{
			CheckOnly = (num2 == 0)
		};
	}

	public SpecialDungeonUsage? MistHardTitle(ModernRaidRun run, SpecialDungeonOwner owner)
	{
		if (!Cn110MistRaidSettlement.EarnsHardTitle(run, owner))
		{
			return null;
		}
		int before = store.Usage(owner.Account, owner.Character, Key(run.RaidId), "lifetime", "mist-hard-title", -1);
		return new SpecialDungeonUsage("lifetime", "mist-hard-title", -1, 1, int.MaxValue, before);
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

	// The payment can have committed before BindRun. Recover that exact vote,
	// but leave unrelated locks to the atomic entry transaction.
	internal ModernRaidRun? FindAdmissionReplay(SpecialDungeonOwner actor, string? runId, Guid vote, DateTimeOffset now)
	{
		if (runId != null || AdmissionEngine?.Raids == null)
			return Find(actor, runId, now);
		var saved = store.Find(actor.Account, actor.Character);
		if (saved == null || !saved.Content.StartsWith("modern-raid:", StringComparison.Ordinal))
			return null;
		try
		{
			var envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload);
			return envelope?.State?.Recruitment?.Vote == vote ? Decode(saved, now) : null;
		}
		catch (JsonException ex)
		{
			throw new InvalidDataException("Invalid modern raid admission snapshot", ex);
		}
	}

	public ModernRaidRun? Find(SpecialDungeonOwner actor, string? runId, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, runId);
		if ((object)savedSpecialDungeon != null)
		{
			EnsureModernRaidContent(savedSpecialDungeon);
			return Decode(savedSpecialDungeon, now);
		}
		return null;
	}

	internal SpecialDungeonReclaimTarget? TryPrepareReclaimTarget(
		SpecialDungeonLockOccupancy block,
		DateTimeOffset now,
		Func<string, bool> hasLiveInMemoryMember)
	{
		if (!block.IsSpecialDungeon || !block.Content.StartsWith("modern-raid:", StringComparison.Ordinal))
		{
			return null;
		}
		Envelope? envelope;
		try
		{
			envelope = JsonSerializer.Deserialize<Envelope>(block.Payload);
		}
		catch (JsonException)
		{
			return null;
		}
		if (envelope?.State?.Members == null || string.IsNullOrWhiteSpace(envelope.Period))
		{
			return null;
		}
		ModernRaidRun.Checkpoint state = envelope.State;
		try
		{
			Cn110RaidAdmissionIdentityR183.Verify(envelope.AdmissionIdentityR183,
				Cn110RaidAdmissionIdentityR183.Modern(state, envelope.Period));
		}
		catch (InvalidDataException)
		{
			return null;
		}
		if (block.RunId != state.Id.ToString("N") ||
			block.Content != Key(state.RaidId) ||
			block.RulesHash != state.RulesHash ||
			!catalog.Entries.TryGetValue(state.RaidId, out PvfModernRaidCatalog.Entry? rule) ||
			state.RulesHash != rule.RulesFingerprint)
		{
			return null;
		}
		SpecialDungeonOwner[] expectedOwners = state.Members
			.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))
			.ToArray();
		if (block.ActiveRunOwners.Count == 0 ||
			block.ActiveRunOwners.Any((SpecialDungeonOwner o) => !expectedOwners.Contains(o)))
		{
			return null;
		}
		ModernRaidRun probe;
		try
		{
			probe = ModernRaidRun.Restore(rule, state, now, disconnect: false, SquadFriendly);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		if (probe.Closed != block.Closed || hasLiveInMemoryMember(block.RunId))
		{
			return null;
		}
		if (block.Closed)
		{
			return new SpecialDungeonReclaimTarget(
				block.Owner,
				block.RunId,
				block.Content,
				block.RulesHash,
				block.Revision,
				ExpectAlreadyClosed: true,
				block.ActiveRunOwners);
		}
		// Inae failure requires an account-quota refund commit; do not bypass Execute for open Inae failure runs.
		// An already-settled Inae run whose participants all acknowledged (or expired) and whose auction is complete
		// needs no quota refund and can be finalized cleanly to prevent permanent character lockouts.
		probe.ExpireDisconnected(now);
		bool settledResultReady = probe.State == ModernRaidRun.RunState.Result &&
			(!probe.HasAuction || probe.Auction is { State: RaidAuction.Stage.Complete }) &&
			probe.Participants.All(id => probe.Acknowledgements.Contains(id) ||
				probe.Members.Any(m => m.Character == id && m.Expired));
		if (probe.IsInae && !settledResultReady)
		{
			return null;
		}
		if (settledResultReady)
		{
			probe.FinishResultDelivery();
		}
		if (!probe.Closed && probe.State == ModernRaidRun.RunState.Failed &&
			probe.ActiveMembers.Count == 0 && probe.FrozenReward.Length == 0 && !probe.HasAuction)
		{
			probe.CloseFailed();
		}
		if (!probe.Closed || (!settledResultReady && (probe.ActiveMembers.Count != 0 || probe.FrozenReward.Length != 0 || probe.HasAuction)))
		{
			return null;
		}
		ModernRaidRun.Checkpoint closedState = probe.Capture();
		try
		{
			ModernRaidRun.Restore(rule, closedState, now, disconnect: false, SquadFriendly);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		byte[] closedPayload = JsonSerializer.SerializeToUtf8Bytes(new Envelope(envelope.Process, closedState)
		{
			Period = envelope.Period,
			RewardAccess = envelope.RewardAccess,
			AdmissionIdentityR183 = Cn110RaidAdmissionIdentityR183.Modern(closedState, envelope.Period)
		});
		return new SpecialDungeonReclaimTarget(
			block.Owner,
			block.RunId,
			block.Content,
			block.RulesHash,
			block.Revision,
			ExpectAlreadyClosed: false,
			block.ActiveRunOwners,
			closedPayload);
	}

	public string AdmissionPeriod(SpecialDungeonOwner actor, string id)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned raid");
		EnsureModernRaidContent(savedSpecialDungeon);
		string text = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload)?.Period;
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
		ModernRaidRun.Restore(catalog[modernRaidRun.RaidId], modernRaidRun.Capture(), now, disconnect: false, SquadFriendly);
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
				ModernRaidRun.Restore(catalog[modernRaidRun.RaidId], modernRaidRun.Capture(), now, disconnect: false, SquadFriendly);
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
		Transition transition2 = transition(run);
		if (state == ModernRaidRun.RunState.Succeeded && run.State == ModernRaidRun.RunState.Result)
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
				List<SpecialDungeonUsage> expectedUsage = new List<SpecialDungeonUsage> { specialDungeonUsage, specialDungeonUsage2 };
				if (MistHardTitle(run, item.Owner) is { } titleUsage)
				{
					expectedUsage.Add(titleUsage);
				}
				if (item.GoldCost != 0 || item.Materials.Count != 0 || item.Shared.Count != 0 || (object)item.Fatigue != null || item.Usage.Count != expectedUsage.Count || !item.Usage.ToHashSet().SetEquals(expectedUsage) || (specialDungeonUsage2.Amount == 0 && (item.GoldReward != 0 || item.Deliveries.Count != 0 || item.StackUpdates.Count != 0 || (object)item.Mail != null)))
				{
					throw new InvalidDataException("Modern raid reward differs from its earned allowance");
				}
			}
		}
		else if (transition2.Economy.Count != 0 || transition2.Quests.Count != 0)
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
				Economy = Owners(run).Select((SpecialDungeonOwner owner) =>
				{
					int num = store.AccountUsage(owner.Account, Key(run.RaidId), period, "inae-reservations", -1);
					int num2 = store.AccountUsage(owner.Account, Key(run.RaidId), period, "inae-refunds", -1);
					if (num <= num2)
					{
						throw new InvalidDataException("Inae failure has no reserved account slot");
					}
					return new SpecialDungeonEconomy(owner, checked((uint)inventory.Gold(owner.Account, owner.Character)), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(period, "inae-refunds", -1, 1, num, num2)
					{
						AccountScope = true
					}));
				}).ToArray()
			};
		}
		ModernRaidRun.Restore(catalog[run.RaidId], run.Capture(), now, disconnect: false, SquadFriendly);
		SpecialDungeonCheckpoint state3 = new SpecialDungeonCheckpoint(runId, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(run, period), run.Closed)
		{
			ReleasedOwners = (from m in run.Members.Where(run.ReleasedFromRecruitment)
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		};
		return inventory.CommitSpecialDungeon(actor, state3, Owners(run), key, identity, transition2.Response, transition2.Economy, transition2.Quests,
            playClearCounter: state == ModernRaidRun.RunState.Succeeded && run.State == ModernRaidRun.RunState.Result ? "clear" : null);
	}

	private ModernRaidRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		EnsureModernRaidContent(saved);
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing modern raid state");
		ModernRaidRun.Checkpoint state = envelope.State;
		Cn110RaidAdmissionIdentityR183.Verify(envelope.AdmissionIdentityR183,
			Cn110RaidAdmissionIdentityR183.Modern(state, envelope.Period));
		if (saved.RunId != state.Id.ToString("N") || saved.Content != Key(state.RaidId) || saved.RulesHash != state.RulesHash || !saved.Owners.ToHashSet().SetEquals(state.Members.Select((ModernRaidRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))) || !catalog.Entries.TryGetValue(state.RaidId, out PvfModernRaidCatalog.Entry value))
		{
			throw new InvalidDataException("Modern raid state differs from its stored identity");
		}
		ModernRaidRun modernRaidRun = ModernRaidRun.Restore(value, state, now, envelope.Process != process, SquadFriendly);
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
		Envelope? envelope = null;
		if ((object)savedSpecialDungeon != null)
		{
			EnsureModernRaidContent(savedSpecialDungeon);
			envelope = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload);
		}
		if ((object)envelope == null || envelope.State.RewardDraw.Length == 0)
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
	}

	private static void EnsureModernRaidContent(SavedSpecialDungeon saved)
	{
		if (!saved.Content.StartsWith("modern-raid:", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Another special run owns this character");
		}
	}

	private byte[] Serialize(ModernRaidRun run, string period)
	{
		ModernRaidRun.Checkpoint checkpoint = run.Capture();
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, checkpoint)
		{
			Period = period,
			RewardAccess = ((run.RewardDraw.Length != 0) ? RewardAccess(run) : null),
			AdmissionIdentityR183 = Cn110RaidAdmissionIdentityR183.Modern(checkpoint, period)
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
