using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ActivityEvents
{
	private sealed class OnlineClock
	{
		public long Account;

		public long Character;

		public long Observed;
	}

	private sealed record AttendanceState(int Days, uint Claimed, string Last);

	private sealed record HoneyState(string Day, uint Today, uint Period, int DailyClaimed, int PeriodClaimed);

	private sealed record ConnectionState(string First, int Week, uint Seconds, uint Reached, uint Signed, uint Claimed);

	private const int MailLifetimeSeconds = 2592000;

	private const long FlushSeconds = 30L;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<PvfActivityEventScripts?> scripts;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly ICharacterStore characters;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	private readonly ConditionalWeakTable<GameConnectionState, OnlineClock> clocks = new ConditionalWeakTable<GameConnectionState, OnlineClock>();

	private Cn115RoutineActivities? routine;

	private readonly object routineGate = new object();

	




	private Cn115SeasonActivities? season;

	private readonly object seasonGate = new object();

	public Cn115SeasonActivities? SeasonOverride { get; init; }

	/// <summary>
	/// 通用活动奖励表（PVF 脚本解析出的奖励物品，已按 PVF 物品索引校验）。
	/// 没有专用脚本解析器（Attendance / HoneyTime / PeriodConnection）的活动走这里，
	/// 让 123 条中文活动都能真正领取，而不是只显示开关。
	/// </summary>
	public Cn115GenericActivityRewards? GenericRewards { get; init; }


	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Func<int, string?>? ActivityName { get; init; }

	public Cn115SpecEvents? SpecEvents { get; init; }

	public uint? RoutineDeliveryRewardItem { get; init; }

	public uint RoutineDeliveryRewardCount { get; init; } = 1;

	






	internal Cn115RoutineActivities Routine
	{
		get
		{
			Cn115RoutineActivities? current2 = Volatile.Read(in routine);
			if (current2 != null)
			{
				return current2;
			}
			lock (routineGate)
			{
				routine ??= new Cn115RoutineActivities(store, plan, active, offset, (int)reset.TotalHours, log)
				{
					DeliveryReward = RoutineDeliveryRewardItem,
					DeliveryCount = RoutineDeliveryRewardCount
				};
				return routine;
			}
		}
	}

	public Cn115PassEvents? Passes { get; init; }

	/// <summary>
	/// 802 / 2698 / 2966 / 3154 四条（通行证 / 加速特训）的运行时。
	/// 由宿主在构造时注入（<c>server103_host.cs</c> 的 <c>Cn115ActivityEvents</c> 初始化处一行），
	/// 因为只有宿主手里有 <see cref="PvfContentSource"/> 的 <c>Read</c> 与活动目录的 <c>Path</c>。
	/// </summary>
	public Cn115PassActivities? PassActivities { get; init; }

	public Cn115Capsule2567Service? Capsule2567 { get; init; }

	/// <summary>365/367/2719/2208/2567/2637 引擎（惰性自建，理由见字段注释）。</summary>
	internal Cn115SeasonActivities Season
	{
		get
		{
			if (SeasonOverride != null)
			{
				return SeasonOverride;
			}
			Cn115SeasonActivities? existing = Volatile.Read(in season);
			if (existing != null)
			{
				return existing;
			}
			lock (seasonGate)
			{
				season ??= new Cn115SeasonActivities(store, plan, active, offset, (int)reset.TotalHours, log);
				return season;
			}
		}
	}

	public Cn115EpicGrowthSimulator? Simulator { get; init; }

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

	public Cn115ActivityEvents(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfActivityEventScripts?> scripts, Func<IReadOnlyCollection<ushort>> active, ICharacterStore characters, Cn115FatigueOptions day, IProtocolLog log)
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
		this.characters = characters;
		this.log = log;
		offset = TimeSpan.FromMinutes(day.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(day.ResetHour);
	}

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

	private long NextReset(long unix)
	{
		return new DateTimeOffset(Day(unix).AddDays(1).ToDateTime(TimeOnly.MinValue) + reset, offset).ToUnixTimeSeconds();
	}

	private static string Key(DateOnly day)
	{
		return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	internal static int WeekType(DateOnly day)
	{
		DayOfWeek dayOfWeek = day.DayOfWeek;
		bool flag = ((dayOfWeek == DayOfWeek.Sunday || dayOfWeek == DayOfWeek.Saturday) ? true : false);
		return flag ? 1 : 0;
	}

	public async Task SendLoginAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		// Start online accounting at authenticated character selection, before the first later C2S.
		Tick(connection);

		await SendBuliangrenLoginAsync(connection, character, ct);
        if (IsActive(807) && connection.Session.AccountId == character.AccountId && connection.Session.SelectedCharacterId == character.Id
            && Cn115Explorer807.Progress807(store, character.AccountId) is { } progress807)
            await SendAsync(connection, 2158, progress807, "CN115 Explorer saved progress", ct);
		PvfActivityEventScripts current = scripts();
		PvfHoneyTimeScript pvfHoneyTimeScript = current?.HoneyTime;
		if ((object)pvfHoneyTimeScript != null && IsActive(313))
		{
			await SendHoneyTimeAsync(connection, character.AccountId, pvfHoneyTimeScript, ct);
		}
		PvfAttendanceDailyScript pvfAttendanceDailyScript = current?.Attendance;
		if ((object)pvfAttendanceDailyScript != null && IsActive(331))
		{
			var (attendanceState, popup) = Attend(character, pvfAttendanceDailyScript);
			await SendAsync(connection, 1379, AttendanceDailyEventCn115.Build(popup, (uint)attendanceState.Days, States(attendanceState)), "CN115 activity331 attendance", ct);
		}
		PvfPeriodConnectionScript pvfPeriodConnectionScript = current?.PeriodConnection;
		if ((object)pvfPeriodConnectionScript != null && IsActive(387) && character.Level >= pvfPeriodConnectionScript.LevelLimit)
		{
			await SendConnectionAsync(connection, character.AccountId, pvfPeriodConnectionScript, anchor: true, ct);
		}
		Cn115RoutineActivities routine = Routine;
		if (routine != null && IsActive(PvfRoutineActivityScripts.SurpriseEvent))
		{
			await routine.AddLoginDayAsync(character, ct);
		}
		Cn115PassActivities? passActivities = PassActivities;
		if (passActivities != null)
		{
			ActivityClaimStatus passLogin = passActivities.RecordLogin(character);
			if (passLogin is ActivityClaimStatus.Applied or ActivityClaimStatus.Conflict)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"pass login attendance account={character.AccountId} result={passLogin}", connection.ConnectionId);
			}
		}
		// 365/2719 的累计签到天数、2208 的本周签到天数（与 331 同一套「登录当天算一天」口径）。
		await Season.AddLoginAsync(character, ct).ConfigureAwait(continueOnCapturedContext: false);
		Cn115PassEvents pass = Passes;
		Func<Task> passes = ((pass != null) ? ((Func<Task>)(() => pass.SendTownAsync(connection, character, ct))) : null);
		Cn115EpicGrowthSimulator egs = Simulator;
		Func<Task> func = ((egs != null) ? ((Func<Task>)(() => egs.SendTownAsync(connection, character, ct))) : null);
		Cn115SpecEvents specEvents = SpecEvents;
		if (specEvents != null)
		{
			await specEvents.SendTownAsync(connection, character, ct, passes, func);
			return;
		}
		if (func != null)
		{
			await func();
		}
		if (passes != null)
		{
			await passes();
		}
	}

	public void Tick(GameConnectionState connection)
	{
		long now = Now;
		if (connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					OnlineClock orCreateValue = clocks.GetOrCreateValue(connection);
					if (orCreateValue.Character != valueOrDefault2 || orCreateValue.Account != valueOrDefault)
					{
						if (orCreateValue.Character != 0L)
						{
							Flush(orCreateValue, now);
						}
						orCreateValue.Account = valueOrDefault;
						orCreateValue.Character = valueOrDefault2;
						orCreateValue.Observed = now;
					}
					else if (now - orCreateValue.Observed >= 30 || Day(now) != Day(orCreateValue.Observed))
					{
						Flush(orCreateValue, now);
					}
					return;
				}
			}
		}
		Stop(connection, now);
	}

	public void Disconnect(GameConnectionState connection)
	{
		Stop(connection, Now);
	}

	private void Stop(GameConnectionState connection, long now)
	{
		if (clocks.TryGetValue(connection, out OnlineClock value))
		{
			if (value.Character != 0L)
			{
				Flush(value, now);
			}
			clocks.Remove(connection);
		}
	}

	private void Flush(OnlineClock clock, long now)
	{
		if (now > clock.Observed)
		{
			AddOnline(clock.Account, clock.Observed, now);
		}
		clock.Observed = now;
	}

	private void FlushConnection(GameConnectionState connection)
	{
		if (clocks.TryGetValue(connection, out OnlineClock value) && value.Character != 0L)
		{
			Flush(value, Now);
		}
	}

	internal void AddOnline(long account, long from, long to)
	{
		if (to > from)
		{
			PvfActivityEventScripts pvfActivityEventScripts = scripts();
			PvfHoneyTimeScript pvfHoneyTimeScript = pvfActivityEventScripts?.HoneyTime;
			if ((object)pvfHoneyTimeScript != null && IsActive(313))
			{
				AddHoneyTime(account, pvfHoneyTimeScript, from, to);
			}
			PvfPeriodConnectionScript pvfPeriodConnectionScript = pvfActivityEventScripts?.PeriodConnection;
			if ((object)pvfPeriodConnectionScript != null && IsActive(387))
			{
				AddConnection(account, pvfPeriodConnectionScript, from, to);
			}
			Cn115RoutineActivities routine = Routine;
			if (routine != null)
			{
				// 2791 weekly `Play Time`：与 313/387 用同一份在线时长来源。
				routine.AddPlaySeconds(account, from, to);
			}
			// 367 的「每日在线 N 秒」（N 逐字取自 [daily reward time]），同一份在线时长来源。
			Season.AddOnline(account, from, to);
		}
	}

	private void AddHoneyTime(long account, PvfHoneyTimeScript script, long from, long to)
	{
		for (int i = 0; i < 3; i++)
		{
			ActivityEventRecord activityEventRecord = store.Find(account, 313);
			HoneyState honeyState = Honey(activityEventRecord, script);
			long num = from;
			while (num < to)
			{
				long num2 = Math.Min(to, NextReset(num));
				DateOnly day = Day(num);
				honeyState = Roll(honeyState, day);
				long val = Math.Max(0L, (long)script.DailyLimitSeconds[WeekType(day)] - (long)honeyState.Today);
				uint num3 = (uint)Math.Min(num2 - num, val);
				honeyState = honeyState with
				{
					Today = honeyState.Today + num3,
					Period = checked(honeyState.Period + num3)
				};
				num = num2;
			}
			if (store.Save(account, 313, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(honeyState, Json), Now))
			{
				return;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event313 online time for account {account} lost three concurrent updates");
	}

	private void AddConnection(long account, PvfPeriodConnectionScript script, long from, long to)
	{
		for (int i = 0; i < 3; i++)
		{
			ActivityEventRecord activityEventRecord = store.Find(account, 387);
			ConnectionState connectionState = Connection(activityEventRecord, script, Day(from));
			long num = from;
			while (num < to)
			{
				long num2 = Math.Min(to, NextReset(num));
				connectionState = Roll(connectionState, Day(num));
				if (connectionState.Week >= 1 && connectionState.Week <= script.Weeks.Length)
				{
					uint seconds = script.Weeks[connectionState.Week - 1].Seconds;
					uint num3 = (uint)Math.Min(seconds, connectionState.Seconds + (num2 - num));
					connectionState = connectionState with
					{
						Seconds = num3,
						Reached = ((num3 >= seconds) ? (connectionState.Reached | (uint)(1 << connectionState.Week)) : connectionState.Reached)
					};
				}
				num = num2;
			}
			if (store.Save(account, 387, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(connectionState, Json), Now))
			{
				return;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event387 online time for account {account} lost three concurrent updates");
	}

	// Keep both draw and collection on one path. Never let disabled events or missing
	// inventory fall through to a generic reward or success-without-state response.
	private async Task<bool> HandleSnowMageAsync(GameConnectionState connection, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		if (opcode != ActivityEventCn115.RewardCommand && opcode != ActivityEventCn115.RequestCommand) return false;
		var selection = Cn115TitleSync.CaptureSelection(connection);
		if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId is not long account ||
			connection.Session.SelectedCharacterId is not long id || connection.Cn115KeyMaterial is not { Length: 334 } keys ||
			connection.Session.Token is not { } token) return true;
		bool Current() => !ct.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected &&
			ReferenceEquals(keys, connection.Cn115KeyMaterial) && ReferenceEquals(token, connection.Session.Token) &&
			Cn115TitleSync.IsCurrentSelection(connection, account, id, selection);
		void EnsureCurrent()
		{
			if (!Current()) throw new OperationCanceledException("Snow mage selection changed", selection.Cancellation);
		}
		Cn115SeasonActivities.ClaimOutcome result;
		try
		{
			EnsureCurrent();
			result = IsActive(PvfSeasonActivityScripts.Capsule2567Event) && characters.Find(account, id) is { } character
				? Season.SettleSnowMage(character, opcode, command, Capsule2567, connection.ConnectionId, EnsureCurrent)
				: Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "inactive or unavailable");
		}
		catch (OperationCanceledException) when (!Current()) { return true; }
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2567 C{opcode} refused: {ex.GetType().Name}", connection.ConnectionId);
			result = Cn115SeasonActivities.ClaimOutcome.Failed(ActivityClaimStatus.Conflict, "exception");
		}
		// A failed projection after commit is not a failed claim. Never send a second result.
		if (Current()) await ReplySeasonAsync(connection, opcode, command.Event, result, ct).ConfigureAwait(false);
		return true;
	}

	public async Task<bool> HandleAsync(GameConnectionState connection, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		if (command.Event == PvfSeasonActivityScripts.Capsule2567Event)
			return await HandleSnowMageAsync(connection, opcode, command, ct).ConfigureAwait(false);
		try
		{
			return await HandleCoreAsync(connection, opcode, command, ct);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			// sa-1：领取路径绝不能让异常上浮 —— 上浮会被 handler 归类成「未处理异常」并掐断连接
			//（真实事故：InvalidDataException: Expired item 490043312，见 server103_diag.log:5990）。
			// 这里统一转成结构化的 Conflict 回包 + 一条能看出活动与原因的 Warn 日志。
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"C{opcode} event={command.Event} claim failed with {ex.GetType().Name}: {ex.Message}");
			if (opcode == 680)
			{
				await ReplyAsync(connection, (int)command.Event, ActivityClaimStatus.Conflict, Array.Empty<uint>(), ct);
			}
			return true;
		}
	}

	private async Task<bool> HandleCoreAsync(GameConnectionState connection, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
		// [probe 2026-11-25] 未实现事件必须先现形：不猜业务、不改分发，只落一条带 event/words 的日志，
		// 供后续按真实 event id 逐个补实现。已实现集合与下方 switch 保持一致。
		// A mission ID is only unique within its group. Never let this command
		// reach the single-index generic reward store, even without a catalog.
		if (opcode == ActivityEventCn115.RewardCommand && command.Event == BuliangrenMissionRequestCn115.Event)
		{
			await HandleBuliangrenAsync(connection, command, ct);
			return true;
		}
		if (command.Event is not (331u or 313u or 387u or 2662u))
		{
			log.Write(ProtocolLogLevel.Info, "ACTEVENT",
				$"op={opcode} event={command.Event} dispatch words=[{string.Join(",", command.Words)}] body规则=16B块",
				connection.ConnectionId);
		}
		if (connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
					if ((object)characterRecord != null)
					{
						byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
						{
							PvfActivityEventScripts pvfActivityEventScripts = scripts();
							bool flag;
							switch (command.Event)
							{
							case 2832u:
                                await AnniversaryAsync(connection, characterRecord, opcode, command, ct);
                                return true;
                            case 331u:
								if (opcode == 680)
								{
									PvfAttendanceDailyScript pvfAttendanceDailyScript = pvfActivityEventScripts?.Attendance;
									if ((object)pvfAttendanceDailyScript != null && IsActive(331))
									{
										await ClaimAttendanceAsync(connection, characterRecord, pvfAttendanceDailyScript, command.Word(0), ct);
										return true;
									}
								}
								break;
							case 313u:
								if (opcode == 680)
								{
									PvfHoneyTimeScript pvfHoneyTimeScript = pvfActivityEventScripts?.HoneyTime;
									if ((object)pvfHoneyTimeScript != null && IsActive(313))
									{
										await HoneyTimeAsync(connection, characterRecord, pvfHoneyTimeScript, command.Word(0), command.Word(1), ct);
										return true;
									}
								}
								break;
							case 387u:
								flag = opcode == 680;
								if (flag)
								{
									uint num = command.Word(0);
									bool flag2 = num - 1 <= 1;
									flag = flag2;
								}
								if (flag)
								{
									PvfPeriodConnectionScript pvfPeriodConnectionScript = pvfActivityEventScripts?.PeriodConnection;
									if ((object)pvfPeriodConnectionScript != null && IsActive(387) && characterRecord.Level >= pvfPeriodConnectionScript.LevelLimit)
									{
										await ConnectionAsync(connection, characterRecord, pvfPeriodConnectionScript, command, ct);
										return true;
									}
								}
								break;
							case 2662u:
							{
								Cn115EpicGrowthSimulator simulator = Simulator;
								if (simulator != null)
								{
									return await simulator.HandleAsync(connection, characterRecord, opcode, command, ct);
								}
								break;
							}
							}
							// 802/2698/2966/3154（通行证 / 加速特训）：同样只在已注册的 680/681 上按 event id 分流，
							// 不注册新 opcode；解析状态与每次请求都写 ACTIVITY-RAW（证据见 Cn115PassActivities 类头）。
							Cn115PassActivities passActivities = PassActivities;
							if (passActivities != null && await passActivities.HandleAsync(connection, characterRecord, opcode, command, ct))
							{
								return true;
							}
							Cn115RoutineActivities routine = Routine;
							if (routine != null && await routine.HandleAsync(connection, characterRecord, opcode, command, ct))
							{
								return true;
							}
							// 当季六条（365/367/2719/2208/2567/2637）：只在已注册的 680/681 上按 event id 分流，
							// 不注册新 opcode（协议证据见 Cn115SeasonActivities 类头）。
							Cn115SeasonActivities season = Season;
							if (await season.HandleAsync(connection, characterRecord, opcode, command, ct))
							{
								return true;
							}
							Cn115SpecEvents specEvents = SpecEvents;
							flag = specEvents != null;
							if (flag)
							{
								flag = await specEvents.HandleAsync(connection, characterRecord, opcode, command, ct);
							}
							if (flag) return true;
							// A specialized activity must never fall through into index-based delivery.
                            if (command.Event is > 0 and <= ushort.MaxValue && GenericRewards is {} table &&
                                table.Has((int)command.Event) && IsActive((int)command.Event) &&
                                command.Event is 754 or 760 or 2941 or 2968 or 2969 &&
                                table.Path((int)command.Event)?.Replace('\\','/').StartsWith("Live/Event/Chn/", StringComparison.OrdinalIgnoreCase) == true)
                            {
                                await LocalTierAsync(connection, characterRecord, opcode, command, ct);
                                return true;
                            }
                            return false;
						}
					}
				}
			}
		}
		// [fallback 2026-11-25] 未实现活动的统一应答：入口打开、不静默丢帧、不伪造奖励。
		// 681=查询 → Success(空状态)；680=领取 → Failure(SilentError)。两者都不发任何物品。
		// 依据：同族 ReplySeasonAsync 已对 680/681 使用同一组 ActivityEventCn115 构造器。
		if (opcode == ActivityEventCn115.RequestCommand || opcode == ActivityEventCn115.RewardCommand)
		{
			byte[] fallbackBody = (opcode == ActivityEventCn115.RequestCommand)
				? ActivityEventCn115.Success(opcode, command.Event, ReadOnlySpan<uint>.Empty)
				: ActivityEventCn115.Failure(opcode, ActivityEventCn115.SilentError, command.Event);
			log.Write(ProtocolLogLevel.Info, "ACTIVITY-FALLBACK",
				$"op={opcode} event={command.Event} words=[{string.Join(",", command.Words)}] reply={(opcode == ActivityEventCn115.RequestCommand ? "Success-empty" : "Failure-8")}",
				connection.ConnectionId);
			await Send(connection, 1, opcode, fallbackBody, $"CN115 activity{command.Event} fallback", ct).ConfigureAwait(continueOnCapturedContext: false);
			return true;
		}
		return false;
	}

	private (AttendanceState State, bool Popup) Attend(CharacterRecord character, PvfAttendanceDailyScript script)
	{
		string text = Key(Day(Now));
		for (int i = 0; i < 3; i++)
		{
			ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 331);
			AttendanceState attendanceState = Attendance(activityEventRecord, script);
			if (attendanceState.Last == text || attendanceState.Days >= script.Days.Length || character.Level < script.LevelLimit)
			{
				return (State: attendanceState, Popup: false);
			}
			AttendanceState attendanceState2 = attendanceState with
			{
				Days = attendanceState.Days + 1,
				Last = text
			};
			if (store.Save(character.AccountId, 331, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(attendanceState2, Json), Now))
			{
				return (State: attendanceState2, Popup: script.Popup);
			}
		}
		return (State: Attendance(store.Find(character.AccountId, 331), script), Popup: false);
	}

	private async Task ClaimAttendanceAsync(GameConnectionState connection, CharacterRecord character, PvfAttendanceDailyScript script, uint day, CancellationToken ct)
	{
		ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 331);
		AttendanceState attendanceState = Attendance(activityEventRecord, script);
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		if (day < (uint)attendanceState.Days && (attendanceState.Claimed & (uint)(1 << (int)day)) == 0)
		{
			string text = $"day:{day}";
			ActivityRewardMail activityRewardMail = Mail(character.AccountId, 331, script.Edition, text, script.MailTitle, script.Days[day].Items);
			status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 331, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(attendanceState with
			{
				Claimed = (attendanceState.Claimed | (uint)(1 << (int)day))
			}, Json), text, Fingerprint(331, script.Edition, text, script.Days[day].Items), activityRewardMail, Now));
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event331 claim day={day} result={status} reason={Describe(status)} claimed=0x{attendanceState.Claimed:X} days={attendanceState.Days}", connection.ConnectionId);
		AttendanceState attendanceState2 = Attendance(store.Find(character.AccountId, 331), script);
		await SendAsync(connection, 1379, AttendanceDailyEventCn115.Build(popup: false, (uint)attendanceState2.Days, States(attendanceState2)), "CN115 activity331 attendance", ct);
		await ReplyAsync(connection, 331, status, new uint[1] { day }, ct);
	}

	/// <summary>
	/// 通用活动领奖：按奖励表轮转发放，状态写入 activity store，回包与专用活动一致。
	/// 仅用于有奖励映射且没有专用处理器的活动；本地分档活动由专用路径处理。
	/// </summary>
	public Cn115Inventory? ActivityInventory { get; init; }

    public void PrepareLoginCatalogs()
    {
        // Use the existing cached services, without touching any account or marking a login.
        _ = scripts();
        var shared = Routine;
        SpecEvents?.BindRoutine(shared);
        _ = shared.Scripts();
        _ = Season.Scripts();
    }

    // [SERVER_POLICY] Local-only non-mission boards: keep legacy idx receipts, one
    // new consecutive tier per game day. Query never mutates the ledger.
    private async Task LocalTierAsync(GameConnectionState connection, CharacterRecord character, ushort op,
        ActivityEventCn115.Command command, CancellationToken ct)
    {
        int id = (int)command.Event;
        const string edition = "generic-v1";
        var snapshot = store.Snapshot(character.AccountId, id);
        var current = snapshot.State;
        bool ours = current == null || current.Edition == edition;
        var items = GenericRewards!.Items(id);
        int next = 0;
        while (next < items.Count && snapshot.Claims.Contains($"idx:{next}")) next++;
        bool open = ours && next < items.Count && (current == null || Day(current.UpdatedAt) < Day(Now));
        if (op == 681)
        {
            uint[] state = [(uint)next, (uint)items.Count, open ? 1u : 0u];
            await Send(connection, 1, op, ours ? ActivityEventCn115.Success(op, command.Event, state)
                : ActivityEventCn115.Failure(op, 8, command.Event), $"CN115 local tier {id}", ct);
            return;
        }
        uint index = command.Word(0);
        var result = ActivityClaimStatus.Conflict;
        if (op == 680 && open && index == (uint)next && command.Words.Skip(1).All(x => x == 0))
        {
            var (item, units) = GenericRewards.ItemCountAt(id, index);
            string key = $"idx:{index}";
            ActivityRewardItem[] reward = [new(item, units)];
            if (item != 0 && Mail(character.AccountId, id, edition, key, "GM", reward) is {} mail)
                result = store.Claim(character.AccountId, character.Id, id, edition, current?.Revision ?? 0,
                    JsonSerializer.Serialize(new { next = next + 1, day = Key(Day(Now)) }, Json), key,
                    Fingerprint(id, edition, key, reward), mail, Now);
        }
        await ReplyAsync(connection, id, result, [index], ct);
    }

    private sealed record Anniversary(string Day, int Gauge, int Decorated, bool DailyClaimed, int Milestones);

    // 56.2.17 Live/Event/Chn/2026/0611_AnniversaryTown/AnniversaryTownEvent.cos.
    // [SERVER_POLICY] A local board advances only from actual actions. Query=1
    // was observed at login; actions use independent explicit commands, never a query grant.
    private async Task AnniversaryAsync(GameConnectionState connection, CharacterRecord c, ushort op,
        ActivityEventCn115.Command command, CancellationToken ct)
    {
        const int id = 2832;
        const string edition = "cn562170-town-v1";
        long now = Now;
        string day = Key(Day(now));
        var row = store.Find(c.AccountId, id);
        bool open = IsActive(id) && (row == null || row.Edition == edition);
        var state = row?.Edition == edition ? JsonSerializer.Deserialize<Anniversary>(row.State, Json) : null;
        state ??= new(day, 0, 0, false, 0);
        if (state.Day != day) state = state with { Day=day, Gauge=0, DailyClaimed=false };
        uint action = command.Word(0);
        bool exact = command.Words.Skip(1).All(x => x == 0);
        var status = ActivityClaimStatus.Conflict;
        bool refresh = false;
        if (open && exact && op == 681 && action == 1) status = ActivityClaimStatus.Applied;
        if (open && exact && op == 681 && action == 2 && !state.DailyClaimed && state.Gauge < 100)
        {
            var next = state with { Gauge=Math.Min(100, state.Gauge + 8) };
            if (store.Save(c.AccountId, id, edition, row?.Revision ?? 0, JsonSerializer.Serialize(next, Json), now))
            { state = next; status = ActivityClaimStatus.Applied; }
        }
        if (open && exact && op == 680)
        {
            string? key = null;
            uint item = 0;
            var next = state;
            InventoryConsumption? debit = null;
            if (action == 1 && state.Gauge == 100 && !state.DailyClaimed)
            {
                key = $"chest:{day}"; item = 490042490; next = state with { DailyClaimed=true };
            }
            else if (action == 2 && state.Decorated < 100 && ActivityInventory != null)
            {
                var source = ActivityInventory.Stackable(490042133);
                var rule = source == null ? null : PvfStackableInventoryRules.Read(source);
                var stack = rule == null ? null : ActivityInventory.MaterialItems(c).FirstOrDefault(x =>
                    x.Item == 490042133 && Cn115MaterialInventory.CanConsume(x, rule) && x.State.Length == 212 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(x.State.AsSpan(6)) >= 2 &&
                    (ActivityInventory.ItemsNeverExpire || !(ActivityInventory.LocalCalendar?.IsItemExpired(x.State, rule.ExpirationLocal,
                        DateTimeOffset.FromUnixTimeSeconds(now)) ?? Cn115ItemExpiration.IsExpired(x.State, rule.ExpirationLocal,
                        DateTimeOffset.FromUnixTimeSeconds(now), false))));
                if (stack != null)
                {
                    var remaining = stack.State.ToArray();
                    uint amount = BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(6)) - 2;
                    BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), amount);
                    debit = new InventoryConsumption(stack, amount == 0 ? null : remaining);
                    item = 490042495; key = $"decorate:{state.Decorated}";
                    next = state with { Decorated=state.Decorated+1 };
                }
            }
            else if (action is >= 3 and <= 5)
            {
                int n = (int)action-3;
                int[] goals = [15,50,100]; uint[] prizes = [490042444,490042445,490042446];
                if (state.Decorated >= goals[n] && (state.Milestones & (1<<n)) == 0)
                { key=$"stage:{n}"; item=prizes[n]; next=state with { Milestones=state.Milestones | (1<<n) }; }
            }
            ActivityRewardItem[] rewards = [new(item, 1)];
            if (key != null && Mail(c.AccountId, id, edition, key, "GM", rewards) is {} mail)
            {
                string json=JsonSerializer.Serialize(next, Json), fingerprint=Fingerprint(id,edition,key,rewards);
                status = debit == null
                    ? store.Claim(c.AccountId,c.Id,id,edition,row?.Revision ?? 0,json,key,fingerprint,mail,now)
                    : store.ClaimTownDecoration(c.AccountId,c.Id,edition,row?.Revision ?? 0,json,key,fingerprint,mail,now,debit);
                if (status == ActivityClaimStatus.Applied) { state=next; refresh=debit!=null; }
            }
        }
        uint[] words = [action, (uint)state.Gauge, (uint)state.Decorated, state.DailyClaimed ? 1u : 0u, (uint)state.Milestones];
        byte[] reply = status == ActivityClaimStatus.Applied ? ActivityEventCn115.Success(op, id, words)
            : ActivityEventCn115.Failure(op, status == ActivityClaimStatus.MailboxFull ? (ushort)118 : (ushort)8, id);
        await Send(connection, 1, op, reply, $"CN115 anniversary action={action} status={status}", ct);
        if (refresh) await ActivityInventory!.SendBagsAsync(connection, c, ct, () => connection.Session.SelectedCharacterId == c.Id, false);
    }

	private static AttendanceState Attendance(ActivityEventRecord? record, PvfAttendanceDailyScript script)
	{
		if (!(record?.Edition == script.Edition))
		{
			return new AttendanceState(0, 0u, "");
		}
		return JsonSerializer.Deserialize<AttendanceState>(record.State, Json);
	}

	private static byte[] States(AttendanceState state)
	{
		return (from day in Enumerable.Range(0, state.Days)
			select (byte)(((state.Claimed & (uint)(1 << day)) == 0) ? 1 : 2)).ToArray();
	}

	private async Task HoneyTimeAsync(GameConnectionState connection, CharacterRecord character, PvfHoneyTimeScript script, uint group, uint index, CancellationToken ct)
	{
		FlushConnection(connection);
		if (group == 0)
		{
			await SendHoneyTimeAsync(connection, character.AccountId, script, ct);
			await ReplyAsync(connection, 313, ActivityClaimStatus.Applied, Array.Empty<uint>(), ct);
			return;
		}
		ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 313);
		DateOnly day = Day(Now);
		HoneyState honeyState = Roll(Honey(activityEventRecord, script), day);
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		var (array, num, seconds, text) = group switch
		{
			1u => (script.Daily[WeekType(day)], honeyState.DailyClaimed, honeyState.Today, $"daily:{honeyState.Day}:{index}"), 
			2u => (script.Period, honeyState.PeriodClaimed, honeyState.Period, $"period:{index}"), 
			_ => (Array.Empty<PvfHoneyTimeScript.Tier>(), -1, 0u, ""), 
		};
		if (num >= 0 && index == (uint)num && index < (uint)PvfHoneyTimeScript.Unlocked(array, seconds))
		{
			HoneyState value = ((group == 1) ? honeyState with
			{
				DailyClaimed = num + 1
			} : honeyState with
			{
				PeriodClaimed = num + 1
			});
			ActivityRewardItem[] items = new ActivityRewardItem[1] { array[index].Item };
			ActivityRewardMail activityRewardMail = Mail(character.AccountId, 313, script.Edition, text, ActivityName?.Invoke(313) ?? "", items);
			status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 313, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(value, Json), text, Fingerprint(313, script.Edition, text, items), activityRewardMail, Now));
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event313 claim group={group} index={index} result={status} reason={Describe(status)} today={honeyState.Today}s dailyClaimed={honeyState.DailyClaimed} periodClaimed={honeyState.PeriodClaimed}", connection.ConnectionId);
		await SendHoneyTimeAsync(connection, character.AccountId, script, ct);
		await ReplyAsync(connection, 313, status, new uint[2] { group, index }, ct);
		if (status == ActivityClaimStatus.Applied && group == 1)
		{
			Cn115SpecEvents specEvents = SpecEvents;
			if (specEvents != null)
			{
				await specEvents.RecordAsync(connection, character, "affected by other event", new int[2] { 313, 1 }, ct);
			}
		}
	}

	private Task SendHoneyTimeAsync(GameConnectionState connection, long account, PvfHoneyTimeScript script, CancellationToken ct)
	{
		DateOnly day = Day(Now);
		HoneyState honeyState = Roll(Honey(store.Find(account, 313), script), day);
		byte[] body = HoneyTimeEventCn115.Build(new HoneyTimeEventCn115.State(honeyState.Today, honeyState.Period, new uint[4]
		{
			(uint)honeyState.DailyClaimed,
			(uint)honeyState.PeriodClaimed,
			0u,
			0u
		}, (ushort)WeekType(day)));
		return SendAsync(connection, 1294, body, "CN115 activity313 online time", ct);
	}

	private static HoneyState Honey(ActivityEventRecord? record, PvfHoneyTimeScript script)
	{
		if (!(record?.Edition == script.Edition))
		{
			return new HoneyState("", 0u, 0u, 0, 0);
		}
		return JsonSerializer.Deserialize<HoneyState>(record.State, Json);
	}

	private static HoneyState Roll(HoneyState state, DateOnly day)
	{
		if (!(state.Day == Key(day)))
		{
			return state with
			{
				Day = Key(day),
				Today = 0u,
				DailyClaimed = 0
			};
		}
		return state;
	}

	private async Task ConnectionAsync(GameConnectionState connection, CharacterRecord character, PvfPeriodConnectionScript script, ActivityEventCn115.Command command, CancellationToken ct)
	{
		FlushConnection(connection);
		if (command.Word(0) == 1)
		{
			await SendConnectionAsync(connection, character.AccountId, script, anchor: true, ct);
			await ReplyAsync(connection, 387, ActivityClaimStatus.Applied, Array.Empty<uint>(), ct);
			return;
		}
		ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 387);
		ConnectionState connectionState = Roll(Connection(activityEventRecord, script, Day(Now)), Day(Now));
		uint target = command.Word(1);
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		ActivityRewardItem activityRewardItem = null;
		string title = "";
		string text;
		ConnectionState value;
		if (target >= 100)
		{
			int count = (int)(target - 100);
			PvfPeriodConnectionScript.Accumulated accumulated = ((command.Word(2) == target && script.ClickRewards) ? script.Rewards.FirstOrDefault((PvfPeriodConnectionScript.Accumulated r) => r.Count == count) : null);
			text = $"accumulated:{count}";
			value = connectionState with
			{
				Claimed = (connectionState.Claimed | (uint)((count > 0 && count < 32) ? (1 << count) : 0))
			};
			if ((object)accumulated != null && BitOperations.PopCount(connectionState.Signed) >= count && (connectionState.Claimed & (uint)(1 << count)) == 0)
			{
				ActivityRewardItem item = accumulated.Item;
				title = accumulated.Title;
				activityRewardItem = item;
			}
		}
		else
		{
			int num = (int)target;
			text = $"week:{num}";
			value = connectionState with
			{
				Signed = (connectionState.Signed | (uint)((num > 0 && num < 32) ? (1 << num) : 0))
			};
			if (num >= 1 && num <= script.Weeks.Length && (connectionState.Reached & (uint)(1 << num)) != 0 && (connectionState.Signed & (uint)(1 << num)) == 0)
			{
				ActivityRewardItem item2 = script.Weeks[num - 1].Item;
				title = script.Weeks[num - 1].Title;
				activityRewardItem = item2;
			}
		}
		if ((object)activityRewardItem != null)
		{
			ActivityRewardMail activityRewardMail = Mail(character.AccountId, 387, script.Edition, text, title, new global::_003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(activityRewardItem));
			status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 387, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(value, Json), text, Fingerprint(387, script.Edition, text, new global::_003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(activityRewardItem)), activityRewardMail, Now));
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event387 claim {text} result={status} reason={Describe(status)} reached=0x{connectionState.Reached:X} signed=0x{connectionState.Signed:X} claimed=0x{connectionState.Claimed:X}", connection.ConnectionId);
		await SendConnectionAsync(connection, character.AccountId, script, anchor: false, ct);
		await ReplyAsync(connection, 387, status, new uint[2] { 2u, target }, ct);
	}

	private async Task SendConnectionAsync(GameConnectionState connection, long account, PvfPeriodConnectionScript script, bool anchor, CancellationToken ct)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, 387);
		DateOnly day = Day(Now);
		ConnectionState connectionState = Roll(Connection(activityEventRecord, script, day), day);
		if (anchor && activityEventRecord?.Edition != script.Edition)
		{
			store.Save(account, 387, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(connectionState, Json), Now);
		}
		byte[] body = PeriodConnectionKeepingCn115.Build(connectionState.Reached, (byte)Math.Clamp(connectionState.Week, 0, 255), connectionState.Seconds, connectionState.Signed, connectionState.Claimed);
		await SendAsync(connection, 1753, body, "CN115 activity387 weekly sign-in", ct);
	}

	private static DateOnly WeekStart(DateOnly day)
	{
		return day.AddDays(-((int)(day.DayOfWeek - 4 + 7) % 7));
	}

	private static ConnectionState Connection(ActivityEventRecord? record, PvfPeriodConnectionScript script, DateOnly day)
	{
		if (!(record?.Edition == script.Edition))
		{
			return new ConnectionState(Key(WeekStart(day)), 1, 0u, 0u, 0u, 0u);
		}
		return JsonSerializer.Deserialize<ConnectionState>(record.State, Json);
	}

	private static ConnectionState Roll(ConnectionState state, DateOnly day)
	{
		int num = 1 + (WeekStart(day).DayNumber - DateOnly.ParseExact(state.First, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber) / 7;
		if (num != state.Week)
		{
			return state with
			{
				Week = num,
				Seconds = 0u
			};
		}
		return state;
	}

	private ActivityRewardMail? Mail(long account, int eventId, string edition, string key, string title, IReadOnlyList<ActivityRewardItem> items)
	{
		List<MailAttachment> list = new List<MailAttachment>();
		foreach (ActivityRewardItem item in items)
		{
			IReadOnlyList<MailAttachment> readOnlyList;
			string reason;
			try
			{
				readOnlyList = plan(item.Item, item.Count);
				reason = null;
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException)
			{
				readOnlyList = null;
				reason = ex.GetType().Name + ": " + ex.Message;
			}
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				// sa-1：可投递性失败要一眼看见「哪个活动 / 哪个 key / 哪个道具 / 为什么」。
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{eventId} claim {key} reward item={item.Item} x{item.Count} undeliverable: {reason ?? "delivery plan returned no attachment (capacity or item rejected)"}");
				return null;
			}
			list.AddRange(readOnlyList);
		}
		return new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"activity|{account}|{eventId}|{edition}|{key}")).AsSpan(0, 16)), Sender(title, eventId), list, checked(Now + 2592000));
	}

	/// <summary>
	/// 活动奖励投递计划器（发到邮件）。
	/// sa-1：这里绝不抛异常 —— 任何不可投递（期限 / 背包与邮件容量 / 缺道具 / 非背包类型）
	/// 都返回 null，由调用方转成结构化的 ActivityClaimStatus（Conflict / MailboxFull），
	/// 不再让 InvalidDataException 冒出 handler 把连接打死（原实现直接让 Plan 的 throw 上浮）。
	/// </summary>
	public static Func<uint, uint, IReadOnlyList<MailAttachment>?> Planner(Cn115ShopInventory delivery)
	{
		return (uint item, uint count) =>
		{
			try
			{
				Cn115StackGrantPlanner.Plan plan = delivery.Plan(Array.Empty<InventoryItemRecord>(), new (uint Item, uint Count)[1] { (item, count) });
				if ((object)plan == null)
				{
					return null;
				}
				return plan.NewItems.Select((CashShopDelivery row) => new MailAttachment(row.Item, ((object)delivery.Stackable(row.Item) == null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)), row.State, row.Sockets, row.Auxiliary)).ToArray();
			}
			catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException)
			{
				return null;
			}
		};
	}

	public static string Sender(string? title, int eventId)
	{
		string text = (string.IsNullOrWhiteSpace(title) ? $"活动{eventId}奖励" : title.Trim());
		while (Encoding.UTF8.GetByteCount(text) > 29)
		{
			string text2 = text;
			text = text2.Substring(0, text2.Length - 1);
		}
		return text;
	}

	private static string Fingerprint(int eventId, string edition, string key, IReadOnlyList<ActivityRewardItem> items)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { eventId, edition, key, items })));
	}

	/// <summary>sa-1：把领取结果翻成一眼能看懂的原因，避免日志只有枚举名。</summary>
	internal static string Describe(ActivityClaimStatus status)
	{
		return status switch
		{
			ActivityClaimStatus.Applied => "applied",
			ActivityClaimStatus.Replayed => "replayed: already claimed, nothing granted twice",
			ActivityClaimStatus.Conflict => "conflict: not claimable now (condition unmet or reward undeliverable)",
			ActivityClaimStatus.Stale => "stale: activity state revision moved, retry the claim",
			ActivityClaimStatus.MailboxFull => "mailbox full: reply code 118, free mail space",
			ActivityClaimStatus.NotOwned => "not owned: character does not belong to this account",
			_ => status.ToString(),
		};
	}

	private Task ReplyAsync(GameConnectionState connection, int eventId, ActivityClaimStatus status, uint[] words, CancellationToken ct)
	{
		bool flag = (uint)status <= 1u;
		byte[] body = (flag ? ActivityEventCn115.Success(680, (uint)eventId, words) : ActivityEventCn115.Failure(680, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), (uint)eventId));
		return Send(connection, 1, 680, body, $"CN115 activity{eventId} reply {status}", ct);
	}

	private Task ReplySeasonAsync(GameConnectionState connection, ushort opcode, uint eventId, Cn115SeasonActivities.ClaimOutcome outcome, CancellationToken ct)
	{
		bool success = outcome.Status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;
		byte[] body = success
			? ActivityEventCn115.Success(opcode, eventId, ReadOnlySpan<uint>.Empty)
			: ActivityEventCn115.Failure(opcode, (ushort)((outcome.Status == ActivityClaimStatus.MailboxFull) ? 118 : 8), eventId);
		return Send(connection, 1, opcode, body, $"CN115 activity{eventId} reply {outcome.Status}", ct);
	}

	private static Task SendAsync(GameConnectionState connection, ushort notification, byte[] body, string description, CancellationToken ct)
	{
		return Send(connection, 0, notification, body, description, ct);
	}

	private static Task Send(GameConnectionState connection, byte category, ushort opcode, byte[] body, string description, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true)), description, ct);
	}
}
