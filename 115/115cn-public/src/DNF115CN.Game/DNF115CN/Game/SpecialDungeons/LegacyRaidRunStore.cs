using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class LegacyRaidRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, Func<int, PvfRaidCatalog> catalog)
{
	internal Cn115QuestAdventure? AdmissionEngine { get; set; }

	public sealed record Envelope(string Process, string Week, string Day, RaidRun.Checkpoint State)
	{
		public Dictionary<int, DungeonAccessSettings>? RewardAccess { get; set; }

		public string AdmissionIdentityR183 { get; set; } = "";
	}

	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy);

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public static string Content(int raid)
	{
		return "legacy-raid:" + raid.ToString(CultureInfo.InvariantCulture);
	}

	private static SpecialDungeonOwner[] Owners(RaidRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, RaidRun preparing, string week, string day, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission, DateTimeOffset now)
	{
		if (actor.Character != preparing.Leader || !Owners(preparing).Contains(actor) || string.IsNullOrWhiteSpace(week) || string.IsNullOrWhiteSpace(day))
		{
			throw new InvalidDataException("Invalid legacy raid admission owner or calendar");
		}
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, preparing.Id.ToString("N"), key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		RaidRun.Checkpoint checkpoint = preparing.PaidStartCheckpoint(now);
		RaidRun raidRun = RaidRun.Restore(catalog(preparing.RaidType), checkpoint, now, disconnect: false, SquadFriendly);
		SpecialDungeonOwner[] array = Owners(raidRun);
		if (raidRun.State != RaidRun.Status.Fighting || !raidRun.Paid || raidRun.PhaseIndex != 0 || checkpoint.Rewards.Count != 0 || admission.Count != array.Length || !admission.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || admission.Any((SpecialDungeonEconomy e) => e.Usage.Count != 0 || e.GoldReward != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || (object)e.Mail != null || (object)e.Fatigue != null))
		{
			throw new InvalidDataException("Invalid legacy raid admission plan");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		if (Access.FreeEntryMaterials && admission.Any((SpecialDungeonEconomy e) => e.GoldCost != 0 || e.Materials.Count != 0 || e.Shared.Count != 0))
		{
			throw new InvalidDataException("Free legacy raid admission must not consume entry costs");
		}
		foreach (SpecialDungeonEconomy item in admission)
		{
			SpecialDungeonUsage[] array2 = AdmissionUsage(raidRun, item.Owner, week, day);
			if (array2.Any((SpecialDungeonUsage u) => u.ExpectedCount >= u.Maximum))
			{
				return null;
			}
			list.Add(item with
			{
				Usage = array2
			});
		}
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(raidRun.Id.ToString("N"), Content(raidRun.RaidType), raidRun.Pvf.RulesFingerprint, -1L, Encode(raidRun, week, day));
		return Cn115QuestAdventure.CommitRaidEntry(AdmissionEngine, now, plan =>
			inventory.CommitSpecialDungeonDetailed(actor, state, array, key, identity, response, list, orphanReleases: plan));
	}

	private SpecialDungeonUsage[] AdmissionUsage(RaidRun run, SpecialDungeonOwner owner, string week, string day)
	{
		int phase = run.Rules.Phases.Length - 1;
		List<SpecialDungeonUsage> list = new List<SpecialDungeonUsage> { Usage(run, owner, week, "reward", phase, 0, Access.WeeklyLimit(run.Pvf.WeeklyClearLimit(RaidRules.Mode.Normal)), check: true) };
		if (run.Rules.Mode == RaidRules.Mode.Hard)
		{
			list.Add(Usage(run, owner, week, "hard-reward", phase, 0, Access.WeeklyLimit(run.Pvf.WeeklyClearLimit(RaidRules.Mode.Hard)), check: true));
		}
		int? dailyAccountEntryLimit = run.Pvf.DailyAccountEntryLimit;
		if (dailyAccountEntryLimit.HasValue)
		{
			int valueOrDefault = dailyAccountEntryLimit.GetValueOrDefault();
			list.Add(new SpecialDungeonUsage(day, "entry", -1, 1, Access.DailyLimit(valueOrDefault), store.AccountUsage(owner.Account, Content(run.RaidType), day, "entry", -1))
			{
				AccountScope = true
			});
		}
		return list.ToArray();
	}

	public SpecialDungeonUsage[] RewardUsage(RaidRun run, SpecialDungeonOwner owner, string week, int phase)
	{
		if (!Owners(run).Contains(owner) || phase < 0 || phase >= run.Rules.Phases.Length || string.IsNullOrWhiteSpace(week))
		{
			throw new InvalidDataException("Invalid legacy reward owner or phase");
		}
		DungeonAccessSettings dungeonAccessSettings = RewardAccess(run, phase);
		SpecialDungeonUsage specialDungeonUsage = Usage(run, owner, week, "reward", phase, 0, dungeonAccessSettings.RewardLimit(run.Pvf.WeeklyClearLimit(RaidRules.Mode.Normal)), check: true);
		SpecialDungeonUsage specialDungeonUsage2 = ((run.Rules.Mode == RaidRules.Mode.Hard) ? Usage(run, owner, week, "hard-reward", phase, 0, dungeonAccessSettings.RewardLimit(run.Pvf.WeeklyClearLimit(RaidRules.Mode.Hard)), check: true) : null);
		if (run.RewardEligible(owner.Character, phase) && specialDungeonUsage.ExpectedCount < specialDungeonUsage.Maximum && ((object)specialDungeonUsage2 == null || specialDungeonUsage2.ExpectedCount < specialDungeonUsage2.Maximum))
		{
			specialDungeonUsage = specialDungeonUsage with
			{
				Amount = 1,
				CheckOnly = false
			};
			if ((object)specialDungeonUsage2 != null)
			{
				specialDungeonUsage2 = specialDungeonUsage2 with
				{
					Amount = 1,
					CheckOnly = false
				};
			}
		}
		if ((object)specialDungeonUsage2 == null)
		{
			return new SpecialDungeonUsage[1] { specialDungeonUsage };
		}
		return new SpecialDungeonUsage[2] { specialDungeonUsage, specialDungeonUsage2 };
	}

	private SpecialDungeonUsage Usage(RaidRun run, SpecialDungeonOwner owner, string week, string counter, int phase, int amount, int maximum, bool check)
	{
		return new SpecialDungeonUsage(week, counter, phase, amount, maximum, store.Usage(owner.Account, owner.Character, Content(run.RaidType), week, counter, phase))
		{
			CheckOnly = check
		};
	}

	public RaidRun? Find(SpecialDungeonOwner actor, string? id, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon != null && savedSpecialDungeon.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
		{
			return Decode(savedSpecialDungeon, now).Run;
		}
		return null;
	}

	internal SpecialDungeonReclaimTarget? TryPrepareReclaimTarget(
		SpecialDungeonLockOccupancy block,
		DateTimeOffset now,
		Func<string, bool> hasLiveInMemoryMember)
	{
		if (!block.IsSpecialDungeon || !block.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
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
		if (envelope?.State?.Members == null || string.IsNullOrWhiteSpace(envelope.Process) ||
			string.IsNullOrWhiteSpace(envelope.Week) || string.IsNullOrWhiteSpace(envelope.Day))
		{
			return null;
		}
		RaidRun.Checkpoint state = envelope.State;
		try
		{
			Cn110RaidAdmissionIdentityR183.Verify(envelope.AdmissionIdentityR183,
				Cn110RaidAdmissionIdentityR183.Legacy(state, envelope.Week, envelope.Day));
		}
		catch (InvalidDataException)
		{
			return null;
		}
		PvfRaidCatalog rule;
		try
		{
			rule = catalog(state.RaidType);
		}
		catch (KeyNotFoundException)
		{
			return null;
		}
		if (block.RunId != state.Id.ToString("N") ||
			block.Content != Content(state.RaidType) ||
			block.RulesHash != state.RulesHash ||
			state.RulesHash != rule.RulesFingerprint ||
			!state.Paid)
		{
			return null;
		}
		SpecialDungeonOwner[] expectedOwners = state.Members
			.Select((RaidRun.MemberCheckpoint m) => new SpecialDungeonOwner(m.Account, m.Character))
			.ToArray();
		if (block.ActiveRunOwners.Count == 0 ||
			block.ActiveRunOwners.Any((SpecialDungeonOwner o) => !expectedOwners.Contains(o)))
		{
			return null;
		}
		RaidRun probe;
		try
		{
			probe = RaidRun.Restore(rule, state, now, disconnect: false, SquadFriendly);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		if ((probe.State == RaidRun.Status.Closed) != block.Closed || hasLiveInMemoryMember(block.RunId))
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
		probe.ExpireDisconnected(now);
		bool allMembersSettledOrExpired = probe.Members.All((RaidRun.Member m) =>
			m.Expired || (probe.Released.Contains(m.Character) && (probe.Departures.GetValueOrDefault(m.Character)?.Saved ?? false)));
		bool auctionSettled = probe.Auction == null || probe.Auction.State == RaidAuction.Stage.Complete;
		if (probe.State is RaidRun.Status.Failed or RaidRun.Status.Succeeded &&
			allMembersSettledOrExpired &&
			auctionSettled &&
			!probe.Departures.Values.Any((RaidRun.Departure d) => !d.Saved))
		{
			probe.Close();
		}
		if (probe.State != RaidRun.Status.Closed || !auctionSettled)
		{
			return null;
		}
		RaidRun.Checkpoint closedState = probe.Capture();
		try
		{
			RaidRun.Restore(rule, closedState, now, disconnect: false, SquadFriendly);
		}
		catch (InvalidDataException)
		{
			return null;
		}
		byte[] closedPayload = JsonSerializer.SerializeToUtf8Bytes(new Envelope(envelope.Process, envelope.Week, envelope.Day, closedState)
		{
			RewardAccess = envelope.RewardAccess,
			AdmissionIdentityR183 = Cn110RaidAdmissionIdentityR183.Legacy(closedState, envelope.Week, envelope.Day)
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

	public string AdmissionWeek(SpecialDungeonOwner actor, string id)
	{
		return Read(store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned legacy raid")).Week;
	}

	public SpecialDungeonCommitResult? Receipt(SpecialDungeonOwner actor, string id, string key, byte[] identity)
	{
		return store.FindReceipt(actor.Account, actor.Character, id, key, identity);
	}

	internal SpecialDungeonCheckpoint PrepareAuction(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<RaidRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned legacy auction");
		(RaidRun Run, Envelope Envelope) tuple = Decode(savedSpecialDungeon, now);
		RaidRun item = tuple.Run;
		Envelope item2 = tuple.Envelope;
		RaidRun.Checkpoint before = item.Capture();
		if (!savedSpecialDungeon.Closed && item.State == RaidRun.Status.Succeeded)
		{
			RaidAuction auction = item.Auction;
			if (auction != null)
			{
				long revision = auction.Revision;
				if (!transition(item) || item.State != RaidRun.Status.Succeeded || item.Auction.Revision != checked(revision + 1))
				{
					throw new InvalidDataException("Legacy auction operation is stale");
				}
				ValidateTransition(item, before, item.Capture(), item2.Week, Array.Empty<SpecialDungeonEconomy>());
				RaidRun.Restore(catalog(item.RaidType), item.Capture(), now, disconnect: false, SquadFriendly);
				return new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Encode(item, item2.Week, item2.Day));
			}
		}
		throw new InvalidDataException("Legacy auction is not available");
	}

	public (RaidRun Run, SpecialDungeonOwner Owner)[] RecoverOpen(int raid, DateTimeOffset now)
	{
		return store.OpenRuns(Content(raid)).Select(((string RunId, SpecialDungeonOwner Owner) saved) =>
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(saved.Owner, saved.RunId, text, Encoding.UTF8.GetBytes(text), now, (RaidRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw new InvalidDataException("Legacy raid recovery conflicted");
			}
			return (Find(saved.Owner, saved.RunId, now) ?? throw new InvalidDataException("Missing recovered legacy raid"), saved.Owner);
		}).ToArray();
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string id, string key, byte[] identity, DateTimeOffset now, Func<RaidRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon == null || !savedSpecialDungeon.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
		{
			return null;
		}
		(RaidRun, Envelope) tuple = Decode(savedSpecialDungeon, now);
		RaidRun run = tuple.Item1;
		Envelope item = tuple.Item2;
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, id, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		RaidRun.Checkpoint before = run.Capture();
		Transition transition2 = transition(run);
		RaidRun.Checkpoint checkpoint = run.Capture();
		ValidateTransition(run, before, checkpoint, item.Week, transition2.Economy);
		RaidRun.Restore(catalog(run.RaidType), checkpoint, now, disconnect: false, SquadFriendly);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Encode(run, item.Week, item.Day), run.State == RaidRun.Status.Closed)
		{
			ReleasedOwners = (from o in Owners(run)
				where run.Departures.GetValueOrDefault(o.Character)?.Saved ?? false
				select o).ToArray()
		}, Owners(run), key, identity, transition2.Response, transition2.Economy);
	}

	private void ValidateTransition(RaidRun run, RaidRun.Checkpoint before, RaidRun.Checkpoint after, string week, IReadOnlyList<SpecialDungeonEconomy> economy)
	{
		if (!after.Paid || before.Id != after.Id || before.Key != after.Key || before.Mode != after.Mode || before.Route != after.Route || before.Released.Except(after.Released).Any() || before.Departures.Any((KeyValuePair<long, RaidRun.Departure> p) => !after.Departures.TryGetValue(p.Key, out RaidRun.Departure value2) || p.Value.Position != value2.Position || (p.Value.Saved && !value2.Saved)) || !before.Members.Select((RaidRun.MemberCheckpoint m) => (Account: m.Account, Character: m.Character)).ToHashSet().SetEquals(after.Members.Select((RaidRun.MemberCheckpoint m) => (Account: m.Account, Character: m.Character))) || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(before.Recruitment).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(after.Recruitment)))
		{
			throw new InvalidDataException("Legacy raid transition changed paid ownership");
		}
		foreach (KeyValuePair<int, RaidRun.PhaseReward> reward in before.Rewards)
		{
			if (!after.Rewards.TryGetValue(reward.Key, out RaidRun.PhaseReward value) || !((ReadOnlySpan<byte>)reward.Value.Draw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Draw) || (reward.Value.Committed && (!value.Committed || !((ReadOnlySpan<byte>)reward.Value.Plan.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Plan))))
			{
				throw new InvalidDataException("Legacy raid rerolled an earned reward");
			}
		}
		Dictionary<uint, RaidRun.GroundDrop> drops = after.GroundDrops.ToDictionary((RaidRun.GroundDrop d) => d.Key);
		if (before.GroundDrops.Any((RaidRun.GroundDrop d) => !drops.TryGetValue(d.Key, out var value2) || d with
		{
			Core = Array.Empty<byte>()
		} != value2 with
		{
			Core = Array.Empty<byte>()
		} || !((ReadOnlySpan<byte>)d.Core.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value2.Core)))
		{
			throw new InvalidDataException("Legacy loot changed outside its pickup transaction");
		}
		RaidAuction.Checkpoint auction = before.Auction;
		if ((object)auction != null)
		{
			RaidAuction.Checkpoint auction2 = after.Auction;
			if ((object)auction2 == null || auction2.Rules != auction.Rules || !auction2.Eligible.SequenceEqual(auction.Eligible) || auction2.Revision < auction.Revision || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(auction.Lots.Select((RaidAuction.Lot l) => l.Item)).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(auction2.Lots.Select((RaidAuction.Lot l) => l.Item))))
			{
				throw new InvalidDataException("Legacy auction changed its frozen lots or earned owners");
			}
		}
		KeyValuePair<int, RaidRun.PhaseReward>[] array = after.Rewards.Where((KeyValuePair<int, RaidRun.PhaseReward> p) =>
		{
			if (p.Value.Committed)
			{
				RaidRun.PhaseReward? valueOrDefault2 = before.Rewards.GetValueOrDefault(p.Key);
				if ((object)valueOrDefault2 == null)
				{
					return true;
				}
				return !valueOrDefault2.Committed;
			}
			return false;
		}).ToArray();
		if (array.Length != 0)
		{
			if (array.Length == 1 && array[0].Key == before.PhaseIndex && before.State == RaidRun.Status.PhaseResult)
			{
				int? num = before.Rewards.GetValueOrDefault(before.PhaseIndex)?.Draw.Length;
				if (num.HasValue && num.GetValueOrDefault() > 0 && ((ReadOnlySpan<byte>)array[0].Value.Plan.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(economy)) && economy.Count == run.Members.Count && economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(Owners(run)))
				{
					foreach (SpecialDungeonEconomy item in economy)
					{
						SpecialDungeonUsage[] array2 = RewardUsage(run, item.Owner, week, before.PhaseIndex);
						if (item.GoldCost != 0 || item.Materials.Count != 0 || item.Shared.Count != 0 || (object)item.Fatigue != null || item.Usage.Count != array2.Length || !item.Usage.ToHashSet().SetEquals(array2) || (array2[0].Amount == 0 && (item.GoldReward != 0 || item.Deliveries.Count != 0 || item.StackUpdates.Count != 0 || (object)item.Mail != null)))
						{
							throw new InvalidDataException("Legacy raid reward differs from earned phase allowance");
						}
					}
					goto IL_05cc;
				}
			}
			throw new InvalidDataException("Legacy raid reward requires a previously saved draw and the exact whole-roster plan");
		}
		if (economy.Count != 0)
		{
			throw new InvalidDataException("Legacy economy mutation has no reward transition");
		}
		goto IL_05cc;
		IL_05cc:
		if (!after.Rewards.Keys.Except(before.Rewards.Keys).Any((int p) => p != before.PhaseIndex || before.State != RaidRun.Status.PhaseResult))
		{
			if (before.State != RaidRun.Status.PhaseResult || (after.State == before.State && after.PhaseIndex == before.PhaseIndex))
			{
				return;
			}
			RaidRun.PhaseReward? valueOrDefault = after.Rewards.GetValueOrDefault(before.PhaseIndex);
			if ((object)valueOrDefault != null && valueOrDefault.Committed)
			{
				return;
			}
		}
		throw new InvalidDataException("Legacy phase cannot bypass its durable settlement");
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<RaidRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned legacy raid");
		(RaidRun Run, Envelope Envelope) tuple = Decode(savedSpecialDungeon, now);
		RaidRun item = tuple.Run;
		Envelope item2 = tuple.Envelope;
		RaidRun.Checkpoint before = item.Capture();
		if (savedSpecialDungeon.Closed || item.State != RaidRun.Status.Fighting || !transition(item) || item.State != RaidRun.Status.Fighting)
		{
			throw new InvalidDataException("Legacy raid battle use is not available");
		}
		RaidRun.Checkpoint checkpoint = item.Capture();
		ValidateTransition(item, before, checkpoint, item2.Week, Array.Empty<SpecialDungeonEconomy>());
		RaidRun.Restore(catalog(item.RaidType), checkpoint, now, disconnect: false, SquadFriendly);
		return new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Encode(item, item2.Week, item2.Day));
	}

	private static Envelope Read(SavedSpecialDungeon saved)
	{
		if (!saved.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Another special run owns this character");
		}
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing legacy raid checkpoint");
		if (string.IsNullOrWhiteSpace(envelope.Process) || string.IsNullOrWhiteSpace(envelope.Week) || string.IsNullOrWhiteSpace(envelope.Day))
		{
			throw new InvalidDataException("Missing legacy raid calendar");
		}
		return envelope;
	}

	private (RaidRun Run, Envelope Envelope) Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		Envelope envelope = Read(saved);
		RaidRun.Checkpoint state = envelope.State;
		Cn110RaidAdmissionIdentityR183.Verify(envelope.AdmissionIdentityR183,
			Cn110RaidAdmissionIdentityR183.Legacy(state, envelope.Week, envelope.Day));
		if (saved.RunId != state.Id.ToString("N") || saved.Content != Content(state.RaidType) || saved.RulesHash != state.RulesHash || !state.Paid || saved.Closed != (state.State == RaidRun.Status.Closed) || !saved.Owners.ToHashSet().SetEquals(state.Members.Select((RaidRun.MemberCheckpoint m) => new SpecialDungeonOwner(m.Account, m.Character))))
		{
			throw new InvalidDataException("Legacy raid checkpoint differs from stored ownership");
		}
		return (Run: RaidRun.Restore(catalog(state.RaidType), state, now, envelope.Process != process, SquadFriendly), Envelope: envelope);
	}

	private DungeonAccessSettings RewardAccess(RaidRun run, int phase)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		Envelope envelope = (((object)savedSpecialDungeon == null) ? null : Read(savedSpecialDungeon));
		if ((object)envelope == null || !envelope.State.Rewards.ContainsKey(phase))
		{
			return Access;
		}
		return envelope.RewardAccess?.GetValueOrDefault(phase) ?? new DungeonAccessSettings();
	}

	private byte[] Encode(RaidRun run, string week, string day)
	{
		RaidRun.Checkpoint checkpoint = run.Capture();
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, week, day, checkpoint)
		{
			RewardAccess = checkpoint.Rewards.Keys.ToDictionary((int phase) => phase, (int phase) => RewardAccess(run, phase)),
			AdmissionIdentityR183 = Cn110RaidAdmissionIdentityR183.Legacy(checkpoint, week, day)
		});
	}

	public SpecialDungeonCommitResult? PickGround(SpecialDungeonOwner actor, string id, long connection, string encounter, int room, int layer, uint key, short slot, Cn115Inventory.GroundPickup? grant, byte[] response, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id);
		if ((object)savedSpecialDungeon == null || savedSpecialDungeon.Closed || !savedSpecialDungeon.Content.StartsWith("legacy-raid:", StringComparison.Ordinal))
		{
			return null;
		}
		(RaidRun Run, Envelope Envelope) tuple = Decode(savedSpecialDungeon, now);
		RaidRun item = tuple.Run;
		Envelope item2 = tuple.Envelope;
		RaidRun.Member member = item.Find(actor.Character);
		if ((object)member == null || member.Expired || member.DisconnectedAt.HasValue || member.Account != actor.Account || member.Connection != connection)
		{
			return null;
		}
		RaidRun.GroundDrop groundDrop = item.GroundDrops.SingleOrDefault((RaidRun.GroundDrop d) => d.Key == key && d.Character == actor.Character && d.Encounter == encounter && d.Room == room && d.Layer == layer);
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
		if (num == 0 != ((object)grant == null) || ((object)grant != null && !Cn115GroundPickupValidation.Matches(groundDrop.Core, grant, slot)) || !item.PickGround(actor.Character, connection, encounter, room, layer, key, slot))
		{
			return null;
		}
		uint num3 = checked((uint)inventory.Gold(actor.Account, actor.Character));
		if ((ulong)((long)num3 + (long)num2) > 4294967295uL)
		{
			return null;
		}
		RaidRun.Restore(catalog(item.RaidType), item.Capture(), now, disconnect: false, SquadFriendly);
		return inventory.CommitSpecialDungeon(actor, new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Encode(item, item2.Week, item2.Day)), Owners(item), text, bytes, response, new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonEconomy>(new SpecialDungeonEconomy(actor, num3, 0u, num2, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), grant?.Plan.NewItems ?? Array.Empty<CashShopDelivery>(), grant?.Plan.Updates ?? Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())));
	}
}
