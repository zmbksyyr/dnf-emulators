using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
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

public sealed class Cn115EpicGrowthSimulator
{
	private sealed record Run(long CharacterId, long StartedMs, int Difficulty);

	private sealed class State
	{
		public string Day { get; set; } = "";

		public long Seals { get; set; }

		public int Extractions { get; set; }

		public int Extracted { get; set; }

		public long[] Buffs { get; set; } = new long[11];

		public int[] Purchases { get; set; } = new int[11];

		public int[] Bought { get; set; } = new int[11];

		public int Capacity { get; set; } = 12;

		public int[] Bag { get; set; } = new int[60];

		public int[][] Owned { get; set; } = (from _ in Enumerable.Range(0, 12)
			select new int[5]).ToArray();

		public uint[] BookClaimed { get; set; } = new uint[12];

		public bool[] Claimed { get; set; } = new bool[41];

		public bool Login { get; set; }

		public int Runs { get; set; }

		public int StonesToday { get; set; }

		public int Stones { get; set; }

		public int DailyDone { get; set; }

		public int Syntheses { get; set; }

		public int Clears { get; set; }

		public int Fails { get; set; }

		public List<byte> Boxes { get; set; } = new List<byte>();

		public int Opened { get; set; }

		public int OathLevel { get; set; } = 1;

		public int OathExp { get; set; }

		public int Potion { get; set; } = -1;

		public int Set { get; set; }
	}

	[Flags]
	private enum Push
	{
		None = 0,
		State = 1,
		Inventory = 2,
		Book = 4,
		Missions = 8,
		Box = 0x10,
		Oath = 0x20
	}

	private sealed record Reward(string Key, ActivityRewardItem[] Items);

	private sealed record Outcome(ushort Error, uint[] Words, Push Push = Push.None, Reward? Mail = null, bool Changed = true, EpicGrowthSimulatorCn115.State? Prelude = null, bool FatigueBuff = false);

	private const long ClearTimeJitterMs = 500L;

	private readonly object runGate = new();

	private const int MailLifetimeSeconds = 2592000;

	private const int BagStep = 12;

	private const int BagStart = 12;

	private const int DropNothing = 0;

	private const int DropSeals = 3;

	private const int DropStone = 5;

	private const byte EpicBox = 1;

	private const byte PrimevalBox = 2;

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

	private readonly SqliteActivityEventStore store;

	private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> plan;

	private readonly Func<PvfEpicGrowthSimulator?> rules;

	private readonly Func<IReadOnlyCollection<ushort>> active;

	private readonly IProtocolLog log;

	private readonly TimeSpan offset;

	private readonly TimeSpan reset;

	private readonly ConditionalWeakTable<GameConnectionState, Run> runs = new ConditionalWeakTable<GameConnectionState, Run>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public Random Random { get; set; } = System.Random.Shared;

	public Func<GameConnectionState, CharacterRecord, CancellationToken, Task>? FatigueBuffBought { get; set; }

	private long Now => Clock.GetUtcNow().ToUnixTimeSeconds();

	private long NowMs => Clock.GetUtcNow().ToUnixTimeMilliseconds();

	public Cn115EpicGrowthSimulator(SqliteActivityEventStore store, Func<uint, uint, IReadOnlyList<MailAttachment>?> plan, Func<PvfEpicGrowthSimulator?> rules, Func<IReadOnlyCollection<ushort>> active, Cn115FatigueOptions day, IProtocolLog log)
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
		this.rules = rules;
		this.active = active;
		this.log = log;
		offset = TimeSpan.FromMinutes(day.UtcOffsetMinutes);
		reset = TimeSpan.FromHours(day.ResetHour);
	}

	private string GameDay(long unix)
	{
		return (DateTimeOffset.FromUnixTimeSeconds(unix).ToOffset(offset) - reset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	public PvfEpicGrowthSimulator? Active()
	{
		if (!active().Contains<ushort>(2662))
		{
			return null;
		}
		return rules();
	}

	public async Task SendTownAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
        var projectionOwnerR1680 = Cn110ProjectionIdentityR1680.Capture(connection, character);
        if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
		PvfEpicGrowthSimulator pvfEpicGrowthSimulator = Active();
		if ((object)pvfEpicGrowthSimulator == null)
		{
			return;
		}
		long now = Now;
		State state = null;
		for (int i = 0; i < 3; i++)
		{
			if (state != null)
			{
				break;
			}
			(ActivityEventRecord? Record, State State) tuple = Load(character.AccountId, pvfEpicGrowthSimulator, now);
			ActivityEventRecord item = tuple.Record;
			State item2 = tuple.State;
			bool flag = Roll(item2, pvfEpicGrowthSimulator, now);
			if ((object)item == null || item.Edition != pvfEpicGrowthSimulator.Edition)
			{
				flag = true;
			}
			if (!flag || store.Save(character.AccountId, 2662, pvfEpicGrowthSimulator.Edition, item?.Revision ?? 0, Serialize(item2), now))
			{
				state = item2;
			}
		}
		if (state == null)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2662 login for account {character.AccountId} lost three concurrent updates");
		}
		else
		{
            Cn110ActivityProjectionBatchR880 growthProjectionR880 =
                store.CaptureProjectionBatchR880(character.AccountId, character.Id, 2662, pvfEpicGrowthSimulator.Edition);
			await SendAsync(connection, 2323, EpicGrowthSimulatorCn115.Build(Snapshot(state, pvfEpicGrowthSimulator, now)), ct);
            if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
            store.AdvanceProjectionBatchR880(growthProjectionR880, 1, true, now);
		}
	}

	public async Task<bool> HandleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
	{
        var projectionOwnerR1680 = Cn110ProjectionIdentityR1680.Capture(connection, character);
        if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return false;
		if (opcode == 681 && command.Event == 2662)
		{
			PvfEpicGrowthSimulator r = Active();
			if ((object)r != null)
			{
				uint sub = command.Word(0);
				Run? claimedRun = null;
				if (sub == 2)
				{
					long nowMs = NowMs;
					long minClearMs = Math.Max(0L, r.MinimumClearSeconds * 1000L - ClearTimeJitterMs);
					lock (runGate)
					{
						if (runs.TryGetValue(connection, out Run? value) && value.CharacterId == character.Id && character.Level >= r.RestrictLevel && nowMs - value.StartedMs >= minClearMs)
						{
							runs.Remove(connection);
							claimedRun = value;
						}
					}
				}
				Func<State, long, Outcome> func;
				switch (sub)
				{
				case 1u:
					func = (State state, long now) => StartRun(connection, character, state, r, now);
					break;
				case 2u:
					func = (State state, long now) => EndRun(connection, character, claimedRun, state, r, now);
					break;
				case 7u:
				case 9u:
				case 10u:
				case 20u:
				case 21u:
				case 22u:
					func = (State state, long now) => Buy(state, r, sub, command.Word(1), now);
					break;
				case 11u:
					func = (State state, long _) => ClaimMissionReward(state, r, command.Word(1), command.Word(2));
					break;
				case 12u:
					func = (State state, long _) => ExtractSet(state, r, command.Word(1));
					break;
				case 13u:
					func = (State state, long _) => ClaimBookReward(state, r, command.Word(1), command.Word(2));
					break;
				case 14u:
					func = (State _, long _) => new Outcome(0, new uint[1] { 14u }, Push.Missions, null, Changed: false);
					break;
				case 16u:
					func = (State state, long _) => SynthesizeStones(state, r, Materials(command, 5));
					break;
				case 17u:
					func = (State state, long _) => OpenTreasureBox(state, r);
					break;
				case 18u:
					func = (State state, long _) => DisjointStones(state, r, Materials(command, 8));
					break;
				case 19u:
					func = (State state, long _) => WearSet(state, command.Word(1));
					break;
				default:
					func = null;
					break;
				}
				Func<State, long, Outcome> func2 = func;
				if (func2 == null)
				{
					return false;
				}
				await ExecuteAsync(connection, character, r, sub, func2, ct, claimedRun);
				return true;
			}
		}
		return false;
	}

	private void RestoreRun(GameConnectionState connection, Run? claimedRun)
	{
		if (claimedRun == null)
		{
			return;
		}
		lock (runGate)
		{
			if (!runs.TryGetValue(connection, out _))
			{
				runs.AddOrUpdate(connection, claimedRun);
			}
		}
	}

	private async Task ExecuteAsync(GameConnectionState connection, CharacterRecord character, PvfEpicGrowthSimulator r, uint sub, Func<State, long, Outcome> change, CancellationToken ct, Run? claimedRun = null)
	{
		bool committed = false;
		try
		{
			var projectionOwnerR1680 = Cn110ProjectionIdentityR1680.Capture(connection, character);
			if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
			long now = Now;
			for (int i = 0; i < 3; i++)
			{
				string projectionClaimR149 = null;
				(ActivityEventRecord, State) tuple = Load(character.AccountId, r, now);
				ActivityEventRecord item = tuple.Item1;
				State state = tuple.Item2;
				bool flag = (object)item == null || item.Edition != r.Edition;
				bool flag2 = Roll(state, r, now);
				EpicGrowthSimulatorCn115.State state2 = ((flag2 && !flag) ? Snapshot(state, r, now) : null);
				Outcome outcome = change(state, now);
				if (outcome.Error != 0)
				{
					log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2662 sub={sub} refused code={outcome.Error}", connection.ConnectionId);
					await SendAsync(connection, 1, 681, ActivityEventCn115.Failure(681, outcome.Error, 2662u, new ReadOnlySpan<uint>((uint)sub)), ct);
					return;
				}
				if (outcome.Changed | flag2 | flag)
				{
					string state3 = Serialize(state);
					Reward mail = outcome.Mail;
					if ((object)mail != null)
					{
						ActivityRewardMail activityRewardMail = Mail(character.AccountId, r, mail);
						ActivityClaimStatus activityClaimStatus = (((object)activityRewardMail == null) ? ActivityClaimStatus.Conflict : store.Claim(character.AccountId, character.Id, 2662, r.Edition, item?.Revision ?? 0, state3, mail.Key, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { r.Edition, mail.Key, mail.Items }))), activityRewardMail, now));
						if (activityClaimStatus == ActivityClaimStatus.Stale)
						{
							continue;
						}
						log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2662 sub={sub} {mail.Key} result={activityClaimStatus}", connection.ConnectionId);
						if (Cn110GrowthRewardReplayR65.IsCommitted(activityClaimStatus)) projectionClaimR149 = mail.Key;
						if (!Cn110GrowthRewardReplayR65.IsCommitted(activityClaimStatus))
						{
							ushort error = (ushort)((activityClaimStatus == ActivityClaimStatus.MailboxFull) ? 118 : 8);
							await SendAsync(connection, 1, 681, ActivityEventCn115.Failure(681, error, 2662u, new ReadOnlySpan<uint>((uint)sub)), ct);
							return;
						}
					}
					else if (!store.Save(character.AccountId, 2662, r.Edition, item?.Revision ?? 0, state3, now))
					{
						continue;
					}
				}
				committed = true;
				EpicGrowthSimulatorCn115.State state4 = outcome.Prelude ?? state2;
				int projectionStageR500 = projectionClaimR149 != null
					? store.ProjectionStageR440(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149)
					: -1;
				if (projectionClaimR149 == null || projectionStageR500 < 1)
				{
					if ((object)state4 != null)
					{
						await SendAsync(connection, 2323, EpicGrowthSimulatorCn115.Build(state4), ct);
					}
					if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
					if (projectionClaimR149 != null)
						store.AdvanceProjectionR119(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 1, now);
				}
				EpicGrowthSimulatorCn115.State projectionStateR820 = Snapshot(state, r, now);
				if (projectionClaimR149 == null)
				{
					await PushAsync(connection, projectionStateR820, outcome.Push, ct);
					await SendAsync(connection, 1, 681, ActivityEventCn115.Success(681, 2662u, outcome.Words), ct);
				}
				else
				{
					bool fullStateR820 = outcome.Push.HasFlag(Push.State);
					if (projectionStageR500 < 2)
					{
						if (fullStateR820)
							await SendAsync(connection, 2323, EpicGrowthSimulatorCn115.Build(projectionStateR820), ct);
						else if (outcome.Push.HasFlag(Push.Inventory))
							await SendAsync(connection, 2324, EpicGrowthSimulatorCn115.Inventory(projectionStateR820), ct);
						if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
						store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 2, now);
					}
					if (fullStateR820)
					{
						store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 6, now);
					}
					else
					{
						if (projectionStageR500 < 3)
						{
							if (outcome.Push.HasFlag(Push.Book))
								await SendAsync(connection, 2325, EpicGrowthSimulatorCn115.Book(projectionStateR820), ct);
							if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
							store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 3, now);
						}
						if (projectionStageR500 < 4)
						{
							if (outcome.Push.HasFlag(Push.Missions))
								await SendAsync(connection, 2326, EpicGrowthSimulatorCn115.MissionList(projectionStateR820), ct);
							if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
							store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 4, now);
						}
						if (projectionStageR500 < 5)
						{
							if (outcome.Push.HasFlag(Push.Box))
								await SendAsync(connection, 3005, EpicGrowthSimulatorCn115.TreasureBox(projectionStateR820), ct);
							if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
							store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 5, now);
						}
						if (projectionStageR500 < 6)
						{
							if (outcome.Push.HasFlag(Push.Oath))
								await SendAsync(connection, 3006, EpicGrowthSimulatorCn115.Oath(projectionStateR820), ct);
							if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
							store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 6, now);
						}
					}
					if (projectionStageR500 < 7)
					{
						await SendAsync(connection, 1, 681, ActivityEventCn115.Success(681, 2662u, outcome.Words), ct);
						if (!Cn110ProjectionIdentityR1680.Owns(connection, character, projectionOwnerR1680)) return;
						store.AdvanceProjectionR820(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 7, now);
					}
					store.CompleteProjectionR440(character.AccountId, character.Id, 2662, r.Edition, projectionClaimR149, 7);
				}
				if (outcome.FatigueBuff)
				{
					Func<GameConnectionState, CharacterRecord, CancellationToken, Task> fatigueBuffBought = FatigueBuffBought;
					if (fatigueBuffBought != null)
					{
						await fatigueBuffBought(connection, character, ct);
					}
				}
				return;
			}
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2662 sub={sub} for account {character.AccountId} lost three concurrent updates", connection.ConnectionId);
			await SendAsync(connection, 1, 681, ActivityEventCn115.Failure(681, 8, 2662u, new ReadOnlySpan<uint>((uint)sub)), ct);
		}
		finally
		{
			if (!committed)
			{
				RestoreRun(connection, claimedRun);
			}
		}
	}

	private static Outcome Fail(uint sub, ushort code = 8)
	{
		return new Outcome(code, new uint[1] { sub }, Push.None, null, Changed: false);
	}

	private Outcome StartRun(GameConnectionState connection, CharacterRecord character, State state, PvfEpicGrowthSimulator r, long now)
	{
		if (character.Level < r.RestrictLevel)
		{
			return Fail(1u, 8);
		}
		if (FreeSlot(state) < 0)
		{
			return Fail(1u, 118);
		}
		lock (runGate)
		{
			runs.AddOrUpdate(connection, new Run(character.Id, NowMs, Array.IndexOf(r.Difficulties, r.DifficultyFor(SetPoints(state, r, state.Set)))));
		}
		return new Outcome(0, new uint[2] { 1u, 0u }, Push.None, null, Changed: false);
	}

	private Outcome EndRun(GameConnectionState connection, CharacterRecord character, Run? value, State state, PvfEpicGrowthSimulator r, long now)
	{
		Push push = Push.Missions | Push.Box | Push.Oath;
		if (value == null || value.CharacterId != character.Id || character.Level < r.RestrictLevel)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2662 run end without a valid {r.MinimumClearSeconds}s run", connection.ConnectionId);
			return new Outcome(0, new uint[6]
			{
				2u,
				0u,
				0u,
				Seals(state),
				0u,
				(uint)state.Potion
			}, push, null, Changed: false);
		}
		PvfEpicGrowthSimulator.Difficulty difficulty = r.Difficulties[Math.Clamp(value.Difficulty, 0, r.Difficulties.Length - 1)];
		bool fatigue = state.Buffs[3] > now;
		PvfEpicGrowthSimulator.Weighted weighted = Pick(difficulty.Drops.Select((PvfEpicGrowthSimulator.Weighted d) => (!((d.Key == 5) & fatigue)) ? d : d with
		{
			Weight = d.Weight + r.FatigueBuff.Rate
		}).ToArray());
		int num = weighted?.Key ?? 0;
		int num2 = 0;
		EpicGrowthSimulatorCn115.State prelude = null;
		Push push2 = push;
		if (num == 5)
		{
			int rarity = Pick(difficulty.Rarities)?.Key ?? 0;
			int set = ((state.Potion >= 0) ? state.Potion : (Pick(difficulty.SetWeights)?.Key ?? (-1)));
			PvfEpicGrowthSimulator.Item item = r.Stone(set, rarity);
			if ((object)item == null)
			{
				num = 0;
			}
			else
			{
				if (FreeSlot(state) < 0)
				{
					return Fail(2u, 118);
				}
				if (state.Potion >= 0)
				{
					state.Potion = -1;
					prelude = Snapshot(state, r, now);
				}
				AddStone(state, r, item.Index);
				num2 = item.Index;
				state.StonesToday++;
				state.Stones++;
				push2 |= Push.Inventory | Push.Book;
			}
		}
		if (num == 3)
		{
			state.Seals += Cn110ActivityReliefR1700.EpicGrowth(weighted.Count);
		}
		state.Runs++;
		AddOathExp(state, r, difficulty.ClearExp);
		RollBox(state, r);
		return new Outcome(0, new uint[6]
		{
			2u,
			(uint)num,
			(uint)num2,
			Seals(state),
			0u,
			(uint)state.Potion
		}, push2, null, Changed: true, prelude);
	}

	private void RollBox(State state, PvfEpicGrowthSimulator r)
	{
		PvfEpicGrowthSimulator.Box treasureBox = r.TreasureBox;
		state.Clears++;
		if (state.Boxes.Count < treasureBox.MaximumCount && Random.Next(10000) < treasureBox.EpicBase + (long)treasureBox.EpicBonus * (long)state.Clears)
		{
			state.Clears = 0;
			bool flag = Random.Next(10000) < treasureBox.PrimevalBase + (long)treasureBox.PrimevalBonus * (long)state.Fails;
			state.Fails = ((!flag) ? (state.Fails + 1) : 0);
			state.Boxes.Add((byte)((!flag) ? 1 : 2));
		}
	}

	private Outcome Buy(State state, PvfEpicGrowthSimulator r, uint sub, uint choice, long now)
	{
		int num = sub switch
		{
			7u => 2, 
			9u => 3, 
			10u => 4, 
			20u => 8, 
			21u => 9, 
			_ => 10, 
		};
		PvfEpicGrowthSimulator.ShopRow shopRow = r.ShopFor(num);
		if ((object)shopRow == null || shopRow.Currency != 1 || state.Purchases[num] >= shopRow.Limit)
		{
			return Fail(sub, 8);
		}
		if (state.Seals < shopRow.Price)
		{
			return Fail(sub, 286);
		}
		Push push = Push.Missions;
		switch (num)
		{
		case 2:
			if (state.Capacity < 60)
			{
				state.Capacity = Math.Min(60, state.Capacity + 12);
				break;
			}
			goto default;
		case 3:
			if (state.Buffs[3] <= now)
			{
				state.Buffs[3] = now + r.FatigueBuff.Seconds;
				break;
			}
			goto default;
		case 4:
			if (state.Buffs[4] <= now)
			{
				state.Buffs[4] = now + r.AllBuffSeconds;
				break;
			}
			goto default;
		case 8:
			if (choice < 12 && state.Potion < 0)
			{
				state.Potion = (int)choice;
				break;
			}
			goto default;
		case 9:
			if (r.OathBoxItems.Contains((int)choice))
			{
				if (!AddStone(state, r, (int)choice))
				{
					return Fail(sub, 118);
				}
				push |= Push.Inventory | Push.Book;
				break;
			}
			goto default;
		case 10:
			AddOathExp(state, r, r.OathMissionExp);
			push |= Push.Oath;
			break;
		default:
			return Fail(sub, 8);
		}
		state.Seals -= shopRow.Price;
		state.Purchases[num]++;
		state.Bought[num]++;
		uint num2 = Seals(state);
		uint[] array;
		switch (num)
		{
		case 2:
			array = new uint[5]
			{
				sub,
				num2,
				0u,
				(uint)state.Capacity,
				(uint)state.Purchases[2]
			};
			break;
		case 3:
		case 4:
			array = new uint[4]
			{
				sub,
				num2,
				0u,
				(uint)state.Buffs[num]
			};
			break;
		case 8:
			array = new uint[4]
			{
				sub,
				num2,
				(uint)state.Potion,
				(uint)state.Purchases[8]
			};
			break;
		case 9:
			array = new uint[5]
			{
				sub,
				0u,
				0u,
				num2,
				(uint)state.Purchases[9]
			};
			break;
		default:
			array = new uint[3]
			{
				sub,
				num2,
				(uint)state.Purchases[10]
			};
			break;
		}
		uint[] words = array;
		return new Outcome(0, words, push, null, Changed: true, null, num == 3);
	}

	private Outcome ClaimMissionReward(State state, PvfEpicGrowthSimulator r, uint id, uint choice)
	{
		PvfEpicGrowthSimulator.Mission mission = r.MissionFor((int)id);
		if ((object)mission != null && id < 41 && Cn110GrowthRewardReplayR65.CanReplayMission(state.Claimed[id], mission.Reward, mission.Item))
		{
			string key = mission.Daily ? $"mission:{id}:{state.Day}" : $"mission:{id}";
			return new Outcome(0, new uint[4] { 11u, id, Seals(state), 0u }, Push.Missions,
				new Reward(key, new ActivityRewardItem[1] { new ActivityRewardItem(mission.Item, (uint)mission.Count) }));
		}
		if ((object)mission == null || id >= 41 || state.Claimed[id] || Progress(state, r, mission) < mission.Value)
		{
			return Fail(11u, 8);
		}
		Push push = Push.Missions;
		Reward mail = null;
		switch (mission.Reward)
		{
		case "gold":
			state.Seals += mission.Count;
			break;
		case "real":
			if (mission.Item != 0)
			{
				mail = new Reward(mission.Daily ? $"mission:{id}:{state.Day}" : $"mission:{id}", new ActivityRewardItem[1]
				{
					new ActivityRewardItem(mission.Item, (uint)mission.Count)
				});
				break;
			}
			goto default;
		case "part set":
			if (mission.Select.Contains((int)choice))
			{
				for (int i = 0; i < mission.Count; i++)
				{
					if (!AddStone(state, r, (int)choice))
					{
						return Fail(11u, 118);
					}
				}
				push |= Push.Inventory | Push.Book;
				break;
			}
			goto default;
		case "fog oath exp":
			AddOathExp(state, r, mission.Count * r.OathMissionExp);
			push |= Push.Oath;
			break;
		case "set drop buff":
			if (state.Potion >= 0)
			{
				return Fail(11u, 8);
			}
			if (mission.Select.Contains((int)choice))
			{
				PvfEpicGrowthSimulator.Item item = r.Find((int)choice);
				if ((object)item != null)
				{
					int set = item.Set;
					if (set >= 0 && set < 12)
					{
						state.Potion = item.Set;
						push = Push.State;
						break;
					}
				}
			}
			goto default;
		default:
			return Fail(11u, 8);
		}
		state.Claimed[id] = true;
		if (mission.Daily)
		{
			state.DailyDone++;
		}
		return new Outcome(0, new uint[4]
		{
			11u,
			id,
			Seals(state),
			0u
		}, push, mail);
	}

	private Outcome ClaimBookReward(State state, PvfEpicGrowthSimulator r, uint set, uint tier)
	{
		PvfEpicGrowthSimulator.BookReward existing = set < 12 && tier < 3
			? r.BookRewards.FirstOrDefault((PvfEpicGrowthSimulator.BookReward b) => b.Set == set && b.Tier == tier)
			: null;
		if ((object)existing != null && Cn110GrowthRewardReplayR65.CanReplayBook(state.BookClaimed[set], tier))
		{
			return new Outcome(0, new uint[6] { 13u, set, tier, Seals(state), 0u, (uint)state.Extractions },
				Push.Book, new Reward($"book:{set}:{tier}", new ActivityRewardItem[1]
				{
					new ActivityRewardItem(existing.Item, existing.Count)
				}));
		}
		if (set < 12 && tier < 3 && (state.BookClaimed[set] & (uint)(1 << (int)tier)) == 0)
		{
			PvfEpicGrowthSimulator.BookReward bookReward = existing;
			if ((object)bookReward != null && r.GradeGroup(SetPoints(state, r, (int)set)) >= PvfEpicGrowthSimulator.Rank(bookReward.Grade))
			{
				state.BookClaimed[set] |= (uint)(1 << (int)tier);
				return new Outcome(0, new uint[6]
				{
					13u,
					set,
					tier,
					Seals(state),
					0u,
					(uint)state.Extractions
				}, Push.Book, new Reward($"book:{set}:{tier}", new ActivityRewardItem[1]
				{
					new ActivityRewardItem(bookReward.Item, bookReward.Count)
				}));
			}
		}
		return Fail(13u, 8);
	}

	private Outcome ExtractSet(State state, PvfEpicGrowthSimulator r, uint set)
	{
		if (state.Extractions <= 0 || set != state.Set || SetPoints(state, r, state.Set) <= 0)
		{
			return Fail(12u, 8);
		}
		PvfEpicGrowthSimulator.Item?[] source = (from i in Combination(state, r, state.Set)
			where i != 0
			select r.Find(i)).ToArray();
		ActivityRewardItem[] items = (from s in source
			group s by s.Real into g
			select new ActivityRewardItem(g.Key, (uint)g.Count())).ToArray();
		int index = source.MaxBy((PvfEpicGrowthSimulator.Item s) => PvfEpicGrowthSimulator.Rank(s.Rarity)).Index;
		state.Extractions--;
		state.Extracted++;
		return new Outcome(0, new uint[5]
		{
			12u,
			0u,
			0u,
			(uint)index,
			(uint)state.Extractions
		}, Push.Missions, new Reward($"extract:{state.Extracted}", items));
	}

	private static Outcome WearSet(State state, uint set)
	{
		if (set >= 12)
		{
			return Fail(19u, 8);
		}
		state.Set = (int)set;
		return new Outcome(0, new uint[1] { 19u }, Push.State);
	}

	private static int[] Materials(ActivityEventCn115.Command command, int maximum)
	{
		uint num = command.Word(1);
		if (num == 0 || num > maximum)
		{
			return Array.Empty<int>();
		}
		return (from slot in Enumerable.Range(2, (int)num).Select(command.Word)
			where slot != uint.MaxValue
			select (int)Math.Min(slot, 2147483647u)).ToArray();
	}

	private bool Valid(State state, int[] slots)
	{
		if (slots.Length != 0 && slots.Distinct().Count() == slots.Length)
		{
			return slots.All((int s) => s >= 0 && s < state.Capacity && state.Bag[s] != 0);
		}
		return false;
	}

	private Outcome SynthesizeStones(State state, PvfEpicGrowthSimulator r, int[] slots)
	{
		bool flag = !Valid(state, slots);
		if (!flag)
		{
			int num = slots.Length;
			bool flag2 = ((num < 2 || num > 5) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return Fail(16u, 8);
		}
		PvfEpicGrowthSimulator.Item[] array = slots.Select((int s) => r.Find(state.Bag[s])).ToArray();
		int rarity = array[0]?.Rarity ?? 0;
		if (!array.Any((PvfEpicGrowthSimulator.Item m) => (object)m == null || !m.Stone || m.Set < 0 || m.Rarity != rarity))
		{
			PvfEpicGrowthSimulator.SynthesisCost synthesisCost = r.SynthesisCosts.FirstOrDefault((PvfEpicGrowthSimulator.SynthesisCost c) => c.Rarity == rarity && c.Count == slots.Length);
			if ((object)synthesisCost != null)
			{
				if (state.Seals < synthesisCost.Seals)
				{
					return Fail(16u, 286);
				}
				PvfEpicGrowthSimulator.Weighted weighted = Pick((from x in r.SynthesisRates
					where x.Material == rarity && x.Count == slots.Length
					select new PvfEpicGrowthSimulator.Weighted(x.Result, x.Weight)).ToArray());
				int[] array2 = array.Select((PvfEpicGrowthSimulator.Item m) => m.Set).Distinct().ToArray();
				int set = ((array2.Length == 1) ? array2[0] : Random.Next(12));
				if ((object)weighted != null)
				{
					PvfEpicGrowthSimulator.Item item = r.Stone(set, weighted.Key);
					if ((object)item != null && r.SynthesisItems.Contains(item.Index))
					{
						int[] array3 = slots;
						foreach (int num2 in array3)
						{
							state.Bag[num2] = 0;
						}
						state.Seals -= synthesisCost.Seals;
						AddStone(state, r, item.Index);
						state.Syntheses++;
						return new Outcome(0, new uint[2]
						{
							16u,
							(uint)item.Index
						}, Push.State);
					}
				}
				return Fail(16u, 8);
			}
		}
		return Fail(16u, 8);
	}

	private Outcome DisjointStones(State state, PvfEpicGrowthSimulator r, int[] slots)
	{
		if (!Valid(state, slots) || slots.Length > 8)
		{
			return Fail(18u, 8);
		}
		int num = 0;
		int[] array = slots;
		int num2 = 0;
		while (num2 < array.Length)
		{
			int num3 = array[num2];
			PvfEpicGrowthSimulator.Item item = r.Find(state.Bag[num3]);
			if ((object)item != null && item.Stone)
			{
				PvfEpicGrowthSimulator.Weighted weighted = r.DisjointValues.FirstOrDefault((PvfEpicGrowthSimulator.Weighted d) => d.Key == item.Rarity);
				if ((object)weighted != null)
				{
					num += weighted.Weight;
					num2++;
					continue;
				}
			}
			return Fail(18u, 8);
		}
		array = slots;
		foreach (int num4 in array)
		{
			state.Bag[num4] = 0;
		}
		state.Seals += num;
		return new Outcome(0, new uint[1] { 18u }, Push.State);
	}

	private Outcome OpenTreasureBox(State state, PvfEpicGrowthSimulator r)
	{
		if (state.Boxes.Count == 0)
		{
			return Fail(17u, 8);
		}
		PvfEpicGrowthSimulator.Weighted[] rows = ((state.Boxes[0] == 2) ? r.TreasureBox.PrimevalRewards : r.TreasureBox.EpicRewards);
		PvfEpicGrowthSimulator.Weighted weighted = Pick(rows);
		if ((object)weighted != null)
		{
			PvfEpicGrowthSimulator.Item item = r.Find(weighted.Key);
			if ((object)item != null && item.Stone)
			{
				if (!AddStone(state, r, weighted.Key))
				{
					return Fail(17u, 118);
				}
				state.Boxes.RemoveAt(0);
				state.Opened++;
				Reward mail = null;
				uint num = 0u;
				PvfEpicGrowthSimulator.Weighted bonus = r.TreasureBox.Bonus;
				if ((object)bonus != null && Random.Next(10000) < bonus.Weight)
				{
					mail = new Reward($"box:{state.Opened}", new ActivityRewardItem[1]
					{
						new ActivityRewardItem((uint)bonus.Key, (uint)bonus.Count)
					});
					num = (uint)bonus.Key;
				}
				return new Outcome(0, new uint[4]
				{
					17u,
					0u,
					(uint)weighted.Key,
					num
				}, Push.Inventory | Push.Book | Push.Box, mail);
			}
		}
		return Fail(17u, 8);
	}

	public (ActivityClaimStatus Status, long Seals)? GrantSeals(long account, long character, Guid request, int amount)
	{
		bool flag = ((amount < 1 || amount > 1000000) ? true : false);
		if (flag || request == Guid.Empty)
		{
			throw new ArgumentException("巡礼之印须为1至1000000，且需要有效请求编号。");
		}
		return Grant(account, character, request, new { amount }, checked((State state, PvfEpicGrowthSimulator _) =>
		{
			state.Seals += amount;
		}), (State state) => state.Seals);
	}

	public (ActivityClaimStatus Status, long Boxes)? GrantBoxes(long account, long character, Guid request, int count)
	{
		bool flag = ((count < 1 || count > 20) ? true : false);
		if (flag || request == Guid.Empty)
		{
			throw new ArgumentException("宝箱须为1至20个，且需要有效请求编号。");
		}
		return Grant(account, character, request, new
		{
			boxes = count
		}, (State state, PvfEpicGrowthSimulator r) =>
		{
			for (int i = 0; i < count; i++)
			{
				if (state.Boxes.Count >= r.TreasureBox.MaximumCount)
				{
					break;
				}
				bool flag2 = Random.Next(10000) < r.TreasureBox.PrimevalBase + (long)r.TreasureBox.PrimevalBonus * (long)state.Fails;
				state.Fails = ((!flag2) ? (state.Fails + 1) : 0);
				state.Boxes.Add((byte)((!flag2) ? 1 : 2));
			}
		}, (State state) => state.Boxes.Count);
	}

	private (ActivityClaimStatus Status, long Value)? Grant(long account, long character, Guid request, object fingerprint, Action<State, PvfEpicGrowthSimulator> change, Func<State, long> value)
	{
		PvfEpicGrowthSimulator pvfEpicGrowthSimulator = Active();
		if ((object)pvfEpicGrowthSimulator == null)
		{
			return null;
		}
		long now = Now;
		var (activityEventRecord, state) = Load(account, pvfEpicGrowthSimulator, now);
		Roll(state, pvfEpicGrowthSimulator, now, online: false);
		change(state, pvfEpicGrowthSimulator);
		string text = "gm:" + request.ToString("N");
		ActivityClaimStatus activityClaimStatus = store.Claim(account, character, 2662, pvfEpicGrowthSimulator.Edition, activityEventRecord?.Revision ?? 0, Serialize(state), text, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			Edition = pvfEpicGrowthSimulator.Edition,
			key = text,
			fingerprint = fingerprint
		}))), null, now);
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2662 GM {JsonSerializer.Serialize(fingerprint)} account={account} {text} result={activityClaimStatus}");
		return (activityClaimStatus, value(Load(account, pvfEpicGrowthSimulator, now).State));
	}

	private (ActivityEventRecord? Record, State State) Load(long account, PvfEpicGrowthSimulator r, long now)
	{
		ActivityEventRecord activityEventRecord = store.Find(account, 2662);
		if (activityEventRecord?.Edition == r.Edition)
		{
			State state = JsonSerializer.Deserialize<State>(activityEventRecord.State, Json);
			if (state != null)
			{
				return (Record: activityEventRecord, State: state);
			}
		}
		return (Record: activityEventRecord, State: new State
		{
			Day = GameDay(now),
			Extractions = r.Extractions
		});
	}

	private static string Serialize(State state)
	{
		return JsonSerializer.Serialize(state, Json);
	}

	private bool Roll(State state, PvfEpicGrowthSimulator r, long now, bool online = true)
	{
		string text = GameDay(now);
		bool flag = state.Day != text;
		if (flag)
		{
			state.Day = text;
			state.Login = false;
			state.Runs = 0;
			state.StonesToday = 0;
			foreach (PvfEpicGrowthSimulator.Mission item in r.Missions.Where((PvfEpicGrowthSimulator.Mission m) => m.Daily && m.Id < state.Claimed.Length))
			{
				state.Claimed[item.Id] = false;
			}
			foreach (PvfEpicGrowthSimulator.ShopRow item2 in r.Shop.Where((PvfEpicGrowthSimulator.ShopRow s) => s.Period == 1))
			{
				state.Purchases[item2.Type] = 0;
			}
		}
		if (!online)
		{
			return flag;
		}
		bool flag2 = !state.Login;
		state.Login = true;
		return flag | flag2;
	}

	private int Progress(State state, PvfEpicGrowthSimulator r, PvfEpicGrowthSimulator.Mission mission)
	{
		long val = mission.Value;
		return (int)Math.Min(val, mission.Kind switch
		{
			"connect" => state.Login ? 1 : 0, 
			"end game" => state.Runs, 
			"drop oath item" => mission.Daily ? state.StonesToday : state.Stones, 
			"clear daily mission" => state.DailyDone, 
			"upgrade inven" => state.Bought[2], 
			"buy oath box" => state.Bought[9], 
			"synthesis" => state.Syntheses, 
			"buy fatigue buff" => state.Bought[3], 
			"buy all buff" => state.Bought[4], 
			"achieve set point" => Enumerable.Range(0, 12).Count((int set) => SetPoints(state, r, set) >= mission.Param), 
			"packaging" => state.Extracted, 
			_ => 0L, 
		});
	}

	private static int FreeSlot(State state)
	{
		return Array.FindIndex(state.Bag, 0, state.Capacity, (int slot) => slot == 0);
	}

	private static bool AddStone(State state, PvfEpicGrowthSimulator r, int index)
	{
		int num = FreeSlot(state);
		if (num >= 0)
		{
			PvfEpicGrowthSimulator.Item item = r.Find(index);
			if ((object)item != null && item.Stone)
			{
				int set = item.Set;
				if (set >= 0 && set < 12 && PvfEpicGrowthSimulator.Rank(item.Rarity) >= 1)
				{
					state.Bag[num] = index;
					state.Owned[item.Set][PvfEpicGrowthSimulator.Rank(item.Rarity)]++;
					return true;
				}
			}
		}
		return false;
	}

	private static void AddOathExp(State state, PvfEpicGrowthSimulator r, int exp)
	{
		exp = Cn110ActivityReliefR1700.EpicGrowth(exp);
		state.OathExp += Math.Max(0, exp);
		while (true)
		{
			PvfEpicGrowthSimulator.Oath oath = r.Oaths.FirstOrDefault((PvfEpicGrowthSimulator.Oath o) => o.Level == state.OathLevel);
			if ((object)oath == null || oath.Exp <= 0 || state.OathExp < oath.Exp)
			{
				break;
			}
			state.OathExp -= oath.Exp;
			state.OathLevel++;
		}
		PvfEpicGrowthSimulator.Oath oath2 = r.Oaths.FirstOrDefault((PvfEpicGrowthSimulator.Oath o) => o.Level == state.OathLevel);
		if ((object)oath2 != null && oath2.Exp == 0)
		{
			state.OathExp = 0;
		}
	}

	private static int[] Combination(State state, PvfEpicGrowthSimulator r, int set)
	{
		int[] array = state.Owned[set];
		int num = Math.Min(3, array[4]);
		int num2 = ((num > 0) ? (r.Stone(set, 8)?.Index ?? 0) : 0);
		if (num2 == 0)
		{
			num = 0;
		}
		List<int> list = new List<int>(11);
		(int, int)[] array2 = new (int, int)[3]
		{
			(3, 4),
			(2, 6),
			(1, 3)
		};
		for (int i = 0; i < array2.Length; i++)
		{
			(int, int) tuple = array2[i];
			int item = tuple.Item1;
			int item2 = tuple.Item2;
			PvfEpicGrowthSimulator.Item item3 = r.Stone(set, item2);
			if ((object)item3 == null)
			{
				continue;
			}
			for (int j = 0; j < array[item]; j++)
			{
				if (list.Count >= 11 - num)
				{
					break;
				}
				list.Add(item3.Index);
			}
		}
		while (list.Count < 11 - num)
		{
			list.Add(1);
		}
		int[] array3 = new int[11];
		for (int k = 0; k < Math.Min(8, list.Count); k++)
		{
			array3[k] = list[k];
		}
		for (int l = 0; l < num; l++)
		{
			array3[8 + l] = num2;
		}
		for (int m = 8; m < list.Count; m++)
		{
			array3[m + num] = list[m];
		}
		return array3;
	}

	private static int SetPoints(State state, PvfEpicGrowthSimulator r, int set)
	{
		PvfEpicGrowthSimulator.Item[] source = Combination(state, r, set).Select(r.Find).OfType<PvfEpicGrowthSimulator.Item>().ToArray();
		if (!source.Any((PvfEpicGrowthSimulator.Item s) => s.Set == set))
		{
			return 0;
		}
		return source.Where((PvfEpicGrowthSimulator.Item s) => s.Set == set || s.Set < 0).Sum((PvfEpicGrowthSimulator.Item s) => s.Points) + r.OathPoints(state.OathLevel);
	}

	private static uint Seals(State state)
	{
		return (uint)Math.Clamp(state.Seals, 0L, 4294967295L);
	}

	private EpicGrowthSimulatorCn115.State Snapshot(State state, PvfEpicGrowthSimulator r, long now)
	{
		uint[] array = new uint[11];
		int[] array2 = new int[2] { 3, 4 };
		foreach (int num in array2)
		{
			array[num] = (uint)((state.Buffs[num] > now) ? state.Buffs[num] : 0u);
		}
		if (state.Potion >= 0)
		{
			array[8] = uint.MaxValue;
		}
		EpicGrowthSimulatorCn115.Mission[] missions = new EpicGrowthSimulatorCn115.Mission[41];
		foreach (PvfEpicGrowthSimulator.Mission item in r.Missions.Where((PvfEpicGrowthSimulator.Mission m) => m.Id < missions.Length))
		{
			missions[item.Id] = new EpicGrowthSimulatorCn115.Mission((uint)Progress(state, r, item), state.Claimed[item.Id]);
		}
		byte[] array3 = new byte[132];
		for (int num2 = 0; num2 < 12; num2++)
		{
			int[] array4 = Combination(state, r, num2);
			for (int num3 = 0; num3 < 11; num3++)
			{
				array3[num2 * 11 + num3] = (byte)array4[num3];
			}
		}
		return new EpicGrowthSimulatorCn115.State(0u, Seals(state), (byte)Math.Clamp(state.Extractions, 0, 255), array, state.Purchases.Select((int p) => (byte)Math.Clamp(p, 0, 255)).ToArray(), (uint)state.Capacity, (from result in Combination(state, r, state.Set)
			select (uint)result).ToArray(), state.Bag.Select((int result) => (uint)result).ToArray(), state.BookClaimed.ToArray(), array3, missions, new EpicGrowthSimulatorCn115.Box((uint)state.Clears, (uint)state.Fails, (byte)((state.Boxes.Count > 0) ? state.Boxes[0] : 0), (uint)state.Boxes.Count), (uint)state.OathLevel, (uint)state.OathExp, state.Potion, state.Set);
	}

	private PvfEpicGrowthSimulator.Weighted? Pick(PvfEpicGrowthSimulator.Weighted[] rows)
	{
		long num = ((IEnumerable<PvfEpicGrowthSimulator.Weighted>)rows).Sum((Func<PvfEpicGrowthSimulator.Weighted, long>)((PvfEpicGrowthSimulator.Weighted x) => Math.Max(0, x.Weight)));
		if (num <= 0)
		{
			return null;
		}
		long num2 = (long)(Random.NextDouble() * (double)num);
		foreach (PvfEpicGrowthSimulator.Weighted weighted in rows)
		{
			if (weighted.Weight > 0)
			{
				if (num2 < weighted.Weight)
				{
					return weighted;
				}
				num2 -= weighted.Weight;
			}
		}
		return rows.Last((PvfEpicGrowthSimulator.Weighted x) => x.Weight > 0);
	}

	private ActivityRewardMail? Mail(long account, PvfEpicGrowthSimulator r, Reward reward)
	{
		List<MailAttachment> list = new List<MailAttachment>();
		ActivityRewardItem[] items = reward.Items;
		foreach (ActivityRewardItem activityRewardItem in items)
		{
			IReadOnlyList<MailAttachment>? readOnlyList;
			try
			{
				readOnlyList = plan(activityRewardItem.Item, activityRewardItem.Count);
			}
			catch (InvalidDataException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2662 mail plan rejected item={activityRewardItem.Item} x{activityRewardItem.Count}: {ex.Message}");
				return null;
			}
			if (readOnlyList == null || readOnlyList.Count <= 0)
			{
				return null;
			}
			list.AddRange(readOnlyList);
		}
		return new ActivityRewardMail(new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"activity|{account}|{2662}|{r.Edition}|{reward.Key}")).AsSpan(0, 16)), Cn115ActivityEvents.Sender(r.MailTitle, 2662), list, checked(Now + 2592000));
	}

	private static async Task PushAsync(GameConnectionState connection, EpicGrowthSimulatorCn115.State state, Push push, CancellationToken ct)
	{
		if (push.HasFlag(Push.State))
		{
			await SendAsync(connection, 2323, EpicGrowthSimulatorCn115.Build(state), ct);
			return;
		}
		if (push.HasFlag(Push.Inventory))
		{
			await SendAsync(connection, 2324, EpicGrowthSimulatorCn115.Inventory(state), ct);
		}
		if (push.HasFlag(Push.Book))
		{
			await SendAsync(connection, 2325, EpicGrowthSimulatorCn115.Book(state), ct);
		}
		if (push.HasFlag(Push.Missions))
		{
			await SendAsync(connection, 2326, EpicGrowthSimulatorCn115.MissionList(state), ct);
		}
		if (push.HasFlag(Push.Box))
		{
			await SendAsync(connection, 3005, EpicGrowthSimulatorCn115.TreasureBox(state), ct);
		}
		if (push.HasFlag(Push.Oath))
		{
			await SendAsync(connection, 3006, EpicGrowthSimulatorCn115.Oath(state), ct);
		}
	}

	private static Task SendAsync(GameConnectionState connection, ushort notification, byte[] body, CancellationToken ct)
	{
		return SendAsync(connection, 0, notification, body, ct);
	}

	private static Task SendAsync(GameConnectionState connection, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		bool flag = category == 0 && body.Length > 256;
		if (flag)
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(body);
			}
			body = memoryStream.ToArray();
		}
		int num = opcode % 14;
		bool flag2 = (((uint)(num - 2) <= 2u || num == 9 || num == 12) ? true : false);
		int num2;
		if (flag2)
		{
			num2 = 16;
		}
		else
		{
			num2 = ((opcode % 14 == 10) ? 4 : 8);
		}
		Array.Resize(ref body, (body.Length + num2 - 1) / num2 * num2);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true), flag), $"CN115 activity2662 {category}/{opcode}", ct);
	}
}
