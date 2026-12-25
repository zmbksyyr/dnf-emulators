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

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ActivityEvents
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

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Func<int, string?>? ActivityName { get; init; }

	public Cn115SpecEvents? SpecEvents { get; init; }

	public Cn115PassEvents? Passes { get; init; }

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

	private bool IsActive(int id)
	{
		return active().Contains((ushort)id);
	}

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
		return (dayOfWeek == DayOfWeek.Sunday || dayOfWeek == DayOfWeek.Saturday) ? 1 : 0;
	}

	public async Task SendLoginAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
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

	public async Task<bool> HandleAsync(GameConnectionState connection, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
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
							Cn115SpecEvents specEvents = SpecEvents;
							flag = specEvents != null;
							if (flag)
							{
								flag = await specEvents.HandleAsync(connection, characterRecord, opcode, command, ct);
							}
							return flag;
						}
					}
				}
			}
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
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event331 claim day={day} result={status}", connection.ConnectionId);
		AttendanceState attendanceState2 = Attendance(store.Find(character.AccountId, 331), script);
		await SendAsync(connection, 1379, AttendanceDailyEventCn115.Build(popup: false, (uint)attendanceState2.Days, States(attendanceState2)), "CN115 activity331 attendance", ct);
		await ReplyAsync(connection, 331, status, new uint[1] { day }, ct);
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
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event313 claim group={group} index={index} result={status}", connection.ConnectionId);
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
			ActivityRewardMail activityRewardMail = Mail(character.AccountId, 387, script.Edition, text, title, new _003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(activityRewardItem));
			status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 387, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(value, Json), text, Fingerprint(387, script.Edition, text, new _003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(activityRewardItem)), activityRewardMail, Now));
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event387 claim {text} result={status}", connection.ConnectionId);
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
			IReadOnlyList<MailAttachment> readOnlyList = plan(item.Item, item.Count);
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				return null;
			}
			list.AddRange(readOnlyList);
		}
		return new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"activity|{account}|{eventId}|{edition}|{key}")).AsSpan(0, 16)), Sender(title, eventId), list, checked(Now + 2592000));
	}

	public static Func<uint, uint, IReadOnlyList<MailAttachment>?> Planner(Cn115ShopInventory delivery)
	{
		return (uint item, uint count) => delivery.Plan(Array.Empty<InventoryItemRecord>(), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((item, count)))?.NewItems.Select((CashShopDelivery row) => new MailAttachment(row.Item, ((object)delivery.Stackable(row.Item) == null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(6)), row.State, row.Sockets, row.Auxiliary)).ToArray();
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

	private Task ReplyAsync(GameConnectionState connection, int eventId, ActivityClaimStatus status, uint[] words, CancellationToken ct)
	{
		bool flag = (uint)status <= 1u;
		byte[] body = (flag ? ActivityEventCn115.Success(680, (uint)eventId, words) : ActivityEventCn115.Failure(680, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), (uint)eventId));
		return Send(connection, 1, 680, body, $"CN115 activity{eventId} reply {status}", ct);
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
