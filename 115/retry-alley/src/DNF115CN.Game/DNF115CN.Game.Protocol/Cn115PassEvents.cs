using System;
using System.Collections.Concurrent;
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
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115PassEvents
{
	private sealed record Daily(long Count, bool Done);

	private sealed record Ledger(string Day, int Used);

	private sealed class State
	{
		public int Tier { get; set; }

		public long Exp { get; set; }

		public int Day { get; set; } = -1;

		public Dictionary<int, Daily> Daily { get; set; } = new Dictionary<int, Daily>();

		public int Week { get; set; } = -1;

		public Dictionary<int, long> Repeat { get; set; } = new Dictionary<int, long>();

		public Dictionary<int, Daily> Season { get; set; } = new Dictionary<int, Daily>();

		public long WeekExp { get; set; }

		public int LoginDay { get; set; } = -1;

		public Dictionary<long, Ledger> Fatigue { get; set; } = new Dictionary<long, Ledger>();

		public ulong Free { get; set; }

		public ulong Paid { get; set; }
	}

	public const int LoginMission = 30;

	public const int FatigueMission = 3;

	public const int DungeonMission = 0;

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	/// <summary>已经写过 ACTIVITY-RAW 的期号（每期一条，避免刷屏）。</summary>
	private readonly ConcurrentDictionary<int, bool> reported = new ConcurrentDictionary<int, bool>();

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<PvfPassEvents?> scripts;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public int RecommendedMinimumLevel { get; init; } = 115;

	public Func<long, long, CharacterFatigueState?>? FatigueLedger { get; init; }

	public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private readonly Cn115ActivityTimeContext timeContext = new();
    private DateTimeOffset Now => timeContext.Current ?? Clock.GetUtcNow();

	public Cn115PassEvents(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfPassEvents?> scripts, Func<IReadOnlyCollection<ushort>> active, Cn115FatigueOptions day, IProtocolLog log)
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

	private string GameDay(DateTimeOffset now)
	{
		return (now.ToOffset(offset) - reset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public PvfPassEvent? ActivePass()
	{
		IReadOnlyCollection<ushort> source = active();
		if (!source.Contains<ushort>(PvfPassEvents.System))
		{
			return null;
		}
		// 2763/2764/2765 都是同一套 PassEventSystem 的「期」：只按 GM 打开的期 + 活动期选当期，
		// 不再硬编码 2763（旧实现要求 2762+2763 同时打开且只认 2763，导致第二/三期永远不响应）。
		PvfPassEvent? season = scripts()?.Season(Now, (int id) => source.Contains((ushort)id));
		Report(season);
		return season;
	}

	/// <summary>每期只落一条 ACTIVITY-RAW：哪一期被选中、活动期、等级上限、奖励条数、证书道具。</summary>
	private void Report(PvfPassEvent? pass)
	{
		if ((object)pass == null || !reported.TryAdd(pass.Event, true))
		{
			return;
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY-RAW", $"pass season event{pass.Event} edition={pass.Edition} levels={pass.MaximumLevel} max_exp={pass.MaximumExp} rewards={pass.Rewards.Length} missions={pass.Missions.Length} certificate={pass.Certificate} season={pass.SeasonStart:yyyy-MM-dd}..{pass.SeasonEnd:yyyy-MM-dd}");
	}

	private (ActivityEventRecord? Record, State State) Load(long account, PvfPassEvent pass)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, pass.Event);
		return (Record: activityEventRecord, State: (activityEventRecord?.Edition == pass.Edition) ? (JsonSerializer.Deserialize<State>(activityEventRecord.State, Json) ?? new State()) : new State());
	}

	private bool Update(long account, PvfPassEvent pass, Func<State, bool> change)
	{
		for (int i = 0; i < 3; i++)
		{
			var (activityEventRecord, state) = Load(account, pass);
			if (!change(state))
			{
				return false;
			}
			if (store.Save(account, pass.Event, pass.Edition, activityEventRecord?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now.ToUnixTimeSeconds()))
			{
				return true;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{pass.Event} progress for account {account} lost three concurrent updates");
		return false;
	}

	private bool Roll(State state, PvfPassEvent pass)
	{
		int num = pass.DayIndex(Now);
        if (num < 0) return false;
		int num2 = ((num < 0) ? (-1) : (num / 7));
		bool result = false;
		if (state.Day != num)
		{
			state.Day = num;
			state.Daily = new Dictionary<int, Daily>();
			result = true;
		}
		if (state.Week != num2)
		{
			state.Week = num2;
			state.Repeat = new Dictionary<int, long>();
			state.WeekExp = 0L;
			result = true;
		}
		return result;
	}

	private static long Grant(State state, PvfPassEvent pass, long exp)
	{
		long num = Math.Clamp(Math.Min(pass.CapFor(state.Week), pass.MaximumExp) - state.Exp, 0L, exp);
		state.Exp += num;
		state.WeekExp += num;
		return num;
	}

	private static bool Advance(State state, PvfPassEvent pass, int type, long amount)
	{
		bool result = false;
		foreach (PvfPassEvent.Mission item in from m in pass.DailyFor(state.Day).Select(pass.Find).OfType<PvfPassEvent.Mission>()
			where m.Type == type
			select m)
		{
			Daily daily = state.Daily.GetValueOrDefault(item.Id) ?? new Daily(0L, Done: false);
			if (!daily.Done)
			{
				long num = daily.Count + amount;
				state.Daily[item.Id] = new Daily(num, num >= item.Goal);
				if (num >= item.Goal)
				{
					Grant(state, pass, item.Exp);
				}
				result = true;
			}
		}
		foreach (PvfPassEvent.Mission item2 in from m in pass.RepeatFor(state.Week).Select(pass.Find).OfType<PvfPassEvent.Mission>()
			where m.Type == type
			select m)
		{
			long num2;
			for (num2 = state.Repeat.GetValueOrDefault(item2.Id) + amount; num2 >= item2.Goal; num2 -= item2.Goal)
			{
				Grant(state, pass, item2.Exp);
			}
			state.Repeat[item2.Id] = num2;
			result = true;
		}
		foreach (PvfPassEvent.Mission item3 in from id in pass.SeasonMissions
			where id != 0
			select pass.Find(id) into m
			where m != null && m.Type == type
			select m)
		{
			Daily current = state.Season.GetValueOrDefault(item3.Id) ?? new Daily(0L, Done: false);
			if (!current.Done)
			{
				long count = current.Count + amount;
				state.Season[item3.Id] = new Daily(count, count >= item3.Goal);
				if (count >= item3.Goal)
				{
					Grant(state, pass, item3.Exp);
				}
				result = true;
			}
		}
		return result;
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		PvfPassEvent pass = ActivePass();
		if ((object)pass == null)
		{
			return;
		}
		Update(character.AccountId, pass, delegate(State state)
		{
			bool flag = Roll(state, pass);
			if (state.Day >= 0 && state.LoginDay != state.Day)
			{
				state.LoginDay = state.Day;
				Advance(state, pass, 30, 1L);
				flag = true;
			}
			return Observe(state, pass, character.AccountId, character.Id).Changed | flag;
		});
		State saved = Load(character.AccountId, pass).State;
		await SendStateAsync(connection, pass, saved, ct);
		await SendMissionsAsync(connection, pass, saved, ct);
		await SendRewardsAsync(connection, pass, saved, ct);
	}

	public Task SendStateAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,account,connection.Session.SelectedCharacterId ?? 0);
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent == null)
		{
			return Task.CompletedTask;
		}
		return SendStateAsync(connection, pvfPassEvent, Load(account, pvfPassEvent).State, ct);
	}

	public async Task SendEventsAsync(GameConnectionState connection, long account, IEnumerable<int> eventIds, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,account,connection.Session.SelectedCharacterId ?? 0);
		PvfPassEvents? all = scripts();
		if (all == null)
		{
			return;
		}
		IReadOnlyCollection<ushort> enabled = active();
        if (!enabled.Contains((ushort)PvfPassEvents.System)) return;
		foreach (int eventId in eventIds.Distinct())
		{
			PvfPassEvent? pass = all.Find(eventId);
			if (pass == null || !enabled.Contains((ushort)eventId) || pass.DayIndex(Now) < 0)
			{
				continue;
			}
			State state = Load(account, pass).State;
			await SendStateAsync(connection, pass, state, ct);
			await SendMissionsAsync(connection, pass, state, ct);
			await SendRewardsAsync(connection, pass, state, ct);
		}
	}

	private Task SendStateAsync(GameConnectionState connection, PvfPassEvent pass, State state, CancellationToken ct)
	{
		var (level, num) = pass.LevelOf(state.Exp);
		if (PassStatePush.Mode == 0)
		{
			// 只对拍不发：PASS-STATE-RAW 由 SendMissionsAsync 统一打（它能看到三段行块）。
			return Task.CompletedTask;
		}
		byte[] body = (PassStatePush.LegacyBodies
			? PassEventCn115.BuildState((uint)pass.Event, (byte)state.Tier, (uint)level, (uint)num)
			: PassStateFrame.State((uint)pass.Event, (byte)state.Tier, (uint)level, (ulong)num));
		return Send(connection, 0, 2996, body, $"CN115 activity{pass.Event} pass state {body.Length}B", ct);
	}

	private Task SendMissionsAsync(GameConnectionState connection, PvfPassEvent pass, State state, CancellationToken ct)
	{
		State current = Rolled(state, pass);
		PassStateFrame.Row[] daily = pass.DailyFor(current.Day).Take(PassStateFrame.DailySlots).Select(delegate(int id)
		{
			Daily valueOrDefault = current.Daily.GetValueOrDefault(id);
			return ((object)valueOrDefault == null) ? new PassStateFrame.Row((ushort)id, 0u, Completed: false) : new PassStateFrame.Row((ushort)id, (uint)Math.Min(valueOrDefault.Count, 4294967295L), valueOrDefault.Done);
		})
			.ToArray();
		PassStateFrame.RepeatRow[] repeat = (from id in pass.RepeatFor(current.Week).Take(PassStateFrame.RepeatSlots)
			select new PassStateFrame.RepeatRow((ushort)id, (ulong)Math.Min(current.Repeat.GetValueOrDefault(id), 9223372036854775807L))).ToArray();
		PassStateFrame.Row[] season = pass.SeasonMissions
			.Where(id => id != 0)
			.Take(PassStateFrame.SeasonSlots)
			.Select(id =>
			{
				Daily? value = current.Season.GetValueOrDefault(id);
				return new PassStateFrame.Row((ushort)id, (uint)Math.Min(value?.Count ?? 0L, uint.MaxValue), value?.Done ?? false);
			})
			.ToArray();
		uint weekExp = (uint)Math.Min(current.WeekExp, 4294967295L);
		uint weekCap = (uint)pass.CapFor(Math.Max(current.Week, 0));
		(int Level, long Exp) levelOf = pass.LevelOf(current.Exp);
		ulong free = MaskState(state.Free, 0);
		ulong paid = ((state.Tier == 1) ? MaskState(state.Paid, 1) : state.Paid);
		PassStatePush.Report(pass, current.Day, current.Week, (byte)state.Tier, levelOf.Level, levelOf.Exp, current.Exp, weekExp, weekCap, daily, season, repeat, free, paid, log, connection.ConnectionId);
		if (PassStatePush.Mode == 0)
		{
			return Task.CompletedTask;
		}
		byte[] body = (PassStatePush.LegacyBodies
			? PassEventCn115.BuildMissions((uint)pass.Event, weekExp, weekCap, LegacyDaily(daily), LegacyRepeat(repeat))
			: PassStateFrame.Missions((uint)pass.Event, weekExp, weekCap, daily, season, repeat));
		return Send(connection, 0, 2997, body, $"CN115 activity{pass.Event} pass missions {body.Length}B", ct);
		// 已领取位是按“该等级有奖励”推出的：没有奖励的等级视作已领，避免面板出现空领取位。
		ulong MaskState(ulong claimed, int tier)
		{
			int level = pass.LevelOf(state.Exp).Level;
			for (int i = 1; i <= level; i++)
			{
				if ((object)pass.RewardFor(i, tier) == null)
				{
					claimed |= (ulong)(1L << i - 1);
				}
			}
			return claimed;
		}
		static PassEventCn115.Row[] LegacyDaily(PassStateFrame.Row[] rows)
		{
			return rows.Select((PassStateFrame.Row r) => new PassEventCn115.Row(r.Mission, r.Progress, r.Completed)).ToArray();
		}
		static PassEventCn115.Row[] LegacyRepeat(PassStateFrame.RepeatRow[] rows)
		{
			return rows.Select((PassStateFrame.RepeatRow r) => new PassEventCn115.Row(r.Mission, (uint)Math.Min(r.Progress, 4294967295UL), Completed: false)).ToArray();
		}
	}

	private State Rolled(State state, PvfPassEvent pass)
	{
		State state2 = JsonSerializer.Deserialize<State>(JsonSerializer.Serialize(state, Json), Json);
		Roll(state2, pass);
		return state2;
	}

	private Task SendRewardsAsync(GameConnectionState connection, PvfPassEvent pass, State state, CancellationToken ct)
	{
		int level = pass.LevelOf(state.Exp).Level;
		if (PassStatePush.Mode == 0)
		{
			return Task.CompletedTask;
		}
		ulong free = Mask(state.Free, 0);
		ulong paid = ((state.Tier == 1) ? Mask(state.Paid, 1) : state.Paid);
		byte[] body = (PassStatePush.LegacyBodies
			? PassEventCn115.BuildRewards((uint)pass.Event, free, paid)
			: PassStateFrame.Rewards((uint)pass.Event, free, paid));
		return Send(connection, 0, 2998, body, $"CN115 activity{pass.Event} pass rewards {body.Length}B", ct);
		ulong Mask(ulong claimed, int tier)
		{
			for (int i = 1; i <= level; i++)
			{
				if ((object)pass.RewardFor(i, tier) == null)
				{
					claimed |= (ulong)(1L << i - 1);
				}
			}
			return claimed;
		}
	}

	private (bool Changed, bool Advanced) Observe(State state, PvfPassEvent pass, long account, long character)
	{
		CharacterFatigueState characterFatigueState = FatigueLedger?.Invoke(account, character);
		if ((object)characterFatigueState == null)
		{
			return (Changed: false, Advanced: false);
		}
		string today = GameDay(Now);
		Ledger valueOrDefault = state.Fatigue.GetValueOrDefault(character);
		int num = ((characterFatigueState.Day == today) ? characterFatigueState.Used : 0);
		if ((object)valueOrDefault != null && valueOrDefault.Day == today && valueOrDefault.Used == num)
		{
			return (Changed: false, Advanced: false);
		}
		int num2 = num - ((valueOrDefault?.Day == today) ? valueOrDefault.Used : 0);
		state.Fatigue[character] = new Ledger(today, num);
		long[] array = (from f in state.Fatigue
			where f.Value.Day != today
			select f.Key).ToArray();
		foreach (long key in array)
		{
			state.Fatigue.Remove(key);
		}
		return (Changed: true, Advanced: num2 > 0 && Advance(state, pass, 3, num2));
	}

	public async Task ObserveFatigueAsync(GameConnectionState connection, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,connection.Session.AccountId ?? 0,connection.Session.SelectedCharacterId ?? 0);
		PvfPassEvent pass = ActivePass();
		if ((object)pass == null)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (accountId.HasValue)
		{
			long character = accountId.GetValueOrDefault();
			long exp = Load(account, pass).State.Exp;
			bool progressed = false;
			Update(account, pass, delegate(State state)
			{
				bool num = Roll(state, pass);
				(bool Changed, bool Advanced) tuple = Observe(state, pass, account, character);
				bool item = tuple.Changed;
				bool item2 = tuple.Advanced;
				progressed = item2;
				return num | item;
			});
			if (progressed)
			{
				await PushAsync(connection, pass, account, exp, ct);
			}
		}
	}

	public async Task RecordDungeonAsync(GameConnectionState connection, CharacterRecord character, QuestAdventureProfile profile, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		PvfPassEvent pass = ActivePass();
		if ((object)pass != null && profile.Ordinary && profile.MinimumLevel >= RecommendedMinimumLevel)
		{
			long exp = Load(character.AccountId, pass).State.Exp;
			bool counted = false;
			Update(character.AccountId, pass, delegate(State state)
			{
				bool num = Roll(state, pass);
				counted = Advance(state, pass, 0, 1L);
				return num | counted;
			});
			if (counted)
			{
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pass.Event} recommended dungeon {profile.Id} counted", connection.ConnectionId);
				await PushAsync(connection, pass, character.AccountId, exp, ct);
			}
		}
	}

	private async Task PushAsync(GameConnectionState connection, PvfPassEvent pass, long account, long before, CancellationToken ct)
	{
		State state = Load(account, pass).State;
		if (state.Exp != before)
		{
			await SendStateAsync(connection, pass, state, ct);
		}
		await SendMissionsAsync(connection, pass, state, ct);
		if (state.Exp != before && pass.LevelOf(state.Exp).Level != pass.LevelOf(before).Level)
		{
			await SendRewardsAsync(connection, pass, state, ct);
		}
	}

	public async Task HandleClaimAsync(GameConnectionState connection, CharacterRecord character, ReadOnlyMemory<byte> body, CancellationToken ct)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,character.AccountId,character.Id);
		PassEventCn115.Claim claim = PassEventCn115.ParseClaim(body.Span);
		// 领取按帧里自带的 event 反查那一期：2763/2764/2765 是同一套系统的不同期，
		// 只认「当期」会把另外两期的真实领取全拒掉（旧实现的行为）。
		PvfPassEvent? pvfPassEvent = scripts()?.Find((int)claim.Event);
		if ((object)pvfPassEvent == null || !active().Contains((ushort)PvfPassEvents.System) || !active().Contains((ushort)pvfPassEvent.Event) || pvfPassEvent.DayIndex(Now) < 0)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C2486 event={claim.Event} is not an active pass season: refused", connection.ConnectionId);
			await Send(connection, 1, 2486, PassEventCn115.BuildReply(granted: false), "CN115 pass claim refused", ct);
			return;
		}
		int granted = 0;
		ActivityClaimStatus activityClaimStatus = ActivityClaimStatus.Conflict;
		State item = Load(character.AccountId, pvfPassEvent).State;
		int item2 = pvfPassEvent.LevelOf(item.Exp).Level;
		byte tier = claim.Tier;
		bool flag = (uint)tier <= 1u;
		if (flag && (claim.Tier == 0 || item.Tier == 1) && claim.Level >= 1)
		{
			IEnumerable<int> enumerable2;
			if (!claim.All)
			{
				if (claim.Level > item2)
				{
					IEnumerable<int> enumerable = Array.Empty<int>();
					enumerable2 = enumerable;
				}
				else
				{
					IEnumerable<int> enumerable = new global::_003C_003Ez__ReadOnlySingleElementList<int>((int)claim.Level);
					enumerable2 = enumerable;
				}
			}
			else
			{
				enumerable2 = Enumerable.Range(1, (int)Math.Min(claim.Level, (uint)item2));
			}
			foreach (int item3 in enumerable2)
			{
				PvfPassEvent.Reward reward = pvfPassEvent.RewardFor(item3, claim.Tier);
				if ((object)reward != null)
				{
					activityClaimStatus = Claim(character, pvfPassEvent, claim.Tier, item3, reward);
					switch (activityClaimStatus)
					{
					case ActivityClaimStatus.Applied:
						granted++;
						break;
					case ActivityClaimStatus.Replayed:
					case ActivityClaimStatus.Conflict:
						break;
					default:
						goto end_IL_0247;
					}
				}
				continue;
				end_IL_0247:
				break;
			}
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pvfPassEvent.Event} claim tier={claim.Tier} level={claim.Level} all={claim.All} paid={granted} last={activityClaimStatus}", connection.ConnectionId);
		await SendRewardsAsync(connection, pvfPassEvent, Load(character.AccountId, pvfPassEvent).State, ct);
		await Send(connection, 1, 2486, PassEventCn115.BuildReply(granted > 0), "CN115 pass claim reply", ct);
	}

    // [SERVER_POLICY] The local panel uses the same edition, unlocks, reward mask and
    // delivery transaction as the regular pass. Level zero only refreshes the open season.
    internal int ApplyPanel(CharacterRecord character, RawTransfer1769Request request)
    {
        var pass = ActivePass() ?? throw new InvalidDataException("No enabled battle pass season");
        int tier = request.Raw1;
        int level = checked((int)request.Raw3);
        if (tier > 1 || request.Raw2 > 1 || level > pass.MaximumLevel || level > 64)
            throw new InvalidDataException("Invalid pass selection");
        if (level == 0)
        {
            if (tier != 0 || request.Raw2 != 0) throw new InvalidDataException("Invalid pass refresh");
            return pass.Event;
        }
        var state = Load(character.AccountId, pass).State;
        if ((tier == 1 && state.Tier != 1) || level > pass.LevelOf(state.Exp).Level)
            throw new InvalidDataException("Pass reward not unlocked");
        bool granted = false;
        for (int n = request.Raw2 == 0 ? level : 1; n <= level; ++n)
        {
            var reward = pass.RewardFor(n, tier);
            if (reward != null && Claim(character, pass, tier, n, reward, requireCurrentSeason: true) == ActivityClaimStatus.Applied)
                granted = true;
        }
        if (!granted) throw new InvalidDataException("Pass rewards unavailable or already claimed");
        return pass.Event;
    }

	private ActivityClaimStatus Claim(CharacterRecord character, PvfPassEvent pass, int tier, int level, PvfPassEvent.Reward reward, bool requireCurrentSeason = false)
	{
		for (int i = 0; i < 3; i++)
		{
			(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pass);
			ActivityEventRecord item = tuple.Record;
			State item2 = tuple.State;
            if (requireCurrentSeason && (ActivePass() is not { } activePass || activePass.Event != pass.Event
                || activePass.Edition != pass.Edition || level > pass.LevelOf(item2.Exp).Level || (tier == 1 && item2.Tier != 1)))
                return ActivityClaimStatus.Conflict;
			ulong num = (ulong)(1L << level - 1);
			if ((((tier == 0) ? item2.Free : item2.Paid) & num) != 0L)
			{
				return ActivityClaimStatus.Conflict;
			}
			if (tier == 0)
			{
				item2.Free |= num;
			}
			else
			{
				item2.Paid |= num;
			}
			string text = $"{((tier == 0) ? "free" : "paid")}:{level}";
			IReadOnlyList<MailAttachment> readOnlyList = plan(reward.Item, reward.Count);
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				return ActivityClaimStatus.Conflict;
			}
			ActivityRewardMail mail = new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"pass|{character.AccountId}|{pass.Event}|{pass.Edition}|{text}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(pass.Title, pass.Event), readOnlyList, checked(Now.ToUnixTimeSeconds() + 2592000));
			ActivityClaimStatus activityClaimStatus = store.Claim(character.AccountId, character.Id, pass.Event, pass.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
			{
				Event = pass.Event,
				Edition = pass.Edition,
				key = text,
				reward = reward
			}))), mail, Now.ToUnixTimeSeconds());
			if (activityClaimStatus != ActivityClaimStatus.Stale)
			{
				return activityClaimStatus;
			}
		}
		return ActivityClaimStatus.Stale;
	}

#nullable enable annotations
    // [SERVER_POLICY] Only server-owned terminal transitions qualify. Weekly content groups are
    // not map IDs: intermediate rooms, regular clears, reward reads and other eras never qualify.
    public ActivityStateGrant? BuildTerminalMissionGrant(SpecialDungeonOwner owner, MissionDungeonKind kind,
        string content, string runId, string rulesHash, long nowMs)
    {
        if (owner.Account <= 0 || owner.Character <= 0 || nowMs <= 0 || string.IsNullOrWhiteSpace(rulesHash) ||
            !Guid.TryParseExact(runId, "N", out var run) || run == Guid.Empty) return null;
        var (slot, type) = (kind, content) switch
        {
            (MissionDungeonKind.Higher, "azure-main") => (13, 109),
            (MissionDungeonKind.Legion, "legion:Apocalypse" or "legion:Venus Legion") => (14, 112),
            (MissionDungeonKind.Raid, "modern-raid:12" or "modern-raid:13" or "modern-raid:14" or "modern-raid:15") => (15, 113),
            _ => (0, 0)
        };
        if (slot == 0) return null;
        var instant = IsolatedFixtureUtc?.Invoke(owner.Account, owner.Character) ?? DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        using var operation = timeContext.Enter((_, _) => instant, owner.Account, owner.Character);
        if (ActivePass() is not { Event: 2763 } pass) return null;
        int day = pass.DayIndex(instant);
        if (day < 0 || !pass.RepeatFor(day / 7).Contains(slot) || pass.Find(slot) is not
            { Weekly: true, Item: 0, Targets: null, Goal: 1, Exp: > 0 } mission || mission.Type != type) return null;
        // The run is the durable identity, not the current day. A cross-day retry must not earn again.
        string key = $"terminal:{run:N}";
        string material = FormattableString.Invariant($"{pass.Edition}|{key}|{owner.Account}|{owner.Character}|{content}|{rulesHash}|{slot}|{type}");
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new ActivityStateGrant(pass.Event, pass.Edition, json =>
        {
            using var commitTime = timeContext.Enter((_, _) => instant, owner.Account, owner.Character);
            var state = json == null ? new State() : JsonSerializer.Deserialize<State>(json, Json)
                ?? throw new InvalidDataException("Invalid terminal pass state");
            Roll(state, pass);
            if (state.Day != day || !Advance(state, pass, type, 1))
                throw new InvalidDataException("Missing terminal repeat mission");
            return JsonSerializer.Serialize(state, Json);
        }, key, fingerprint) { RequireMatchingEdition = true };
    }

    // [SERVER_POLICY] Only freshly completed daily slots count, including a completed Limit slot.
    // The authoritative event transaction supplies both the key and its isolated or real timestamp.
    public ActivityStateGrant? BuildDailyMissionGrant(long account, long character, string sourceKey,
        int dailyCompleted, int weeklyCompleted, long nowMs)
    {
        if (account <= 0 || character <= 0 || string.IsNullOrWhiteSpace(sourceKey) ||
            dailyCompleted is < 1 or > 4 || weeklyCompleted < 0 || nowMs < 0) return null;
        var instant = DateTimeOffset.FromUnixTimeMilliseconds(nowMs);
        using var operation = timeContext.Enter((_, _) => instant, account, character);
        var pass = ActivePass();
        if (pass is not { Event: 2763 }) return null;
        int day = pass.DayIndex(instant);
        if (day < 0 || !pass.RepeatFor(day / 7).Contains(12) ||
            pass.Find(12) is not { Type: 70, Weekly: true, Item: 0, Goal: > 0, Exp: > 0 }) return null;
        static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
        string key = FormattableString.Invariant($"df:daily:{character}:{day}:{Digest(sourceKey)}");
        string fingerprint = Digest(FormattableString.Invariant($"{pass.Edition}|{key}|completed={dailyCompleted}"));
        return new ActivityStateGrant(pass.Event, pass.Edition, json =>
        {
            using var commitTime = timeContext.Enter((_, _) => instant, account, character);
            var state = json == null ? new State() : JsonSerializer.Deserialize<State>(json, Json)
                ?? throw new InvalidDataException("Invalid daily pass state");
            Roll(state, pass);
            if (state.Day != day || !Advance(state, pass, 70, dailyCompleted))
                throw new InvalidDataException("Missing authored weekly pass mission");
            return JsonSerializer.Serialize(state, Json);
        }, key, fingerprint) { RequireMatchingEdition = true };
    }

#nullable restore annotations
	public ActivityStateGrant? PaidTier(uint item)
	{
		PvfPassEvent? pvfPassEvent = PaidPass(item);
		if ((object)pvfPassEvent == null)
		{
			return null;
		}
		return new ActivityStateGrant(pvfPassEvent.Event, pvfPassEvent.Edition, delegate(string? json)
		{
			State state = ((json == null) ? new State() : (JsonSerializer.Deserialize<State>(json, Json) ?? new State()));
			if (state.Tier == 1)
			{
				return (string?)null;
			}
			state.Tier = 1;
			ApplyPurchaseMission(state, pvfPassEvent, item);
			return JsonSerializer.Serialize(state, Json);
		});
	}

	/// <summary>PVF type=123 pass missions complete on a successful purchase of their authored item.</summary>
	public IReadOnlyList<ActivityStateGrant> PurchaseMissionGrants(uint item, int? excludedEvent = null)
	{
		PvfPassEvents? all = scripts();
		if (all == null || item == 0)
		{
			return Array.Empty<ActivityStateGrant>();
		}
		IReadOnlyCollection<ushort> enabled = active();
		return all.Passes
			.Where(pass => pass.Event != excludedEvent && enabled.Contains((ushort)pass.Event) && HasPurchaseMission(pass, item))
			.Select(pass => new ActivityStateGrant(pass.Event, pass.Edition, json =>
			{
				State state = json == null ? new State() : JsonSerializer.Deserialize<State>(json, Json) ?? new State();
				ApplyPurchaseMission(state, pass, item);
				return JsonSerializer.Serialize(state, Json);
			}))
			.ToArray();
	}

	private static bool HasPurchaseMission(PvfPassEvent pass, uint item)
	{
		return pass.SeasonMissions.Any(id => id != 0 && pass.Find(id) is PvfPassEvent.Mission mission && mission.Type == 123 && mission.Item == item);
	}

	private static bool ApplyPurchaseMission(State state, PvfPassEvent pass, uint item)
	{
		bool matched = false;
		state.Season ??= new Dictionary<int, Daily>();
		foreach (int id in pass.SeasonMissions.Where(id => id != 0))
		{
			PvfPassEvent.Mission? mission = pass.Find(id);
			if (mission == null || mission.Type != 123 || mission.Item != item)
			{
				continue;
			}
			matched = true;
			Daily current = state.Season.GetValueOrDefault(id) ?? new Daily(0L, Done: false);
			if (current.Done)
			{
				continue;
			}
			long count = checked(current.Count + 1);
			bool done = count >= mission.Goal;
			state.Season[id] = new Daily(count, done);
			if (done)
			{
				Grant(state, pass, mission.Exp);
			}
		}
		return matched;
	}

	public bool OwnsPaidTier(long account, uint item)
	{
		PvfPassEvent? pass = PaidPass(item);
		return pass != null && Load(account, pass).State.Tier == 1;
	}

	public bool OwnsPaidTier(long account)
	{
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent != null)
		{
			return Load(account, pvfPassEvent).State.Tier == 1;
		}
		return false;
	}

	/// <summary>
	/// 证书道具 → 对应的那一期。多期并存时（2763/2764/2765）按证书 id 反查，
	/// 而不是只比对「当期」——否则第二/三期的通行券买了也不会解锁。
	/// </summary>
	private PvfPassEvent? PaidPass(uint item)
	{
		PvfPassEvents? all = scripts();
		if ((object)all == null || item == 0)
		{
			return null;
		}
		IReadOnlyCollection<ushort> source = active();
		return all.Passes.FirstOrDefault((PvfPassEvent p) => p.Certificate == item && source.Contains((ushort)p.Event));
	}

	public (ActivityClaimStatus Status, int Level, long Exp)? GrantExp(long account, long character, Guid request, int amount)
	{
        using var operationTime = timeContext.Enter(IsolatedFixtureUtc,account,character);
		bool flag = ((amount < 1 || amount > 100000) ? true : false);
		if (flag || request == Guid.Empty)
		{
			throw new ArgumentException("经验须为1至100000，且需要有效请求编号。");
		}
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent == null)
		{
			return null;
		}
		(ActivityEventRecord? Record, State State) tuple = Load(account, pvfPassEvent);
		ActivityEventRecord item = tuple.Record;
		State item2 = tuple.State;
		item2.Exp = Math.Min(pvfPassEvent.MaximumExp, checked(item2.Exp + amount));
		string text = "gm:" + request.ToString("N");
		ActivityClaimStatus activityClaimStatus = store.Claim(account, character, pvfPassEvent.Event, pvfPassEvent.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Event = pvfPassEvent.Event,
			Edition = pvfPassEvent.Edition,
			key = text,
			amount = amount
		}))), null, Now.ToUnixTimeSeconds());
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{pvfPassEvent.Event} GM exp +{amount} account={account} {text} result={activityClaimStatus}");
		var (item3, item4) = pvfPassEvent.LevelOf(Load(account, pvfPassEvent).State.Exp);
		return (activityClaimStatus, item3, item4);
	}

	private static Task Send(GameConnectionState connection, byte category, ushort opcode, byte[] body, string description, CancellationToken ct)
	{
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true)), description, ct);
	}
}
