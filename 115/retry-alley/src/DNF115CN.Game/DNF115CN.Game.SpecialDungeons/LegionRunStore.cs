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
		public IReadOnlyList<SpecialDungeonQuestProgress> Quests { get; init; } = Array.Empty<SpecialDungeonQuestProgress>();

		public IReadOnlyList<SpecialDungeonActivityGrant> ActivityProgress { get; init; } = Array.Empty<SpecialDungeonActivityGrant>();

		public long ActivityNowUnix { get; init; }

		internal Func<(long Unix, IReadOnlyList<SpecialDungeonActivityGrant> Grants)>? ActivityAtCommit { get; init; }
	}

	public sealed record Envelope(string Process, LegionRun.Checkpoint State)
	{
		public DungeonAccessSettings? RewardAccess { get; init; }
	}

	private readonly string process = Guid.NewGuid().ToString("N");

	public Cn115GmDropRules? GmDrops { get; init; }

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

	public SpecialDungeonCommitResult? Start(SpecialDungeonOwner actor, LegionRun run, string entryPeriod, string key, byte[] identity, byte[] response, IReadOnlyList<SpecialDungeonEconomy> admission)
	{
		PvfLegionCatalog.Definition rule = catalog.Definitions[run.Content];
		SpecialDungeonOwner[] array = Owners(run);
		if (run.State != LegionRun.RunState.Countdown || actor.Character != run.Leader || !array.Contains(actor) || !admission.Select((SpecialDungeonEconomy e) => e.Owner).ToHashSet().SetEquals(array) || admission.Count != array.Length || admission.Any((SpecialDungeonEconomy e) => e.Usage.Count != 0 || e.Deliveries.Count != 0 || e.StackUpdates.Count != 0 || e.GoldReward != 0 || (object)e.Mail != null || (object)e.Fatigue != null) || run.RulesHash != rule.RulesHash || string.IsNullOrWhiteSpace(entryPeriod))
		{
			throw new InvalidDataException("Invalid legion admission plan");
		}
		SpecialDungeonEconomy[] economy = admission.Select((SpecialDungeonEconomy e) => e with
		{
			Usage = new global::_003C_003Ez__ReadOnlySingleElementList<SpecialDungeonUsage>(new SpecialDungeonUsage(entryPeriod, "entry", -1, 1, Access.WeeklyLimit(rule.WeeklyEntries)))
		}).ToArray();
		SpecialDungeonCheckpoint state = new SpecialDungeonCheckpoint(run.Id.ToString("N"), Key(run.Content), run.RulesHash, -1L, Serialize(run));
		return inventory.CommitSpecialDungeon(actor, state, array, key, identity, response, economy);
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
		if (transition2.ActivityAtCommit != null && (!flag || !run.IsTerminalStage || run.Attempt != attempt || run.Phase != phase))
		{
			throw new InvalidDataException("Deferred Legion activity requires its terminal reward transition");
		}
		if (transition2.ActivityProgress.Count > 0 && (!flag || !run.IsTerminalStage || run.Attempt != attempt || run.Phase != phase || transition2.ActivityProgress.Any((SpecialDungeonActivityGrant grant) => !Owners(run).Contains(grant.Owner) || !run.Participated(grant.Owner.Character))))
		{
			throw new InvalidDataException("Legion activity progress requires a terminal reward for participating owners");
		}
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
		// A terminal draw can earn both P0A progress and a pass credit. The inventory
		// transaction accepts exactly one mode: retain the participant checks above,
		// and validate/apply the complete set at the deferred provider's commit time.
		if (transition2.ActivityAtCommit is { } deferred && transition2.ActivityProgress.Count > 0)
		{
			var earned = transition2.ActivityProgress.ToArray();
			var eligible = Owners(run).Where(o => run.Participated(o.Character)).ToHashSet();
			transition2 = transition2 with
			{
				ActivityProgress = Array.Empty<SpecialDungeonActivityGrant>(),
				ActivityNowUnix = 0,
				ActivityAtCommit = () =>
				{
					var (unix, pass) = deferred();
					if (pass.Any(g => !eligible.Contains(g.Owner)))
						throw new InvalidDataException("Deferred Legion credit requires a participating owner");
					return (unix, earned.Concat(pass).ToArray());
				}
			};
		}
        var terminalClear = flag && run.IsTerminalStage && run.Attempt==attempt && run.Phase==phase
                ? new SpecialDungeonMissionClear(MissionDungeonKind.Legion, Owners(run).Where(o=>run.Participated(o.Character)).ToArray()) : null;
		SpecialDungeonCheckpoint state2 = new SpecialDungeonCheckpoint(runId, savedSpecialDungeon.Content, savedSpecialDungeon.RulesHash, savedSpecialDungeon.Revision, Serialize(run), run.Closed)
		{
			ActivityAtCommit = transition2.ActivityAtCommit,
            MissionClear = terminalClear,
            PassClear = terminalClear,
			ReleasedOwners = (from m in run.Members.Where(delegate(LegionRun.Member m)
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
		return inventory.CommitSpecialDungeon(actor, state2, Owners(run), key, identity, transition2.Response, transition2.Economy,
			transition2.Quests, activityProgress: transition2.ActivityProgress, activityNowUnix: transition2.ActivityNowUnix);
	}

	private LegionRun Decode(SavedSpecialDungeon saved, DateTimeOffset now)
	{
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
		Envelope envelope = (((object)savedSpecialDungeon == null) ? null : JsonSerializer.Deserialize<Envelope>(savedSpecialDungeon.Payload));
		if ((object)envelope == null || envelope.State.Phase != run.Phase || envelope.State.Attempt != run.Attempt || (envelope.State.RewardDraw.Length == 0 && envelope.State.FrozenReward.Length == 0))
		{
			return Access;
		}
		return envelope.RewardAccess ?? new DungeonAccessSettings();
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
