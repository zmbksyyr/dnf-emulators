using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;





































public sealed class Cn115SeasonActivities
{
	private sealed class AttendanceState
	{
		public string Day { get; set; } = "";

		public int Days { get; set; }

		public int DailyMask { get; set; }

		public int AccumMask { get; set; }
	}

	private sealed class TimeState
	{
		public string Day { get; set; } = "";

		public int Seconds { get; set; }
	}

	private sealed class WeeklyState
	{
		public string Week { get; set; } = "";

		public string LoginDay { get; set; } = "";

		public int Days { get; set; }

		public Dictionary<string, int> WeekDays { get; set; } = new Dictionary<string, int>();

		public Dictionary<string, long> WeekSeconds { get; set; } = new Dictionary<string, long>();

		public Dictionary<string, List<long[]>> WeekOnlineIntervals { get; set; } = new Dictionary<string, List<long[]>>();

		public HashSet<string> Claimed { get; set; } = new HashSet<string>();

		public int Makeup { get; set; }
	}

	private sealed class CapsuleState
	{
		public int Draws { get; set; }

		public HashSet<uint> Owned { get; set; } = new HashSet<uint>();

		public HashSet<string> Claimed { get; set; } = new HashSet<string>();
	}

	private sealed class MatchState
	{
		public string Day { get; set; } = "";

		public int Plays { get; set; }
	}

	private const int MailLifetimeSeconds = 2592000;

	private const long WeeklyAttendanceSeconds = 3600L;

	private const long RecommendedDungeonClearSeconds = 60L;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	private PvfSeasonActivityScripts? cached;

	private readonly object scriptGate = new object();

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>测试/审计用脚本注入点；host 不设置（生产走 PvfGameContent.Current）。</summary>
	public PvfSeasonActivityScripts? ScriptOverride { get; init; }

	/// <summary>2208 沿用通行证推荐地下城判定，见 Cn115PassEvents.RecordDungeonAsync。</summary>
	public int RecommendedMinimumLevel { get; init; } = 115;

	/// <summary>2637：是否把 words[0] 当作「连对数」索引 [reward] 行（1..N）。</summary>
	public bool CardMatchTierFromWords { get; init; } = true;

	/// <summary>680/681 收到请求时是否直接结算（幂等，不会重复发奖）。</summary>
	public bool ClaimOnRequest { get; init; } = true;

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

	public Cn115SeasonActivities(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<IReadOnlyCollection<ushort>> active, TimeSpan utcOffset, int resetHour, IProtocolLog log)
	{
		if (utcOffset < TimeSpan.FromMinutes(-840) || utcOffset > TimeSpan.FromMinutes(840) || resetHour < 0 || resetHour > 23)
		{
			throw new InvalidDataException("Invalid game day policy");
		}
		this.store = store;
		this.plan = plan;
		this.active = active;
		this.log = log;
		offset = utcOffset;
		reset = TimeSpan.FromHours(resetHour);
	}

	// ───────────────────────── 脚本装载 ─────────────────────────

	public PvfSeasonActivityScripts Scripts()
	{
		PvfSeasonActivityScripts? injected = ScriptOverride;
		if (injected != null)
		{
			return injected;
		}
		PvfSeasonActivityScripts? loaded = Volatile.Read(in cached);
		if (loaded != null)
		{
			return loaded;
		}
		lock (scriptGate)
		{
			if (cached != null)
			{
				return cached;
			}
			cached = Load();
			return cached;
		}
	}

	private PvfSeasonActivityScripts Load()
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", "season 365/367/2719/2208/2567/2637: PVF content unavailable, scripts disabled");
			return PvfSeasonActivityScripts.Empty;
		}
		PvfStringTable strings = new PvfStringTable(content.Documents);
		Func<string, string?> key = Key(strings);
		PvfDau2719Script? dau = ReadCompiled(content, PvfSeasonActivityParser.Dau2719Path, "2719");
		if (dau != null)
		{
			// CTP 里存的是文案键（`SnowMage_Invitation_Daily_Title` 等），这里过一遍字符串表换成正文。
			dau = dau with
			{
				MailTitleKey = key(dau.MailTitleKey) ?? dau.MailTitleKey,
				MailMessageKey = key(dau.MailMessageKey) ?? dau.MailMessageKey,
				AccumulatedTitleKey = key(dau.AccumulatedTitleKey) ?? dau.AccumulatedTitleKey,
				AccumulatedMessageKey = key(dau.AccumulatedMessageKey) ?? dau.AccumulatedMessageKey
			};
		}
		return new PvfSeasonActivityScripts(
			Read(content, strings, PvfSeasonActivityParser.National365Path, "365", (IReadOnlyList<PvfToken> t, string p) => PvfSeasonActivityParser.National365(t, p, key)),
			Read(content, strings, PvfSeasonActivityParser.Time367Path, "367", (IReadOnlyList<PvfToken> t, string p) => PvfSeasonActivityParser.Time367(t, p)),
			dau,
			Read(content, strings, PvfSeasonActivityParser.Weekly2208Path, "2208", (IReadOnlyList<PvfToken> t, string p) => PvfSeasonActivityParser.Weekly2208(t, p, key)),
			Read(content, strings, PvfSeasonActivityParser.Capsule2567Path, "2567", (IReadOnlyList<PvfToken> t, string p) => PvfSeasonActivityParser.Capsule2567(t, p, key)),
			Read(content, strings, PvfSeasonActivityParser.Match2637Path, "2637", (IReadOnlyList<PvfToken> t, string p) => PvfSeasonActivityParser.Match2637(t, p, key)));
	}

	private static Func<string, string?> Key(PvfStringTable strings)
	{
		return (string key) => strings.Find(4, key) ?? strings.Find(23, key) ?? strings.Find(20, key);
	}

	private T? Read<T>(PvfGameContent content, PvfStringTable strings, string path, string id, Func<IReadOnlyList<PvfToken>, string, T> parse) where T : class
	{
		try
		{
			if (!content.Source.Contains(path))
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season {id} script absent from PVF: {path}");
				return null;
			}
			T value = parse(content.Source.Read(path), path);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season {id} script loaded from {path}");
			return value;
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is PvfFormatException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season {id} script rejected ({path}): {ex.GetType().Name}: {ex.Message}");
			return null;
		}
	}

	private PvfDau2719Script? ReadCompiled(PvfGameContent content, string path, string id)
	{
		try
		{
			if (!content.Source.Contains(path))
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season {id} compiled table absent from PVF: {path}");
				return null;
			}
			PvfCompiledTable table = content.Source.ReadCompiledTable(path);
			PvfDau2719Script value = PvfSeasonActivityParser.Dau2719(table, path);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season {id} compiled table loaded from {path}: records={table.Records.Length} max={value.Max} slots={value.Slots.Length} accum={value.Accumulated.Length}");
			return value;
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is PvfFormatException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season {id} compiled table rejected ({path}): {ex.GetType().Name}: {ex.Message}");
			return null;
		}
	}

	// ───────────────────────── 基础口径 ─────────────────────────

	/// <summary>
	/// 本服策略：活动期只用于展示，不作为「能不能玩」的门槛。
	/// 默认放行（过期照常可用）；需要严格按官方时间时设 DFO_ACTIVITY_PERIOD_STRICT=1。
	/// </summary>
	// The activity registry already projects historical periods. A disabled
	// GM entry must not silently progress or mail a reward in the background.
	private bool IsActive(int id) => id is > 0 and <= ushort.MaxValue && active().Contains((ushort)id);

	internal DateOnly Day(long unix)
	{
		return DateOnly.FromDateTime((DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset) - reset).DateTime);
	}

	private static string Key(DateOnly day)
	{
		return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	/// <summary>周起始：与 387 / 2791 一致（周四），见 Cn115ActivityEvents.WeekStart 与 PVF 文案「每周四重置1次」。</summary>
	internal static DateOnly WeekStart(DateOnly day)
	{
		return day.AddDays(-((int)(day.DayOfWeek - 4 + 7) % 7));
	}

	public bool Owns(uint eventId)
	{
		return Scripts().Owns(eventId);
	}

	// ───────────────────────── 进度推进 ─────────────────────────

	/// <summary>登录推进：仅 365/2719 的 PVF 签到天数；2208 只由在线时长与已应用的推荐地下城结算推进。</summary>
	public Task AddLoginAsync(CharacterRecord character, CancellationToken ct)
	{
		long now = Now;
		PvfSeasonActivityScripts scripts = Scripts();
		PvfNational365Script? national = scripts.National365;
		if (national != null && IsActive(PvfSeasonActivityScripts.National365Event) && character.Level >= national.LevelLimit)
		{
			Update(character.AccountId, PvfSeasonActivityScripts.National365Event, national.Edition, delegate(AttendanceState state)
			{
				return Advance(state, Day(now), Math.Max(1, national.Days));
			});
		}
		PvfDau2719Script? dau = scripts.Dau2719;
		if (dau != null && IsActive(PvfSeasonActivityScripts.Dau2719Event))
		{
			Update(character.AccountId, PvfSeasonActivityScripts.Dau2719Event, dau.Edition, delegate(AttendanceState state)
			{
				return Advance(state, Day(now), Math.Max(1, dau.Slots.Length));
			});
		}
		return Task.CompletedTask;
	}

	/// <summary>累计签到天数推进（同一游戏日只算一次）。</summary>
	private static bool Advance(AttendanceState state, DateOnly today, int cap)
	{
		string day = Key(today);
		if (state.Day == day || state.Days >= cap)
		{
			if (state.Day != day)
			{
				state.Day = day;
				return true;
			}
			return false;
		}
		state.Day = day;
		state.Days++;
		return true;
	}

	private static void Roll(WeeklyState state, string week)
	{
		if (state.Week != week)
		{
			state.Week = week;
			state.Days = state.WeekDays.TryGetValue(week, out int days) ? days : 0;
		}
	}

	/// <summary>在线秒数推进：367 的「每日在线 N 秒」（N 逐字取自 [daily reward time]）。</summary>
	public void AddOnline(long account, long from, long to)
	{
		if (to <= from)
		{
			return;
		}
		AddWeeklyOnlineSeconds(account, from, to);
		PvfTime367Script? script = Scripts().Time367;
		if (script == null || !IsActive(PvfSeasonActivityScripts.Time367Event))
		{
			return;
		}
		for (int attempt = 0; attempt < 3; attempt++)
		{
			ActivityEventRecord? stored = store.Find(account, PvfSeasonActivityScripts.Time367Event);
			TimeState state = stored?.Edition == script.Edition ? (JsonSerializer.Deserialize<TimeState>(stored.State, Json) ?? new TimeState()) : new TimeState();
			long cursor = from;
			bool changed = false;
			while (cursor < to)
			{
				DateOnly day = Day(cursor);
				long boundary = NextReset(cursor);
				long end = Math.Min(to, boundary);
				string key = Key(day);
				if (state.Day != key)
				{
					if (state.Day.Length != 0)
					{
						changed = true;
					}
					state.Day = key;
					state.Seconds = 0;
				}
				int next = (int)Math.Min(script.DailySeconds, (long)state.Seconds + (end - cursor));
				if (next != state.Seconds)
				{
					state.Seconds = next;
					changed = true;
				}
				cursor = boundary;
			}
			if (!changed)
			{
				return;
			}
			if (store.Save(account, PvfSeasonActivityScripts.Time367Event, script.Edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now))
			{
				return;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event367 online time for account {account} lost three concurrent updates");
	}

	private long NextReset(long unix)
	{
		return new DateTimeOffset(Day(unix).AddDays(1).ToDateTime(TimeOnly.MinValue) + reset, offset).ToUnixTimeSeconds();
	}

	private void AddWeeklyOnlineSeconds(long account, long from, long to)
	{
		PvfWeekly2208Script? script = Scripts().Weekly2208;
		if (script == null || !IsActive(PvfSeasonActivityScripts.Weekly2208Event))
		{
			return;
		}
		long cursor = from;
		while (cursor < to)
		{
			string week = Key(WeekStart(Day(cursor)));
			DateOnly nextWeek = DateOnly.ParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(7);
			long boundary = new DateTimeOffset(nextWeek.ToDateTime(TimeOnly.MinValue) + reset, offset).ToUnixTimeSeconds();
			long end = Math.Min(to, boundary);
			if (end <= cursor)
			{
				return;
			}
			string recordKey = "online:" + week + ":" + cursor.ToString(CultureInfo.InvariantCulture) + ":" + end.ToString(CultureInfo.InvariantCulture);
			string fingerprint = "online:" + week + ":" + cursor.ToString(CultureInfo.InvariantCulture) + ":" + end.ToString(CultureInfo.InvariantCulture);
			RecordWeeklyOnlineInterval(account, script, week, cursor, end, recordKey, fingerprint);
			cursor = end;
		}
	}

	private bool RecordWeeklyOnlineInterval(long account, PvfWeekly2208Script script, string week, long from, long to, string recordKey, string fingerprint)
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			ActivityEventRecord? stored = store.Find(account, PvfSeasonActivityScripts.Weekly2208Event);
			WeeklyState state = stored?.Edition == script.Edition ? (JsonSerializer.Deserialize<WeeklyState>(stored.State, Json) ?? new WeeklyState()) : new WeeklyState();
			state.WeekSeconds ??= new Dictionary<string, long>();
			state.WeekOnlineIntervals ??= new Dictionary<string, List<long[]>>();
			state.WeekSeconds.TryGetValue(week, out long seconds);
			if (seconds >= WeeklyAttendanceSeconds)
			{
				return true;
			}
			if (!state.WeekOnlineIntervals.TryGetValue(week, out List<long[]>? ranges))
			{
				ranges = new List<long[]>();
				state.WeekOnlineIntervals[week] = ranges;
			}
			long added = AddUncoveredSeconds(ranges, from, to);
			if (added <= 0)
			{
				return true;
			}
			state.WeekSeconds[week] = Math.Min(WeeklyAttendanceSeconds, seconds + added);
			ActivityClaimStatus status = store.RecordProgress(account, PvfSeasonActivityScripts.Weekly2208Event, script.Edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), recordKey, fingerprint, Now);
			if (status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
			{
				return true;
			}
			if (status != ActivityClaimStatus.Stale)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2208 online receipt {recordKey} rejected: {status}");
				return false;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2208 online interval for account {account} lost three concurrent updates");
		return false;
	}

	private static long AddUncoveredSeconds(List<long[]> ranges, long from, long to)
	{
		long added = to - from;
		foreach (long[] range in ranges)
		{
			long overlap = Math.Max(0L, Math.Min(to, range[1]) - Math.Max(from, range[0]));
			added -= overlap;
		}
		if (added > 0)
		{
			ranges.Add(new[] { from, to });
			ranges.Sort((left, right) => left[0].CompareTo(right[0]));
			for (int i = ranges.Count - 1; i > 0; i--)
			{
				if (ranges[i - 1][1] >= ranges[i][0])
				{
				ranges[i - 1][1] = Math.Max(ranges[i - 1][1], ranges[i][1]);
				ranges.RemoveAt(i);
				}
			}
		}
		return added;
	}

	/// <summary>为一次已应用的推荐地下城结算追加 60 秒；runId 是跨重放的原子收据键。</summary>
	public bool AddDungeonClear(long account, string runId, QuestAdventureProfile profile)
	{
		if (!Guid.TryParseExact(runId, "N", out _) || !profile.Ordinary || profile.MinimumLevel < RecommendedMinimumLevel)
		{
			return false;
		}
		PvfWeekly2208Script? script = Scripts().Weekly2208;
		if (script == null || !IsActive(PvfSeasonActivityScripts.Weekly2208Event))
		{
			return false;
		}
		string week = Key(WeekStart(Day(Now)));
		return RecordWeeklySeconds(account, script, week, RecommendedDungeonClearSeconds, "clear:" + runId, "clear:dungeon:" + profile.Id.ToString(CultureInfo.InvariantCulture));
	}

	private bool RecordWeeklySeconds(long account, PvfWeekly2208Script script, string week, long seconds, string recordKey, string fingerprint)
	{
		if (seconds <= 0)
		{
			return false;
		}
		for (int attempt = 0; attempt < 3; attempt++)
		{
			ActivityEventRecord? stored = store.Find(account, PvfSeasonActivityScripts.Weekly2208Event);
			WeeklyState state = stored?.Edition == script.Edition ? (JsonSerializer.Deserialize<WeeklyState>(stored.State, Json) ?? new WeeklyState()) : new WeeklyState();
			state.WeekSeconds ??= new Dictionary<string, long>();
			state.WeekSeconds.TryGetValue(week, out long current);
			if (current >= WeeklyAttendanceSeconds)
			{
				return true;
			}
			long next = current >= WeeklyAttendanceSeconds ? WeeklyAttendanceSeconds : current + Math.Min(seconds, WeeklyAttendanceSeconds - current);
			state.WeekSeconds[week] = next;
			ActivityClaimStatus status = store.RecordProgress(account, PvfSeasonActivityScripts.Weekly2208Event, script.Edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), recordKey, fingerprint, Now);
			if (status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
			{
				return true;
			}
			if (status != ActivityClaimStatus.Stale)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2208 progress receipt {recordKey} rejected: {status}");
				return false;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2208 progress for account {account} lost three concurrent updates");
		return false;
	}

	private (ActivityEventRecord? Record, T State) Load<T>(long account, int eventId, string edition) where T : new()
	{
		ActivityEventRecord? stored = store.Find(account, eventId);
		T state = stored?.Edition == edition ? (JsonSerializer.Deserialize<T>(stored.State, Json) ?? new T()) : new T();
		return (stored, state);
	}

	private bool Update<T>(long account, int eventId, string edition, Func<T, bool> change) where T : new()
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? stored, T state) = Load<T>(account, eventId, edition);
			if (!change(state))
			{
				return false;
			}
			if (store.Save(account, eventId, edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now))
			{
				return true;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season{eventId} progress for account {account} lost three concurrent updates");
		return false;
	}

	// ───────────────────────── 请求处理 ─────────────────────────

	public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		// 只接已注册的 680/681 —— 不注册新 opcode（见类头协议证据）。
		if (opcode != ActivityEventCn115.RewardCommand && opcode != ActivityEventCn115.RequestCommand)
		{
			return false;
		}
		if (!Owns(command.Event))
		{
			return false;
		}
		int eventId = (int)command.Event;
		if (!IsActive(eventId))
		{
			return false;
		}
		// 取证：无论后面成功与否，先把客户端真实发的东西落盘。
		log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"season event={eventId} opcode={opcode} words={string.Join(',', command.Words)} character={character.Id} level={character.Level}", connection.ConnectionId);
		try
		{
			ClaimOutcome outcome;
			if (!ClaimOnRequest)
			{
				outcome = ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "claim-on-request disabled");
			}
			else
			{
				outcome = await ClaimAsync(connection, character, eventId, command, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			await ReplyAsync(connection, opcode, command.Event, outcome, ct).ConfigureAwait(continueOnCapturedContext: false);
			// [SERVER_POLICY][P0A-ACT2719] The current client consumes a separate
			// (0,2713) attendance notification after the generic 680/681 result.
			// Emit the evidence-backed 12-byte projection so the claim is visible
			// without requiring a UI click; the durable state remains in the
			// account_activity_event row updated by ClaimAttendance.
			if (eventId == PvfSeasonActivityScripts.Dau2719Event && Scripts().Dau2719 is not null)
			{
				await SendDau2719NotificationAsync(connection, character, command.Word(0), outcome, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// 领取路径绝不能让异常上浮：上浮会被 handler 归类成未处理异常并掐断连接。
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season event={eventId} C{opcode} failed with {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			await ReplyAsync(connection, opcode, command.Event, ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "exception"), ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
	}

	/// <summary>领取结果：结构化，永不 throw（拒绝原因写在 Detail 里）。</summary>
	public sealed record ClaimOutcome(ActivityClaimStatus Status, int Granted, string Detail)
	{
		public static ClaimOutcome Failed(ActivityClaimStatus status, string detail)
		{
			return new ClaimOutcome(status, 0, detail);
		}
	}

	private Task<ClaimOutcome> ClaimAsync(GameConnectionState connection, CharacterRecord character, int eventId, ActivityEventCn115.Command command, CancellationToken ct)
	{
		long now = Now;
		PvfSeasonActivityScripts scripts = Scripts();
		switch (eventId)
		{
			case PvfSeasonActivityScripts.National365Event:
				if (scripts.National365 == null)
				{
					return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script"));
				}
				return Task.FromResult(ClaimAttendance(connection.ConnectionId, character, 365, scripts.National365.Edition, scripts.National365.LevelLimit, scripts.National365.Daily.Length, scripts.National365.Accumulated, scripts.National365.MailTitleKey, scripts.National365.Daily, command, now));
			case PvfSeasonActivityScripts.Dau2719Event:
				if (scripts.Dau2719 == null)
				{
					return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script"));
				}
				return Task.FromResult(ClaimAttendance(connection.ConnectionId, character, 2719, scripts.Dau2719.Edition, 1, scripts.Dau2719.Slots.Length, scripts.Dau2719.Accumulated, scripts.Dau2719.MailTitleKey, scripts.Dau2719.Slots, command, now));
			case PvfSeasonActivityScripts.Time367Event:
				if (scripts.Time367 == null)
				{
					return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script"));
				}
				return Task.FromResult(ClaimTime(connection.ConnectionId, character, scripts.Time367, now));
			case PvfSeasonActivityScripts.Weekly2208Event:
				if (scripts.Weekly2208 == null)
				{
					return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script"));
				}
				return Task.FromResult(ClaimWeekly(connection.ConnectionId, character, scripts.Weekly2208, command, now));
			case PvfSeasonActivityScripts.Capsule2567Event:
				// Dispatch requires the selected-character guard supplied by Cn115ActivityEvents.
				return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "requires guarded capsule dispatch"));
			case PvfSeasonActivityScripts.Match2637Event:
				if (scripts.Match2637 == null)
				{
					return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script"));
				}
				return Task.FromResult(ClaimMatch(connection.ConnectionId, character, scripts.Match2637, command, now));
			default:
				return Task.FromResult(ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "unknown event"));
		}
	}

	// ───────────────────────── 365 / 2719：累计签到 + 累计档 ─────────────────────────

	/// <summary>
	/// 签到族统一结算。寻址约定（与 331/387 同族，属结构性推断，见类头）：
	///   words[0] &lt; 100    → 第 words[0] 个每日槽（0-based，必须 &lt; 已签到天数）
	///   words[0] ≥ 100    → 累计档：(words[0]-100) 命中 [accumulated reward] 的阈值；
	///                        若没有阈值相同的档，则按 0-based 索引取第 (words[0]-100) 档
	/// </summary>
	private ClaimOutcome ClaimAttendance(long? connectionId, CharacterRecord character, int eventId, string edition, int levelLimit, int slotCount, PvfSeasonAccumulated[] accumulated, string title, PvfSeasonReward[] slots, ActivityEventCn115.Command command, long now)
	{
		if (character.Level < levelLimit)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} claim refused: level {character.Level} < {levelLimit}", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "level limit");
		}
		(ActivityEventRecord? stored, AttendanceState state) = Load<AttendanceState>(character.AccountId, eventId, edition);
		uint target = command.Word(0);
		if (target < 100)
		{
			int day = (int)target;
			if (day >= state.Days || day >= slotCount)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} claim day={day} refused: signed={state.Days} slots={slotCount}", connectionId);
				return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "not signed that day");
			}
			int bit = 1 << day;
			if ((state.DailyMask & bit) != 0)
			{
				return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "day already claimed");
			}
			PvfSeasonReward reward = slots[day];
			string key = "day:" + day.ToString(CultureInfo.InvariantCulture);
			AttendanceState next = new AttendanceState { Day = state.Day, Days = state.Days, DailyMask = state.DailyMask | bit, AccumMask = state.AccumMask };
			return Grant(character, eventId, edition, stored, next, key, title, new PvfSeasonReward[1] { reward }, connectionId, now);
		}
		int wanted = (int)(target - 100);
		PvfSeasonAccumulated? match = null;
		foreach (PvfSeasonAccumulated row in accumulated)
		{
			if (row.Threshold == wanted)
			{
				match = row;
				break;
			}
		}
		string reason = "threshold";
		if (match == null && wanted >= 0 && wanted < accumulated.Length)
		{
			match = accumulated[wanted];
			reason = "index";
		}
		if (match == null)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} accumulated target={wanted} refused: no such threshold/index", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no such accumulated reward");
		}
		if (state.Days < match.Threshold)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} accumulated threshold={match.Threshold} refused: signed={state.Days}", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "not enough days");
		}
		int index = Array.IndexOf(accumulated, match);
		int accumBit = 1 << index;
		if ((state.AccumMask & accumBit) != 0)
		{
			return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "accumulated already claimed");
		}
		string accumKey = "accum:" + match.Threshold.ToString(CultureInfo.InvariantCulture);
		AttendanceState accumNext = new AttendanceState { Day = state.Day, Days = state.Days, DailyMask = state.DailyMask, AccumMask = state.AccumMask | accumBit };
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} accumulated target={wanted} matched by {reason} threshold={match.Threshold} signed={state.Days}", connectionId);
		return Grant(character, eventId, edition, stored, accumNext, accumKey, string.IsNullOrEmpty(match.TitleKey) ? title : match.TitleKey, new PvfSeasonReward[1] { match.Reward }, connectionId, now);
	}

	// ───────────────────────── 367：每日在线时长 ─────────────────────────

	private ClaimOutcome ClaimTime(long? connectionId, CharacterRecord character, PvfTime367Script script, long now)
	{
		if (character.Level < script.LevelLimit)
		{
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "level limit");
		}
		DateOnly today = Day(now);
		if (script.WindowsClosed(today))
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event367 claim refused: PVF window closed at {Key(script.Rows[script.Rows.Length - 1].End)} (today {Key(today)})", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "activity window closed");
		}
		PvfTime367Row? row = script.Today(today);
		if (row == null)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event367 claim refused: no [daily reward] row for {Key(today)} (window {Key(script.Rows[0].Start)}..{Key(script.Rows[script.Rows.Length - 1].End)})", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no reward row for today");
		}
		(ActivityEventRecord? stored, TimeState state) = Load<TimeState>(character.AccountId, PvfSeasonActivityScripts.Time367Event, script.Edition);
		if (state.Day != Key(today))
		{
			state = new TimeState { Day = Key(today), Seconds = 0 };
		}
		if (state.Seconds < script.DailySeconds)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event367 claim refused: online {state.Seconds}s < {script.DailySeconds}s required today", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "not enough online time");
		}
		string key = "row:" + Key(row.Start);
		return Grant(character, PvfSeasonActivityScripts.Time367Event, script.Edition, stored, state, key, row.TitleKey, row.Items, connectionId, now);
	}

	// ───────────────────────── 2208：周常签到 ─────────────────────────

	/// <summary>
	/// 寻址：words[0] ∈ [1,Weeks] → 第 N 周签到奖励（本周累计在线秒数与推荐地下城通关分钟合计至少 3600）；
	///       words[0] ≥ 100 → 累计达标周数档（N = words[0]-100，命中 [total attendance week] 的阈值）。
	/// </summary>
	private ClaimOutcome ClaimWeekly(long? connectionId, CharacterRecord character, PvfWeekly2208Script script, ActivityEventCn115.Command command, long now)
	{
		string week = Key(WeekStart(Day(now)));
		(ActivityEventRecord? stored, WeeklyState state) = Load<WeeklyState>(character.AccountId, PvfSeasonActivityScripts.Weekly2208Event, script.Edition);
		state.WeekSeconds ??= new Dictionary<string, long>();
		Roll(state, week);
		uint target = command.Word(0);
		if (target >= 100)
		{
			int wanted = (int)(target - 100);
			PvfSeasonAccumulated? match = null;
			foreach (PvfSeasonAccumulated row in script.TotalWeeks)
			{
				if (row.Threshold == wanted)
				{
					match = row;
					break;
				}
			}
			if (match == null && wanted >= 0 && wanted < script.TotalWeeks.Length)
			{
				match = script.TotalWeeks[wanted];
			}
			if (match == null)
			{
				return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no such total-weeks reward");
			}
			int satisfied = 0;
			foreach (KeyValuePair<string, long> pair in state.WeekSeconds)
			{
				if (pair.Value >= WeeklyAttendanceSeconds)
				{
					satisfied++;
				}
			}
			if (satisfied < match.Threshold)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2208 total threshold={match.Threshold} refused: satisfied weeks={satisfied}", connectionId);
				return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "not enough weeks");
			}
			string totalKey = "total:" + match.Threshold.ToString(CultureInfo.InvariantCulture);
			if (state.Claimed.Contains(totalKey))
			{
				return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "total already claimed");
			}
			state.Claimed.Add(totalKey);
			return Grant(character, PvfSeasonActivityScripts.Weekly2208Event, script.Edition, stored, state, totalKey, script.MailTitleKey, new PvfSeasonReward[1] { match.Reward }, connectionId, now);
		}
		int index = (int)target;
		if (index < 1 || index > script.Weekly.Length)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2208 claim week={index} refused: script has {script.Weekly.Length} weeks", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no such week");
		}
		string weekKey = "week:" + index.ToString(CultureInfo.InvariantCulture);
		if (state.Claimed.Contains(weekKey))
		{
			return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "week already claimed");
		}
		state.WeekSeconds.TryGetValue(week, out long seconds);
		bool makeup = seconds < WeeklyAttendanceSeconds && command.Word(1) == 1;
		if (seconds < WeeklyAttendanceSeconds && !makeup)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2208 claim week={index} refused: progress {seconds}/{WeeklyAttendanceSeconds} seconds", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "weekly attendance not met");
		}
		if (makeup && state.Makeup >= script.BonusAttendance)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2208 makeup refused: account limit {state.Makeup}/{script.BonusAttendance} used", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no makeup attendance remaining");
		}
		if (makeup)
		{
			state.Makeup++;
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2208 makeup claim week={index}: {state.Makeup}/{script.BonusAttendance} used", connectionId);
		}
		state.Claimed.Add(weekKey);
		return Grant(character, PvfSeasonActivityScripts.Weekly2208Event, script.Edition, stored, state, weekKey, script.MailTitleKey, new PvfSeasonReward[1] { script.Weekly[index - 1] }, connectionId, now);
	}

	// ───────────────────────── 2567：扭蛋机 ─────────────────────────

	// [SERVER_POLICY] Only an explicit reward action can spend tickets. There is no
	// verified native query projection yet; a request must not draw or claim implicitly.
	// Preserve the local selector split, not a claim of official client semantics.
	public ClaimOutcome SettleSnowMage(CharacterRecord character, ushort opcode, ActivityEventCn115.Command command,
		Cn115Capsule2567Service? service, long? connectionId, Action ensureCurrent)
	{
		const int id = PvfSeasonActivityScripts.Capsule2567Event;
		ArgumentNullException.ThrowIfNull(ensureCurrent);
		if (command.Event != id || opcode != ActivityEventCn115.RewardCommand || command.Words.Length == 0)
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "not an explicit reward action");
		if (!ClaimOnRequest || !IsActive(id) || Scripts().Capsule2567 is not { } script)
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "inactive or missing script");
		uint target = command.Word(0);
		if (target is >= 101 and <= 103)
			return ClaimSnowMageCollection(character, script, (int)target - 100, connectionId, ensureCurrent);
		if (target >= 100 || service == null)
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "unknown tier or no inventory service");
		return service.Draw(character, script, connectionId, ensureCurrent);
	}

	// [SERVER_POLICY] Collection tier = the complete group of that tier in [creatures].
	// An account may distribute pets across characters; claim ownership and mail are transactional.
	public ClaimOutcome ClaimSnowMageCollection(CharacterRecord character, PvfCapsule2567Script script, int tier, long? connectionId = null, Action? ensureCurrent = null)
	{
		const int id = PvfSeasonActivityScripts.Capsule2567Event;
		if (!ClaimOnRequest || !IsActive(id) || script.Event != id || tier is < 1 or > 3)
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "inactive or unknown collection tier");
		_ = new Cn115SnowMagePool(script, Clock.GetUtcNow());
		var required = script.Creatures.Where(p => p.Tier == tier).Select(p => p.Item).ToArray();
		var reward = script.Collection.Single(p => p.Tier == tier);
		var (stored, state) = Load<CapsuleState>(character.AccountId, id, script.Edition);
		string key = "collection:" + tier.ToString(CultureInfo.InvariantCulture);
		if (!state.Claimed.Add(key)) return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "collection already claimed");
		return Grant(character, id, script.Edition, stored, state, key, script.MailTitleKey,
			new[] { new PvfSeasonReward(reward.Item, reward.Count) }, connectionId, Now, required, ensureCurrent);
	}

	// ───────────────────────── 2637：福运对对碰 ─────────────────────────

	/// <summary>
	/// [reward] 是 6 组 (道具,数量)，原文没有「连对数 → 行」的档位列，
	/// 因此档位映射依赖 words[0]（1..N）这一结构性推断；CardMatchTierFromWords=false 时只取证不发奖。
	/// 每日次数上限 [daily play count] 由「同日 claim_key 唯一」自然满足（一天只发一次）。
	/// </summary>
	private ClaimOutcome ClaimMatch(long? connectionId, CharacterRecord character, PvfMatch2637Script script, ActivityEventCn115.Command command, long now)
	{
		uint pairs = command.Word(0);
		if (!CardMatchTierFromWords)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2637 claim refused: reward tier mapping disabled (CardMatchTierFromWords=0), words={string.Join(',', command.Words)}", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "tier mapping disabled");
		}
		if (pairs < 1 || pairs > script.Rewards.Length)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2637 claim refused: pairs={pairs} outside 1..{script.Rewards.Length}", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "pairs out of range");
		}
		DateOnly today = Day(now);
		(ActivityEventRecord? stored, MatchState state) = Load<MatchState>(character.AccountId, PvfSeasonActivityScripts.Match2637Event, script.Edition);
		if (state.Day != Key(today))
		{
			state.Day = Key(today);
			state.Plays = 0;
		}
		if (state.Plays >= Math.Max(1, script.DailyPlay))
		{
			return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "daily play used");
		}
		state.Plays++;
		(int Pairs, uint Item, uint Count) row = script.Rewards[pairs - 1];
		string key = "play:" + Key(today) + ":" + pairs.ToString(CultureInfo.InvariantCulture);
		return Grant(character, PvfSeasonActivityScripts.Match2637Event, script.Edition, stored, state, key, script.MailTitleKey, new PvfSeasonReward[1] { new PvfSeasonReward(row.Item, row.Count) }, connectionId, now);
	}

	// ───────────────────────── 投递 + 台账 ─────────────────────────

	private ClaimOutcome Grant<T>(CharacterRecord character, int eventId, string edition, ActivityEventRecord? stored, T state, string key, string title, IReadOnlyList<PvfSeasonReward> rewards, long? connectionId, long now, uint[]? collectionPets = null, Action? ensureCurrent = null) where T : class
	{
		List<ActivityRewardItem> items = new List<ActivityRewardItem>();
		foreach (PvfSeasonReward reward in rewards)
		{
			items.Add(reward.ToRewardItem());
		}
		ActivityRewardMail? mail = Mail(character.AccountId, eventId, edition, key, title, items);
		if (mail == null)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season{eventId} claim {key} refused: reward undeliverable (planner rejected every item)", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "undeliverable");
		}
		if (eventId == PvfSeasonActivityScripts.Capsule2567Event && mail != null)
			mail = mail with { ExpiresAt = checked(now + MailLifetimeSeconds) };
		string persisted = JsonSerializer.Serialize(state, Json);
		string fingerprint = Fingerprint(eventId, edition, key, items);
		ActivityClaimStatus status = collectionPets == null
			? store.Claim(character.AccountId, character.Id, eventId, edition, stored?.Revision ?? 0, persisted, key, fingerprint, mail, now)
			: store.ClaimSnowMageCollection(character.AccountId, character.Id, edition, stored?.Revision ?? 0, persisted, key, fingerprint, mail!, now, collectionPets, ensureCurrent);
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"season{eventId} claim key={key} items={items.Count} result={status} ({Describe(status)})", connectionId);
		if (status == ActivityClaimStatus.Applied || status == ActivityClaimStatus.Replayed)
		{
			return new ClaimOutcome(status, status == ActivityClaimStatus.Applied ? items.Count : 0, key);
		}
		return ClaimOutcome.Failed(status, key);
	}

	/// <summary>
	/// 奖励投递计划器（发邮件）：与 313/331/387 完全同一条路 —— `plan` = Cn115ActivityEvents.Planner(Cn115ShopInventory)，
	/// 也就是 Cn115ContentRewards.Allocate 内部用的同一个 Plan；本类不碰背包表。
	/// </summary>
	private ActivityRewardMail? Mail(long account, int eventId, string edition, string key, string title, IReadOnlyList<ActivityRewardItem> items)
	{
		List<MailAttachment> attachments = new List<MailAttachment>();
		foreach (ActivityRewardItem item in items)
		{
			IReadOnlyList<MailAttachment>? planned;
			string? reason = null;
			try
			{
				planned = plan(item.Item, item.Count);
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException)
			{
				planned = null;
				reason = ex.GetType().Name + ": " + ex.Message;
			}
			if (planned == null || planned.Count == 0)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"season{eventId} claim {key} reward item={item.Item} x{item.Count} undeliverable: {reason ?? "delivery plan returned no attachment"}");
				return null;
			}
			attachments.AddRange(planned);
		}
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"season|{account}|{eventId}|{edition}|{key}")).AsSpan(0, 16));
		return new ActivityRewardMail(request, Cn115ActivityEvents.Sender(title, eventId), attachments, checked(Now + MailLifetimeSeconds));
	}

	private static string Fingerprint(int eventId, string edition, string key, IReadOnlyList<ActivityRewardItem> items)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { eventId, edition, key, items })));
	}

	internal static string Describe(ActivityClaimStatus status)
	{
		return status switch
		{
			ActivityClaimStatus.Applied => "applied",
			ActivityClaimStatus.Replayed => "replayed: already claimed, nothing granted twice",
			ActivityClaimStatus.Conflict => "conflict: not claimable now (condition unmet or reward undeliverable)",
			ActivityClaimStatus.Stale => "stale: activity state revision moved, retry the claim",
			ActivityClaimStatus.MailboxFull => "mailbox full: free mail space",
			ActivityClaimStatus.NotOwned => "not owned: character does not belong to this account",
			_ => status.ToString(),
		};
	}

	private async Task ReplyAsync(GameConnectionState connection, ushort opcode, uint eventId, ClaimOutcome outcome, CancellationToken ct)
	{
		bool ok = (uint)outcome.Status <= 1u;
		byte[] body = (ok
			? ActivityEventCn115.Success(opcode, eventId, ReadOnlySpan<uint>.Empty)
			: ActivityEventCn115.Failure(opcode, (ushort)((outcome.Status == ActivityClaimStatus.MailboxFull) ? 118 : 8), eventId));
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(keys, opcode, body, encrypt: true)), $"CN115 season{eventId} reply {outcome.Status}", ct).ConfigureAwait(continueOnCapturedContext: false);
	}

	private async Task SendDau2719NotificationAsync(GameConnectionState connection, CharacterRecord character, uint slot, ClaimOutcome outcome, CancellationToken ct)
	{
		PvfDau2719Script? script = Scripts().Dau2719;
		if (script is null)
		{
			return;
		}
		(ActivityEventRecord? stored, AttendanceState state) = Load<AttendanceState>(character.AccountId, PvfSeasonActivityScripts.Dau2719Event, script.Edition);
		byte[] body = DauAttendanceCheckCn115.Build(new DauAttendanceCheckCn115.NotificationData(
			Chance: (ushort)(outcome.Status == ActivityClaimStatus.Applied ? 1 : 0),
			AttChkSlot: slot,
			AttChkBitset: unchecked((uint)state.DailyMask),
			AttChkCount: checked((ushort)Math.Clamp(state.Days, 0, ushort.MaxValue))));
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(DauAttendanceCheckCn115.Category, DauAttendanceCheckCn115.Notification,
				Cn115PacketCipher.Transform(keys, DauAttendanceCheckCn115.Notification, body, encrypt: true)),
			$"CN115 activity2719 notification status={outcome.Status} slot={slot} days={state.Days} revision={stored?.Revision ?? 0}", ct).ConfigureAwait(continueOnCapturedContext: false);
	}
}
