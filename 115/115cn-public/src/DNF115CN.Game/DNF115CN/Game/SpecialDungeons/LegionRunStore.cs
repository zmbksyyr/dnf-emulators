using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class LegionRunStore(SqliteSpecialDungeonStore store, SqliteInventoryStore inventory, PvfLegionCatalog catalog)
{
	public sealed record Transition(byte[] Response, IReadOnlyList<SpecialDungeonEconomy> Economy)
	{
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; set; } = Array.Empty<SpecialDungeonQuestProgress>();
	}

	public sealed record Envelope(string Process, LegionRun.Checkpoint State)
	{
		public DungeonAccessSettings? RewardAccess { get; set; }
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; set; }

	public DungeonAccessSettings Access => GmDrops?.Access ?? new DungeonAccessSettings();

	public LegionRun[] RecoverOpen(string content, DateTimeOffset now)
	{
		List<LegionRun> list = new List<LegionRun>();
		foreach (var item in store.OpenRuns(Key(content)))
		{
			string text = "process-recovery:" + process;
			if ((object)Execute(item.Owner, item.RunId, text, Encoding.UTF8.GetBytes(text), now, (LegionRun _) => new Transition(new byte[1] { 1 }, Array.Empty<SpecialDungeonEconomy>())) == null)
			{
				throw new InvalidDataException("Open legion recovery conflicted");
			}
			list.Add(Find(item.Owner, item.RunId, now));
		}
		return list.ToArray();
	}

	public SpecialDungeonCheckpoint PrepareBattleUse(SpecialDungeonOwner actor, string id, DateTimeOffset now, Func<LegionRun, bool> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, id) ?? throw new InvalidDataException("Missing owned special dungeon");
		LegionRun legionRun = Decode(savedSpecialDungeon, now);
		if (savedSpecialDungeon.Closed || legionRun.State != LegionRun.RunState.Fighting || !transition(legionRun) || legionRun.State != LegionRun.RunState.Fighting)
		{
			throw new InvalidDataException("Legion battle use is not available");
		}
		LegionRun.Restore(catalog.Definitions[legionRun.Content], legionRun.Capture(), now, disconnect: false);
		return new SpecialDungeonCheckpoint(id, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(legionRun));
	}

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, LegionRun run, string entryPeriod, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission) =>
		StartDetailed(actor, run, entryPeriod, key, identity, response, admission, orphanReleases: null).Result;

	public SpecialDungeonCommitAttempt StartDetailed(SpecialDungeonOwner actor, LegionRun run, string entryPeriod, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission, SpecialDungeonOrphanReleasePlan? orphanReleases = null)
	{
		PvfLegionCatalog.Definition rule = catalog.Definitions[run.Content];
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != LegionRun.RunState.Countdown || actor.Character != run.Leader || !array.Contains(actor) || !admission.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || admission.Count != array.Length || admission.Any((SpecialDungeonEconomy e) => e.Usage.Count != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || e.GoldReward != 0 || (object)e.Mail != null || (object)e.Fatigue != null) || run.RulesHash != rule.RulesHash || string.IsNullOrWhiteSpace(entryPeriod))
		{
			throw new InvalidDataException("Invalid legion admission plan");
		}
		SpecialDungeonEconomy[] economy = admission.Select((SpecialDungeonEconomy e) => e with
		{
			Usage = new _003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(entryPeriod, "entry", -1, 1, Access.WeeklyLimit(rule.WeeklyEntries)))
		}).ToArray();
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(run.Id.ToString("N"), Key(run.Content), run.RulesHash, -1L, Serialize(run));
		return inventory.CommitSpecialDungeonDetailed(actor, state, array, key, identity, response, economy, orphanReleases: orphanReleases);
	}

	internal SpecialDungeonReclaimTarget? TryPrepareReclaimTarget(
		SpecialDungeonLockOccupancy block,
		DateTimeOffset now,
		Func<string, bool> hasLiveInMemoryMember)
	{
		if (!block.IsSpecialDungeon || !block.Content.StartsWith("legion:", StringComparison.Ordinal))
		{
			return null;
		}
		string name = block.Content["legion:".Length..];
		if (!catalog.Definitions.TryGetValue(name, out PvfLegionCatalog.Definition rule))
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
		if (envelope == null)
		{
			return null;
		}
		LegionRun.Checkpoint state = envelope.State;
		if (block.RunId != state.Id.ToString("N") ||
			block.Content != Key(state.Content) ||
			block.RulesHash != state.RulesHash ||
			state.RulesHash != rule.RulesHash ||
			state.Content != name)
		{
			return null;
		}
		SpecialDungeonOwner[] expectedOwners = state.Members
			.Select((LegionRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))
			.ToArray();
		if (block.ActiveRunOwners.Count == 0 ||
			block.ActiveRunOwners.Any((SpecialDungeonOwner o) => !expectedOwners.Contains(o)))
		{
			return null;
		}
		LegionRun probe;
		try
		{
			probe = LegionRun.Restore(rule, state, now, disconnect: false);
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
		probe.ExpireDisconnected(now);
		if (!probe.Closed || probe.ActiveMembers.Count != 0)
		{
			return null;
		}
		byte[] closedPayload = JsonSerializer.SerializeToUtf8Bytes(new Envelope(envelope.Process, probe.Capture())
		{
			RewardAccess = envelope.RewardAccess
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

	public LegionRun? Find(SpecialDungeonOwner actor, string? runId, DateTimeOffset now)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, runId);
		if ((object)savedSpecialDungeon != null && savedSpecialDungeon.Content.StartsWith("legion:", StringComparison.Ordinal))
		{
			return Decode(savedSpecialDungeon, now);
		}
		return null;
	}

	public SpecialDungeonUsage RewardAllowance(LegionRun run, SpecialDungeonOwner owner, string period)
	{
		if (!Owners(run).Contains(owner) || string.IsNullOrWhiteSpace(period))
		{
			throw new InvalidDataException("Invalid legion reward owner or period");
		}
		int num = RewardAccess(run).RewardLimit(catalog.Definitions[run.Content].PhaseRewardCount);
		int num2 = store.Usage(owner.Account, owner.Character, Key(run.Content), period, "reward", run.RewardStageIndex);
		bool flag = !run.Members.Single((LegionRun.Member m) => m.Character == owner.Character).Expired || run.Participated(owner.Character);
		return new SpecialDungeonUsage(period, "reward", run.RewardStageIndex, (flag && num2 < num) ? 1 : 0, num, num2);
	}

	public SpecialDungeonCommitResult? Execute(SpecialDungeonOwner actor, string runId, string key, byte[] identity, DateTimeOffset now, Func<LegionRun, Transition> transition)
	{
		SavedSpecialDungeon savedSpecialDungeon = store.Find(actor.Account, actor.Character, runId);
		if ((object)savedSpecialDungeon == null)
		{
			return null;
		}
		LegionRun run = Decode(savedSpecialDungeon, now);
		SpecialDungeonCommitResult specialDungeonCommitResult = store.FindReceipt(actor.Account, actor.Character, runId, key, identity);
		if ((object)specialDungeonCommitResult != null)
		{
			return specialDungeonCommitResult;
		}
		if (savedSpecialDungeon.Closed)
		{
			return null;
		}
		LegionRun.RunState state = run.State;
		long attempt = run.Attempt;
		int phase = run.Phase;
		byte[] frozenReward = run.FrozenReward;
		byte[] rewardDraw = run.RewardDraw;
		Transition transition2 = transition(run);
		if (transition2.Quests.Count > 0 && (state != LegionRun.RunState.Fighting || run.State != LegionRun.RunState.Defeated || run.Attempt != attempt || run.Phase != phase || transition2.Quests.Any((SpecialDungeonQuestProgress q) => !Owners(run).Contains(q.Owner))))
		{
			throw new InvalidDataException("Legion quest progress requires its owned boss defeat");
		}
		bool flag = state == LegionRun.RunState.Defeated && run.State == LegionRun.RunState.Result;
		if (flag)
		{
			if (rewardDraw.Length == 0 || !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)run.RewardDraw))
			{
				throw new InvalidDataException("Legion reward requires a previously persisted draw");
			}
			frozenReward = run.FrozenReward;
		}
		if (((state == LegionRun.RunState.RewardPending) | flag) && run.State == LegionRun.RunState.Result)
		{
			SpecialDungeonOwner[] array = Owners(run);
			if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(transition2.Economy).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)frozenReward) || transition2.Economy.Count != array.Length || !transition2.Economy.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || transition2.Economy.Any((SpecialDungeonEconomy e) => e.GoldCost != 0 || e.Materials.Count != 0 || e.Shared.Count != 0 || (object)e.Fatigue != null || e.Usage.Count != 1 || e.Usage[0].Counter != "reward" || e.Usage[0].Stage != run.RewardStageIndex || e.Usage[0].Maximum != RewardAccess(run).RewardLimit(catalog.Definitions[run.Content].PhaseRewardCount) || (e.Usage[0].Amount != 1 && (e.Usage[0].Amount != 0 || (!(e.Usage[0].ExpectedCount >= e.Usage[0].Maximum) && (!run.Members.Single((LegionRun.Member m) => m.Character == e.Owner.Character).Expired || run.Participated(e.Owner.Character))) || e.GoldReward != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || (object)e.Mail != null))))
			{
				throw new InvalidDataException("Legion reward requires a complete roster and stage allowance");
			}
		}
		else if (transition2.Economy.Count != 0)
		{
			throw new InvalidDataException("Legion awards require the reward transition");
		}
		LegionRun.Restore(catalog.Definitions[run.Content], run.Capture(), now, disconnect: false);
		SpecialDungeonCheckpoint state2 = new SpecialDungeonCheckpoint(runId, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ReleasedOwners = (from m in run.Members.Where((LegionRun.Member m) =>
				{
					bool flag2 = m.Expired;
					if (flag2)
					{
						bool flag3 = run.Participated(m.Character);
						if (flag3)
						{
							LegionRun.RunState state3 = run.State;
							bool flag4 = (uint)(state3 - 5) <= 1u;
							flag3 = flag4;
						}
						flag2 = !flag3;
					}
					return flag2;
				})
				select new SpecialDungeonOwner(m.Account, m.Character)).ToArray()
		};
		bool playClear = rewardDraw.Length != 0 && run.State == LegionRun.RunState.Result && run.IsTerminalStage &&
            (state is LegionRun.RunState.Defeated or LegionRun.RunState.RewardPending) && transition2.Economy.Count != 0 &&
            Cn115LegionAwards.Read(run).OperationSucceeded;
        return inventory.CommitSpecialDungeon(actor, state2, Owners(run), key, identity, transition2.Response, transition2.Economy, transition2.Quests,
            playClearCounter: playClear ? "reward" : null);
	}

	private LegionRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
		EnsureLegionContent(saved);
		Envelope envelope = JsonSerializer.Deserialize<Envelope>(saved.Payload) ?? throw new InvalidDataException("Missing legion state");
		LegionRun.Checkpoint state = envelope.State;
		if (saved.RunId != state.Id.ToString("N") || saved.Content != Key(state.Content) || saved.RulesHash != state.RulesHash || !saved.Owners.ToHashSet().SetEquals(state.Members.Select((LegionRun.Member m) => new SpecialDungeonOwner(m.Account, m.Character))) || !catalog.Definitions.TryGetValue(state.Content, out PvfLegionCatalog.Definition value))
		{
			throw new InvalidDataException("Legion state differs from its stored identity");
		}
		LegionRun legionRun = LegionRun.Restore(value, state, now, envelope.Process != process);
		if (saved.Closed != legionRun.Closed)
		{
			throw new InvalidDataException("Legion closed state differs from its store");
		}
		return legionRun;
	}

	private DungeonAccessSettings RewardAccess(LegionRun run)
	{
		SpecialDungeonOwner specialDungeonOwner = Owners(run)[0];
		SavedSpecialDungeon savedSpecialDungeon = store.Find(specialDungeonOwner.Account, specialDungeonOwner.Character, run.Id.ToString("N"));
		Envelope? envelope = null;
		if ((object)savedSpecialDungeon != null)
		{
			EnsureLegionContent(savedSpecialDungeon);
			envelope = JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload);
		}
		if ((object)envelope == null || envelope.State.Phase != run.Phase || envelope.State.Attempt != run.Attempt || (envelope.State.RewardDraw.Length == 0 && envelope.State.FrozenReward.Length == 0))
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
	}

	private static void EnsureLegionContent(SavedSpecialDungeon saved)
	{
		if (!saved.Content.StartsWith("legion:", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Another special run owns this character");
		}
	}

	private byte[] Serialize(LegionRun run)
	{
		return JsonSerializer.SerializeToUtf8Bytes(new Envelope(process, run.Capture())
		{
			RewardAccess = ((run.RewardDraw.Length != 0 || run.FrozenReward.Length != 0) ? RewardAccess(run) : null)
		});
	}

	private static string Key(string content)
	{
		return "legion:" + content;
	}

	private static SpecialDungeonOwner[] Owners(LegionRun run)
	{
		return (from m in run.Members
			select new SpecialDungeonOwner(m.Account, m.Character) into o
			orderby o.Character
			select o).ToArray();
	}
}
