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

		public bool Entered { get; set; }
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

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public bool LocalPermanentItems { get; set; }

	public Func<long, long, IReadOnlyList<uint>>? CompletedQuests { get; set; }

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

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
		return scripts()?.Events.Where((PvfSpecEventScript e) => ids.Contains((ushort)e.Event)) ?? Array.Empty<PvfSpecEventScript>();
	}

	public async Task SendSelectionAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		foreach (PvfSpecEventScript item in from s in Active()
			where s.Window != PvfSpecWindow.Light
			select s)
		{
            Cn110ActivityProjectionBatchR880 characterSpecProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, item.Event, item.Edition);
			await SendListsAsync(connection, character, item, Load(character.AccountId, item).State, account: false, ct);
            store.AdvanceProjectionBatchR880(characterSpecProjectionR880, 2, true, Now);
		}
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<Task>? beforeBoard = null, Func<Task>? beforeLight = null)
	{
		foreach (PvfSpecEventScript script in Active())
		{
			if (script.Window == PvfSpecWindow.Light && beforeLight != null)
			{
				await beforeLight();
				beforeLight = null;
			}
			Update(character, script, (State state, long now) => Login(script, state, character, now));
            Cn110ActivityProjectionBatchR880 accountSpecProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, script.Event, script.Edition);
			await SendListsAsync(connection, character, script, Load(character.AccountId, script).State, account: true, ct);
            bool terminalR800 = script.Window == PvfSpecWindow.Light;
            store.AdvanceProjectionBatchR880(accountSpecProjectionR880, 1, terminalR800, Now);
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
            Cn110ActivityProjectionBatchR880 townProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id,
                    pvfWanderingBandTown.Event, pvfWanderingBandTown.Edition);
			await SendBoardAsync(connection, character.AccountId, pvfWanderingBandTown, ct);
            store.AdvanceProjectionBatchR880(townProjectionR880, 1, true, Now);
		}
	}

	public async Task RecordAsync(GameConnectionState connection, CharacterRecord character, string mission, int[] values, CancellationToken ct)
	{
		foreach (PvfSpecEventScript script in Active())
		{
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
		SpecEventCn115.Entry[] entries = script.Specs.Select((PvfSpec spec) =>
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
		var owner = Cn110ProjectionIdentityR1680.Capture(connection, character);
		bool CurrentOwner() => Cn110ProjectionIdentityR1680.Owns(connection, character, owner);
		if (!CurrentOwner()) return true;
		if (opcode == 681 && command.Event == 2833)
		{
			PvfWanderingBandTown pvfWanderingBandTown = ActiveTown();
			if ((object)pvfWanderingBandTown != null)
			{
				return await BoardAsync(connection, character, pvfWanderingBandTown, command, ct);
			}
		}
		if (opcode == 681)
		{
			PvfSpecEventScript lightScript = Active().FirstOrDefault((PvfSpecEventScript s) => s.Event == command.Event && s.Window == PvfSpecWindow.Light);
			if ((object)lightScript != null)
			{
				if (command.Words.Length > ActivityEventCn115.CallbackWords) return false;
				await SendListsAsync(connection, character, lightScript, Load(character.AccountId, lightScript).State, account: true, ct);
				if (!CurrentOwner()) return true;
				uint[] replyWords = command.Words.Length == 0 ? Array.Empty<uint>() : command.Words.ToArray();
				await Send(connection, 1, 681, ActivityEventCn115.Success(681, (uint)lightScript.Event, replyWords), $"CN115 activity{lightScript.Event} C681 sync", ct);
				if (!CurrentOwner()) return true;
				return true;
			}
		}
		if (opcode == 680)
		{
			PvfSpecEventScript script = Active().FirstOrDefault((PvfSpecEventScript s) => s.Event == command.Event);
			if ((object)script != null)
			{
				int specId = (int)Math.Min(command.Word(0), 2147483647u);
				PvfSpec spec = script.Specs.FirstOrDefault((PvfSpec s) => s.Id == specId);
				(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, script);
				ActivityEventRecord item = tuple.Record;
				State item2 = tuple.State;
				long now = Now;
				ActivityClaimStatus status = ActivityClaimStatus.Conflict;
				string text = "";
				if ((object)spec != null && character.Level >= script.LevelLimit)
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
					else if (Cn110SpecClaimReplayR64.CanReplay(progress.Count, progress.Claimed, spec.Goal, spec.Loops))
					{
						text = Cn110SpecClaimReplayR64.Key(spec.Character, character.Id, spec.Id, progress.Period, progress.Claimed);
						string fingerprint = Fingerprint(script, text, spec);
						status = store.IsClaimOwnerR118(character.AccountId, character.Id, script.Event, script.Edition, text, fingerprint)
							? ActivityClaimStatus.Replayed
							: ActivityClaimStatus.Conflict;
					}
				}
				log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event{script.Event} claim spec={specId} {text} result={status}", connection.ConnectionId);
				State after = Load(character.AccountId, script).State;
				bool flag = (uint)status <= 1u;
				bool success = flag;
				int projectionStageR440 = success ? store.ProjectionStageR440(character.AccountId, character.Id, script.Event, script.Edition, text) : -1;
				if (projectionStageR440 < 1)
				{
					await SendListsAsync(connection, character, script, after, account: true, ct);
					if (!CurrentOwner()) return true;
					if (success) store.AdvanceProjectionR119(character.AccountId, character.Id, script.Event, script.Edition, text, 1, Now);
				}
				if (script.Window != PvfSpecWindow.Light && projectionStageR440 < 2)
				{
					await SendListsAsync(connection, character, script, after, account: false, ct);
					if (!CurrentOwner()) return true;
					if (success) store.AdvanceProjectionR119(character.AccountId, character.Id, script.Event, script.Edition, text, 2, Now);
				}
				if (success && script.Window == PvfSpecWindow.Dpl && projectionStageR440 < 3)
				{
					await Send(connection, 0, 2105, SpecEventCn115.DplRewardNotice(), "CN115 activity510 reward notice", ct);
					if (!CurrentOwner()) return true;
					store.AdvanceProjectionR119(character.AccountId, character.Id, script.Event, script.Edition, text, 3, Now);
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
						uint[] buffer = new uint[3];
						buffer[0] = (uint)specId;
						buffer[1] = 0u;
						buffer[2] = (uint)specId;
						words = buffer;
					}
					array = ActivityEventCn115.Success(680, eventId, words);
				}
				byte[] body = array;
				if (!success || projectionStageR440 < 4)
				{
					await Send(connection, 1, 680, body, $"CN115 activity{script.Event} reply {status}", ct);
					if (!CurrentOwner()) return true;
					if (success) store.AdvanceProjectionR119(character.AccountId, character.Id, script.Event, script.Edition, text, 4, Now);
				}
                PvfWanderingBandTown pvfWanderingBandTownR820 = success && (object)spec != null && spec.RewardPoints != 0
                    ? ActiveTown()
                    : null;
                bool boardProjectionR820 = (object)pvfWanderingBandTownR820 != null;
                if (boardProjectionR820 && projectionStageR440 < 5)
                {
                    await SendBoardAsync(connection, character.AccountId, pvfWanderingBandTownR820, ct);
                    if (!CurrentOwner()) return true;
                    store.AdvanceProjectionR820(character.AccountId, character.Id, script.Event, script.Edition, text, 5, Now);
                }
				if (success) store.CompleteProjectionR440(character.AccountId, character.Id, script.Event, script.Edition, text, boardProjectionR820 ? 5 : 4);
				return true;
			}
		}
		return false;
	}

	private PvfWanderingBandTown? ActiveTown()
	{
		PvfWanderingBandTown pvfWanderingBandTown = scripts()?.Town;
		if ((object)pvfWanderingBandTown == null || !active().Contains((ushort)pvfWanderingBandTown.Event))
		{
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
		byte[] body = SpecEventCn115.Town((uint)Math.Min(Energy(account, item), 4294967295L), item.Village, item.Block, item.Unlocked, item.Entered);
		return Send(connection, 0, 3007, body, "CN115 activity2833 board", ct);
	}

	private bool MarkBoardEntered(long account, PvfWanderingBandTown town)
	{
		for (int i = 0; i < 3; i++)
		{
			var (record, state) = LoadBoard(account, town);
			if (state.Entered)
			{
				return true;
			}
			state.Entered = true;
			if (store.Save(account, town.Event, town.Edition, record?.Revision ?? 0, JsonSerializer.Serialize(state, Json), Now))
			{
				return true;
			}
		}
		log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event{town.Event} board enter for account {account} lost three concurrent updates");
		return false;
	}

	private async Task<bool> BoardAsync(GameConnectionState connection, CharacterRecord character, PvfWanderingBandTown town, ActivityEventCn115.Command command, CancellationToken ct)
	{
		var owner = Cn110ProjectionIdentityR1680.Capture(connection, character);
		bool CurrentOwner() => Cn110ProjectionIdentityR1680.Owns(connection, character, owner);
		if (!CurrentOwner()) return true;
		switch (command.Word(0))
		{
		case 1u:
			if (!MarkBoardEntered(character.AccountId, town))
			{
				await Send(connection, 1, 681, ActivityEventCn115.Failure(681, ActivityEventCn115.SilentError, command.Event), "CN115 activity2833 board conflict", ct);
				return true;
			}
			await SendBoardAsync(connection, character.AccountId, town, ct);
			if (!CurrentOwner()) return true;
			await Send(connection, 1, 681, ActivityEventCn115.Success(681, (uint)town.Event, new uint[3] { 1u, 0u, 0u }), "CN115 activity2833 board open", ct);
			if (!CurrentOwner()) return true;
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
			PvfWanderingBandTown.Block block2;
			if (village >= 4)
			{
				block2 = ((((village == 4) & flag) && block < town.Sub.Length) ? town.Sub[block] : null);
			}
			else
			{
				block2 = ((block == item2.Unlocked[village] && block < town.Villages[village].Length) ? town.Villages[village][block] : null);
			}
			ActivityClaimStatus status = ActivityClaimStatus.Conflict;
			string text = "";
            string projectionFingerprintR150 = "";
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
				ActivityRewardMail activityRewardMail = Mail(character.AccountId, town.Event, town.Edition, text, town.MailTitle, new _003C_003Ez__ReadOnlySingleElementList<ActivityRewardItem>(block2.Reward));
                projectionFingerprintR150 = Cn110ActivityProjectionR150.TownFingerprint(town.Event, town.Edition, text, block2);
				status = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, town.Event, town.Edition, item?.Revision ?? 0, JsonSerializer.Serialize(item2, Json), text, projectionFingerprintR150, activityRewardMail, Now));
			}
            else if (village >= 0 && village < 4 && block >= 0 && block < item2.Unlocked[village] && block < town.Villages[village].Length)
            {
                block2 = town.Villages[village][block];
                text = $"block:{village}:{block}";
                projectionFingerprintR150 = Cn110ActivityProjectionR150.TownFingerprint(town.Event, town.Edition, text, block2);
                status = store.IsClaimOwnerR118(character.AccountId, character.Id, town.Event, town.Edition, text, projectionFingerprintR150)
                    ? ActivityClaimStatus.Replayed
                    : ActivityClaimStatus.Conflict;
            }
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2833 unlock village={village} block={block} {text} result={status}", connection.ConnectionId);
            bool committedR500 = Cn110ActivityProjectionR150.Committed(status) && text.Length != 0;
            int projectionStageR500 = committedR500
                ? store.ProjectionStageR440(character.AccountId, character.Id, town.Event, town.Edition, text)
                : -1;
            if (!committedR500 || projectionStageR500 < 1)
            {
				await SendBoardAsync(connection, character.AccountId, town, ct);
				if (!CurrentOwner()) return true;
                if (committedR500)
                    store.AdvanceProjectionR119(character.AccountId, character.Id, town.Event, town.Edition, text, 1, Now);
            }
			byte[] array;
			if ((uint)status > 1u)
			{
				array = ActivityEventCn115.Failure(681, (ushort)((status == ActivityClaimStatus.MailboxFull) ? 118 : 8), (uint)town.Event);
			}
			else
			{
				int eventId = town.Event;
				InlineArray3<uint> buffer = default;
				buffer[0] = 0u;
				buffer[1] = (uint)village;
				buffer[2] = (uint)block;
				array = ActivityEventCn115.Success(681, (uint)eventId, buffer);
			}
			byte[] body = array;
            if (!committedR500 || projectionStageR500 < 2)
            {
				await Send(connection, 1, 681, body, $"CN115 activity2833 reply {status}", ct);
				if (!CurrentOwner()) return true;
                if (committedR500)
                    store.AdvanceProjectionR119(character.AccountId, character.Id, town.Event, town.Edition, text, 2, Now);
            }
            if (committedR500)
                store.CompleteProjectionR440(character.AccountId, character.Id, town.Event, town.Edition, text, 2);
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
		if (CompletedQuests != null && script.Specs.Any((PvfSpec s) => s.Mission == "clear quest" && s.Conditions.Length != 0))
		{
			IReadOnlyList<uint> completed = CompletedQuests(character.AccountId, character.Id);
			if (completed.Count > 0)
			{
				foreach (PvfSpec spec in script.Specs)
				{
					if (spec.Mission != "clear quest" || spec.Conditions.Length == 0 || !InWindow(spec, now))
					{
						continue;
					}
					Progress existing = Current(script, spec, Scope(state, spec, character), now, 0);
					if (existing.Count >= spec.Goal || existing.Claimed > 0)
					{
						continue;
					}
					foreach (int[] cond in spec.Conditions)
					{
						if (cond.Length == 1 && cond[0] > 0 && completed.Contains((uint)cond[0]))
						{
							flag |= Advance(script, state, character, "clear quest", cond, now, spec.Character);
							break;
						}
					}
				}
			}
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
				int relievedCount = (int)Math.Min(spec.Goal, progress2.Count + Cn110ActivityReliefR1700.Progress(1));
				dictionary[spec.Id] = progress2 with
				{
					Count = relievedCount
				};
				flag = true;
				if (relievedCount == spec.Goal && spec.Reset == PvfSpecReset.Weekly)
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
			int val = spec.Conditions.SelectMany((int[] c) => c).Distinct().Count((int id) =>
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
		if (!LocalPermanentItems && dateTime2.HasValue)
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
