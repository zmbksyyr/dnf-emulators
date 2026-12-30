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

public sealed partial class Cn115ActivityEvents
{
	private sealed class OnlineClock
	{
		public long Account;

		public long Character;

		public long Observed;
	}

	private sealed record AttendanceState(int Days, uint Claimed, string Last);

	private sealed record HoneyState(string Day, uint Today, uint Period, int DailyClaimed, int PeriodClaimed, uint DailyMask = 0, uint PeriodMask = 0);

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

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Func<int, string?>? ActivityName { get; set; }

	public Cn115SpecEvents? SpecEvents { get; set; }

	public Cn115PassEvents? Passes { get; set; }

	public Cn115EpicGrowthSimulator? Simulator { get; set; }

	public Cn115BoostUpPass? BoostUpPass { get; set; }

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
        var projectionOwnerR1680 = Cn110ProjectionIdentityR1680.Capture(connection, character);
        if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
		PvfActivityEventScripts current = scripts();
		PvfHoneyTimeScript pvfHoneyTimeScript = current?.HoneyTime;
		if ((object)pvfHoneyTimeScript != null && IsActive(313))
		{
			if (pvfHoneyTimeScript.AutoGet)
                await AutoClaimHoneyDailyAsync(connection, character, pvfHoneyTimeScript, ct);
            Cn110ActivityProjectionBatchR880 honeyLoginProjectionR900 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, 313, pvfHoneyTimeScript.Edition);
            await SendHoneyTimeAsync(connection, character.AccountId, pvfHoneyTimeScript, ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
            if (pvfHoneyTimeScript.AutoGet)
                store.AdvanceProjectionBatchR880(honeyLoginProjectionR900, 2, true, Now);
		}
		PvfAttendanceDailyScript pvfAttendanceDailyScript = current?.Attendance;
		if ((object)pvfAttendanceDailyScript != null && IsActive(331))
		{
			var (attendanceState, popup) = Attend(character, pvfAttendanceDailyScript);
            Cn110ActivityProjectionBatchR880 attendanceProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, 331, pvfAttendanceDailyScript.Edition);
			await SendAsync(connection, 1379, AttendanceDailyEventCn115.Build(popup, (uint)attendanceState.Days, States(attendanceState)), "CN115 activity331 attendance", ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
            store.AdvanceProjectionBatchR880(attendanceProjectionR880, 1, true, Now);
		}
		PvfPeriodConnectionScript pvfPeriodConnectionScript = current?.PeriodConnection;
		if ((object)pvfPeriodConnectionScript != null && IsActive(387) && character.Level >= pvfPeriodConnectionScript.LevelLimit)
		{
            Cn110ActivityProjectionBatchR880 connectionProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, 387, pvfPeriodConnectionScript.Edition);
			await SendConnectionAsync(connection, character.AccountId, pvfPeriodConnectionScript, anchor: true, ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
            store.AdvanceProjectionBatchR880(connectionProjectionR880, 1, true, Now);
		}
		Cn115PassEvents pass = Passes;
		Func<Task> passes = ((pass != null) ? ((Func<Task>)(() => pass.SendTownAsync(connection, character, ct))) : null);
		Cn115EpicGrowthSimulator egs = Simulator;
		Func<Task> func = ((egs != null) ? ((Func<Task>)(() => egs.SendTownAsync(connection, character, ct))) : null);
		Cn115SpecEvents specEvents = SpecEvents;
		if (specEvents != null)
		{
			await specEvents.SendTownAsync(connection, character, ct, passes, func);
		}
		else
		{
			if (func != null)
			{
				await func();
			}
			if (passes != null)
			{
				await passes();
			}
		}
		if (BoostUpPass != null && Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680))
		{
			await BoostUpPass.SendTownAsync(connection, character, ct);
		}
		if (IsActive(DestinyEventId) && character.Level >= 100 && Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680))
		{
			await SendDestinyStatusAsync(connection, character, ct);
		}
        // R800: no owner-wide projection cleanup; callbacks above confirm only sent editions.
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

	public async Task TickAsync(GameConnectionState connection, CancellationToken ct)
    {
        long previous = clocks.TryGetValue(connection, out OnlineClock? oldClock) ? oldClock.Observed : -1L;
        Tick(connection);
        if (previous < 0 || !clocks.TryGetValue(connection, out OnlineClock? current) ||
            current.Character == 0 || current.Observed <= previous ||
            connection.Session.State != SessionState.CharacterSelected ||
            connection.Cn115KeyMaterial is not { Length: 334 })
            return;

        PvfHoneyTimeScript? script = scripts()?.HoneyTime;
        if (script == null || !IsActive(313))
            return;
        CharacterRecord? character = characters.Find(current.Account, current.Character);
        if (character == null)
            return;
        if (script.AutoGet)
            await AutoClaimHoneyDailyAsync(connection, character, script, ct);
        // The client-local timer does not itself unlock the claim controls. Publish
        // authoritative time/claimed counts after each persisted clock flush.
        Cn110ActivityProjectionBatchR880 honeyTickProjectionR880 =
            store.CaptureProjectionBatchR880(character.AccountId, character.Id, 313, script.Edition);
        await SendHoneyTimeAsync(connection, current.Account, script, ct);
        if (script.AutoGet)
            store.AdvanceProjectionBatchR880(honeyTickProjectionR880, 2, true, Now);
    }

    private async Task AutoClaimHoneyDailyAsync(GameConnectionState connection, CharacterRecord character, PvfHoneyTimeScript script, CancellationToken ct)
    {
        if (!script.AutoGet) return;
        DateOnly day = Day(Now);
        PvfHoneyTimeScript.Tier[] tiers = script.Daily[WeekType(day)];
        ActivityEventRecord? replayRecord = store.Find(character.AccountId, 313);
        HoneyState replayState = Roll(Honey(replayRecord, script), day);
        await ReplayHoneySpecsR71AAsync(connection, character, script.Edition, replayState, tiers.Length, ct);
        int limit = Math.Min(tiers.Length, 32);
        for (int attempt = 0; attempt < limit; attempt++)
        {
            ActivityEventRecord? record = store.Find(character.AccountId, 313);
            HoneyState state = Roll(Honey(record, script), day);
            int unlocked = Math.Min(limit, PvfHoneyTimeScript.Unlocked(tiers, state.Today));
            uint currentMask = HoneyMask(state.DailyClaimed, state.DailyMask);
            int index = -1;
            for (int candidate = 0; candidate < unlocked; candidate++)
            {
                if ((currentMask & (1u << candidate)) == 0)
                {
                    index = candidate;
                    break;
                }
            }
            if (index < 0)
                break;
            uint updatedMask = currentMask | (1u << index);
            string key = $"daily:{state.Day}:{index}";
            ActivityRewardItem[] rewards = [tiers[index].Item];
            ActivityRewardMail? mail = Mail(character.AccountId, 313, script.Edition, key, ActivityName?.Invoke(313) ?? "", rewards);
            if (mail == null)
            {
                log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event313 auto claim item unavailable index={index}; entitlement preserved", connection.ConnectionId);
                break;
            }
            HoneyState updatedState = state with
            {
                DailyClaimed = BitOperations.PopCount(updatedMask),
                DailyMask = updatedMask
            };
            ActivityClaimStatus status = store.Claim(character.AccountId, character.Id, 313, script.Edition,
                record?.Revision ?? 0, JsonSerializer.Serialize(updatedState, Json),
                key, Fingerprint(313, script.Edition, key, rewards), mail, Now);
            if (status != ActivityClaimStatus.Applied)
            {
                log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event313 auto claim index={index} result={status}; eligibility retained unless committed", connection.ConnectionId);
                break;
            }
            log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event313 auto claim index={index} committed", connection.ConnectionId);
            await RecordHoneySpecR71AAsync(connection, character, state.Day, (uint)index, ct);
            store.AdvanceProjectionR119(character.AccountId, character.Id, 313,
                script.Edition, key, 1, Now);
        }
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
				uint num3 = (uint)Math.Min(Cn110ActivityReliefR1700.OnlineSeconds(num2 - num), val);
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
					uint num3 = (uint)Math.Min(seconds, connectionState.Seconds + Cn110ActivityReliefR1700.OnlineSeconds(num2 - num));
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
							case 4171u:
								if (opcode == 681)
								{
									await DestinyRequestAsync(connection, characterRecord, command, ct);
									return true;
								}
								break;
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
								if (opcode == 680 || opcode == 681)
								{
									PvfHoneyTimeScript pvfHoneyTimeScript = pvfActivityEventScripts?.HoneyTime;
									if ((object)pvfHoneyTimeScript != null && IsActive(313))
									{
										await HoneyTimeAsync(connection, characterRecord, pvfHoneyTimeScript, command.Word(0), command.Word(1), opcode, ct);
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
							case 2966u:
							{
								Cn115BoostUpPass boostUpPass = BoostUpPass;
								if (boostUpPass != null)
								{
									return await boostUpPass.HandleAsync(connection, characterRecord, opcode, command, ct);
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
        var projectionOwnerR1680 = Cn110ProjectionIdentityR1680.Capture(connection, character);
        if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
		ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 331);
		AttendanceState attendanceState = Attendance(activityEventRecord, script);
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		if (character.Level >= script.LevelLimit && day < (uint)attendanceState.Days && day < script.Days.Length && day < 32)
		{
			string text = $"day:{day}";
			string fingerprint = Fingerprint(331, script.Edition, text, script.Days[day].Items);
			if ((attendanceState.Claimed & (uint)(1 << (int)day)) == 0)
			{
				ActivityRewardMail activityRewardMail = Mail(character.AccountId, 331, script.Edition, text, script.MailTitle, script.Days[day].Items);
				status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 331, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(attendanceState with
				{
					Claimed = (attendanceState.Claimed | (uint)(1 << (int)day))
				}, Json), text, fingerprint, activityRewardMail, Now));
			}
			else
			{
				status = ReplayStatus(character.AccountId, character.Id, 331, script.Edition, text, fingerprint);
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event331 claim day={day} result={status}", connection.ConnectionId);
		AttendanceState attendanceState2 = Attendance(store.Find(character.AccountId, 331), script);
		string projectionKeyR440 = $"day:{day}";
		int projectionStageR440 = (uint)status <= 1u ? store.ProjectionStageR440(character.AccountId, character.Id, 331, script.Edition, projectionKeyR440) : -1;
		if (projectionStageR440 < 1)
		{
			await SendAsync(connection, 1379, AttendanceDailyEventCn115.Build(popup: false, (uint)attendanceState2.Days, States(attendanceState2)), "CN115 activity331 attendance", ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
			if ((uint)status <= 1u) store.AdvanceProjectionR119(character.AccountId, character.Id, 331, script.Edition, projectionKeyR440, 1, Now);
		}
		if (projectionStageR440 < 2)
		{
			await ReplyAsync(connection, 331, status, new uint[1] { day }, ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
			if ((uint)status <= 1u) store.AdvanceProjectionR119(character.AccountId, character.Id, 331, script.Edition, projectionKeyR440, 2, Now);
		}
		if ((uint)status <= 1u) store.CompleteProjectionR440(character.AccountId, character.Id, 331, script.Edition, projectionKeyR440, 2);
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

	private async Task HoneyTimeAsync(GameConnectionState connection, CharacterRecord character, PvfHoneyTimeScript script, uint group, uint index, ushort replyOpcode, CancellationToken ct)
	{
		var owner = Cn110ProjectionIdentityR1680.Capture(connection, character);
		bool CurrentOwner() => Cn110ProjectionIdentityR1680.Owns(connection, character, owner);
		if (!CurrentOwner()) return;
		FlushConnection(connection);
		if (group == 0)
		{
			await SendHoneyTimeAsync(connection, character.AccountId, script, ct);
			if (!CurrentOwner()) return;
			await ReplyAsync(connection, 313, ActivityClaimStatus.Applied, Array.Empty<uint>(), ct, replyOpcode);
			if (!CurrentOwner()) return;
			return;
		}
		ActivityEventRecord activityEventRecord = store.Find(character.AccountId, 313);
		DateOnly day = Day(Now);
		HoneyState honeyState = Roll(Honey(activityEventRecord, script), day);
		ActivityClaimStatus status = ActivityClaimStatus.Conflict;
		var (array, currentMask, seconds, text) = group switch
		{
			1u => (script.Daily[WeekType(day)], HoneyMask(honeyState.DailyClaimed, honeyState.DailyMask), honeyState.Today, $"daily:{honeyState.Day}:{index}"),
			2u => (script.Period, HoneyMask(honeyState.PeriodClaimed, honeyState.PeriodMask), honeyState.Period, $"period:{index}"),
			_ => (Array.Empty<PvfHoneyTimeScript.Tier>(), 0u, 0u, ""),
		};
		int unlocked = PvfHoneyTimeScript.Unlocked(array, seconds);
		if (group is 1u or 2u && index < 32u && index < (uint)array.Length && index < (uint)unlocked)
		{
			uint bit = 1u << (int)index;
			ActivityRewardItem[] items = new ActivityRewardItem[1] { array[index].Item };
			if ((currentMask & bit) == 0u)
			{
				uint updatedMask = currentMask | bit;
				int updatedCount = BitOperations.PopCount(updatedMask);
				HoneyState value = ((group == 1) ? honeyState with
				{
					DailyClaimed = updatedCount,
					DailyMask = updatedMask
				} : honeyState with
				{
					PeriodClaimed = updatedCount,
					PeriodMask = updatedMask
				});
				ActivityRewardMail activityRewardMail = Mail(character.AccountId, 313, script.Edition, text, ActivityName?.Invoke(313) ?? "", items);
				status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 313, script.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(value, Json), text, Fingerprint(313, script.Edition, text, items), activityRewardMail, Now));
			}
			else
			{
				status = ReplayStatus(character.AccountId, character.Id, 313, script.Edition, text, Fingerprint(313, script.Edition, text, items));
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event313 claim group={group} index={index} result={status}", connection.ConnectionId);
		int projectionStageR440 = (uint)status <= 1u ? store.ProjectionStageR440(character.AccountId, character.Id, 313, script.Edition, text) : -1;
		// Projection receipts recover interrupted delivery; they must not suppress a new live click.
		// The native callback identifies the daily/period group and the selected reward index.
		await SendHoneyTimeAsync(connection, character.AccountId, script, ct);
		if (!CurrentOwner()) return;
		await ReplyAsync(connection, 313, status, new uint[2] { group, index }, ct, replyOpcode);
		if (!CurrentOwner()) return;
		if ((uint)status <= 1u && projectionStageR440 < 1)
			store.AdvanceProjectionR119(character.AccountId, character.Id, 313, script.Edition, text, 1, Now);
		if ((uint)status <= 1u && projectionStageR440 < 2)
			store.AdvanceProjectionR119(character.AccountId, character.Id, 313, script.Edition, text, 2, Now);
        if (HoneySpecCommittedR71A(status) && projectionStageR440 < 3)
        {
            if (group == 1)
                await RecordHoneySpecR71AAsync(connection, character, honeyState.Day, index, ct);
                if (!CurrentOwner()) return;
            store.AdvanceProjectionR820(character.AccountId, character.Id, 313,
                script.Edition, text, 3, Now);
        }
		if ((uint)status <= 1u) store.CompleteProjectionR440(character.AccountId, character.Id, 313, script.Edition, text, 3);
	}

	private Task SendHoneyTimeAsync(GameConnectionState connection, long account, PvfHoneyTimeScript script, CancellationToken ct)
	{
		DateOnly day = Day(Now);
		HoneyState honeyState = Roll(Honey(store.Find(account, 313), script), day);
		uint today = honeyState.Today;
		uint period = honeyState.Period;
		uint dailyMask = HoneyMask(honeyState.DailyClaimed, honeyState.DailyMask);
		uint periodMask = HoneyMask(honeyState.PeriodClaimed, honeyState.PeriodMask);
		uint[] claimed = new uint[4]
		{
			(uint)BitOperations.PopCount(dailyMask),
			(uint)BitOperations.PopCount(periodMask),
			0u,
			0u
		};
		uint[] masks = new uint[4]
		{
			dailyMask,
			periodMask,
			0u,
			0u
		};
		byte[] body = HoneyTimeEventCn115.Build(new HoneyTimeEventCn115.State(today, period, claimed, (ushort)WeekType(day)), masks);
		return SendAsync(connection, 1294, body, "CN115 activity313 online time", ct);
	}

	private static uint HoneyMask(int claimedCount, uint mask)
	{
		if (mask != 0u)
		{
			return mask;
		}
		return claimedCount > 0 ? HoneyTimeEventCn115.Mask((uint)Math.Min(claimedCount, 32)) : 0u;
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
				DailyClaimed = 0,
				DailyMask = 0u
			};
		}
		return state;
	}

	private async Task ConnectionAsync(GameConnectionState connection, CharacterRecord character, PvfPeriodConnectionScript script, ActivityEventCn115.Command command, CancellationToken ct)
	{
		var owner = Cn110ProjectionIdentityR1680.Capture(connection, character);
		bool CurrentOwner() => Cn110ProjectionIdentityR1680.Owns(connection, character, owner);
		if (!CurrentOwner()) return;
		FlushConnection(connection);
		if (command.Word(0) == 1)
		{
			await SendConnectionAsync(connection, character.AccountId, script, anchor: true, ct);
			if (!CurrentOwner()) return;
			await ReplyAsync(connection, 387, ActivityClaimStatus.Applied, Array.Empty<uint>(), ct);
			if (!CurrentOwner()) return;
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
			if ((object)accumulated != null && count is > 0 and < 32 && BitOperations.PopCount(connectionState.Signed) >= count && (connectionState.Claimed & (uint)(1 << count)) == 0)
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
		else if (target >= 100)
		{
			int count = (int)(target - 100);
			PvfPeriodConnectionScript.Accumulated accumulated = ((command.Word(2) == target && script.ClickRewards) ? script.Rewards.FirstOrDefault((PvfPeriodConnectionScript.Accumulated r) => r.Count == count) : null);
			if ((object)accumulated != null && count > 0 && count < 32 && (connectionState.Claimed & (uint)(1 << count)) != 0)
			{
				ActivityRewardItem replayItem = accumulated.Item;
				status = ReplayStatus(character.AccountId, character.Id, 387, script.Edition, text, Fingerprint(387, script.Edition, text, new _003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(replayItem)));
			}
		}
		else
		{
			int week = (int)target;
			if (week >= 1 && week <= script.Weeks.Length && (connectionState.Signed & (uint)(1 << week)) != 0)
			{
				ActivityRewardItem replayItem = script.Weeks[week - 1].Item;
				status = ReplayStatus(character.AccountId, character.Id, 387, script.Edition, text, Fingerprint(387, script.Edition, text, new _003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(replayItem)));
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event387 claim {text} result={status}", connection.ConnectionId);
		int projectionStageR440 = (uint)status <= 1u ? store.ProjectionStageR440(character.AccountId, character.Id, 387, script.Edition, text) : -1;
		if (projectionStageR440 < 1)
		{
			await SendConnectionAsync(connection, character.AccountId, script, anchor: false, ct);
			if (!CurrentOwner()) return;
			if ((uint)status <= 1u) store.AdvanceProjectionR119(character.AccountId, character.Id, 387, script.Edition, text, 1, Now);
		}
		if (projectionStageR440 < 2)
		{
			await ReplyAsync(connection, 387, status, new uint[2] { 2u, target }, ct);
			if (!CurrentOwner()) return;
			if ((uint)status <= 1u) store.AdvanceProjectionR119(character.AccountId, character.Id, 387, script.Edition, text, 2, Now);
		}
		if ((uint)status <= 1u) store.CompleteProjectionR440(character.AccountId, character.Id, 387, script.Edition, text, 2);
	}

	public async Task SendPeriodConnectionAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		PvfPeriodConnectionScript? script = scripts()?.PeriodConnection;
		if (script != null && IsActive(387) && character.Level >= script.LevelLimit)
		{
			await SendConnectionAsync(connection, character.AccountId, script, anchor: false, ct);
		}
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

	// 1.0.6 L1098. The per-run receipt and progress use the same SQLite transaction.
	public async Task RecordWeekClearAsync(GameConnectionState connection, CharacterRecord character, QuestAdventureState run, bool settlementApplied, CancellationToken ct)
	{
		var profile = run.Profile;
		if (!settlementApplied || !run.Settled || profile.IsPractice || !profile.Ordinary || profile.IsTrainingRoom || profile.IsBoostUpTraining ||
			profile.MinimumLevel < (Passes?.RecommendedMinimumLevel ?? 115) || !IsActive(387) ||
			scripts()?.PeriodConnection is not { DungeonBonusSeconds: > 0 } script || character.Level < script.LevelLimit ||
			!Guid.TryParseExact(run.RunId, "N", out _)) return;
		long now = Now;
		var day = Day(now);
		for (int attempt = 0; attempt < 3; attempt++)
		{
			var record = store.Find(character.AccountId, 387);
			var state = Roll(Connection(record, script, day), day);
			if (state.Week < 1 || state.Week > script.Weeks.Length) return;
			uint limit = script.Weeks[state.Week - 1].Seconds;
			if (state.Seconds >= limit) return;
			uint seconds = (uint)Math.Min((long)limit, (long)state.Seconds + script.DungeonBonusSeconds);
			var updated = state with { Seconds = seconds, Reached = seconds == limit ? state.Reached | (1u << state.Week) : state.Reached };
			string claimKeyR149 = "clear:" + character.Id + ":" + run.RunId;
            var status = store.Claim(character.AccountId, character.Id, 387, script.Edition, record?.Revision ?? 0,
				JsonSerializer.Serialize(updated, Json), claimKeyR149, run.RunId, null, now);
			if (status == ActivityClaimStatus.Stale) continue;
			if ((uint)status <= 1u)
            {
                int projectionStageR500 = store.ProjectionStageR440(character.AccountId, character.Id, 387, script.Edition, claimKeyR149);
                if (projectionStageR500 < 1)
                {
					await SendConnectionAsync(connection, character.AccountId, script, false, ct);
                    store.AdvanceProjectionR119(character.AccountId, character.Id, 387, script.Edition, claimKeyR149, 1, now);
                }
                store.CompleteProjectionR440(character.AccountId, character.Id, 387, script.Edition, claimKeyR149, 1);
            }
			return;
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event387 clear contention for {run.RunId}", connection.ConnectionId);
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

	private Task ReplyAsync(GameConnectionState connection, int eventId, ActivityClaimStatus status, uint[] words, CancellationToken ct, ushort replyOpcode = 680)
	{
		bool flag = (uint)status <= 1u;
		byte[] body = (flag ? ActivityEventCn115.Success(replyOpcode, (uint)eventId, words) : ActivityEventCn115.Failure(replyOpcode, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), (uint)eventId));
		return Send(connection, 1, replyOpcode, body, $"CN115 activity{eventId} reply {status}", ct);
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
