using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 国服「通行证 / 加速特训」四条的运行时：<b>802 破浪者通行券</b>、<b>2698 女蓝拳使者通行券</b>、
/// <b>2966 艾娜的奇迹加速特训营</b>、<b>3154 魔界雪人冲浪特训法</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么走 680/681 而不是新 opcode</b></para>
/// <para>活动事件族只有 680（领取）/681（请求）两个 opcode 被实机观测过，并且都已经注册
/// （<c>Cn115SeasonActivities</c> 类头记录：C680 event=387 ×38、C681 event=2791 ×25、event=2938 ×17）。
/// 这四条活动从来没有被开启过，客户端一个包都没发过 ⇒ <b>没有新 opcode 的证据</b>。
/// 因此本类不注册任何 opcode，只在已注册的 680/681 上按 body 首字（event id）分流，
/// 每次进入都写一条 <c>ACTIVITY-RAW</c>，把 opcode / event / words 原样落盘供后续取证。</para>
///
/// <para><b>等级/经验/奖励全部来自 PVF</b></para>
/// <para>802/2698 见 <see cref="Cn115NewCharacterPass"/>，2966 见 <see cref="Cn115BoostUpPassActivity"/>，
/// 3154 见 <see cref="Cn115SnowSurferActivity"/>。三者都用 <see cref="PvfContentSource.Read"/> 的 token 流解析
/// （归档里这三个文件是 token 脚本，<c>PvfContentSource.ReadText</c> 只对 UTF-16 文本文件成立）。
/// 解析产物再投影成框架通用的 <see cref="PvfPassEvent"/>，于是等级门槛、两档奖励、幂等台账
/// 与 PassEventSystem 族（2762–2765）共用同一套代码与同一套表。</para>
///
/// <para><b>台账与幂等</b></para>
/// <list type="bullet">
/// <item>进度：<c>account_activity_event</c>（PK=account,event，state=JSON，revision 做 CAS）。</item>
/// <item>领取：<c>account_activity_event_claim</c>（PK=account,event,edition,claim_key）。
/// claim_key = <c>lvl:{level}:tier:{tier}</c> / <c>week:{n}</c> / <c>day:{yyyy-MM-dd}:{slot}</c>。
/// 重复领取返回 <see cref="ActivityClaimStatus.Replayed"/>，不会二次发奖。</item>
/// <item>奖励投递：一律经构造参数 <paramref name="plan"/>（= <c>Cn115ActivityEvents.Planner(Cn115ShopInventory)</c>）
/// 变成 <see cref="MailAttachment"/>，再由 <c>SqliteActivityEventStore.Claim</c> 与台账同一事务写邮件队列 ——
/// 与 <c>Cn115SeasonActivities</c> 完全同一条投递层（<c>Cn115ContentRewards.Allocate</c> 内部调的正是
/// <c>Cn115ShopInventory.Plan</c>），本类不写背包。</item>
/// </list>
///
/// <para><b>进度接线与证据边界</b></para>
/// <list type="bullet">
/// <item>802/2698 已由登录、分解、Cube、疲劳、击杀与结算生产事件推进；同次结算命中的
/// 普通达标和 Endkeeper 任务合并为一个活动状态授权，与副本回执同事务提交。</item>
/// <item>2966 仅推进原 PVF 明列的目标；无目标的中天高级副本条件不作为任意通关条件。
/// 3154 依据 PVF 精确类型和已证 kind 映射，由成功清图的同事务授权推进。</item>
/// <item>2966 的 A/B 两档谁是免费谁是付费没有证据（PVF 只给 0/1 标记）⇒ 本类沿用
/// <see cref="Cn115BoostUpPass"/> 的 A/B 口径，A=免费、B=需证书，并在 <c>ACTIVITY-RAW</c> 里写明来源。</item>
/// </list>
/// </remarks>
public sealed class Cn115PassActivities
{
	/// <summary>802 破浪者通行券（<c>NewCharacterPassEvent.evt</c> / Breaker）。</summary>
	public const int Breaker = 802;

	/// <summary>2698 女蓝拳使者通行券（<c>NewCharacterPassEvent.evt</c> / ATInfighter）。</summary>
	public const int AtInfighter = 2698;

	/// <summary>2966 艾娜的奇迹加速特训营（<c>BoostUpPass.etc</c>）。</summary>
	public const int BoostUpPass = 2966;

	/// <summary>3154 魔界雪人冲浪特训法（<c>SnowMageSurfer.evt</c>）。</summary>
	public const int SnowMageSurfer = 3154;

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<string, IReadOnlyList<PvfToken>?> read;

	private readonly Func<int, string?> path;

	private readonly Func<int, string?> name;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	private readonly ConcurrentDictionary<int, Parsed> passes = new ConcurrentDictionary<int, Parsed>();

	private readonly ConcurrentDictionary<int, SurferParsed> surfers = new ConcurrentDictionary<int, SurferParsed>();

	private readonly ConcurrentDictionary<string, bool> reported = new ConcurrentDictionary<string, bool>();

	private readonly Lazy<HashSet<uint>> endkeeperDungeons;

	public TimeProvider Clock { get; }
	private Cn115LocalActivityCalendar? Calendar { get; init; }

	public Func<DateTimeOffset, bool>? BoostUpEnabledAt { get; set; }

	public Func<DateTimeOffset, bool?>? InaeBoostUpEnabledAt { get; set; }

	/// <summary>802 的付费档证书来自 <c>[pass item index]</c> 第一格（结构性推断）。置 false 则 802 只有免费档。</summary>
	public bool CertificateInferred { get; }

	/// <summary>没有实机包时按 words 解释领取目标（结构性推断）。置 false 则只记 ACTIVITY-RAW 并拒绝。</summary>
	public bool ClaimFromWords { get; }

	private DateTimeOffset Now => Clock.GetUtcNow();

	private Cn115PassActivities(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<string, IReadOnlyList<PvfToken>?> read, Func<int, string?> path, Func<int, string?> name, Func<IReadOnlyCollection<ushort>> active, Cn115FatigueOptions day, IProtocolLog log, bool certificateInferred, bool claimFromWords, TimeProvider? clock)
	{
		this.store = store;
		this.plan = plan;
		this.read = read;
		this.path = path;
		this.name = name;
		this.active = active;
		this.log = log;
		this.CertificateInferred = certificateInferred;
		this.ClaimFromWords = claimFromWords;
		Clock = clock ?? TimeProvider.System;
		offset = TimeSpan.FromMinutes(day.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(day.ResetHour);
		endkeeperDungeons = new Lazy<HashSet<uint>>(ReadEndkeeperDungeons);
	}

	public static Cn115PassActivities Create(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<string, IReadOnlyList<PvfToken>?> read, Func<int, string?> path, Func<int, string?> name, Func<IReadOnlyCollection<ushort>> active, Cn115FatigueOptions day, IProtocolLog log, bool certificateInferred = true, bool claimFromWords = true, TimeProvider? clock = null, Cn115LocalActivityCalendar? calendar = null)
	{
		if (day.UtcOffsetMinutes < -840 || day.UtcOffsetMinutes > 840 || day.ResetHour < 0 || day.ResetHour > 23)
		{
			throw new InvalidDataException("Invalid game day policy");
		}
		return new Cn115PassActivities(store, plan, read, path, name, active, day, log, certificateInferred, claimFromWords, clock) { Calendar=calendar };
	}

	// ────────────────────────────────── 解析 ──────────────────────────────────

#nullable enable annotations
	private sealed record Parsed(PvfPassEvent? Pass, string Status, string Detail, int? EligibleJob = null, int? EligibleGrowth = null, Cn115BoostUpPassActivity? Boost = null);
#nullable restore annotations

	private sealed record SurferParsed(Cn115SnowSurferActivity? Script, string Status, string Detail);

	/// <summary>802/2698/2966 → <see cref="PvfPassEvent"/>（带解析状态与原因，永不抛）。</summary>
	public PvfPassEvent? TryGetPass(int eventId)
	{
		if (passes.TryGetValue(eventId, out Parsed? cached))
		{
			return cached.Pass;
		}
		Parsed parsed;
		try
		{
			string activityPath = path(eventId) ?? throw new FileNotFoundException("activity catalog has no path for " + eventId);
			IReadOnlyList<PvfToken> tokens = read(activityPath) ?? throw new FileNotFoundException("PVF script not readable: " + activityPath);
			string title = name(eventId) ?? ("活动" + eventId.ToString(CultureInfo.InvariantCulture));
			PvfPassEvent pass;
			string detail;
			int? eligibleJob = null;
			int? eligibleGrowth = null;
			var boost = default(Cn115BoostUpPassActivity);
			if (eventId == Breaker || eventId == AtInfighter)
			{
				Cn115NewCharacterPass script = Cn115NewCharacterPass.Parse(eventId, activityPath, tokens);
				pass = script.ToPassEvent(title);
				eligibleJob = script.GrowType;
				eligibleGrowth = script.GrowGrowth;
				detail = FormattableString.Invariant($"levels={script.LevelCap} total_exp={script.LevelExperience.Sum()} rewards={script.Rewards.Length} daily={script.DailyMissions.Length} weekly={script.WeeklyMissions.Length} grow={eligibleJob}/{eligibleGrowth} beryl={script.BerylItem}x{script.BerylMaximum} window={script.Start:yyyy-MM-dd}..{script.End:yyyy-MM-dd}");
			}
			else if (eventId == BoostUpPass)
			{
				Cn115BoostUpPassActivity script = Cn115BoostUpPassActivity.Parse(eventId, activityPath, tokens);
				boost = script;
				pass = script.ToPassEvent(title);
				if (!CertificateInferred)
				{
					pass = pass with { Certificate = 0u };
				}
				detail = FormattableString.Invariant($"levels={script.LevelCap} total_exp={script.LevelExperience.Sum()} rewards={script.Rewards.Length} missions={script.Missions.Length} cert={script.CertificateItem} ipg={script.CertificateIpg} raid_extra={script.RaidExtraGroups} semi_raid_extra={script.SemiRaidExtraGroups} login={script.LoginRewards.Length} window={script.Start:yyyy-MM-dd}..{script.End:yyyy-MM-dd}");
			}
			else
			{
				throw new InvalidDataException("no parser for event " + eventId.ToString(CultureInfo.InvariantCulture));
			}
			parsed = new Parsed(Calendar?.Project(pass) ?? pass, "ok", detail, eligibleJob, eligibleGrowth, boost);
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException || ex is FormatException || ex is OverflowException)
		{
			parsed = new Parsed(null, (ex is FileNotFoundException) ? "absent" : "invalid", ex.Message);
		}
		passes[eventId] = parsed;
		Report(eventId, parsed.Status, parsed.Detail, parsed.Pass);
		return parsed.Pass;
	}

	/// <summary>3154 → <see cref="Cn115SnowSurferActivity"/>（带解析状态与原因，永不抛）。</summary>
	internal Cn115SnowSurferActivity? TryGetSurfer(int eventId = SnowMageSurfer)
	{
		if (surfers.TryGetValue(eventId, out SurferParsed? cached))
		{
			return cached.Script;
		}
		SurferParsed parsed;
		try
		{
			string activityPath = path(eventId) ?? throw new FileNotFoundException("activity catalog has no path for " + eventId);
			IReadOnlyList<PvfToken> tokens = read(activityPath) ?? throw new FileNotFoundException("PVF script not readable: " + activityPath);
			Cn115SnowSurferActivity script = Cn115SnowSurferActivity.Parse(eventId, activityPath, tokens);
			parsed = new SurferParsed(Calendar?.Project(script) ?? script, "ok", FormattableString.Invariant($"level>={script.LevelLimit} proper={script.ProperDungeonCount}/day kinds=[{string.Join(',', script.AllowedDungeonKinds)}] milestones={script.Milestones.Length}({script.Milestones[0].Clears}..{script.Milestones[^1].Clears}) dailies={script.Dailies.Length} weekly_arrive={script.WeeklyArriveReward} window={script.Start:yyyy-MM-dd}..{script.End:yyyy-MM-dd}"));
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is FileNotFoundException || ex is FormatException || ex is OverflowException)
		{
			parsed = new SurferParsed(null, (ex is FileNotFoundException) ? "absent" : "invalid", ex.Message);
		}
		surfers[eventId] = parsed;
		Report(eventId, parsed.Status, parsed.Detail, null);
		return parsed.Script;
	}

	/// <summary>每个 event 只写一次 ACTIVITY-RAW（解析结论 + 关键表规模），失败原因原样落盘。</summary>
	private void Report(int eventId, string status, string detail, PvfPassEvent? pass)
	{
		string key = eventId.ToString(CultureInfo.InvariantCulture) + ":" + status;
		if (!reported.TryAdd(key, true))
		{
			return;
		}
		if (pass == null)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"event{eventId} pass-script status={status} detail={detail}");
			return;
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"event{eventId} pass-script status={status} edition={pass.Edition} levels={pass.MaximumLevel} max_exp={pass.MaximumExp} rewards={pass.Rewards.Length} missions={pass.Missions.Length} certificate={pass.Certificate} detail={detail}");
	}

	private static bool WithinPassWindow(PvfPassEvent pass, DateTimeOffset time)
	{
		return time >= pass.SeasonStart && time <= pass.SeasonEnd;
	}

	// ────────────────────────────────── 入口 ──────────────────────────────────

	/// <summary>在已注册的 680/681 上按 event id 分流。返回值 = 是否已经处理（true 表示不用再往下传）。</summary>
	public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		int eventId = (int)command.Event;
		if (opcode != ActivityEventCn115.RewardCommand && opcode != ActivityEventCn115.RequestCommand)
		{
			return false;
		}
		bool known = eventId == Breaker || eventId == AtInfighter || eventId == BoostUpPass || eventId == SnowMageSurfer;
		if (!known)
		{
			return false;
		}
		if (!active().Contains((ushort)eventId))
		{
			// 活动没开：记 RAW 但不回包，交给上层（与 SeasonActivities 同口径）。
			log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"C{opcode} event{eventId} words=[{string.Join(',', command.Words)}] ignored: activity is not active", connection.ConnectionId);
			return true;
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"C{opcode} event{eventId} words=[{string.Join(',', command.Words)}] character={character.Id} level={character.Level}", connection.ConnectionId);
		var operation = new ClaimOperation(connection, character, ct);
		if (!operation.IsCurrent()) return true;
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, connection.Disconnected, operation.Selection.Cancellation);
		ct = lifetime.Token;
		try
		{
			operation.EnsureCurrent();
			if (eventId == SnowMageSurfer)
			{
				await HandleSurferAsync(connection, character, opcode, command, ct, operation);
				return true;
			}
			PvfPassEvent? pass = TryGetPass(eventId);
			if (pass == null)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{eventId} pass script unavailable; C{opcode} refused", connection.ConnectionId);
				await ReplyAsync(connection, opcode, eventId, ActivityClaimStatus.Conflict, ct, operation);
				return true;
			}
			if (!WithinPassWindow(pass, Now))
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{eventId} pass request refused: PVF window closed", connection.ConnectionId);
				await ReplyAsync(connection, opcode, eventId, ActivityClaimStatus.NotOwned, ct, operation);
				return true;
			}
			await HandlePassAsync(connection, character, pass, opcode, command, ct, operation);
			return true;
		}
		catch (OperationCanceledException) when (!operation.IsCurrent())
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C{opcode} event{eventId} stopped: original selection expired", connection.ConnectionId);
			return true;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// 领取路径绝不上浮：上浮会被 dispatcher 归类成未处理异常并掐断连接。
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"C{opcode} event{eventId} failed with {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
			await ReplyAsync(connection, opcode, eventId, ActivityClaimStatus.Conflict, ct, operation);
			return true;
		}
	}

	// ────────────────────────────────── 等级通行证（802/2698/2966）──────────────────────────────────

	private sealed class PassState
	{
		public long Exp { get; set; }

		public bool Paid { get; set; }

		public string Day { get; set; } = "";

		public Dictionary<string, long> Daily { get; set; } = new Dictionary<string, long>();

		public string Week { get; set; } = "";

		public long WeekExp { get; set; }

		public Dictionary<string, long> Missions { get; set; } = new Dictionary<string, long>();
	}

	private sealed record Outcome(ActivityClaimStatus Status, int Level, int Tier, uint Item, uint Count);

	private async Task HandlePassAsync(GameConnectionState connection, CharacterRecord character, PvfPassEvent pass, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct, ClaimOperation operation)
	{
		if (opcode == ActivityEventCn115.RequestCommand)
		{
			// [SERVER_POLICY] Project the durable state through private S27 text.
			// Native 2966 window fields remain subject to the user's visual acceptance.
			await SendPassPanelAsync(connection, character, pass, ct, operation);
			await ReplyAsync(connection, opcode, pass.Event, ActivityClaimStatus.Applied, ct, operation);
			return;
		}
		// The current BoostUpPassWindow sender at 0x140BC4470 writes
		// event, action=1, tier, level.  Other 2966 action shapes have not
		// been attributed to a reward transaction; never reinterpret them.
		if (pass.Event == BoostUpPass)
		{
			if (command.Words.Length != 3 || command.Word(0) != 1u || command.Word(1) > 1u
				|| command.Word(2) == 0u || command.Word(2) > (uint)pass.MaximumLevel)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pass.Event} C{opcode} unsupported action/shape; refused", connection.ConnectionId);
				await ReplyAsync(connection, opcode, pass.Event, ActivityClaimStatus.Conflict, ct, operation);
				return;
			}
			int tier2966 = (int)command.Word(1);
			int level2966 = (int)command.Word(2);
			Outcome result2966 = ClaimPass(character, pass, level2966, tier2966, false, operation.EnsureCurrent);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pass.Event} claim action=1 tier={tier2966} level={level2966} -> {result2966.Status} item={result2966.Item}x{result2966.Count}", connection.ConnectionId);
			await ReplyAsync(connection, opcode, pass.Event, result2966.Status, ct, operation);
			return;
		}
		if (!ClaimFromWords)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pass.Event} claim refused: ClaimFromWords=off (no packet evidence)", connection.ConnectionId);
			await ReplyAsync(connection, opcode, pass.Event, ActivityClaimStatus.Conflict, ct, operation);
			return;
		}
		int level = (int)Math.Min(command.Word(0), 1000u);
		int tier = (int)Math.Min(command.Word(1), 1u);
		bool all = level == 0;
		Outcome outcome = ClaimPass(character, pass, level, tier, all, operation.EnsureCurrent);
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pass.Event} claim level={level} tier={tier} all={all} -> {outcome.Status} level_granted={outcome.Level} item={outcome.Item}x{outcome.Count}", connection.ConnectionId);
		await ReplyAsync(connection, opcode, pass.Event, outcome.Status, ct, operation);
	}

	/// <summary>[SERVER_POLICY] Private read-only view of the current PVF edition.</summary>
	public IReadOnlyList<string> PassPanel(long account, int eventId)
	{
		PvfPassEvent? pass = TryGetPass(eventId);
		if (pass == null) return new[] { "[本地通行证] 当前定义不可用", "[本地通行证结束]" };
		var view = store.Snapshot(account, eventId);
		PassState state = Read(view.State, pass);
		var level = pass.LevelOf(state.Exp);
		bool current = view.State?.Edition == pass.Edition;
		string day = DayKey(Now.ToUnixTimeSeconds());
		string week = WeekStart(DateOnly.FromDateTime(Now.ToOffset(offset).DateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		List<string> lines = new() {
			FormattableString.Invariant($"[本地通行证] 活动 {eventId} 等级 {level.Level}/{pass.MaximumLevel} 总经验 {state.Exp}/{pass.MaximumExp} 当前经验 {level.Exp} 付费 {(state.Paid ? 1 : 0)}"),
			FormattableString.Invariant($"[本地通行证周期] {pass.SeasonStart.ToOffset(offset):yyyy-MM-dd HH:mm:ss} 至 {pass.SeasonEnd.ToOffset(offset):yyyy-MM-dd HH:mm:ss} 版本 {pass.Edition}")
		};
		foreach (PvfPassEvent.Mission mission in pass.Missions)
		{
			string key = (mission.Weekly ? "w:" : "d:") + mission.Id.ToString(CultureInfo.InvariantCulture);
			bool same = mission.Weekly ? state.Week == week : state.Day == day;
			long recorded = same ? state.Missions?.GetValueOrDefault(key) ?? 0 : 0;
			if (eventId == BoostUpPass)
				lines.Add(FormattableString.Invariant($"[本地通行证任务] {mission.Id} 次数 {recorded} 每次经验 {mission.Exp}"));
			else
				lines.Add(FormattableString.Invariant($"[本地通行证任务] {mission.Id} 进度 {Math.Min(mission.Goal, recorded)}/{mission.Goal} 经验 {mission.Exp}"));
		}
		string[] receipts = current ? view.Claims.Where(k => k.StartsWith("lvl:", StringComparison.Ordinal)).ToArray() : Array.Empty<string>();
		for (int i = 0; i < receipts.Length; i += 4)
			lines.Add("[本地通行证已领] " + string.Join(" ", receipts.Skip(i).Take(4)));
		if (receipts.Length == 0) lines.Add("[本地通行证已领] 无");
		lines.Add("[本地通行证结束]");
		return lines;
	}

	private async Task SendPassPanelAsync(GameConnectionState connection, CharacterRecord character, PvfPassEvent pass, CancellationToken ct, ClaimOperation operation)
	{
		operation.EnsureCurrent();
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		foreach (string line in PassPanel(character.AccountId, pass.Event))
		{
			operation.EnsureCurrent();
			byte[] text = Encoding.GetEncoding(936).GetBytes(line);
			byte[] body = new byte[(8 + text.Length + 15) & ~15];
			System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), text.Length);
			text.CopyTo(body, 8);
			byte[] packet = GamePacketCn115.Seal(1, 27, Cn115PacketCipher.Transform(operation.Keys!, 27, body, encrypt: true));
			if (connection.Sink is IGuardedPacketSink guarded)
			{
				if (!await guarded.SendGuardedAsync(packet, "CN115 private pass view", operation.IsCurrent, ct).ConfigureAwait(false)) operation.EnsureCurrent();
			}
			else
			{
				operation.EnsureCurrent();
				await connection.Sink.SendAsync(packet, "CN115 private pass view", ct).ConfigureAwait(false);
			}
		}
	}

	private Outcome ClaimPass(CharacterRecord character, PvfPassEvent pass, int level, int tier, bool all, Action? ensureCurrent = null)
	{
		ensureCurrent?.Invoke();
		if (!WithinPassWindow(pass, Now))
		{
			return new Outcome(ActivityClaimStatus.NotOwned, 0, tier, 0u, 0u);
		}
		// Explicitly disabling the inferred certificate is free-tier-only for the Breaker pass.
		// Keep the PVF certificate value intact so tier 1 cannot be opened by clearing it.
		if (!CertificateInferred && tier == 1 && pass.Event == Breaker)
		{
			return new Outcome(ActivityClaimStatus.Conflict, 0, tier, 0u, 0u);
		}
		long now = Now.ToUnixTimeSeconds();
		ActivityEventRecord? record = store.Find(character.AccountId, pass.Event);
		PassState state = Read(record, pass);
		int reached = pass.LevelOf(state.Exp).Level;
		if (tier == 1 && !state.Paid && pass.Certificate != 0)
		{
			return new Outcome(ActivityClaimStatus.Conflict, 0, tier, 0u, 0u);
		}
		int[] targets = all ? Enumerable.Range(1, reached).ToArray() : new[] { level };
		if (!all && (level < 1 || level > reached))
		{
			return new Outcome(ActivityClaimStatus.NotOwned, 0, tier, 0u, 0u);
		}
		Outcome last = new Outcome(ActivityClaimStatus.Conflict, 0, tier, 0u, 0u);
		foreach (int target in targets)
		{
			ensureCurrent?.Invoke();
			// Revision and state must come from the same snapshot for every reward.
			record = store.Find(character.AccountId, pass.Event);
			state = Read(record, pass);
			if (target < 1 || target > pass.LevelOf(state.Exp).Level || !WithinPassWindow(pass, Now))
				return new Outcome(ActivityClaimStatus.NotOwned, target, tier, 0u, 0u);
			if (tier == 1 && !state.Paid && pass.Certificate != 0)
				return new Outcome(ActivityClaimStatus.Conflict, target, tier, 0u, 0u);
			PvfPassEvent.Reward? reward = pass.RewardFor(target, tier);
			if (reward == null)
			{
				continue;
			}
			string claimKey = "lvl:" + target.ToString(CultureInfo.InvariantCulture) + ":tier:" + tier.ToString(CultureInfo.InvariantCulture);
			IReadOnlyList<MailAttachment>? attachments = plan(reward.Item, reward.Count);
			if (attachments == null || attachments.Count == 0)
			{
				last = new Outcome(ActivityClaimStatus.Conflict, target, tier, reward.Item, reward.Count);
				continue;
			}
			ActivityRewardMail mail = new ActivityRewardMail(
				new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"pass|{character.AccountId}|{pass.Event}|{pass.Edition}|{claimKey}")).AsSpan(0, 16)),
				Cn115ActivityEvents.Sender(string.IsNullOrWhiteSpace(pass.Title) ? name(pass.Event) : pass.Title, pass.Event),
				attachments,
				now + MailLifetimeSeconds);
			string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				pass.Event,
				pass.Edition,
				key = claimKey,
				reward.Item,
				reward.Count,
			})));
			ActivityClaimStatus status = store.Claim(character.AccountId, character.Id, pass.Event, pass.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), claimKey, fingerprint, mail, now, ensureCurrent);
			last = new Outcome(status, target, tier, reward.Item, reward.Count);
			switch (status)
			{
			case ActivityClaimStatus.Applied:
				continue;
			case ActivityClaimStatus.Replayed:
				continue;
			default:
				return last;
			}
		}
		return last;
	}

	private static PassState Read(ActivityEventRecord? record, PvfPassEvent pass)
	{
		if (record == null || !string.Equals(record.Edition, pass.Edition, StringComparison.Ordinal) || string.IsNullOrEmpty(record.State))
		{
			return new PassState();
		}
		try
		{
			return JsonSerializer.Deserialize<PassState>(record.State, Json) ?? new PassState();
		}
		catch (JsonException)
		{
			return new PassState();
		}
	}

	/// <summary>加成长经验（任务/通关结算或 GM 调用）。幂等由调用方给的 <paramref name="request"/> 保证。</summary>
	public (ActivityClaimStatus Status, int Level, long Exp)? Award(int eventId, long account, long character, Guid request, int amount)
	{
		if (amount < 1 || amount > 100000 || request == Guid.Empty)
		{
			throw new ArgumentException("经验须为1至100000，且需要有效请求编号。");
		}
		PvfPassEvent? pass = TryGetPass(eventId);
		if (pass == null)
		{
			return null;
		}
		if (!active().Contains((ushort)eventId) || !WithinPassWindow(pass, Now))
		{
			PassState current = Read(store.Find(account, eventId), pass);
			var currentLevel = pass.LevelOf(current.Exp);
			return (ActivityClaimStatus.NotOwned, currentLevel.Level, currentLevel.Exp);
		}
		long now = Now.ToUnixTimeSeconds();
		ActivityEventRecord? record = store.Find(account, eventId);
		PassState state = Read(record, pass);
		state.Exp = Math.Min(pass.MaximumExp, state.Exp + amount);
		string claimKey = "gm:" + request.ToString("N");
		string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { eventId, pass.Edition, claimKey, amount })));
		ActivityClaimStatus status = store.Claim(account, character, eventId, pass.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), claimKey, fingerprint, null, now);
		var (level, exp) = pass.LevelOf(Read(store.Find(account, eventId), pass).Exp);
		return (status, level, exp);
	}

	/// <summary>
	/// Records the PVF-authored daily/weekly Attendance missions at character login.
	/// The activity ledger is account-scoped; the stable day key makes reconnects
	/// idempotent while preserving separate daily and weekly mission counters.
	/// </summary>
	public ActivityClaimStatus RecordLogin(CharacterRecord character)
	{
		bool matched = false;
		ActivityClaimStatus result = ActivityClaimStatus.NotOwned;
		foreach (int eventId in new[] { Breaker, AtInfighter })
		{
			PvfPassEvent? pass = TryGetPass(eventId);
			if (pass == null || !active().Contains((ushort)eventId) || !WithinPassWindow(pass, Now))
			{
				continue;
			}
			Parsed parsed = passes[eventId];
			if (parsed.EligibleJob != character.Job || parsed.EligibleGrowth != character.Growth)
			{
				continue;
			}
			matched = true;
			PvfPassEvent.Mission[] attendance = pass.Missions
				.Where(static mission => mission.Title.Contains("Attendance", StringComparison.OrdinalIgnoreCase))
				.ToArray();
			if (attendance.Length == 0)
			{
				continue;
			}
			for (int attempt = 0; attempt < 3; attempt++)
			{
				long now = Now.ToUnixTimeSeconds();
				string day = DayKey(now);
				string week = WeekStart(DateOnly.FromDateTime(Now.ToOffset(offset).DateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				ActivityEventRecord? record = store.Find(character.AccountId, eventId);
				PassState state = Read(record, pass);
				state.Missions ??= new Dictionary<string, long>();
				if (state.Day != day)
				{
					state.Day = day;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("d:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				if (state.Week != week)
				{
					state.Week = week;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("w:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				bool changed = false;
				long gainedExp = 0;
				foreach (PvfPassEvent.Mission mission in attendance)
				{
					string key = (mission.Weekly ? "w:" : "d:") + mission.Id.ToString(CultureInfo.InvariantCulture);
					long current = state.Missions.GetValueOrDefault(key);
					long next = Math.Min(mission.Goal, current + 1);
					if (next == current) continue;
					state.Missions[key] = next;
					changed = true;
					if (current < mission.Goal && next == mission.Goal) gainedExp = checked(gainedExp + mission.Exp);
				}
				if (!changed)
				{
					result = ActivityClaimStatus.Replayed;
					break;
				}
				state.Exp = Math.Min(pass.MaximumExp, checked(state.Exp + gainedExp));
				string recordKey = "login:" + day;
				string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { eventId, pass.Edition, recordKey, week })));
				ActivityClaimStatus status = store.RecordProgress(character.AccountId, eventId, pass.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), recordKey, fingerprint, now);
				if (status == ActivityClaimStatus.Stale) continue;
				result = status;
				break;
			}
		}
		return matched ? result : ActivityClaimStatus.NotOwned;
	}

	/// <summary>
	/// Build account-scoped progress grants for a completed PVF mission. The caller supplies
	/// the durable producer receipt key; the grant is applied in that producer's transaction.
	/// </summary>
	public IReadOnlyList<ActivityStateGrant> ProgressGrants(CharacterRecord character, string missionTitle, string recordKey, int amount, string sourceFingerprint)
	{
		return ProgressGrants(character, new[] { missionTitle }, recordKey, amount, sourceFingerprint);
	}

	/// <summary>
	/// One dungeon producer may satisfy more than one mission in the same event.
	/// Combine them before creating the grant so they share one durable receipt.
	/// Endkeeper identity comes from the original dungeon list and authored type,
	/// not from a substring of a dungeon name or an unverified numeric kind.
	/// </summary>
	public IReadOnlyList<ActivityStateGrant> DungeonClearProgressGrants(CharacterRecord character, QuestAdventureProfile profile, string recordKey, string sourceFingerprint)
	{
		if (!profile.Ordinary)
		{
			return Array.Empty<ActivityStateGrant>();
		}
		List<string> titles = new List<string>();
		if (profile.MinimumLevel >= 115)
		{
			titles.Add("DungeonClear_ProperLevel");
		}
		if (endkeeperDungeons.Value.Contains(profile.Id))
		{
			titles.Add("ClearEndkeeperOfOrder");
		}
		return ProgressGrants(character, titles, recordKey, 1, sourceFingerprint);
	}

	private HashSet<uint> ReadEndkeeperDungeons()
	{
		const string canonical = "contents/2026/endkeeperoforder/dungeon/endkeeperoforder.dgn";
		try
		{
			IReadOnlyList<PvfToken>? tokens = read(canonical);
			IReadOnlyList<PvfToken>? index = read("list/dungeon.lst");
			if (tokens == null || index == null)
			{
				return new HashSet<uint>();
			}
			PvfSection[] types = PvfTokens.Sections(tokens, quotedLabels: false).Where(section => section.Name == "dungeon type").ToArray();
			if (types.Length != 1 || types[0].Values.Count != 1 || types[0].Values[0].Text != "endkeeper of order")
			{
				return new HashSet<uint>();
			}
			return PvfTokens.List(index)
				.Where(entry => entry.Key > 0 && string.Equals(entry.Value.Replace('\\', '/').Trim('/'), canonical, StringComparison.OrdinalIgnoreCase))
				.Select(entry => checked((uint)entry.Key)).ToHashSet();
		}
		catch (Exception ex) when (ex is FileNotFoundException || ex is InvalidDataException || ex is PvfFormatException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", "Endkeeper mission producer has no verified PVF dungeon identity: " + ex.Message);
			return new HashSet<uint>();
		}
	}

	private IReadOnlyList<ActivityStateGrant> ProgressGrants(CharacterRecord character, IReadOnlyCollection<string> missionTitles, string recordKey, int amount, string sourceFingerprint)
	{
		if (string.IsNullOrWhiteSpace(recordKey) || string.IsNullOrWhiteSpace(sourceFingerprint) || amount <= 0)
		{
			throw new ArgumentException("Progress grants require a receipt key, fingerprint source and positive amount.");
		}
		List<ActivityStateGrant> grants = new List<ActivityStateGrant>();
		foreach (int eventId in new[] { Breaker, AtInfighter })
		{
			PvfPassEvent? pass = TryGetPass(eventId);
			if (pass == null || !active().Contains((ushort)eventId) || !WithinPassWindow(pass, Now))
			{
				continue;
			}
			Parsed parsed = passes[eventId];
			if (parsed.EligibleJob != character.Job || parsed.EligibleGrowth != character.Growth)
			{
				continue;
			}
			PvfPassEvent.Mission[] missions = pass.Missions
				.Where(mission => missionTitles.Contains(mission.Title, StringComparer.OrdinalIgnoreCase))
				.ToArray();
			if (missions.Length == 0)
			{
				continue;
			}
			string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
				$"event={eventId}|edition={pass.Edition}|record={recordKey}|source={sourceFingerprint}|amount={amount.ToString(CultureInfo.InvariantCulture)}")));
			grants.Add(new ActivityStateGrant(eventId, pass.Edition, json =>
			{
				PassState state = ReadState(json);
				string day = DayKey(Now.ToUnixTimeSeconds());
				string week = WeekStart(DateOnly.FromDateTime(Now.ToOffset(offset).DateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				state.Missions ??= new Dictionary<string, long>();
				if (state.Day != day)
				{
					state.Day = day;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("d:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				if (state.Week != week)
				{
					state.Week = week;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("w:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				long gainedExp = 0;
				foreach (PvfPassEvent.Mission mission in missions)
				{
					string key = (mission.Weekly ? "w:" : "d:") + mission.Id.ToString(CultureInfo.InvariantCulture);
					long current = state.Missions.GetValueOrDefault(key);
					long next = Math.Min(mission.Goal, checked(current + amount));
					state.Missions[key] = next;
					if (current < mission.Goal && next == mission.Goal)
					{
						gainedExp = checked(gainedExp + mission.Exp);
					}
				}
				state.Exp = Math.Min(pass.MaximumExp, checked(state.Exp + gainedExp));
				return JsonSerializer.Serialize(state, Json);
			}, recordKey, fingerprint));
		}
		return grants;
	}

	/// <summary>
	/// Build an atomic 2966 map-clear grant from the authored PVF dungeon targets.
	/// Raid targets are raid-list IDs, not map IDs (ordinary dungeons 12–15 collide).
	/// Higher-dungeon and raid completion require their own typed producers.
	/// </summary>
	public IReadOnlyList<ActivityStateGrant> BoostUpDungeonProgressGrants(CharacterRecord character, uint dungeonId, string recordKey, string sourceFingerprint)
	{
		if (string.IsNullOrWhiteSpace(recordKey) || string.IsNullOrWhiteSpace(sourceFingerprint) || dungeonId > int.MaxValue)
		{
			return Array.Empty<ActivityStateGrant>();
		}
		PvfPassEvent? pass = TryGetPass(BoostUpPass);
		if (pass == null || !active().Contains((ushort)BoostUpPass) || !WithinPassWindow(pass, Now))
		{
			return Array.Empty<ActivityStateGrant>();
		}
		PvfPassEvent.Mission[] missions = pass.Missions
			.Where(mission => mission.Targets is { Length: > 0 }
				&& mission.Targets.Contains((int)dungeonId)
				&& string.Equals(mission.Title, "Clear Dungeon", StringComparison.OrdinalIgnoreCase))
			.ToArray();
		if (missions.Length == 0)
		{
			return Array.Empty<ActivityStateGrant>();
		}
		string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
			$"event={BoostUpPass}|edition={pass.Edition}|record={recordKey}|source={sourceFingerprint}|dungeon={dungeonId}")));
		return new[] { BuildBoostUpClearGrant(pass, missions, recordKey, fingerprint, null) };
	}

    // [SERVER_POLICY] Only a distinct, owned Judgment clear can award this authored raid mission.
    // The modern-raid store already validated cards-commit, the runtime clear, and each clear allowance.
    internal SpecialDungeonActivityGrant[] BoostUpJudgmentClearGrants(int raidId, Guid runId, int phase,
        string rulesHash, SpecialDungeonOwner[] cleared, DateTimeOffset at)
    {
        if (raidId != 15 || phase != 0 || runId == Guid.Empty || string.IsNullOrWhiteSpace(rulesHash))
            throw new InvalidDataException("Invalid Judgment settlement identity");
        if (cleared.Length == 0 || BoostUpEnabledAt?.Invoke(at) != true) return [];
        var pass = TryGetPass(BoostUpPass);
        if (pass == null || !WithinPassWindow(pass, at)) return [];
        var missions = pass.Missions.Where(m => string.Equals(m.Title, "Clear Raid", StringComparison.OrdinalIgnoreCase)
            && m.Targets?.Contains(raidId) == true).ToArray();
        if (missions.Length == 0) return [];
        string record = FormattableString.Invariant($"raid:judgment:{raidId}:{runId:N}:{phase}");
        return cleared.OrderBy(o => o.Character).GroupBy(o => o.Account).Select(group =>
        {
            var owner = group.First();
            string source = FormattableString.Invariant($"event={BoostUpPass}|edition={pass.Edition}|record={record}|source={rulesHash}|raid={raidId}|owner={owner.Account}:{owner.Character}");
            string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            return new SpecialDungeonActivityGrant(owner, BuildBoostUpClearGrant(pass, missions, record, fingerprint, at));
        }).ToArray();
    }


	internal IReadOnlyList<SpecialDungeonActivityGrant> BoostUpLegionTerminalGrants(
		PvfPassEvent pass, int legionId, IReadOnlyList<SpecialDungeonOwner> participants, string recordKey, string sourceFingerprint, DateTimeOffset at)
	{
		// IDs are authored Legion identities, never DGN map IDs.
		if (legionId is not (106 or 107) || !WithinPassWindow(pass, at) || BoostUpEnabledAt?.Invoke(at) != true)
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		PvfPassEvent.Mission[] missions = pass.Missions.Where(m =>
			string.Equals(m.Title, "Clear Legion Dungeon", StringComparison.OrdinalIgnoreCase)
			&& m.Targets != null && m.Targets.Contains(legionId)).ToArray();
		if (missions.Length == 0)
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		return participants.Select(owner =>
		{
			string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
				FormattableString.Invariant($"event={BoostUpPass}|edition={pass.Edition}|record={recordKey}|source={sourceFingerprint}|legion={legionId}|owner={owner.Account}:{owner.Character}"))));
			return new SpecialDungeonActivityGrant(owner, BuildBoostUpClearGrant(pass, missions, recordKey, fingerprint, at));
		}).ToArray();
	}

	internal IReadOnlyList<SpecialDungeonActivityGrant> BoostUpInaeTerminalGrants(
		PvfPassEvent? pass, int raidId, IReadOnlyList<SpecialDungeonOwner> participants, string recordKey, string sourceFingerprint, DateTimeOffset at)
	{
		if (raidId != 13)
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		var enabled = InaeBoostUpEnabledAt ?? throw new Cn115RaidAwards.InaeSettlementPendingException("Inae settlement lacks the timed 2966 activation policy");
		bool? active = enabled(at);
		if (active == null)
		{
			throw new Cn115RaidAwards.InaeSettlementPendingException("2966 activation unverified; earned Inae card settlement remains pending");
		}
		if (active == false)
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		if (pass == null)
		{
			throw new Cn115RaidAwards.InaeSettlementPendingException("Active 2966 definition unavailable; earned Inae card settlement remains pending");
		}
		if (!WithinPassWindow(pass, at))
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		PvfPassEvent.Mission[] missions = pass.Missions.Where(mission =>
			string.Equals(mission.Title, "Clear Raid", StringComparison.OrdinalIgnoreCase)
			&& mission.Targets != null && mission.Targets.Contains(raidId)).ToArray();
		if (missions.Length == 0)
		{
			return Array.Empty<SpecialDungeonActivityGrant>();
		}
		return participants.Select(owner =>
		{
			string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
				FormattableString.Invariant($"event={BoostUpPass}|edition={pass.Edition}|record={recordKey}|source={sourceFingerprint}|raid={raidId}|owner={owner.Account}:{owner.Character}"))));
			return new SpecialDungeonActivityGrant(owner, BuildBoostUpClearGrant(pass, missions, recordKey, fingerprint, at));
		}).ToArray();
	}

	private ActivityStateGrant BuildBoostUpClearGrant(PvfPassEvent pass, PvfPassEvent.Mission[] missions, string recordKey, string fingerprint, DateTimeOffset? capturedAt)
	{
		return new ActivityStateGrant(BoostUpPass, pass.Edition, json =>
			{
				PassState state = ReadState(json);
				string day = DayKey((capturedAt ?? Now).ToUnixTimeSeconds());
				string week = WeekStart(DateOnly.FromDateTime((capturedAt ?? Now).ToOffset(offset).DateTime)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				state.Missions ??= new Dictionary<string, long>();
				if (state.Day != day)
				{
					state.Day = day;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("d:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				if (state.Week != week)
				{
					state.Week = week;
					foreach (string key in state.Missions.Keys.Where(static key => key.StartsWith("w:", StringComparison.Ordinal)).ToArray()) state.Missions.Remove(key);
				}
				long gainedExp = 0;
				foreach (PvfPassEvent.Mission mission in missions)
				{
					string key = (mission.Weekly ? "w:" : "d:") + mission.Id.ToString(CultureInfo.InvariantCulture);
					long current = state.Missions.GetValueOrDefault(key);
					// [SERVER_POLICY] 2966 PVF missions specify experience per clear without a daily cap.
					// Count every distinct settlement. The owning transaction deduplicates recordKey.
					state.Missions[key] = checked(current + 1);
					gainedExp = checked(gainedExp + mission.Exp);
				}
				state.Exp = Math.Min(pass.MaximumExp, checked(state.Exp + gainedExp));
				return JsonSerializer.Serialize(state, Json);
			}, recordKey, fingerprint);
	}

	private static PassState ReadState(string? json)
	{
		if (string.IsNullOrEmpty(json))
		{
			return new PassState();
		}
		try
		{
			return JsonSerializer.Deserialize<PassState>(json, Json) ?? new PassState();
		}
		catch (JsonException)
		{
			return new PassState();
		}
	}

	/// <summary>解锁付费档（证书道具使用/商城购买走这条，与 <c>Cn115PassEvents.PaidTier</c> 同形）。</summary>
	public ActivityStateGrant? PaidTier(uint item)
	{
		foreach (int eventId in new[] { Breaker, AtInfighter, BoostUpPass })
		{
			PvfPassEvent? pass = TryGetPass(eventId);
			if (pass == null || pass.Certificate == 0 || pass.Certificate != item || !active().Contains((ushort)eventId) || !WithinPassWindow(pass, Now))
			{
				continue;
			}
			return new ActivityStateGrant(pass.Event, pass.Edition, delegate(string? json)
			{
				PassState state;
				try
				{
					state = string.IsNullOrEmpty(json) ? new PassState() : (JsonSerializer.Deserialize<PassState>(json, Json) ?? new PassState());
				}
				catch (JsonException)
				{
					state = new PassState();
				}
				if (state.Paid)
				{
					return null;
				}
				state.Paid = true;
				return JsonSerializer.Serialize(state, Json);
			});
		}
		return null;
	}

	// ────────────────────────────────── 3154 冲浪特训（达标副本 + 累计档）──────────────────────────────────

#nullable enable
	// [SERVER_POLICY] A single purchase of the exact BoostUpPass certificate opens tier B.
	// The edition key keeps its purchase gift distinct from both tier rewards and seasonal passes.
	internal sealed record BoostCheckout(ActivityStateGrant Grant, CashPurchaseGift Gift);

	internal BoostCheckout? PlanBoostCheckout(long account, Cn115CashShopCatalog.Product product, uint quantity, long now)
	{
		if (account <= 0 || now <= 0 || quantity != 1 || !CertificateInferred ||
			product is not { Section: "package pass", Count: 1, PointsOnly: false, Cash: > 0, Gold: 0 })
			return null;
		PvfPassEvent? pass = TryGetPass(BoostUpPass);
		if (pass == null || pass.Certificate == 0 || pass.Certificate != product.Item ||
			!passes.TryGetValue(BoostUpPass, out var definition) || definition.Boost is not { } script ||
			script.CertificateIpg != product.Commodity || script.CertificateItem != product.Item ||
			!active().Contains((ushort)BoostUpPass) || !WithinPassWindow(pass, Now))
			return null;
		var prior = store.Find(account, pass.Event);
		if (prior != null && (prior.Edition != pass.Edition || Read(prior, pass).Paid))
			return null;
		var (item, count) = script.PurchaseReward;
		if (item == 0 || count == 0) return null;
		var mail = plan(item, count);
		if (mail == null || mail.Count == 0 || mail.Any(x => x.Item != item || x.Quantity == 0) ||
			mail.Sum(x => (long)x.Quantity) != count) return null;
		var grant = new ActivityStateGrant(pass.Event, pass.Edition, json =>
		{
			// Check again on the transactional snapshot. Never replace malformed progress with an empty state.
			PassState? state;
			try { state = json == null ? new PassState() : JsonSerializer.Deserialize<PassState>(json, Json); }
			catch (JsonException) { return null; }
			if (state == null || state.Paid || state.Exp < 0 || state.Exp > pass.MaximumExp ||
				state.Daily == null || state.Missions == null) return null;
			state.Paid = true;
			return JsonSerializer.Serialize(state, Json);
		});
		string giftKey = "pass-purchase:" + pass.Edition;
		var identity = FormattableString.Invariant($"{giftKey}|{account}");
		Guid request = new Guid(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
		var gift = new CashPurchaseGift(giftKey, 0, 1, new PurchaseGiftMail(request, "特训营购买奖励", mail, checked(now + MailLifetimeSeconds)));
		return new BoostCheckout(grant, gift);
	}
#nullable restore

	private sealed class SurferState
	{
		public string Day { get; set; } = "";

		public int Today { get; set; }

		public int Total { get; set; }
	}

	/// <summary>
	/// Server-owned 3154 eligibility from a confirmed clear and the exact authored
	/// dungeon type. The stable run receipt and state update commit with settlement.
	/// This does not claim to reproduce the original activity server's full policy.
	/// </summary>
	public IReadOnlyList<ActivityStateGrant> SurferDungeonProgressGrants(CharacterRecord character, QuestAdventureState run, string recordKey, string sourceFingerprint)
	{
		if (!run.Clear || !Guid.TryParseExact(run.RunId, "N", out _) || run.Profile.Id == 0
			|| recordKey != "dungeon-clear:" + run.RunId || string.IsNullOrWhiteSpace(sourceFingerprint)
			|| ResolveDungeonKind(run.Profile) is not int kind)
		{
			return Array.Empty<ActivityStateGrant>();
		}
		DateTimeOffset now = Now;
		Cn115SnowSurferActivity? script = TryGetSurfer();
		if (script == null || !active().Contains((ushort)SnowMageSurfer)
			|| !WithinEventWindow(script, now) || character.Level < script.LevelLimit || !script.Accepts(kind))
		{
			return Array.Empty<ActivityStateGrant>();
		}
		string day = DayKey(now.ToUnixTimeSeconds());
		string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
			$"event={SnowMageSurfer}|edition={script.Edition}|record={recordKey}|source={sourceFingerprint}|dungeon={run.Profile.Id}|kind={kind}")));
		return new[]
		{
			new ActivityStateGrant(SnowMageSurfer, script.Edition, json =>
			{
				SurferState state = ReadSurferState(json);
				if (!string.Equals(state.Day, day, StringComparison.Ordinal))
				{
					state.Day = day;
					state.Today = 0;
				}
				if (state.Today < script.ProperDungeonCount)
				{
					state.Today = checked(state.Today + 1);
					state.Total = checked(state.Total + 1);
				}
				// A capped clear still succeeds and receives a durable receipt.
				return JsonSerializer.Serialize(state, Json);
			}, recordKey, fingerprint)
		};
	}

	private int? ResolveDungeonKind(QuestAdventureProfile profile)
	{
		if (profile.DungeonType != null)
		{
			return profile.DungeonKind;
		}
		// Active checkpoints written before DungeonType was introduced contain an
		// embedded legacy profile. Recover its type from the exact original index
		// entry, never from an ID range, a directory name or a fatigue policy.
		try
		{
			IReadOnlyList<PvfToken>? index = read("list/dungeon.lst");
			if (index == null || profile.Id > int.MaxValue) return null;
			string? relative = PvfTokens.List(index).GetValueOrDefault((int)profile.Id);
			if (string.IsNullOrEmpty(relative)) return null;
			string scriptPath = relative.Replace('\\', '/').Trim('/');
			IReadOnlyList<PvfToken>? tokens;
			try { tokens = read(scriptPath); }
			catch (FileNotFoundException) { tokens = null; }
			tokens ??= read("dungeon/" + scriptPath);
			return tokens == null ? null : Cn115DungeonKinds.FromPvfType(Cn115DungeonKinds.ReadPvfType(tokens));
		}
		catch (Exception ex) when (ex is FileNotFoundException || ex is InvalidDataException || ex is PvfFormatException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{SnowMageSurfer} legacy profile has no exact PVF type: dungeon={profile.Id}: {ex.Message}");
			return null;
		}
	}

	/// <summary>
	/// Legacy explicit progress entry. Production dungeon settlement uses
	/// <see cref="SurferDungeonProgressGrants"/> to share its run transaction.
	/// <paramref name="dungeonKind"/> 对应 PVF <c>[allowed dungeon type kind]</c>。
	/// 每天最多记 <c>[proper dungeon count]</c> 次（实测 3），累计用于周档。
	/// </summary>
	public void NoteProperDungeon(long account, int dungeonKind, int level, int count = 1)
	{
		Cn115SnowSurferActivity? script = TryGetSurfer();
		if (script == null || !active().Contains((ushort)SnowMageSurfer) || !WithinEventWindow(script, Now) || level < script.LevelLimit || count <= 0 || !script.Accepts(dungeonKind))
		{
			return;
		}
		long now = Now.ToUnixTimeSeconds();
		string day = DayKey(now);
		for (int attempt = 0; attempt < 3; attempt++)
		{
			ActivityEventRecord? record = store.Find(account, SnowMageSurfer);
			SurferState state = ReadSurfer(record, script);
			if (!string.Equals(state.Day, day, StringComparison.Ordinal))
			{
				state.Day = day;
				state.Today = 0;
			}
			int room = script.ProperDungeonCount - state.Today;
			if (room <= 0)
			{
				return;
			}
			int added = Math.Min(room, count);
			state.Today += added;
			state.Total += added;
			if (store.Save(account, SnowMageSurfer, script.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), now))
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{SnowMageSurfer} proper dungeon kind={dungeonKind} +{added} today={state.Today}/{script.ProperDungeonCount} total={state.Total}");
				return;
			}
		}
	}

	private async Task HandleSurferAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct, ClaimOperation operation)
	{
		Cn115SnowSurferActivity? script = TryGetSurfer();
		if (script == null)
		{
			await ReplyAsync(connection, opcode, SnowMageSurfer, ActivityClaimStatus.Conflict, ct, operation);
			return;
		}
		if (!WithinEventWindow(script, Now))
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{SnowMageSurfer} C{opcode} refused outside PVF event window {script.Start:O}..{script.End:O}", connection.ConnectionId);
			await ReplyAsync(connection, opcode, SnowMageSurfer, ActivityClaimStatus.Conflict, ct, operation);
			return;
		}
		if (opcode == ActivityEventCn115.RequestCommand)
		{
			await ReplyAsync(connection, opcode, SnowMageSurfer, ActivityClaimStatus.Applied, ct, operation);
			return;
		}
		if (!ClaimFromWords)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{SnowMageSurfer} claim refused: ClaimFromWords=off", connection.ConnectionId);
			await ReplyAsync(connection, opcode, SnowMageSurfer, ActivityClaimStatus.Conflict, ct, operation);
			return;
		}
		// Both original 3154 buttons send this zero-argument C680 action only
		// after the current reset day reaches the authored proper-dungeon target.
		// Keep this input gate separate from the legacy week-reward policy below.
		if (command.Words.All(static word => word == 0))
		{
			DateTimeOffset requestTime = Now;
			SurferState state = ReadSurfer(store.Find(character.AccountId, script.Event), script);
			if (!string.Equals(state.Day, DayKey(requestTime.ToUnixTimeSeconds()), StringComparison.Ordinal)
				|| state.Today < script.ProperDungeonCount)
			{
				await ReplyAsync(connection, opcode, SnowMageSurfer, ActivityClaimStatus.NotOwned, ct, operation);
				return;
			}
		}
		ActivityClaimStatus status = ClaimSurferCore(character, script, (int)Math.Min(command.Word(0), 1000u), operation.EnsureCurrent);
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{SnowMageSurfer} claim milestone={(int)command.Word(0)} -> {status}", connection.ConnectionId);
		await ReplyAsync(connection, opcode, SnowMageSurfer, status, ct, operation);
	}

	private ActivityClaimStatus ClaimSurfer(CharacterRecord character, Cn115SnowSurferActivity script, int milestone)
	{
		return ClaimSurferCore(character, script, milestone, null);
	}

	private ActivityClaimStatus ClaimSurferCore(CharacterRecord character, Cn115SnowSurferActivity script, int milestone, Action? ensureCurrent)
	{
		ensureCurrent?.Invoke();
		// The account owns progress, but only a PVF-eligible character may claim it.
		// The native 3154 claim UI enforces the same authored level limit.
		if (character.Level < script.LevelLimit)
		{
			return ActivityClaimStatus.NotOwned;
		}
		DateTimeOffset claimTime = Now;
		if (!WithinEventWindow(script, claimTime))
		{
			return ActivityClaimStatus.NotOwned;
		}
		long now = claimTime.ToUnixTimeSeconds();
		int[] targets;
		if (milestone == 0)
		{
			targets = Enumerable.Range(1, script.Milestones.Length)
				.Where(index => WithinMilestoneWindow(script.Milestones[index - 1], claimTime))
				.ToArray();
			if (targets.Length == 0)
			{
				return ActivityClaimStatus.NotOwned;
			}
		}
		else
		{
			if (milestone < 1 || milestone > script.Milestones.Length || !WithinMilestoneWindow(script.Milestones[milestone - 1], claimTime))
			{
				return ActivityClaimStatus.NotOwned;
			}
			targets = new[] { milestone };
		}
		ActivityClaimStatus last = ActivityClaimStatus.Conflict;
		foreach (int target in targets)
		{
			ensureCurrent?.Invoke();
			// Keep the serialized state and CAS revision from the same snapshot for
			// every reward; a replay can occur after a concurrent dungeon clear.
			ActivityEventRecord? record = store.Find(character.AccountId, script.Event);
			SurferState state = ReadSurfer(record, script);
			var row = script.Milestones[target - 1];
			if (state.Total < row.Clears)
			{
				last = ActivityClaimStatus.NotOwned;
				continue;
			}
			string claimKey = "week:" + target.ToString(CultureInfo.InvariantCulture);
			IReadOnlyList<MailAttachment>? attachments = plan(row.Item, row.Count);
			if (attachments == null || attachments.Count == 0)
			{
				last = ActivityClaimStatus.Conflict;
				continue;
			}
			ActivityRewardMail mail = new ActivityRewardMail(
				new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"surf|{character.AccountId}|{script.Event}|{script.Edition}|{claimKey}")).AsSpan(0, 16)),
				Cn115ActivityEvents.Sender(name(script.Event), script.Event),
				attachments,
				now + MailLifetimeSeconds);
			string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				script.Event,
				script.Edition,
				key = claimKey,
				row.Item,
				row.Count,
			})));
			last = store.Claim(character.AccountId, character.Id, script.Event, script.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), claimKey, fingerprint, mail, now, ensureCurrent);
			if (last == ActivityClaimStatus.Applied || last == ActivityClaimStatus.Replayed)
			{
				continue;
			}
			return last;
		}
		return last;
	}

	private static bool WithinEventWindow(Cn115SnowSurferActivity script, DateTimeOffset time)
	{
		return time >= script.Start && time <= script.End;
	}

	private static bool WithinMilestoneWindow((DateTimeOffset Start, DateTimeOffset End, int Clears, uint Item, uint Count, string MailTitle, string MailText) milestone, DateTimeOffset time)
	{
		return time >= milestone.Start && time <= milestone.End;
	}

	private static SurferState ReadSurfer(ActivityEventRecord? record, Cn115SnowSurferActivity script)
	{
		if (record == null || !string.Equals(record.Edition, script.Edition, StringComparison.Ordinal) || string.IsNullOrEmpty(record.State))
		{
			return new SurferState();
		}
		return ReadSurferState(record.State);
	}

	private static SurferState ReadSurferState(string? json)
	{
		if (string.IsNullOrEmpty(json)) return new SurferState();
		try
		{
			return JsonSerializer.Deserialize<SurferState>(json, Json) ?? new SurferState();
		}
		catch (JsonException)
		{
			return new SurferState();
		}
	}

	// ────────────────────────────────── 基础设施 ──────────────────────────────────

	private string DayKey(long unix)
	{
		return (DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset) - reset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	private static DateOnly WeekStart(DateOnly day)
	{
		return day.AddDays(-((int)(day.DayOfWeek - 4 + 7) % 7));
	}

	/// <summary>One request remains bound to its original session token, cipher key and selection.</summary>
	private sealed class ClaimOperation
	{
		private readonly GameConnectionState connection;
		private readonly long account, character;
		private readonly string? token;
		private readonly CancellationToken cancellation;
		public byte[]? Keys { get; }
		public Cn115TitleSync.SelectionToken Selection { get; }
		public ClaimOperation(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		{
			this.connection = connection; account = character.AccountId; this.character = character.Id;
			token = connection.Session.Token; Keys = connection.Cn115KeyMaterial; cancellation = ct;
			Selection = Cn115TitleSync.CaptureSelection(connection);
		}
		public bool IsCurrent() => !cancellation.IsCancellationRequested && Keys is { Length: 334 }
			&& token is not null && ReferenceEquals(token, connection.Session.Token)
			&& ReferenceEquals(Keys, connection.Cn115KeyMaterial)
			&& Cn115TitleSync.IsCurrentSelection(connection, account, character, Selection);
		public void EnsureCurrent()
		{
			if (!IsCurrent()) throw new OperationCanceledException("Pass claim selection expired", Selection.Cancellation);
		}
	}

	private async Task ReplyAsync(GameConnectionState connection, ushort opcode, int eventId, ActivityClaimStatus status, CancellationToken ct, ClaimOperation operation)
	{
		// A transport failure after a successful commit is not a business Conflict.
		// Keep projection errors here, so HandleAsync never sends a contradictory second reply.
		try
		{
			operation.EnsureCurrent();
			bool ok = (uint)status <= 1u;
			byte[] body = ok
				? ActivityEventCn115.Success(opcode, (uint)eventId, ReadOnlySpan<uint>.Empty)
				: ActivityEventCn115.Failure(opcode, (ushort)(status == ActivityClaimStatus.MailboxFull ? 118 : 8), (uint)eventId);
			byte[] packet = GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(operation.Keys!, opcode, body, encrypt: true));
			if (connection.Sink is IGuardedPacketSink guarded)
			{
				if (!await guarded.SendGuardedAsync(packet, $"CN115 pass activity{eventId} reply {status}", operation.IsCurrent, ct).ConfigureAwait(false))
					operation.EnsureCurrent();
			}
			else
			{
				operation.EnsureCurrent();
				await connection.Sink.SendAsync(packet, $"CN115 pass activity{eventId} reply {status}", ct).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) when (!operation.IsCurrent() || ct.IsCancellationRequested)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C{opcode} event{eventId} result={status} projection=stopped", connection.ConnectionId);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"C{opcode} event{eventId} result={status} projection=failed {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
		}
	}
}
