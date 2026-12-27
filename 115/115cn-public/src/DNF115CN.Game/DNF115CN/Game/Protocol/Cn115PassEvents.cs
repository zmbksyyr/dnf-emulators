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
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115PassEvents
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

		public long WeekExp { get; set; }

		public int LoginDay { get; set; } = -1;

		public Dictionary<long, Ledger> Fatigue { get; set; } = new Dictionary<long, Ledger>();

		public Dictionary<long, Ledger> PlayTasks { get; set; } = new Dictionary<long, Ledger>();

		public ulong Free { get; set; }

		public ulong Paid { get; set; }
	}

	public const int LoginMission = 30;

	public const int FatigueMission = 3;

	public const int DungeonMission = 0;

	public const int DailyPlayTaskMission = 70;

	private const int MailLifetimeSeconds = 2592000;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<PvfPassEvents?> scripts;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public int RecommendedMinimumLevel { get; set; } = 115;

	public Func<long, long, CharacterFatigueState?>? FatigueLedger { get; set; }

	public Func<long, long, (int Day, int Completed)>? DailyPlayTaskLedger { get; set; }

	public bool LocalPermanentItems { get; set; }

	private DateTimeOffset Now => Clock.GetUtcNow();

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
		if (source.Contains<ushort>(2762) && source.Contains<ushort>(2763))
		{
			PvfPassEvent pvfPassEvent = scripts()?.Find(2763);
			if ((object)pvfPassEvent != null)
			{
				return pvfPassEvent;
			}
		}
		return null;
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
		if (LocalPermanentItems && num < 0 && Now >= pass.SeasonStart && pass.DailyMissions.Length >= 4)
		{
			int totalDays = pass.DailyMissions.Length / 4;
			num = (int)(((Now - pass.SeasonStart).Ticks / TimeSpan.TicksPerDay) % totalDays);
		}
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

	private long EffectiveCap(State state, PvfPassEvent pass)
	{
		int week = Math.Max(state.Week, 0);
		if (LocalPermanentItems && pass.DayIndex(Now) < 0 && Now >= pass.SeasonStart)
		{
			int elapsedWeek = (int)((Now - pass.SeasonStart).Ticks / TimeSpan.TicksPerDay) / 7;
			week = Math.Max(week, elapsedWeek);
		}
		return pass.CapFor(week);
	}

	private long Grant(State state, PvfPassEvent pass, long exp)
	{
		long num = Math.Clamp(Math.Min(EffectiveCap(state, pass), pass.MaximumExp) - state.Exp, 0L, exp);
		state.Exp += num;
		state.WeekExp += num;
		return num;
	}

	private bool Advance(State state, PvfPassEvent pass, int type, long amount)
	{
		amount = Cn110ActivityReliefR1700.Progress(amount);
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
		return result;
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		PvfPassEvent pass = ActivePass();
		if ((object)pass == null)
		{
			return;
		}
		Update(character.AccountId, pass, (State state) =>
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
        Cn110ActivityProjectionBatchR880 passProjectionR880 =
            store.CaptureProjectionBatchR880(character.AccountId, character.Id, pass.Event, pass.Edition);
		await SendStateAsync(connection, pass, saved, ct);
        store.AdvanceProjectionBatchR880(passProjectionR880, 1, false, Now.ToUnixTimeSeconds());
		await SendMissionsAsync(connection, pass, saved, ct);
        store.AdvanceProjectionBatchR880(passProjectionR880, 2, false, Now.ToUnixTimeSeconds());
		await SendRewardsAsync(connection, pass, saved, ct);
        store.AdvanceProjectionBatchR880(passProjectionR880, 3, true, Now.ToUnixTimeSeconds());
	}

	public Task SendStateAsync(GameConnectionState connection, long account, CancellationToken ct)
	{
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent == null)
		{
			return Task.CompletedTask;
		}
		return SendStateAsync(connection, pvfPassEvent, Load(account, pvfPassEvent).State, ct);
	}

	private Task SendStateAsync(GameConnectionState connection, PvfPassEvent pass, State state, CancellationToken ct)
	{
		var (level, num) = pass.LevelOf(state.Exp);
		return Send(connection, 0, 2996, PassEventCn115.BuildState((uint)pass.Event, (byte)state.Tier, (uint)level, (uint)num), $"CN115 activity{pass.Event} pass state", ct);
	}

	private Task SendMissionsAsync(GameConnectionState connection, PvfPassEvent pass, State state, CancellationToken ct)
	{
		State current = Rolled(state, pass);
		PassEventCn115.Row[] daily = pass.DailyFor(current.Day).Take(4).Select((int id) =>
		{
			Daily valueOrDefault = current.Daily.GetValueOrDefault(id);
			return ((object)valueOrDefault == null) ? new PassEventCn115.Row((ushort)id, 0u, Completed: false) : new PassEventCn115.Row((ushort)id, (uint)Math.Min(valueOrDefault.Count, 4294967295L), valueOrDefault.Done);
		})
			.ToArray();
		PassEventCn115.Row[] repeat = (from id in pass.RepeatFor(current.Week).Take(8)
			select new PassEventCn115.Row((ushort)id, (uint)Math.Min(current.Repeat.GetValueOrDefault(id), 4294967295L), Completed: false)).ToArray();
		byte[] body = PassEventCn115.BuildMissions((uint)pass.Event, (uint)Math.Min(current.WeekExp, 4294967295L), (uint)EffectiveCap(current, pass), daily, repeat);
		return Send(connection, 0, 2997, body, $"CN115 activity{pass.Event} pass missions", ct);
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
		return Send(connection, 0, 2998, PassEventCn115.BuildRewards((uint)pass.Event, Mask(state.Free, 0), (state.Tier == 1) ? Mask(state.Paid, 1) : state.Paid), $"CN115 activity{pass.Event} pass rewards", ct);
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
		bool changed = false;
		bool advanced = false;
		string today = GameDay(Now);

		CharacterFatigueState characterFatigueState = FatigueLedger?.Invoke(account, character);
		if ((object)characterFatigueState != null)
		{
			Ledger valueOrDefault = state.Fatigue.GetValueOrDefault(character);
			int num = ((characterFatigueState.Day == today) ? characterFatigueState.Used : 0);
			if (!((object)valueOrDefault != null && valueOrDefault.Day == today && valueOrDefault.Used == num))
			{
				int num2 = num - ((valueOrDefault?.Day == today) ? valueOrDefault.Used : 0);
				state.Fatigue[character] = new Ledger(today, num);
				long[] array = (from f in state.Fatigue
					where f.Value.Day != today
					select f.Key).ToArray();
				foreach (long key in array)
				{
					state.Fatigue.Remove(key);
				}
				changed = true;
				if (num2 > 0 && Advance(state, pass, 3, num2))
				{
					advanced = true;
				}
			}
		}

		if (DailyPlayTaskLedger != null)
		{
			(int playDay, int completed) = DailyPlayTaskLedger(account, character);
			if (playDay > 0 && completed > 0)
			{
				string playDayKey = playDay.ToString(CultureInfo.InvariantCulture);
				Ledger? prev = state.PlayTasks.GetValueOrDefault(character);
				int prevCount = prev?.Day == playDayKey ? prev.Used : 0;
				if (completed > prevCount)
				{
					int delta = completed - prevCount;
					state.PlayTasks[character] = new Ledger(playDayKey, completed);
					long[] stale = state.PlayTasks.Where(p => p.Value.Day != playDayKey).Select(p => p.Key).ToArray();
					foreach (long key in stale)
					{
						state.PlayTasks.Remove(key);
					}
					changed = true;
					if (Advance(state, pass, DailyPlayTaskMission, delta))
					{
						advanced = true;
					}
				}
			}
		}

		return (Changed: changed, Advanced: advanced);
	}

	public async Task ObserveFatigueAsync(GameConnectionState connection, CancellationToken ct)
	{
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
			Update(account, pass, (State state) =>
			{
				bool flag = Roll(state, pass);
				(bool Changed, bool Advanced) tuple = Observe(state, pass, account, character);
				bool item = tuple.Changed;
				bool item2 = tuple.Advanced;
				progressed = item2;
				return flag | item;
			});
			if (progressed)
			{
				await PushAsync(connection, pass, account, exp, ct);
			}
		}
	}

	public async Task RecordDungeonAsync(GameConnectionState connection, CharacterRecord character, QuestAdventureProfile profile, CancellationToken ct)
	{
		PvfPassEvent pass = ActivePass();
		if ((object)pass != null && profile.Ordinary && profile.MinimumLevel >= RecommendedMinimumLevel)
		{
			long exp = Load(character.AccountId, pass).State.Exp;
			bool counted = false;
			Update(character.AccountId, pass, (State state) =>
			{
				bool flag = Roll(state, pass);
				counted = Advance(state, pass, 0, 1L);
				return flag | counted;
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
		PassEventCn115.Claim claim = PassEventCn115.ParseClaim(body.Span);
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent == null || claim.Event != pvfPassEvent.Event)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C2486 event={claim.Event} without an active pass: refused", connection.ConnectionId);
			await Send(connection, 1, 2486, PassEventCn115.BuildReply(granted: false), "CN115 pass claim refused", ct);
			return;
		}
		int granted = 0;
		List<string> projected = new List<string>();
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
					IEnumerable<int> enumerable = new _003C_003Ez__ReadOnlySingleElementList<int>((int)claim.Level);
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
					case ActivityClaimStatus.Replayed:
						granted++;
						projected.Add(Cn110PassRewardReplayR66.Key(claim.Tier, item3));
						break;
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
		bool rewardsPendingR440 = projected.Count == 0 || projected.Any(key => store.ProjectionStageR440(character.AccountId, character.Id, pvfPassEvent.Event, pvfPassEvent.Edition, key) < 1);
		if (rewardsPendingR440)
		{
			await SendRewardsAsync(connection, pvfPassEvent, Load(character.AccountId, pvfPassEvent).State, ct);
			foreach (string key in projected) store.AdvanceProjectionR119(character.AccountId, character.Id, pvfPassEvent.Event, pvfPassEvent.Edition, key, 1, Now.ToUnixTimeSeconds());
		}
		bool replyPendingR440 = projected.Count == 0 || projected.Any(key => store.ProjectionStageR440(character.AccountId, character.Id, pvfPassEvent.Event, pvfPassEvent.Edition, key) < 2);
		if (replyPendingR440)
		{
			await Send(connection, 1, 2486, PassEventCn115.BuildReply(granted > 0), "CN115 pass claim reply", ct);
			foreach (string key in projected) store.AdvanceProjectionR119(character.AccountId, character.Id, pvfPassEvent.Event, pvfPassEvent.Edition, key, 2, Now.ToUnixTimeSeconds());
		}
		foreach (string key in projected) store.CompleteProjectionR440(character.AccountId, character.Id, pvfPassEvent.Event, pvfPassEvent.Edition, key, 2);
	}

	private ActivityClaimStatus Claim(CharacterRecord character, PvfPassEvent pass, int tier, int level, PvfPassEvent.Reward reward)
	{
		for (int i = 0; i < 3; i++)
		{
			(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pass);
			ActivityEventRecord item = tuple.Record;
			State item2 = tuple.State;
			ulong num = (ulong)(1L << level - 1);
			if ((((tier == 0) ? item2.Free : item2.Paid) & num) != 0L)
			{
				string replayKey = Cn110PassRewardReplayR66.Key(tier, level);
				return Cn110PassRewardReplayR66.Replay(store, character.AccountId, character.Id, pass, replayKey, reward);
			}
			if (tier == 0)
			{
				item2.Free |= num;
			}
			else
			{
				item2.Paid |= num;
			}
			string text = Cn110PassRewardReplayR66.Key(tier, level);
			IReadOnlyList<MailAttachment> readOnlyList = plan(reward.Item, reward.Count);
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				return ActivityClaimStatus.Conflict;
			}
			ActivityRewardMail mail = new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"pass|{character.AccountId}|{pass.Event}|{pass.Edition}|{text}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(pass.Title, pass.Event), readOnlyList, checked(Now.ToUnixTimeSeconds() + 2592000));
			ActivityClaimStatus activityClaimStatus = store.Claim(character.AccountId, character.Id, pass.Event, pass.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, Cn110PassRewardReplayR66.Fingerprint(pass, text, reward), mail, Now.ToUnixTimeSeconds());
			if (activityClaimStatus != ActivityClaimStatus.Stale)
			{
				return activityClaimStatus;
			}
		}
		return ActivityClaimStatus.Stale;
	}

	public bool IsPassCertificate(uint item)
	{
		PvfPassEvents? all = scripts();
		return all != null && all.Passes.Any((PvfPassEvent p) => p.Certificate == item);
	}

	public ActivityStateGrant? PaidTier(uint item)
	{
		PvfPassEvent pvfPassEvent = ActivePass();
		if ((object)pvfPassEvent == null || pvfPassEvent.Certificate != item)
		{
			return null;
		}
		return new ActivityStateGrant(pvfPassEvent.Event, pvfPassEvent.Edition, (string? json) =>
		{
			State state = ((json == null) ? new State() : (JsonSerializer.Deserialize<State>(json, Json) ?? new State()));
			if (state.Tier == 1)
			{
				return (string?)null;
			}
			state.Tier = 1;
			return JsonSerializer.Serialize(state, Json);
		});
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

	public (ActivityClaimStatus Status, int Level, long Exp)? GrantExp(long account, long character, Guid request, int amount)
	{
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
