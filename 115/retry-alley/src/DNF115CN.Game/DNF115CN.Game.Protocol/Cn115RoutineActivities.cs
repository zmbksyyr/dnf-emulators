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
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2791 SurpriseReward（千海天的冒险小惊喜）与 2938 Special_Delivery_New（闪电配送）的服务端实现。
///
/// ── 协议证据（实机日志，work/server103*.log）──────────────────────────────
///   `ACTIVITY c2 C681 event=2791 words=2,0,0`   25 次：登录进镇一次、每次地下城结算后一次
///   `ACTIVITY c2 C681 event=2938 words=1,0,0`   17 次：登录进镇一次
///   ⇒ 两者都用**已注册**的 ActivityEventCn115.RequestCommand(681)，event id 在 body 首字；
///     没有观测到 680(RewardCommand) 请求，也没有观测到任何新的 opcode ⇒ 本类不注册新 opcode。
///   ⚠ word0 的**语义**没有证据（只有恒定值 2791→2 / 2938→1，登录与结算都会自动发），
///     因此不以它推断「这是领取」；见 ClaimOnRequest 与 §未接入。
///
/// ── 脚本证据 ──────────────────────────────────────────────────────────
///   2791：见 Cn115RoutineActivityScripts.cs 顶部逐段原文；奖励 6 个道具、3 组任务。
///   2938：SpecialDelivery.cos 全文 322 字节 = 两个 xui 路径，**无奖励段**。
///         文案证据（string/ui.chn.str、string/etc.chn.str）：
///           chn_All_Delivery_title      = 闪电配送！ 阿拉德尊享豪礼
///           chn_All_Delivery_explan_01  = 活动奖励每个QQ账号只能领取1次。
///           chn_All_Delivery_explan_02  = 奖励将发送至邮件箱， 邮件保管15天。
///           chn_All_Delivery_explan_04  = 请确认要收取邮件的角色。
///           chn_All_Delivery_msg        = [闪电配送！ 阿拉德尊享豪礼]活动奖励已送达， 请注意查收。
///         ⇒ 2938 的语义是「账号一次、指定角色、邮件投递、邮件保管 15 天」，奖励道具由运营配置
///           （DeliveryReward，默认 null = 未配置 ⇒ 结构化拒绝，绝不杜撰道具号）。
///
/// ── 投递层 ────────────────────────────────────────────────────────────
///   本类**不写背包**：奖励一律经构造参数 `plan`（= Cn115ActivityEvents.Planner(Cn115ShopInventory)）
///   变成 MailAttachment[]，再由 SqliteActivityEventStore.Claim 在同一事务里写邮件；
///   而 Cn115ContentRewards.Allocate 内部调用的正是同一个 `Cn115ShopInventory.Plan`
///   （Cn115ContentRewards.cs:186 `cn115ShopInventory.Plan(stored, rewards, ...)`）
///   ⇒ 与副本/活动奖励共用同一条投递层，含期限校验、堆叠拆分、邮件溢出。
///
/// ── 台账与幂等 ────────────────────────────────────────────────────────
///   复用 activity 台账 account_activity_event（进度 state + 修订号 CAS）与
///   account_activity_event_claim（PK = account,event,edition,claim_key ⇒ 重复领取返回 Replayed，
///   不会二次发奖）。claim_key 含期间键（日/周/一次性），跨期不会串。
/// </summary>
public sealed class Cn115RoutineActivities
{
	/// <summary>2791 的脚本没有任何 [db table name]，edition 由本实现铸造（同时作为台账版本号）。</summary>
	public const string SurpriseEdition = "chn-routine-2791-v1";

	/// <summary>2938 同上（脚本只有两个 xui 路径）。</summary>
	public const string DeliveryEdition = "chn-routine-2938-v1";

	/// <summary>2938 邮件保管 15 天（chn_All_Delivery_explan_02）。</summary>
	private const int DeliveryMailLifetimeSeconds = 1296000;

	/// <summary>2791 奖励邮件保管期限：沿用活动框架的 30 天。</summary>
	private const int MailLifetimeSeconds = 2592000;

	/// <summary>
	/// [goal] 的单位在脚本与 PVF 里都没有标注。2791 weekly [type] `Play Time` [goal] 30
	/// 按**分钟**计（= 30 分钟/周）。若运营确认是秒/小时，改这一个常量即可。
	/// [SERVER_POLICY] 单机按分钟解释未标单位的目标，持久化仍以秒计。
	/// </summary>
	private const long PlayTimeUnitSeconds = 60L;

	private const int ObservedSurpriseRequest = 2;

	private const int ObservedDeliveryRequest = 1;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	private readonly object scriptGate = new object();

	private PvfStringTable? strings;

	private PvfRoutineActivityScripts? scripts;

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>
	/// 测试/审计用脚本注入点：非 null 时跳过 PVF 读取。
	/// host 不会设置它（生产路径一律走 PvfGameContent.Current）。
	/// </summary>
	public PvfRoutineActivityScripts? ScriptOverride { get; init; }

	/// <summary>
	/// 2938 的奖励道具号。PVF 里**没有**这个数据（见 PvfRoutineDeliveryScript.Missing），
	/// 必须由运营/配置文件给出；为 null 时领取一律结构化拒绝并写一条 Warn。
	/// 候选集（仅作参考，非默认值）：PVF 里挂 `[flavor text] <闪电配送！ 阿拉德尊享豪礼>`
	/// 的道具共 50 个（490041718-490041721、490043057-490043102），官方实际下发清单未公开。
	/// </summary>
	public uint? DeliveryReward { get; init; }

	/// <summary>2938 奖励数量（同样是运营配置；面板只有一个道具槽）。</summary>
	public uint DeliveryCount { get; init; } = 1;

	public bool DeliveryConfigured => IsDeliveryConfigurationValid(DeliveryReward, DeliveryCount, plan);

	public static bool IsDeliveryConfigurationValid(uint? item, uint count, Func<uint, uint, IReadOnlyList<MailAttachment>?> planner)
	{
		if (!item.HasValue || item.Value == 0 || count == 0 || count > int.MaxValue)
		{
			return false;
		}
		try
		{
			return planner(item.Value, count) is { Count: > 0 };
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException)
		{
			return false;
		}
	}

	/// <summary>
	/// 收到 2791 请求时是否顺手结算「当前已达成」的任务。
	/// 说明：2791 唯一被观测到的请求 (681, 2, 0, 0) 无法证明是「领取」还是「刷新」。
	/// 打开此项时最坏情况是玩家少点一次按钮（每个 clear_key 仍只发一次，不会重复），
	/// 关掉则等主线补上真正的领取触发后再开。
	/// </summary>
	public bool ClaimOnRequest { get; init; } = true;

	public Cn115RoutineActivities(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<IReadOnlyCollection<ushort>> active, TimeSpan utcOffset, int resetHour, IProtocolLog log)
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

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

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

	/// <summary>周起始：与 387 的 WeekStart 一致（周四），见 Cn115ActivityEvents.cs WeekStart。</summary>
	internal static DateOnly WeekStart(DateOnly day)
	{
		return day.AddDays(-((int)(day.DayOfWeek - 4 + 7) % 7));
	}

	// ───────────────────────── 脚本装载 ─────────────────────────

	public PvfRoutineActivityScripts Scripts()
	{
		PvfRoutineActivityScripts? injected = ScriptOverride;
		if (injected != null)
		{
			return injected;
		}
		PvfRoutineActivityScripts? cached = Volatile.Read(in scripts);
		if (cached != null)
		{
			return cached;
		}
		lock (scriptGate)
		{
			if (scripts != null)
			{
				return scripts;
			}
			scripts = LoadScripts();
			return scripts;
		}
	}

	private PvfRoutineActivityScripts LoadScripts()
	{
		PvfGameContent? content = PvfGameContent.Current;
		if (content == null)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", "routine 2791/2938: PVF content unavailable, scripts disabled");
			return PvfRoutineActivityScripts.Empty;
		}
		try
		{
			strings ??= new PvfStringTable(content.Documents);
			PvfActivityCatalog catalog = content.Activities(strings);
			PvfRoutineActivityScript? surprise = null;
			PvfRoutineDeliveryScript? delivery = null;
			PvfActivityCatalog.Activity? a2791 = catalog.FindCn(PvfRoutineActivityScripts.SurpriseEvent);
			if (a2791 != null && a2791.Form == "ok")
			{
				string path = a2791.Path.ToLowerInvariant();
				if (content.Source.Contains(path))
				{
					try
					{
						PvfRoutineActivityScript parsed = PvfRoutineActivityParser.Missions(PvfRoutineActivityScripts.SurpriseEvent, SurpriseEdition, path, content.Source.Read(path), Title);
						surprise = parsed with
						{
							MailTitle = Title(parsed.MailTitle) ?? parsed.MailTitle,
							MailMessage = Title(parsed.MailMessage) ?? Title(parsed.MailTitle) ?? "活动奖励已送达，请及时领取附件。"
						};
						log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine 2791 mail title='{surprise.MailTitle}' message='{surprise.MailMessage}'");
					}
					catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException)
					{
						log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine 2791 script rejected: {ex.Message}");
					}
				}
			}
			PvfActivityCatalog.Activity? a2938 = catalog.FindCn(PvfRoutineActivityScripts.DeliveryEvent);
			if (a2938 != null && a2938.Form == "ok")
			{
				string path = a2938.Path.ToLowerInvariant();
				if (content.Source.Contains(path))
				{
					try
					{
						delivery = PvfRoutineActivityParser.Delivery(PvfRoutineActivityScripts.DeliveryEvent, DeliveryEdition, path, content.Source.Read(path));
					}
					catch (InvalidDataException ex)
					{
						log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine 2938 script rejected: {ex.Message}");
					}
				}
			}
			if (surprise != null)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine 2791 script loaded panel={surprise.Panel} mode={surprise.PanelMode} daily={surprise.Group(PvfRoutineActivityParser.DailyGroup).Length} weekly={surprise.Group(PvfRoutineActivityParser.WeeklyGroup).Length} accum={surprise.Group(PvfRoutineActivityParser.AccumGroup).Length} playTracker={surprise.PlayTimeTracker} ignored={(surprise.Ignored.Length == 0 ? "-" : string.Join(',', surprise.Ignored))}");
			}
			if (delivery != null)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine 2938 script loaded main={delivery.MainXui} confirm={delivery.ConfirmXui} rewards={(DeliveryReward.HasValue ? DeliveryReward.Value.ToString(CultureInfo.InvariantCulture) : "unconfigured")} (PVF 无奖励段)");
			}
			return new PvfRoutineActivityScripts(surprise, delivery);
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is IOException || ex is InvalidOperationException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine activity catalog unavailable: {ex.GetType().Name}: {ex.Message}");
			return PvfRoutineActivityScripts.Empty;
		}
	}

	private string? Title(string text)
	{
		if (string.IsNullOrEmpty(text) || strings == null)
		{
			return null;
		}
		string trimmed = text.Trim();
		if (trimmed.Length > 4 && trimmed[0] == '<' && trimmed[trimmed.Length - 1] == '>')
		{
			int separator = trimmed.IndexOf("::", StringComparison.Ordinal);
			if (separator > 1 && int.TryParse(trimmed.AsSpan(1, separator - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int table))
			{
				string key = trimmed.Substring(separator + 2, trimmed.Length - separator - 3);
				return strings.Find(table, key);
			}
		}
		return strings.Find(4, trimmed) ?? strings.Find(23, trimmed) ?? strings.Find(20, trimmed) ?? FindAnyTable(trimmed);
	}

	/// <summary>Fallback: the same key can live in another string table (e.g. 25); scan them all.</summary>
	private string? FindAnyTable(string key)
	{
		for (int table = 1; table <= 40; table++)
		{
			string text = strings?.Find(table, key);
			if (!string.IsNullOrEmpty(text))
			{
				return text;
			}
		}
		return null;
	}

	// ───────────────────────── 台账状态 ─────────────────────────

	private sealed class State
	{
		public string Day { get; set; } = "";

		public string Week { get; set; } = "";

		public Dictionary<string, int> Progress { get; set; } = new Dictionary<string, int>();

		public HashSet<string> Claimed { get; set; } = new HashSet<string>();

		public string LoginDay { get; set; } = "";

		public int LoginDays { get; set; }

		/// <summary>2938：账号级一次性领取时间（ISO-8601），空 = 未领。</summary>
		public string DeliveryAt { get; set; } = "";

		/// <summary>2938：实际收邮件的角色（confirm.xui「请确认要收取邮件的角色」）。</summary>
		public long DeliveryCharacter { get; set; }
	}

	private (ActivityEventRecord? Record, State State) Load(long account, int eventId, string edition)
	{
		ActivityEventRecord? stored = store.Find(account, eventId);
		State state = stored?.Edition == edition ? (JsonSerializer.Deserialize<State>(stored.State, Json) ?? new State()) : new State();
		return (stored, state);
	}

	private bool Update(long account, int eventId, string edition, Func<State, bool> change)
	{
		for (int i = 0; i < 3; i++)
		{
			(ActivityEventRecord? stored, State state) = Load(account, eventId, edition);
			if (!change(state))
			{
				return false;
			}
			if (store.Save(account, eventId, edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now))
			{
				return true;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine{eventId} progress for account {account} lost three concurrent updates");
		return false;
	}

	private void Roll(State state, long now)
	{
		string day = Key(Day(now));
		if (state.Day != day)
		{
			state.Day = day;
			Prune(state, "0:");
		}
		string week = Key(WeekStart(Day(now)));
		if (state.Week != week)
		{
			state.Week = week;
			Prune(state, "1:");
		}
	}

	private static void Prune(State state, string prefix)
	{
		foreach (string key in state.Progress.Keys.Where((string k) => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
		{
			state.Progress.Remove(key);
		}
	}

	private static string ProgressKey(PvfRoutineMission mission)
	{
		return mission.Group.ToString(CultureInfo.InvariantCulture) + ":" + mission.Id.ToString(CultureInfo.InvariantCulture);
	}

	private static string ClaimKey(PvfRoutineMission mission, State state)
	{
		string period = mission.Group switch
		{
			PvfRoutineActivityParser.DailyGroup => state.Day,
			PvfRoutineActivityParser.WeeklyGroup => state.Week,
			_ => "all",
		};
		return ProgressKey(mission) + ":" + period;
	}

	private static int Progress(PvfRoutineMission mission, State state)
	{
		return state.Progress.TryGetValue(ProgressKey(mission), out int value) ? value : 0;
	}

	// ───────────────────────── 进度推进 ─────────────────────────

	/// <summary>登录日推进：accum 组 `Daily Login` 任务（2791 的 1/5/15 天档）。</summary>
	public Task AddLoginDayAsync(CharacterRecord character, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		PvfRoutineActivityScript? script = Scripts().Surprise;
		if (script == null || !IsActive(PvfRoutineActivityScripts.SurpriseEvent))
		{
			return Task.CompletedTask;
		}
		long now = Now;
		Update(character.AccountId, script.Event, script.Edition, delegate(State state)
		{
			Roll(state, now);
			string day = Key(Day(now));
			if (state.LoginDay == day)
			{
				return false;
			}
			state.LoginDay = day;
			state.LoginDays = state.LoginDays + 1;
			foreach (PvfRoutineMission mission in script.Missions)
			{
				if (mission.Type == "daily login")
				{
					state.Progress[ProgressKey(mission)] = state.LoginDays;
				}
			}
			return true;
		});
		return Task.CompletedTask;
	}

	/// <summary>
	/// 在线时长推进：weekly 组 `Play Time`。
	/// 在线秒数来源与 313/387 相同（GameConnectionState 的 login tick 累计），由
	/// Cn115ActivityEvents.AddOnline 调用，按游戏日切段。
	/// </summary>
	public void AddPlaySeconds(long account, long from, long to)
	{
		PvfRoutineActivityScript? script = Scripts().Surprise;
		if (script == null || to <= from || !IsActive(PvfRoutineActivityScripts.SurpriseEvent))
		{
			return;
		}
		if (!script.Missions.Any((PvfRoutineMission m) => m.Type == "play time"))
		{
			return;
		}
		long cursor = from;
		while (cursor < to)
		{
			long edge = Math.Min(to, NextReset(cursor));
			long seconds = edge - cursor;
			cursor = edge;
			Update(account, script.Event, script.Edition, delegate(State state)
			{
				Roll(state, edge);
				bool changed = false;
				foreach (PvfRoutineMission mission in script.Missions)
				{
					if (mission.Type != "play time")
					{
						continue;
					}
					int units = (int)Math.Min(int.MaxValue / 2, seconds / PlayTimeUnitSeconds);
					if (units <= 0)
					{
						continue;
					}
					int current = Progress(mission, state);
					int next = Math.Min(mission.Goal, current + units);
					if (next != current)
					{
						state.Progress[ProgressKey(mission)] = next;
						changed = true;
					}
				}
				return changed;
			});
		}
	}

	private long NextReset(long unix)
	{
		return new DateTimeOffset(Day(unix).AddDays(1).ToDateTime(TimeOnly.MinValue) + reset, offset).ToUnixTimeSeconds();
	}

	/// <summary>
	/// 通用进度上报。
	/// kind 与脚本 [type] 同字面值小写：`clear dungeon` / `use fatigue` / `play time` / `daily login`。
	/// </summary>
	public Func<ushort, ActivityStateGrant?>? ProgressGrantFactory(string kind, int value, string operationKey)
	{
		PvfRoutineActivityScript? script = Scripts().Surprise;
		if (script == null || string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 192 || !IsActive(PvfRoutineActivityScripts.SurpriseEvent)
			|| !script.Missions.Any(mission => mission.Type == kind && (mission.Conditions.Length == 0 || mission.Conditions.Contains(value))))
		{
			return null;
		}
		long now = Now;
		string recordKey = $"{kind}:{operationKey}";
		return amount =>
		{
			if (amount == 0)
			{
				return null;
			}
			string fingerprint = $"{kind}:{value.ToString(CultureInfo.InvariantCulture)}:{amount.ToString(CultureInfo.InvariantCulture)}";
			return new ActivityStateGrant(script.Event, script.Edition, json =>
			{
				State state = json == null ? new State() : (JsonSerializer.Deserialize<State>(json, Json) ?? new State());
				Roll(state, now);
				bool matched = false;
				foreach (PvfRoutineMission mission in script.Missions)
				{
					if (mission.Type != kind || (mission.Conditions.Length != 0 && !mission.Conditions.Contains(value)))
					{
						continue;
					}
					matched = true;
					int current = Progress(mission, state);
					int next = Math.Min(mission.Goal, current + amount);
					if (next != current)
					{
						state.Progress[ProgressKey(mission)] = next;
					}
				}
				return matched ? JsonSerializer.Serialize(state, Json) : null;
			}, recordKey, fingerprint);
		};
	}

	public ActivityClaimStatus Record(long account, string kind, int value, int amount = 1, string? operationKey = null)
	{
		PvfRoutineActivityScript? script = Scripts().Surprise;
		if (script == null || amount <= 0 || !IsActive(PvfRoutineActivityScripts.SurpriseEvent))
		{
			return ActivityClaimStatus.NotOwned;
		}
		if (operationKey != null && (string.IsNullOrWhiteSpace(operationKey) || operationKey.Length > 192))
		{
			return ActivityClaimStatus.Conflict;
		}
		long now = Now;
		string recordKey = operationKey == null ? "" : $"{kind}:{operationKey}";
		string fingerprint = $"{kind}:{value.ToString(CultureInfo.InvariantCulture)}:{amount.ToString(CultureInfo.InvariantCulture)}";
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? stored, State state) = Load(account, script.Event, script.Edition);
			Roll(state, now);
			bool changed = false;
			bool matched = false;
			foreach (PvfRoutineMission mission in script.Missions)
			{
				if (mission.Type != kind)
				{
					continue;
				}
				if (mission.Conditions.Length != 0 && !mission.Conditions.Contains(value))
				{
					continue;
				}
				matched = true;
				int current = Progress(mission, state);
				int next = Math.Min(mission.Goal, current + amount);
				if (next != current)
				{
					state.Progress[ProgressKey(mission)] = next;
					changed = true;
				}
			}
			if (!matched || (!changed && operationKey == null))
			{
				return ActivityClaimStatus.Conflict;
			}
			string serialized = JsonSerializer.Serialize(state, Json);
			ActivityClaimStatus status = operationKey == null
				? (store.Save(account, script.Event, script.Edition, stored?.Revision ?? 0, serialized, now) ? ActivityClaimStatus.Applied : ActivityClaimStatus.Stale)
				: store.RecordProgress(account, script.Event, script.Edition, stored?.Revision ?? 0, serialized, recordKey, fingerprint, now);
			if (status != ActivityClaimStatus.Stale)
			{
				return status;
			}
		}
		return ActivityClaimStatus.Stale;
	}

	// ───────────────────────── 请求处理 ─────────────────────────

	public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		if (opcode != ActivityEventCn115.RequestCommand)
		{
			return false;
		}
		try
		{
			PvfRoutineActivityScripts known = Scripts();
			if ((int)command.Event == PvfRoutineActivityScripts.SurpriseEvent)
			{
				PvfRoutineActivityScript? script = known.Surprise;
				if (script == null || !IsActive(script.Event))
				{
					return false;
				}
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine2791 request words={string.Join(',', command.Words)} (observed code {ObservedSurpriseRequest})", connection.ConnectionId);
				ClaimOutcome outcome = ClaimRewardable(connection.ConnectionId, character, script);
				await ReplyAsync(connection, script.Event, outcome, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
			if ((int)command.Event == PvfRoutineActivityScripts.DeliveryEvent)
			{
				PvfRoutineDeliveryScript? delivery = known.Delivery;
				if (delivery == null || !IsActive(delivery.Event))
				{
					return false;
				}
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine2938 request words={string.Join(',', command.Words)} (observed code {ObservedDeliveryRequest})", connection.ConnectionId);
				ClaimOutcome outcome = ClaimDelivery(connection.ConnectionId, character, delivery);
				await ReplyAsync(connection, delivery.Event, outcome, ct).ConfigureAwait(continueOnCapturedContext: false);
				return true;
			}
			return false;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// 领取路径绝不能让异常上浮（上浮会被归类成未处理异常并掐断连接）。
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine C{opcode} event={command.Event} failed with {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			await ReplyAsync(connection, (int)command.Event, ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "exception"), ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
	}

	/// <summary>领取结果（结构化，永远不 throw：拒绝原因写在 Detail 里）。</summary>
	public sealed record ClaimOutcome(ActivityClaimStatus Status, int Granted, string Detail)
	{
		public static ClaimOutcome Failed(ActivityClaimStatus status, string detail)
		{
			return new ClaimOutcome(status, 0, detail);
		}
	}

	/// <summary>2791：结算当前所有「已达成且本期未领」的任务（幂等，重复调用返回 Replayed）。</summary>
	public ClaimOutcome ClaimSurprise(CharacterRecord character, long? connectionId = null)
	{
		PvfRoutineActivityScript? script = Scripts().Surprise;
		if (script == null)
		{
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script");
		}
		if (!IsActive(script.Event))
		{
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "activity inactive");
		}
		return ClaimRewardable(connectionId, character, script);
	}

	/// <summary>2938：账号一次性投递（邮件 15 天），重复调用返回 Replayed。</summary>
	public ClaimOutcome ClaimDeliveryOnce(CharacterRecord character, long? connectionId = null)
	{
		PvfRoutineDeliveryScript? script = Scripts().Delivery;
		if (script == null)
		{
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "no script");
		}
		if (!IsActive(script.Event))
		{
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "activity inactive");
		}
		return ClaimDelivery(connectionId, character, script);
	}

	private ClaimOutcome ClaimRewardable(long? connectionId, CharacterRecord character, PvfRoutineActivityScript script)
	{
		if (!ClaimOnRequest)
		{
			// 只刷新台账（日/周滚动），不结算。
			Update(character.AccountId, script.Event, script.Edition, delegate(State state)
			{
				string before = state.Day + "|" + state.Week;
				Roll(state, Now);
				return before != state.Day + "|" + state.Week;
			});
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "ClaimOnRequest=false");
		}
		int granted = 0;
		int already = 0;
		string lastDetail = "nothing rewardable";
		foreach (PvfRoutineMission mission in script.Missions)
		{
			string key = "";
			for (int attempt = 0; attempt < 3; attempt++)
			{
				(ActivityEventRecord? stored, State state) = Load(character.AccountId, script.Event, script.Edition);
				Roll(state, Now);
				key = ClaimKey(mission, state);
				if (state.Claimed.Contains(key))
				{
					already++;
					break;
				}
				if (Progress(mission, state) < mission.Goal)
				{
					break;
				}
				string mailTitle = string.IsNullOrWhiteSpace(script.MailTitle) ? mission.Title : script.MailTitle;
				ActivityRewardMail? mail = Mail(character.AccountId, script, key, mailTitle, mission.Rewards);
				if (mail == null)
				{
					lastDetail = $"mission {ProgressKey(mission)} reward undeliverable";
					log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine{script.Event} claim {key} reward={Describe(mission.Rewards)} undeliverable (planner returned no attachment)", connectionId);
					break;
				}
				Trim(state);
				state.Claimed.Add(key);
				ActivityClaimStatus status = store.Claim(character.AccountId, character.Id, script.Event, script.Edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), key, Fingerprint(script.Event, key, mission.Rewards), mail, Now);
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine{script.Event} claim {key} group={mission.Group} id={mission.Id} type={mission.Type} goal={mission.Goal} progress={Progress(mission, state)} result={status} ({DescribeStatus(status)})", connectionId);
				if (status == ActivityClaimStatus.Applied)
				{
					granted++;
					lastDetail = key;
					break;
				}
				if (status == ActivityClaimStatus.Replayed)
				{
					lastDetail = key;
					break;
				}
				if (status == ActivityClaimStatus.Stale)
				{
					continue;
				}
				lastDetail = key + " " + DescribeStatus(status);
				break;
			}
		}
		if (granted > 0)
		{
			return new ClaimOutcome(ActivityClaimStatus.Applied, granted, lastDetail);
		}
		// 本期已领过（且没有新的可领）→ Replayed，让客户端知道「已经领了」而不是「条件不满足」。
		return new ClaimOutcome(already > 0 ? ActivityClaimStatus.Replayed : ActivityClaimStatus.Conflict, 0, lastDetail);
	}

	private ClaimOutcome ClaimDelivery(long? connectionId, CharacterRecord character, PvfRoutineDeliveryScript script)
	{
		if (!DeliveryConfigured)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine2938 claim refused: {script.Missing} —— 需要配置奖励道具号（Cn115RoutineActivities.DeliveryReward）", connectionId);
			return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "reward unconfigured");
		}
		uint item = DeliveryReward.Value;
		uint count = DeliveryCount;
		for (int attempt = 0; attempt < 3; attempt++)
		{
			(ActivityEventRecord? stored, State state) = Load(character.AccountId, script.Event, script.Edition);
			if (state.DeliveryAt.Length != 0)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine2938 claim replayed: account already delivered at {state.DeliveryAt} to character {state.DeliveryCharacter}", connectionId);
				return new ClaimOutcome(ActivityClaimStatus.Replayed, 0, "once-per-account");
			}
			ActivityRewardMail? mail = Delivery(character.AccountId, script, item, count);
			if (mail == null)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine2938 item {item} x{count} undeliverable (planner returned no attachment)", connectionId);
				return ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "undeliverable");
			}
			state.DeliveryAt = DateTimeOffset.FromUnixTimeSeconds(Now).ToOffset(offset).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
			state.DeliveryCharacter = character.Id;
			ActivityClaimStatus status = store.Claim(character.AccountId, character.Id, script.Event, script.Edition, stored?.Revision ?? 0, JsonSerializer.Serialize(state, Json), "once", Fingerprint(script.Event, "once", new ActivityRewardItem[1] { new ActivityRewardItem(item, count) }), mail, Now);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"routine2938 claim once item={item} x{count} character={character.Id} result={status} ({DescribeStatus(status)})", connectionId);
			if (status == ActivityClaimStatus.Applied || status == ActivityClaimStatus.Replayed)
			{
				return new ClaimOutcome(status, status == ActivityClaimStatus.Applied ? 1 : 0, "once");
			}
			if (status != ActivityClaimStatus.Stale)
			{
				return ClaimOutcome.Failed(status, "claim");
			}
		}
		return ClaimOutcome.Failed(ActivityClaimStatus.Stale, "retry");
	}

	private static void Trim(State state)
	{
		if (state.Claimed.Count > 256)
		{
			state.Claimed.Clear();
		}
	}

	// ───────────────────────── 投递 ─────────────────────────

	private ActivityRewardMail? Mail(long account, PvfRoutineActivityScript script, string key, string title, IReadOnlyList<ActivityRewardItem> items)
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
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine{script.Event} claim {key} reward item={item.Item} x{item.Count} undeliverable: {reason ?? "delivery plan returned no attachment"}");
				return null;
			}
			attachments.AddRange(planned);
		}
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"routine|{account}|{script.Event}|{script.Edition}|{key}")).AsSpan(0, 16));
		return new ActivityRewardMail(request, Cn115ActivityEvents.Sender(title, script.Event), attachments, checked(Now + MailLifetimeSeconds), script.MailMessage);
	}

	private ActivityRewardMail? Delivery(long account, PvfRoutineDeliveryScript script, uint item, uint count)
	{
		IReadOnlyList<MailAttachment>? planned;
		try
		{
			planned = plan(item, count);
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"routine2938 item={item} plan failed: {ex.GetType().Name}: {ex.Message}");
			return null;
		}
		if (planned == null || planned.Count == 0)
		{
			return null;
		}
		Guid request = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"routine|{account}|{script.Event}|{script.Edition}|once|{item}")).AsSpan(0, 16));
		// 邮件标题取 PVF 文案 chn_All_Delivery_title（找不到时退回框架默认「活动N奖励」）。
		string title = Title("chn_All_Delivery_title") ?? "";
		return new ActivityRewardMail(request, Cn115ActivityEvents.Sender(title, script.Event), planned, checked(Now + DeliveryMailLifetimeSeconds));
	}

	private static string Fingerprint(int eventId, string key, IReadOnlyList<ActivityRewardItem> items)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			eventId,
			key,
			items,
		})));
	}

	/// <summary>本地状态说明（不依赖 Cn115ActivityEvents.Describe 的内部可见性）。</summary>
	private static string DescribeStatus(ActivityClaimStatus status)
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

	private static string Describe(IReadOnlyList<ActivityRewardItem> items)
	{
		return string.Join('+', items.Select((ActivityRewardItem i) => i.Item.ToString(CultureInfo.InvariantCulture) + "x" + i.Count.ToString(CultureInfo.InvariantCulture)));
	}

	// ───────────────────────── 回包 ─────────────────────────

	private Task ReplyAsync(GameConnectionState connection, int eventId, ClaimOutcome outcome, CancellationToken ct)
	{
		byte[] body = outcome.Status switch
		{
			ActivityClaimStatus.Applied => ActivityEventCn115.Success(ActivityEventCn115.RequestCommand, (uint)eventId, ReadOnlySpan<uint>.Empty),
			ActivityClaimStatus.Replayed => ActivityEventCn115.Success(ActivityEventCn115.RequestCommand, (uint)eventId, ReadOnlySpan<uint>.Empty),
			ActivityClaimStatus.MailboxFull => ActivityEventCn115.Failure(ActivityEventCn115.RequestCommand, ActivityEventCn115.SpaceError, (uint)eventId),
			_ => ActivityEventCn115.Failure(ActivityEventCn115.RequestCommand, ActivityEventCn115.SilentError, (uint)eventId),
		};
		return connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, ActivityEventCn115.RequestCommand, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, ActivityEventCn115.RequestCommand, body, encrypt: true)),
			$"CN115 routine{eventId} reply {outcome.Status} granted={outcome.Granted} {outcome.Detail}",
			ct);
	}
}
