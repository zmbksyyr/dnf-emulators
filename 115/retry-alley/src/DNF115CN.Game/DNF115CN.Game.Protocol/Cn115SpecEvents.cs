using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115SpecEvents
{
	private sealed record Progress(string Period, int Count, int Claimed);

	private sealed class State
	{
		public string Login { get; set; } = "";

		public Dictionary<int, Progress> Account { get; set; } = new Dictionary<int, Progress>();

		public Dictionary<long, string> CharacterLogin { get; set; } = new Dictionary<long, string>();

		public Dictionary<long, Dictionary<int, Progress>> Characters { get; set; } = new Dictionary<long, Dictionary<int, Progress>>();

		public long Points { get; set; }
	}

	private sealed class TownState
	{
		public long Spent { get; set; }

		public long Granted { get; set; }

		public uint[] Unlocked { get; set; } = new uint[4];

		public int Village { get; set; } = -1;

		public int Block { get; set; } = -1;

		public int SubUnlocks { get; set; }
	}

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<PvfSpecEventScripts?> scripts;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	/// <summary>
	/// 期窗口拒绝/无段只记一次（按 event+verdict+窗口去重），避免面板每刷一次就打一行。
	/// </summary>
	private readonly ActivityPeriodLogGate periodLog = new ActivityPeriodLogGate();

	private Cn115RoutineActivities? routine;

	private readonly object routineGate = new object();

	




	// One cached PVF routine table for login and dungeon progress. Bind during composition only.
	internal void BindRoutine(Cn115RoutineActivities shared)
	{
		ArgumentNullException.ThrowIfNull(shared);
		lock (routineGate)
		{
			if (routine != null && !ReferenceEquals(routine, shared))
				throw new InvalidOperationException("Routine service was already initialized");
			Volatile.Write(ref routine, shared);
		}
	}

	internal Cn115RoutineActivities Routine
	{
		get
		{
			Cn115RoutineActivities? cached = Volatile.Read(in routine);
			if (cached != null)
			{
				return cached;
			}
			lock (routineGate)
			{
				routine ??= new Cn115RoutineActivities(store, plan, active, offset, (int)reset.TotalHours, log);
				return routine;
			}
		}
	}

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	// Supplied only by the isolated server's build-, age- and QA-owner-checked lease resolver.
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private readonly Cn115ActivityTimeContext timeContext = new();
    private long Now => (timeContext.Current ?? Clock.GetUtcNow()).ToUnixTimeSeconds();

	public Cn115SpecEvents(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfSpecEventScripts?> scripts, Func<IReadOnlyCollection<ushort>> active, Cn115FatigueOptions day, IProtocolLog log)
	{
		int utcOffsetMinutes = day.UtcOffsetMinutes;
		bool flag = ((utcOffsetMinutes < -840 || utcOffsetMinutes > 840) ? true : false);
		if (!flag)
		{
			int resetHour = day.ResetHour;
			flag = ((resetHour < 0 || resetHour > 23) ? true : false);
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid game day policy");
		}
		this.store = store;
		this.plan = plan;
		this.scripts = scripts;
		this.active = active;
		this.log = log;
		offset = TimeSpan.FromMinutes(day.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(day.ResetHour);
	}

	private DateOnly Day(long unix)
	{
		return DateOnly.FromDateTime((DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset) - reset).DateTime);
	}

	private static string Key(DateOnly day)
	{
		return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	private IEnumerable<PvfSpecEventScript> Active()
	{
		IReadOnlyCollection<ushort> ids = active();
		return scripts()?.Events.Where((PvfSpecEventScript e) => ids.Contains((ushort)e.Event) && Cn115WaveSwitches.Allows(e.Event)) ?? Array.Empty<PvfSpecEventScript>();
	}

	/// <summary>
	/// 面板下发 / 进度推进用的活动集：波次开关之外再叠一层 PVF `[event period]` 期窗口。
	/// 拒绝时不抛异常，只吞掉该活动并记一行 ACTIVITY-EXPIRED / ACTIVITY-NOT-STARTED；
	/// From/Until 都是 null（脚本没写 [event period]）⇒ 保持原行为放行，只记一次 ACTIVITY-NO-PERIOD。
	/// </summary>
	private IEnumerable<PvfSpecEventScript> ActiveInPeriod(long now)
	{
		foreach (PvfSpecEventScript script in Active())
		{
			if (Allows(script, now, out ActivityPeriodVerdict verdict))
			{
				yield return script;
				continue;
			}
			PeriodLog(verdict, script.Event, script.From, script.Until, null);
		}
	}

	/// <summary>期窗口判定（PVF 时间是本地墙钟，按游戏时区 offset 还原后再比）。</summary>
	private bool Allows(PvfSpecEventScript script, long now, out ActivityPeriodVerdict verdict)
	{
		verdict = Cn115ActivityPeriod.Check(script.From, script.Until, DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(offset).DateTime);
		return verdict == ActivityPeriodVerdict.Open || verdict == ActivityPeriodVerdict.NoPeriod;
	}

	private bool Allows(PvfWanderingBandTown town, long now, out ActivityPeriodVerdict verdict)
	{
		verdict = Cn115ActivityPeriod.Check(town.From, town.Until, DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(offset).DateTime);
		return verdict == ActivityPeriodVerdict.Open || verdict == ActivityPeriodVerdict.NoPeriod;
	}

	/// <summary>去重后写一行 ACTIVITY-EXPIRED / ACTIVITY-NOT-STARTED / ACTIVITY-NO-PERIOD。</summary>
	private void PeriodLog(ActivityPeriodVerdict verdict, int id, DateTime? from, DateTime? until, long? connectionId)
	{
		string line = periodLog.Observe(verdict, id, from, until);
		if (line != null)
		{
			log.Write((verdict == ActivityPeriodVerdict.Open) ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "ACTIVITY", line, connectionId);
		}
	}

	public async Task SendSelectionAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		foreach (PvfSpecEventScript item in from s in ActiveInPeriod(Now)
			where s.Window != PvfSpecWindow.Light
			select s)
		{
			await SendListsAsync(connection, character, item, Load(character.AccountId, item).State, account: false, ct);
		}
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<Task>? beforeBoard = null, Func<Task>? beforeLight = null)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		foreach (PvfSpecEventScript script in ActiveInPeriod(Now))
		{
			if (script.Window == PvfSpecWindow.Light && beforeLight != null)
			{
				await beforeLight();
				beforeLight = null;
			}
			Update(character, script, (State state, long now) => Login(script, state, character, now));
			await SendListsAsync(connection, character, script, Load(character.AccountId, script).State, account: true, ct);
		}
		if (beforeLight != null)
		{
			await beforeLight();
		}
		if (beforeBoard != null)
		{
			await beforeBoard();
		}
		PvfWanderingBandTown pvfWanderingBandTown = ActiveTown();
		if ((object)pvfWanderingBandTown != null)
		{
			await SendBoardAsync(connection, character.AccountId, pvfWanderingBandTown, ct);
		}
	}

	/// <summary>
	/// 通用地下城通关入口。510 只从审判终局事务推进。
	/// </summary>
	public async Task RecordRaidClearAsync(GameConnectionState connection, CharacterRecord character, uint dungeon, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		int id = (int)dungeon;
		// 结算时 connection.QuestAdventure 就是刚通关的那一局，Profile.Difficulty 是玩家选定的难度槽。
		int difficulty = connection.QuestAdventure?.Profile.Difficulty ?? -1;
		foreach (PvfSpecEventScript script in Active())
		{
			if (IsJudgmentSpec(script)) continue;
			PvfSpec[] raidSpecs = script.Specs.Where((PvfSpec s) => s.Mission == "raid clear").ToArray();
			if (raidSpecs.Length == 0 || !Cn115WaveSwitches.CountsClear(script.Event, id))
			{
				continue;
			}
			if (!Cn115RaidClearGate.Allows(raidSpecs, difficulty, Cn115WaveSwitches.RaidClearDifficulties(script.Event), out string reason))
			{
				LogRaidCheck(connection, script.Event, reason, id, difficulty);
				continue;
			}
			if (reason.Length != 0)
			{
				// 软模式下的“难度对不上”：照常计数，但把实测难度留痕（首次实测审判模式全靠这一行）。
				LogRaidCheck(connection, script.Event, reason, id, difficulty);
			}
			await RecordAsync(connection, character, "raid clear", new int[1] { id }, ct);
		}
	}

	/// <summary>通关类闸门的拒绝原因去重日志（每个 event+reason 每分钟最多一行）。</summary>
	private void LogRaidCheck(GameConnectionState connection, int eventId, string reason, int dungeon, int difficulty)
	{
		string key = string.Create(CultureInfo.InvariantCulture, $"raid-clear:{eventId}:{reason}");
		long now = Now;
		lock (raidCheckLog)
		{
			if (raidCheckLog.TryGetValue(key, out long last) && now - last < 60)
			{
				return;
			}
			raidCheckLog[key] = now;
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", string.Create(CultureInfo.InvariantCulture, $"event{eventId} raid clear dungeon={dungeon} difficulty={difficulty} -> {reason}"), connection.ConnectionId);
	}

	private readonly Dictionary<string, long> raidCheckLog = new Dictionary<string, long>(StringComparer.Ordinal);

	public async Task RecordAsync(GameConnectionState connection, CharacterRecord character, string mission, int[] values, CancellationToken ct, string? operationKey = null)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		// 2791 daily `Clear Dungeon`（[condition] == 100005014）：结算点已经带着地下城 id 进来
		// 这里复用唯一结算入口传入的 run id，确保客户端重放不会二次累计。
		if (mission == "clear dungeon" && values != null && values.Length == 1 && !string.IsNullOrWhiteSpace(operationKey))
		{
			Routine.Record(character.AccountId, "clear dungeon", values[0], operationKey: operationKey);
		}
		foreach (PvfSpecEventScript script in ActiveInPeriod(Now))
		{
			if (IsJudgmentSpec(script) && mission=="raid clear") continue;
			if (script.Specs.Any((PvfSpec s) => s.Mission == mission) && Update(character, script, (State state2, long now) => Advance(script, state2, character, mission, values, now)))
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{script.Event} {mission} [{string.Join(',', values)}] advanced", connection.ConnectionId);
				State state = Load(character.AccountId, script).State;
				await SendListsAsync(connection, character, script, state, account: true, ct);
				if (script.Window != PvfSpecWindow.Light && script.Specs.Any((PvfSpec s) => s.Character))
				{
					await SendListsAsync(connection, character, script, state, account: false, ct);
				}
			}
		}
	}

	private Task SendListsAsync(GameConnectionState connection, CharacterRecord character, PvfSpecEventScript script, State state, bool account, CancellationToken ct)
	{
		long now = Now;
		Dictionary<int, Progress> scope = (account ? state.Account : (state.Characters.GetValueOrDefault(character.Id) ?? new Dictionary<int, Progress>()));
		SpecEventCn115.Entry[] entries = script.Specs.Select(delegate(PvfSpec spec)
		{
			Dictionary<int, Progress> dictionary = ((script.Window == PvfSpecWindow.Light) ? Scope(state, spec, character) : ((spec.Character == !account) ? scope : null));
			Progress progress = ((dictionary == null) ? new Progress("", 0, 0) : Current(script, spec, dictionary, now, 0));
			return new SpecEventCn115.Entry((byte)spec.Id, (byte)Math.Min(progress.Claimed, 255), (uint)progress.Count);
		}).ToArray();
		var (opcode, body) = script.Window switch
		{
			PvfSpecWindow.NewSpec => ((ushort, byte[]))(account ? (1775, SpecEventCn115.NewSpec(character: false, entries)) : (1776, SpecEventCn115.NewSpec(character: true, entries))), 
			PvfSpecWindow.Dpl => ((ushort, byte[]))(account ? (2103, SpecEventCn115.Dpl(entries)) : (2104, SpecEventCn115.Dpl(entries))), 
			_ => ((ushort)2331, SpecEventCn115.Light(entries, 0u)), 
		};
		return Send(connection, 0, opcode, body, $"CN115 activity{script.Event} spec list", ct);
	}

	public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		if (opcode == 681 && command.Event == 2833)
		{
			// 2833 棋盘 = 388 的棋盘，只由 ActiveTown() 一个闸决定（波次开关 + 期窗口 + activityEventIds）。
			PvfWanderingBandTown town = ActiveTown();
			if ((object)town != null)
			{
				return await BoardAsync(connection, character, town, command, ct);
			}
			// 棋盘在 PVF 里存在、活动也开着，但被闸掉了（波次开关关 / 已过期）：
			// 回结构化失败码 8，不要静默不答（静默 = 客户端点了没反应、日志里只有一行 TOWN disabled）。
			PvfWanderingBandTown known = scripts()?.Town;
			if ((object)known != null && active().Contains((ushort)known.Event))
			{
				await Send(connection, 1, 681, ActivityEventCn115.Failure(681, 8, (uint)known.Event), $"CN115 activity{known.Event} closed by gate", ct);
				return true;
			}
		}
		if (opcode == 680)
		{
			PvfSpecEventScript script = Active().FirstOrDefault((PvfSpecEventScript s) => s.Event == command.Event);
			if ((object)script != null)
			{
				if (!Allows(script, Now, out ActivityPeriodVerdict verdict))
				{
					PeriodLog(verdict, script.Event, script.From, script.Until, connection.ConnectionId);
					await Send(connection, 1, 680, ActivityEventCn115.Failure(680, 8, command.Event), $"CN115 activity{script.Event} period reject {verdict}", ct);
					log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{script.Event} claim rejected by period {verdict}", connection.ConnectionId);
					return true;
				}
				int specId = (int)Math.Min(command.Word(0), 2147483647u);
				PvfSpec spec = script.Specs.FirstOrDefault((PvfSpec s) => s.Id == specId);
				(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, script);
				ActivityEventRecord item = tuple.Record;
				State item2 = tuple.State;
				long now = Now;
				ActivityClaimStatus status = ActivityClaimStatus.Conflict;
				string text = "";
				if ((object)spec != null && character.Level >= script.LevelLimit && (!IsJudgmentSpec(script) || JudgmentFame?.Invoke(character)>=98455))
				{
					Dictionary<int, Progress> dictionary = Scope(item2, spec, character);
					Progress progress = Current(script, spec, dictionary, now, 0);
					if (progress.Count >= spec.Goal && progress.Claimed < spec.Loops)
					{
						int num = progress.Claimed + 1;
						dictionary[spec.Id] = progress with
						{
							Claimed = num,
							Count = ((num >= spec.Loops) ? progress.Count : 0)
						};
						if (spec.RewardPoints != 0)
						{
							item2.Points += spec.RewardPoints;
						}
						text = $"{(spec.Character ? $"c{character.Id}:" : "")}spec:{spec.Id}:{progress.Period}:{num}";
						ActivityRewardMail activityRewardMail = ((spec.Items.Length == 0) ? null : Mail(character.AccountId, script.Event, script.Edition, text, (spec.MailTitle.Length != 0) ? spec.MailTitle : script.MailTitle, spec.Items));
						status = ((spec.Items.Length != 0 && (object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, script.Event, script.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Fingerprint(script, text, spec), activityRewardMail, now));
					}
				}
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{script.Event} claim spec={specId} {text} result={status}", connection.ConnectionId);
				State after = Load(character.AccountId, script).State;
				bool flag = (uint)status <= 1u;
				bool success = flag;
				if (script.Window == PvfSpecWindow.Light)
				{
					await SendListsAsync(connection, character, script, after, account: true, ct);
				}
				else
				{
					await SendListsAsync(connection, character, script, after, account: true, ct);
					await SendListsAsync(connection, character, script, after, account: false, ct);
					if (success && script.Window == PvfSpecWindow.Dpl)
					{
						await Send(connection, 0, 2105, SpecEventCn115.DplRewardNotice(), "CN115 activity510 reward notice", ct);
					}
				}
				byte[] array;
				if (!success)
				{
					array = ActivityEventCn115.Failure(680, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), command.Event);
				}
				else
				{
					uint eventId = command.Event;
					uint[] words;
						if (script.Window != PvfSpecWindow.NewSpec)
						{
							words = new uint[1] { (uint)specId };
						}
						else
						{
							words = new uint[3] { (uint)specId, 0u, (uint)specId };
						}
					array = ActivityEventCn115.Success(680, eventId, words);
				}
				byte[] body = array;
				await Send(connection, 1, 680, body, $"CN115 activity{script.Event} reply {status}", ct);
				if (status == ActivityClaimStatus.Applied)
				{
					if ((object)spec != null && spec.RewardPoints != 0)
					{
						PvfWanderingBandTown pvfWanderingBandTown2 = ActiveTown();
						if ((object)pvfWanderingBandTown2 != null)
						{
							await SendBoardAsync(connection, character.AccountId, pvfWanderingBandTown2, ct);
						}
					}
				}
				return true;
			}
		}
		return false;
	}

	/// <summary>波次开关把 2833 关掉时只在“进入关闭状态”那一次打日志（文件改回 1 后再次关闭会重新打）。</summary>
	private int townSwitchLogged;

	/// <summary>
	/// 2833 棋盘唯一的激活判定：PVF 有棋盘 → activityEventIds 登记 → 波次开关 → 期窗口。
	///
	/// 波次开关那一层是 2026-10-27 补的：2833 与 388 是同一张棋盘（388 = live/event/chn/2026/
	/// 0910_wanderingbandtown 的 spec 脚本，2833 = 它的 town.ctp 棋盘），而
	/// <see cref="Active"/>() 早就在按 <see cref="Cn115WaveSwitches.Allows"/> 过滤 spec 脚本：
	/// 开关关掉 0910_wanderingbandtown 时 388 已经不进面板，棋盘却还能开 —— 语义不一致。
	/// 现在开关关 ⇒ 棋盘不激活（SendTown 不推、681 开板回失败码 8），日志
	/// `TOWN disabled by wave switch 0910_wanderingbandtown id=2833`。
	/// </summary>
	private PvfWanderingBandTown? ActiveTown()
	{
		PvfWanderingBandTown pvfWanderingBandTown = scripts()?.Town;
		if ((object)pvfWanderingBandTown == null || !active().Contains((ushort)pvfWanderingBandTown.Event))
		{
			return null;
		}
		if (!Cn115WaveSwitches.Allows(pvfWanderingBandTown.Event))
		{
			if (Interlocked.Exchange(ref townSwitchLogged, 1) == 0)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"TOWN disabled by wave switch {Cn115WaveSwitches.WaveOf(pvfWanderingBandTown.Event) ?? "?"} id={pvfWanderingBandTown.Event}");
			}
			return null;
		}
		Interlocked.Exchange(ref townSwitchLogged, 0);
		if (!Allows(pvfWanderingBandTown, Now, out ActivityPeriodVerdict verdict))
		{
			PeriodLog(verdict, pvfWanderingBandTown.Event, pvfWanderingBandTown.From, pvfWanderingBandTown.Until, null);
			return null;
		}
		return pvfWanderingBandTown;
	}

	private (ActivityEventRecord? Record, TownState State) LoadBoard(long account, PvfWanderingBandTown town)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, town.Event);
		TownState townState = ((activityEventRecord?.Edition == town.Edition) ? (JsonSerializer.Deserialize<TownState>(activityEventRecord.State, Json) ?? new TownState()) : new TownState());
		if (townState.Unlocked.Length != 4)
		{
			townState.Unlocked = new uint[4];
		}
		return (Record: activityEventRecord, State: townState);
	}

	private long Energy(long account, TownState state)
	{
		long val = 0L;
		PvfSpecEventScript pvfSpecEventScript = scripts()?.Find(388);
		return Math.Max(val, (((object)pvfSpecEventScript != null) ? Load(account, pvfSpecEventScript).State.Points : 0) + state.Granted - state.Spent);
	}

	public (ActivityClaimStatus Status, long Energy)? GrantTownEnergy(long account, long character, Guid request, int amount)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,account,character);
		bool flag = ((amount < 1 || amount > 100000) ? true : false);
		if (flag || request == Guid.Empty)
		{
			throw new ArgumentException("能量须为1至100000，且需要有效请求编号。");
		}
		PvfWanderingBandTown pvfWanderingBandTown = scripts()?.Town;
		if ((object)pvfWanderingBandTown == null)
		{
			return null;
		}
		var (activityEventRecord, townState) = LoadBoard(account, pvfWanderingBandTown);
		checked
		{
			townState.Granted += amount;
			string text = "gm:" + request.ToString("N");
			ActivityClaimStatus activityClaimStatus = store.Claim(account, character, pvfWanderingBandTown.Event, pvfWanderingBandTown.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(townState, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				Event = pvfWanderingBandTown.Event,
				Edition = pvfWanderingBandTown.Edition,
				key = text,
				amount = amount
			}))), null, Now);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pvfWanderingBandTown.Event} GM energy +{amount} account={account} {text} result={activityClaimStatus}");
			return (activityClaimStatus, Energy(account, LoadBoard(account, pvfWanderingBandTown).State));
		}
	}

	private Task SendBoardAsync(GameConnectionState connection, long account, PvfWanderingBandTown town, CancellationToken ct)
	{
		TownState item = LoadBoard(account, town).State;
		byte[] body = SpecEventCn115.Town((uint)Math.Min(Energy(account, item), 4294967295L), item.Village, item.Block, item.Unlocked, entered: false);
		return Send(connection, 0, 3007, body, "CN115 activity2833 board", ct);
	}

	private async Task<bool> BoardAsync(GameConnectionState connection, CharacterRecord character, PvfWanderingBandTown town, ActivityEventCn115.Command command, CancellationToken ct)
	{
		switch (command.Word(0))
		{
		case 1u:
			await SendBoardAsync(connection, character.AccountId, town, ct);
			await Send(connection, 1, 681, ActivityEventCn115.Success(681, (uint)town.Event, new uint[3] { 1u, 0u, 0u }), "CN115 activity2833 board open", ct);
			return true;
		default:
			return false;
		case 0u:
		{
			int village = (int)Math.Min(command.Word(1), 2147483647u);
			int block = (int)Math.Min(command.Word(2), 2147483647u);
			(ActivityEventRecord? Record, TownState State) tuple = LoadBoard(character.AccountId, town);
			ActivityEventRecord item = tuple.Record;
			TownState item2 = tuple.State;
			bool flag = item2.Unlocked.Select((uint count, int v) => count >= town.Villages[v].Length).All((bool done) => done);
			PvfWanderingBandTown.Block block2 = ((village >= 4) ? ((((village == 4) & flag) && block < town.Sub.Length) ? town.Sub[block] : null) : ((block == item2.Unlocked[village] && block < town.Villages[village].Length) ? town.Villages[village][block] : null));
			ActivityClaimStatus status = ActivityClaimStatus.Conflict;
			string text = "";
			if ((object)block2 != null && Energy(character.AccountId, item2) >= block2.Energy)
			{
				item2.Spent += block2.Energy;
				if (village < 4)
				{
					item2.Unlocked[village]++;
					text = $"block:{village}:{block}";
				}
				else
				{
					item2.SubUnlocks++;
					text = $"sub:{block}:{item2.SubUnlocks}";
				}
				TownState townState = item2;
				int village2 = village;
				int block3 = block;
				item2.Village = village2;
				townState.Block = block3;
				ActivityRewardMail activityRewardMail = Mail(character.AccountId, town.Event, town.Edition, text, town.MailTitle, new global::_003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(block2.Reward));
				status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, town.Event, town.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
				{
					Event = town.Event,
					Edition = town.Edition,
					key = text,
					target = block2
				}))), activityRewardMail, Now));
			}
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2833 unlock village={village} block={block} {text} result={status}", connection.ConnectionId);
			await SendBoardAsync(connection, character.AccountId, town, ct);
			byte[] array;
			if ((uint)status > 1u)
			{
				array = ActivityEventCn115.Failure(681, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), (uint)town.Event);
			}
			else
			{
				int eventId = town.Event;
				InlineArray3<uint> buffer = default(InlineArray3<uint>);
				buffer[0] = 0u;
				buffer[1] = (uint)village;
				buffer[2] = (uint)block;
				array = ActivityEventCn115.Success(681, (uint)eventId, buffer);
			}
			byte[] body = array;
			await Send(connection, 1, 681, body, $"CN115 activity2833 reply {status}", ct);
			return true;
		}
		}
	}

	private (ActivityEventRecord? Record, State State) Load(long account, PvfSpecEventScript script)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, script.Event);
		return (Record: activityEventRecord, State: (activityEventRecord?.Edition == script.Edition) ? (JsonSerializer.Deserialize<State>(activityEventRecord.State, Json) ?? new State()) : new State());
	}

	private bool Update(CharacterRecord character, PvfSpecEventScript script, Func<State, long, bool> change)
	{
		if (character.Level < script.LevelLimit)
		{
			return false;
		}
		for (int i = 0; i < 3; i++)
		{
			(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, script);
			ActivityEventRecord item = tuple.Record;
			State item2 = tuple.State;
			long now = Now;
			if (!change(item2, now))
			{
				return false;
			}
			if (store.Save(character.AccountId, script.Event, script.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), now))
			{
				return true;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{script.Event} progress for account {character.AccountId} lost three concurrent updates");
		return false;
	}

	private bool Login(PvfSpecEventScript script, State state, CharacterRecord character, long now)
	{
		string text = Key(Day(now));
		bool flag = false;
		if (state.Login != text && script.Specs.Any((PvfSpec s) => !s.Character && s.Mission == "daily login"))
		{
			state.Login = text;
			flag |= Advance(script, state, character, "daily login", Array.Empty<int>(), now, false);
		}
		if (state.CharacterLogin.GetValueOrDefault(character.Id) != text && script.Specs.Any((PvfSpec s) => s.Character && s.Mission == "daily login"))
		{
			state.CharacterLogin[character.Id] = text;
			flag |= Advance(script, state, character, "daily login", Array.Empty<int>(), now, true);
		}
		return flag;
	}

	private bool Advance(PvfSpecEventScript script, State state, CharacterRecord character, string mission, int[] values, long now)
	{
		return Advance(script, state, character, mission, values, now, null);
	}

	private bool Advance(PvfSpecEventScript script, State state, CharacterRecord character, string mission, int[] values, long now, bool? characterSpecs)
	{
		bool flag = false;
		List<bool> list = new List<bool>();
		PvfSpec[] specs = script.Specs;
		foreach (PvfSpec spec in specs)
		{
			if (spec.Mission != mission)
			{
				continue;
			}
			if (characterSpecs.HasValue)
			{
				bool valueOrDefault = characterSpecs == true;
				if (spec.Character != valueOrDefault)
				{
					continue;
				}
			}
			if (spec.DailyLimit > 0 || !InWindow(spec, now) || (spec.Conditions.Length != 0 && !spec.Conditions.Any((int[] c) => ((ReadOnlySpan<int>)c.AsSpan()).SequenceEqual((ReadOnlySpan<int>)values))))
			{
				continue;
			}
			Dictionary<int, Progress> dictionary = Scope(state, spec, character);
			if (spec.ExclusiveWith >= 0)
			{
				PvfSpec pvfSpec = script.Specs.FirstOrDefault((PvfSpec s) => s.Id == spec.ExclusiveWith);
				if ((object)pvfSpec != null)
				{
					Progress progress = Current(script, pvfSpec, Scope(state, pvfSpec, character), now, 0);
					if (progress.Count >= pvfSpec.Goal || progress.Claimed > 0)
					{
						continue;
					}
				}
			}
			Progress progress2 = Current(script, spec, dictionary, now, 0);
			if (progress2.Count < spec.Goal && progress2.Claimed < spec.Loops)
			{
				dictionary[spec.Id] = progress2 with
				{
					Count = progress2.Count + 1
				};
				flag = true;
				if (progress2.Count + 1 == spec.Goal && spec.Reset == PvfSpecReset.Weekly)
				{
					list.Add(spec.Character);
				}
			}
		}
		foreach (bool item in list)
		{
			flag |= Advance(script, state, character, "clear weekly mission", Array.Empty<int>(), now, item);
		}
		return flag;
	}

	private static Dictionary<int, Progress> Scope(State state, PvfSpec spec, CharacterRecord character)
	{
		if (!spec.Character)
		{
			return state.Account;
		}
		if (!state.Characters.TryGetValue(character.Id, out Dictionary<int, Progress> value))
		{
			value = (state.Characters[character.Id] = new Dictionary<int, Progress>());
		}
		return value;
	}

	private Progress Current(PvfSpecEventScript script, PvfSpec spec, Dictionary<int, Progress> scope, long now, int depth)
	{
		string text = spec.Reset switch
		{
			PvfSpecReset.Daily => "d" + Key(Day(now)), 
			PvfSpecReset.Weekly => "w" + Key(WeekStart(Day(now), spec.WeeklyDay)), 
			_ => "", 
		};
		Progress progress = ((scope.TryGetValue(spec.Id, out Progress value) && value.Period == text) ? value : new Progress(text, 0, 0));
		if (spec.Mission == "complete spec" && depth < 4 && progress.Claimed < spec.Loops)
		{
			int val = spec.Conditions.SelectMany((int[] c) => c).Distinct().Count(delegate(int id)
			{
				if (id != spec.Id)
				{
					PvfSpec pvfSpec = script.Specs.FirstOrDefault((PvfSpec s) => s.Id == id);
					if ((object)pvfSpec != null && pvfSpec.Character == spec.Character)
					{
						Progress progress2 = Current(script, pvfSpec, scope, now, depth + 1);
						if (progress2.Count < pvfSpec.Goal)
						{
							return progress2.Claimed > 0;
						}
						return true;
					}
				}
				return false;
			});
			progress = progress with
			{
				Count = Math.Min(val, spec.Goal)
			};
		}
		return progress;
	}

	private static DateOnly WeekStart(DateOnly day, int weekday)
	{
		return day.AddDays(-((int)(day.DayOfWeek - weekday + 7) % 7));
	}

	private bool InWindow(PvfSpec spec, long now)
	{
		DateTime dateTime = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(offset).DateTime;
		DateTime? dateTime2 = spec.From;
		if (dateTime2.HasValue)
		{
			DateTime valueOrDefault = dateTime2.GetValueOrDefault();
			if (!(dateTime >= valueOrDefault))
			{
				return false;
			}
		}
		dateTime2 = spec.Until;
		if (dateTime2.HasValue)
		{
			DateTime valueOrDefault2 = dateTime2.GetValueOrDefault();
			return dateTime < valueOrDefault2;
		}
		return true;
	}

	private ActivityRewardMail? Mail(long account, int eventId, string edition, string key, string title, IReadOnlyList<ActivityRewardItem> items)
	{
		List<MailAttachment> list = new List<MailAttachment>();
		foreach (ActivityRewardItem item in items)
		{
			IReadOnlyList<MailAttachment> readOnlyList = plan(item.Item, item.Count);
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				return null;
			}
			list.AddRange(readOnlyList);
		}
		return new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"spec|{account}|{eventId}|{edition}|{key}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(title, eventId), list, checked(Now + 2592000));
	}

	private static string Fingerprint(PvfSpecEventScript script, string key, PvfSpec spec)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { script.Event, script.Edition, key, spec.Items, spec.RewardEvent, spec.RewardPoints })));
	}

	private static Task Send(GameConnectionState connection, byte category, ushort opcode, byte[] body, string description, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true)), description, ct);
	}
}
