using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class TotalWarRun
{
	public sealed record Checkpoint(int Version, Guid Id, string RulesHash, long Leader, RunState State, DateTimeOffset ReadyAt, DateTimeOffset? StartedAt, DateTimeOffset? Deadline, DateTimeOffset? FinishedAt, DateTimeOffset? ReentryAt, long Attempt, int Retreats, int CoinsUsed, PvfTotalWarCatalog.Cell Position, Member[] Members, TotalWarBattlefield.Checkpoint Battlefield, byte[] RewardDraw, byte[] FrozenReward, long[] MovieFinished, long[] Acknowledgements, DateTimeOffset? AbandonDeadline, long[] AbandonVotes)
	{
		public RecruitmentState? Recruitment { get; set; }

		public SceneSet? Scenes { get; set; }

		public SceneDeath[] SceneDeaths { get; set; } = Array.Empty<SceneDeath>();

		public long PotionEpoch { get; set; }

		public GroundDrop[] GroundDrops { get; set; } = Array.Empty<GroundDrop>();
	}

	public enum RunState
	{
		Countdown,
		Fighting,
		Suspended,
		Succeeded,
		Result,
		Complete,
		Abandoned
	}

	public sealed record Member(long Account, long Character, long Connection, byte Seat)
	{
		public DateTimeOffset? DisconnectedAt { get; set; }

		public bool Expired { get; set; }

		public bool Dead { get; set; }

		public int LifeGeneration { get; set; }

		public ushort X { get; set; }

		public ushort Y { get; set; }

		public int PotionsUsed { get; set; }

		public int[] DragonKills { get; set; } = Array.Empty<int>();
	}

	public sealed record GroundDrop(long Character, uint Key, PvfTotalWarCatalog.Cell Cell, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	public sealed record RecruitmentState(byte Server, byte Channel, PartyCn115.CreateRequest Options)
	{
		public RecruitmentState Copy()
		{
			return this with
			{
				Options = Options with
				{
					Title = Options.Title.ToArray(),
					SlotFilters = Options.SlotFilters.ToArray()
				}
			};
		}
	}

	public sealed record SceneActor(int Slot, int Monster, bool Blocking, bool Special);

	public sealed record Scene(PvfTotalWarCatalog.Cell Cell, int Map, SceneActor[] Actors);

	public sealed record SceneSet(string ContentFingerprint, TotalWarBattlefield.Checkpoint Origin, Scene[] Rooms);

	public sealed record SceneDeath(PvfTotalWarCatalog.Cell Cell, int Slot);

	private readonly PvfTotalWarCatalog rules;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private byte[] frozenReward = Array.Empty<byte>();

	private readonly HashSet<long> movieFinished = new HashSet<long>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private readonly HashSet<long> abandonVotes = new HashSet<long>();

	private readonly List<GroundDrop> groundDrops = new List<GroundDrop>();

	private RecruitmentState? recruitment;

	private SceneSet? scenes;

	private readonly HashSet<SceneDeath> sceneDeaths = new HashSet<SceneDeath>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => rules.Fingerprint;

	public long Leader { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset ReadyAt { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? Deadline { get; private set; }

	public DateTimeOffset? FinishedAt { get; private set; }

	public DateTimeOffset? ReentryAt { get; private set; }

	public DateTimeOffset? AbandonDeadline { get; private set; }

	public long Attempt { get; private set; }

	public int Retreats { get; private set; }

	public int CoinsUsed { get; private set; }

	public long PotionEpoch { get; private set; }

	public PvfTotalWarCatalog.Cell Position { get; private set; }

	public TotalWarBattlefield Battlefield { get; private set; }

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).Select(Copy).ToArray();

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 5) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public byte[] RewardDraw => rewardDraw.ToArray();

	public byte[] FrozenReward => frozenReward.ToArray();

	public IReadOnlySet<long> MovieFinished => movieFinished.ToHashSet();

	public int ElapsedMilliseconds
	{
		get
		{
			DateTimeOffset? startedAt = StartedAt;
			if (startedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
				startedAt = FinishedAt;
				if (startedAt.HasValue)
				{
					DateTimeOffset valueOrDefault2 = startedAt.GetValueOrDefault();
					return checked((int)(valueOrDefault2 - valueOrDefault).TotalMilliseconds);
				}
			}
			return 0;
		}
	}

	public IReadOnlyList<GroundDrop> GroundDrops => groundDrops.Select(CopyGround).ToArray();

	public RecruitmentState? Recruitment
	{
		get
		{
			return recruitment?.Copy();
		}
		init
		{
			recruitment = value?.Copy();
		}
	}

	public SceneSet? Scenes
	{
		get
		{
			if ((object)scenes != null)
			{
				return CopyScenes(scenes);
			}
			return null;
		}
	}

	public IReadOnlySet<SceneDeath> SceneDeaths => sceneDeaths.ToHashSet();

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public Checkpoint Capture()
	{
		return new Checkpoint(1, Id, RulesHash, Leader, State, ReadyAt, StartedAt, Deadline, FinishedAt, ReentryAt, Attempt, Retreats, CoinsUsed, Position, Members.ToArray(), Battlefield.Capture(), RewardDraw, FrozenReward, movieFinished.Order().ToArray(), acknowledgements.Order().ToArray(), AbandonDeadline, abandonVotes.Order().ToArray())
		{
			Recruitment = Recruitment,
			Scenes = Scenes,
			PotionEpoch = PotionEpoch,
			GroundDrops = GroundDrops.ToArray(),
			SceneDeaths = (from d in sceneDeaths
				orderby d.Cell.Y, d.Cell.X, d.Slot
				select d).ToArray()
		};
	}

	private TotalWarRun(PvfTotalWarCatalog rules, Checkpoint saved)
	{
		this.rules = rules;
		Id = saved.Id;
		Leader = saved.Leader;
		State = saved.State;
		ReadyAt = saved.ReadyAt;
		StartedAt = saved.StartedAt;
		Deadline = saved.Deadline;
		FinishedAt = saved.FinishedAt;
		ReentryAt = saved.ReentryAt;
		Attempt = saved.Attempt;
		Retreats = saved.Retreats;
		CoinsUsed = saved.CoinsUsed;
		Position = saved.Position;
		Member[] array = saved.Members;
		foreach (Member member in array)
		{
			members.Add(member.Character, Copy(member));
		}
		Battlefield = TotalWarBattlefield.Restore(rules, saved.Battlefield);
		rewardDraw = saved.RewardDraw.ToArray();
		frozenReward = saved.FrozenReward.ToArray();
		movieFinished.UnionWith(saved.MovieFinished);
		acknowledgements.UnionWith(saved.Acknowledgements);
		AbandonDeadline = saved.AbandonDeadline;
		abandonVotes.UnionWith(saved.AbandonVotes);
		recruitment = saved.Recruitment?.Copy();
		scenes = (((object)saved.Scenes == null) ? null : CopyScenes(saved.Scenes));
		sceneDeaths.UnionWith(saved.SceneDeaths);
		PotionEpoch = saved.PotionEpoch;
		groundDrops.AddRange(saved.GroundDrops.Select(CopyGround));
	}

	public static TotalWarRun Restore(PvfTotalWarCatalog rules, Checkpoint saved, DateTimeOffset now, bool disconnect = true, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		RaidSquadFriendlyOptions effectiveSquad = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		ValidateRoster(rules, saved.Leader, saved.Members);
		RunState state = saved.State;
		bool flag = (uint)(state - 3) <= 2u;
		bool flag2 = flag;
		state = saved.State;
		flag = (uint)(state - 4) <= 1u;
		bool flag3 = flag;
		flag = saved.Version != 1 || saved.Id == Guid.Empty || saved.RulesHash != rules.Fingerprint || !Enum.IsDefined(saved.State) || saved.Attempt < 0 || saved.Retreats < 0 || saved.CoinsUsed < 0 || saved.PotionEpoch < 0;
		if (!flag)
		{
			int x = saved.Position.X;
			bool flag4 = ((x < 0 || x > 6) ? true : false);
			flag = flag4;
		}
		bool flag5 = flag;
		if (!flag5)
		{
			int x = saved.Position.Y;
			bool flag4 = ((x < 0 || x > 6) ? true : false);
			flag5 = flag4;
		}
		if (flag5 || !rules.Maps.ContainsKey(saved.Position) || rules.Layout[saved.Position.Y * 7 + saved.Position.X] == "." || !saved.StartedAt.HasValue != !saved.Deadline.HasValue || !saved.StartedAt.HasValue != (saved.Attempt == 0))
		{
			goto IL_02c7;
		}
		DateTimeOffset? startedAt = saved.StartedAt;
		if (startedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = startedAt.GetValueOrDefault();
			int expectedLimit = effectiveSquad.EffectiveRaidDurationSeconds(rules.TimeLimit);
			bool deadlineMatches = saved.Deadline == valueOrDefault.AddSeconds(expectedLimit)
				|| (effectiveSquad.Enabled && saved.Deadline == valueOrDefault.AddSeconds(rules.TimeLimit));
			if (valueOrDefault < saved.ReadyAt || !deadlineMatches)
			{
				goto IL_02c7;
			}
		}
		int num = ((saved.State == RunState.Countdown && saved.StartedAt.HasValue) ? 1 : 0);
		goto IL_02c8;
		IL_02c7:
		num = 1;
		goto IL_02c8;
		IL_02c8:
		bool flag6 = (byte)num != 0;
		if (!flag6)
		{
			state = saved.State;
			bool flag4 = (uint)(state - 1) <= 1u;
			flag6 = flag4 && !saved.StartedAt.HasValue;
		}
		bool flag7 = flag6;
		if (!flag7)
		{
			bool flag4 = saved.ReentryAt.HasValue;
			if (flag4)
			{
				state = saved.State;
				bool flag8 = ((state == RunState.Suspended || state == RunState.Abandoned) ? true : false);
				flag4 = !flag8;
			}
			flag7 = flag4;
		}
		if (flag7 || flag2 != saved.FinishedAt.HasValue || (flag2 && (saved.Battlefield.Dragons.Length != rules.Dragons.Count || saved.FinishedAt < saved.StartedAt || saved.FinishedAt >= saved.Deadline)) || flag3 != (saved.FrozenReward.Length != 0) || (saved.RewardDraw.Length != 0 && !flag2) || (flag3 && saved.RewardDraw.Length == 0) || saved.Members.Any((Member m) => m.DragonKills.Any((int id) => !saved.Battlefield.Dragons.Contains(id))) || new long[3][] { saved.MovieFinished, saved.Acknowledgements, saved.AbandonVotes }.Any((long[] ids) => ids.Distinct().Count() != ids.Length || ids.Any((long id) => !saved.Members.Any((Member m) => m.Character == id))) || (saved.MovieFinished.Length != 0 && !flag2) || (saved.Acknowledgements.Length != 0 && !flag3) || !saved.AbandonDeadline.HasValue != (saved.AbandonVotes.Length == 0) || (saved.AbandonDeadline.HasValue && (flag2 || saved.State == RunState.Abandoned)))
		{
			throw new InvalidDataException("Invalid Total War run checkpoint");
		}
		TotalWarRun totalWarRun = new TotalWarRun(rules, saved)
		{
			SquadFriendly = effectiveSquad
		};
		if ((!saved.StartedAt.HasValue) ? (saved.Battlefield.Patrols.Length != 0) : (!saved.Battlefield.Patrols.Select((TotalWarBattlefield.Patrol p) => p.Id).ToHashSet().SetEquals(saved.Battlefield.Cells.Where((TotalWarCn115.Cell c) => c.Brute != 0).Select((Func<TotalWarCn115.Cell, int>)((TotalWarCn115.Cell c) => c.Brute)))))
		{
			throw new InvalidDataException("Total War patrol clocks differ from active actors");
		}
		RecruitmentState group = saved.Recruitment;
		if ((object)group != null && (group.Options.Mode != 12 || group.Options.Capacity < 1 || group.Options.Capacity > rules.PartyMaximum || group.Options.SlotFilters.Length != 8 || saved.Members.Any((Member m) => m.Seat >= group.Options.Capacity)))
		{
			throw new InvalidDataException("Invalid Total War recruitment checkpoint");
		}
		SceneSet sceneSet = saved.Scenes;
		if ((object)sceneSet != null)
		{
			totalWarRun.ValidateScenes(sceneSet);
		}
		if (saved.SceneDeaths.Distinct().Count() != saved.SceneDeaths.Length || (saved.SceneDeaths.Length != 0 && saved.Attempt == 0L) || saved.SceneDeaths.Any((SceneDeath d) =>
		{
			if (d.Slot >= 0)
			{
				SceneSet? sceneSet2 = saved.Scenes;
				if ((object)sceneSet2 == null)
				{
					return true;
				}
				return sceneSet2.Rooms.SingleOrDefault((Scene r) => r.Cell == d.Cell)?.Actors.Any((SceneActor a) => a.Slot == d.Slot) != true;
			}
			IReadOnlyList<PvfTotalWarCatalog.Cell> value;
			return !rules.BrutePaths.TryGetValue(-d.Slot, out value) || !value.Contains(d.Cell) || !saved.Battlefield.Brutes.Contains(-d.Slot);
		}) || (from d in saved.SceneDeaths
			where d.Slot < 0
			group d by d.Slot).Any((IGrouping<int, SceneDeath> g) => g.Count() != 1))
		{
			throw new InvalidDataException("Invalid Total War scene deaths");
		}
		if (totalWarRun.CoinsUsed > totalWarRun.Battlefield.CoinLimit)
		{
			throw new InvalidDataException("Total War coins exceed earned quota");
		}
		totalWarRun.ValidateGround(saved.GroundDrops);
		if (disconnect && !totalWarRun.Closed)
		{
			foreach (TotalWarBattlefield.Patrol item in totalWarRun.Battlefield.Patrols.Where((TotalWarBattlefield.Patrol p) => p.PausedAt.HasValue))
			{
				totalWarRun.Battlefield.ReleasePatrol(item.Id, now);
			}
			KeyValuePair<long, Member>[] array = totalWarRun.members.ToArray();
			for (int x = 0; x < array.Length; x++)
			{
				var (key, member2) = array[x];
				if (!member2.Expired)
				{
					totalWarRun.members[key] = member2 with
					{
						Connection = 0L,
						DisconnectedAt = (member2.DisconnectedAt ?? now)
					};
				}
			}
			if (totalWarRun.State == RunState.Fighting)
			{
				totalWarRun.State = RunState.Suspended;
			}
		}
		return totalWarRun;
	}

	public TotalWarRun(PvfTotalWarCatalog rules, long leader, IReadOnlyList<Member> roster, ulong seed, DateTimeOffset now)
	{
		this.rules = rules;
		ValidateRoster(rules, leader, roster);
		if (roster.Any((Member m) => m.DisconnectedAt.HasValue || m.Expired || m.Dead || m.LifeGeneration != 0 || m.PotionsUsed != 0 || m.DragonKills.Length != 0))
		{
			throw new InvalidDataException("New Total War roster contains prior progression");
		}
		foreach (Member item in roster)
		{
			members.Add(item.Character, Copy(item));
		}
		Leader = leader;
		ReadyAt = now.AddSeconds(rules.StartSeconds);
		Position = rules.Start;
		Battlefield = new TotalWarBattlefield(rules, seed);
	}

	public bool Owns(long account, long character, long connection)
	{
		if (members.TryGetValue(character, out Member value) && !value.Expired && !value.DisconnectedAt.HasValue && value.Account == account && value.Connection == connection)
		{
			return connection > 0;
		}
		return false;
	}

	private bool Online(long character)
	{
		if (members.TryGetValue(character, out Member value) && !value.Expired && !value.DisconnectedAt.HasValue)
		{
			return value.Connection > 0;
		}
		return false;
	}

	public int Remaining(DateTimeOffset now)
	{
		return (int)Math.Clamp(Math.Ceiling(((Deadline ?? ReadyAt) - now).TotalSeconds), 0.0, 2147483647.0);
	}

	public bool Start(long actor, DateTimeOffset now)
	{
		if (actor != Leader || !Online(actor) || State != RunState.Countdown || now < ReadyAt || members.Values.Any((Member m) => !m.Expired && !Online(m.Character)))
		{
			return false;
		}
		StartedAt = now;
		Deadline = now.AddSeconds(SquadFriendly.EffectiveRaidDurationSeconds(rules.TimeLimit));
		State = RunState.Fighting;
		Attempt++;
		Battlefield.StartPatrols(now);
		AdvancePatrols(now);
		return true;
	}

	public bool Move(long actor, long attempt, PvfTotalWarCatalog.Cell cell, DateTimeOffset now, bool allowUncleared = false)
	{
		AdvancePatrols(now);
		bool flag = !Live(actor, attempt, now) || members[actor].Dead || actor != Leader;
		int x;
		if (!flag)
		{
			x = cell.X;
			bool flag2 = ((x < 0 || x > 6) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			x = cell.Y;
			bool flag2 = ((x < 0 || x > 6) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || rules.Layout[cell.Y * 7 + cell.X] == "." || !rules.Maps.ContainsKey(cell) || (!allowUncleared && (object)scenes != null && !SceneClear(Position)))
		{
			return false;
		}
		x = cell.X - Position.X;
		int num = cell.Y - Position.Y;
		(int, int) tuple;
		switch (x)
		{
		case 1:
			if (num != 0)
			{
				goto default;
			}
			tuple = (1, 4);
			break;
		case -1:
			if (num != 0)
			{
				goto default;
			}
			tuple = (4, 1);
			break;
		case 0:
			if (num != -1)
			{
				if (num != 1)
				{
					goto default;
				}
				tuple = (8, 2);
				break;
			}
			tuple = (2, 8);
			break;
		default:
			tuple = (0, 0);
			break;
		}
		var (num2, num3) = tuple;
		if (num2 == 0 || (rules.Doors[Position] & num2) == 0 || (rules.Doors[cell] & num3) == 0)
		{
			return false;
		}
		Position = cell;
		AdvancePatrols(now);
		return true;
	}

	private bool Live(long actor, long attempt, DateTimeOffset now)
	{
		if (State == RunState.Fighting && Attempt == attempt && Deadline > now)
		{
			return Online(actor);
		}
		return false;
	}

	public TotalWarBattlefield.Kill? RecordKill(long actor, long attempt, PvfTotalWarCatalog.Cell cell, int monster, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || cell != Position)
		{
			return null;
		}
		TotalWarBattlefield.Kill kill = Battlefield.RecordKill(cell, monster);
		if ((object)kill == null)
		{
			return null;
		}
		KeyValuePair<long, Member>[] array;
		checked
		{
			if (kill.ResetPotions)
			{
				PotionEpoch++;
			}
			array = members.ToArray();
		}
		for (int i = 0; i < array.Length; i++)
		{
			var (num2, member2) = array[i];
			if (member2.Expired)
			{
				continue;
			}
			Member member3 = member2;
			int? dragon = kill.Dragon;
			if (dragon.HasValue)
			{
				int valueOrDefault = dragon.GetValueOrDefault();
				if (Online(num2))
				{
					member3 = member3 with
					{
						DragonKills = member2.DragonKills.Append(valueOrDefault).Distinct().Order()
							.ToArray()
					};
				}
			}
			if (kill.ResetPotions)
			{
				member3 = member3 with
				{
					PotionsUsed = 0,
					Dead = false
				};
			}
			members[num2] = member3;
		}
		if (Battlefield.DefeatedDragons.Count == rules.Dragons.Count)
		{
			State = RunState.Succeeded;
			FinishedAt = now;
			AbandonDeadline = null;
			abandonVotes.Clear();
		}
		return kill;
	}

	public bool Retreat(long actor, long attempt, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || actor != Leader)
		{
			return false;
		}
		AdvancePatrols(now);
		checked
		{
			Retreats++;
		}
		ReentryAt = now.AddSeconds(SquadFriendly.EffectiveRetreatRetrySeconds(rules.RetrySeconds[Math.Min(Retreats - 1, rules.RetrySeconds.Length - 1)]));
		State = RunState.Suspended;
		AdvancePatrols(now);
		ResetLife();
		return true;
	}

	public bool Resume(long actor, DateTimeOffset now)
	{
		if (actor != Leader || !Online(actor) || State != RunState.Suspended || ReentryAt > now || Deadline <= now || members.Values.Any((Member m) => !m.Expired && !Online(m.Character)))
		{
			return false;
		}
		AdvancePatrols(now);
		checked
		{
			Attempt++;
			ReentryAt = null;
			State = RunState.Fighting;
			AdvancePatrols(now);
			ResetLife();
			return true;
		}
	}

	private void ResetLife()
	{
		KeyValuePair<long, Member>[] array = members.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			var (key, member2) = array[i];
			members[key] = member2 with
			{
				Dead = false
			};
		}
	}

	public bool Die(long actor, long attempt, DateTimeOffset now, int generation = 0, ushort x = 0, ushort y = 0)
	{
		if (!Live(actor, attempt, now) || members[actor].Dead || (generation != 0 && generation != members[actor].LifeGeneration + 1))
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Dead = true,
			LifeGeneration = checked(members[actor].LifeGeneration + 1),
			X = x,
			Y = y
		};
		return true;
	}

	public bool Revive(long actor, long attempt, DateTimeOffset now, int? generation = null)
	{
		if (Live(actor, attempt, now) && members[actor].Dead && CoinsUsed < Battlefield.CoinLimit)
		{
			if (generation.HasValue)
			{
				int valueOrDefault = generation.GetValueOrDefault();
				if (valueOrDefault != members[actor].LifeGeneration)
				{
					goto IL_0056;
				}
			}
			CoinsUsed++;
			members[actor] = members[actor] with
			{
				Dead = false
			};
			return true;
		}
		goto IL_0056;
		IL_0056:
		return false;
	}

	public bool UsePotion(long actor, long attempt, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || members[actor].Dead || members[actor].PotionsUsed >= rules.PotionLimit)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			PotionsUsed = members[actor].PotionsUsed + 1
		};
		return true;
	}

	public bool Disconnect(long account, long character, long connection, DateTimeOffset now)
	{
		if (Closed || !Owns(account, character, connection))
		{
			return false;
		}
		AdvancePatrols(now);
		members[character] = members[character] with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		AdvancePatrols(now);
		return true;
	}

	public bool Reconnect(long account, long character, long connection, DateTimeOffset now)
	{
		if (!Closed && connection > 0 && members.TryGetValue(character, out Member value) && value.Account == account && !value.Expired && !members.Values.Any((Member m) => m.Character != character && m.Connection == connection))
		{
			DateTimeOffset? disconnectedAt = value.DisconnectedAt;
			if (disconnectedAt.HasValue && !(now >= disconnectedAt.GetValueOrDefault().AddSeconds(rules.DisconnectSeconds)))
			{
				AdvancePatrols(now);
				members[character] = value with
				{
					Connection = connection,
					DisconnectedAt = null
				};
				AdvancePatrols(now);
				return true;
			}
		}
		return false;
	}

	public bool Tick(DateTimeOffset now)
	{
		if (Closed)
		{
			return false;
		}
		bool result = AdvancePatrols(now);
		KeyValuePair<long, Member>[] array = members.ToArray();
		DateTimeOffset? disconnectedAt;
		for (int i = 0; i < array.Length; i++)
		{
			var (key, member2) = array[i];
			if (!member2.Expired)
			{
				disconnectedAt = member2.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(rules.DisconnectSeconds))
				{
					members[key] = member2 with
					{
						Connection = 0L,
						Expired = true
					};
					result = true;
				}
			}
		}
		if (members[Leader].Expired && members.Values.Any((Member m) => !m.Expired))
		{
			Leader = (from m in members.Values
				where !m.Expired
				orderby m.Seat
				select m).First().Character;
			result = true;
		}
		disconnectedAt = AbandonDeadline;
		if (disconnectedAt.HasValue)
		{
			DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
			if (now >= valueOrDefault)
			{
				AbandonDeadline = null;
				abandonVotes.Clear();
				result = true;
			}
		}
		RunState state = State;
		if ((uint)state <= 2u)
		{
			if (members.Values.All((Member m) => m.Expired))
			{
				goto IL_0213;
			}
			disconnectedAt = Deadline;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault2 = disconnectedAt.GetValueOrDefault();
				if (now >= valueOrDefault2)
				{
					goto IL_0213;
				}
			}
		}
		goto IL_0237;
		IL_0213:
		State = RunState.Abandoned;
		AbandonDeadline = null;
		abandonVotes.Clear();
		result = true;
		goto IL_0237;
		IL_0237:
		if (State == RunState.Result && members.Values.Where((Member m) => !m.Expired).All((Member m) => acknowledgements.Contains(m.Character)))
		{
			State = RunState.Complete;
			result = true;
		}
		return result;
	}

	private bool AdvancePatrols(DateTimeOffset now)
	{
		RunState state = State;
		if ((uint)(state - 1) <= 1u)
		{
			DateTimeOffset? deadline = Deadline;
			if (deadline.HasValue)
			{
				DateTimeOffset valueOrDefault = deadline.GetValueOrDefault();
				return Battlefield.AdvancePatrols((now < valueOrDefault) ? now : valueOrDefault, (State == RunState.Fighting && members.Keys.Any(Online)) ? Position : null);
			}
		}
		return false;
	}

	public bool VoteAbandon(long actor, bool agree, DateTimeOffset now)
	{
		bool flag = Closed;
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = flag2;
		}
		if (flag || !Online(actor))
		{
			return false;
		}
		if (!AbandonDeadline.HasValue)
		{
			if (actor != Leader || !agree)
			{
				return false;
			}
			AbandonDeadline = now.AddSeconds(rules.VoteSeconds);
		}
		DateTimeOffset value = now;
		DateTimeOffset? abandonDeadline = AbandonDeadline;
		if (value >= abandonDeadline)
		{
			return false;
		}
		if (!agree)
		{
			AbandonDeadline = null;
			abandonVotes.Clear();
			return true;
		}
		abandonVotes.Add(actor);
		if (members.Values.Where((Member m) => !m.Expired).All((Member m) => abandonVotes.Contains(m.Character)))
		{
			State = RunState.Abandoned;
			AbandonDeadline = null;
			abandonVotes.Clear();
		}
		return true;
	}

	public bool AbandonFromCamp(long actor)
	{
		bool flag = actor != Leader || !Online(actor);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = ((state == RunState.Countdown || state == RunState.Suspended) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Abandoned;
		AbandonDeadline = null;
		abandonVotes.Clear();
		return true;
	}

	public bool LeaveCamp(long actor, DateTimeOffset now)
	{
		bool flag = !Online(actor);
		if (!flag)
		{
			bool flag2;
			switch (State)
			{
			case RunState.Countdown:
			case RunState.Suspended:
			case RunState.Result:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Connection = 0L,
			DisconnectedAt = now,
			Expired = true
		};
		Tick(now);
		return true;
	}

	public bool RewardEligible(long character)
	{
		bool flag = members.TryGetValue(character, out Member value);
		if (flag)
		{
			RunState state = State;
			bool flag2 = (uint)(state - 3) <= 2u;
			flag = flag2;
		}
		if (flag)
		{
			return value.DragonKills.Length >= rules.MinimumBossKillsForReward;
		}
		return false;
	}

	public bool MovieEnd(long actor, DateTimeOffset now)
	{
		if (State != RunState.Succeeded || !Online(actor) || FinishedAt > now)
		{
			return false;
		}
		return movieFinished.Add(actor);
	}

	public bool ResultReady(DateTimeOffset now)
	{
		if (State == RunState.Succeeded)
		{
			DateTimeOffset? finishedAt = FinishedAt;
			if (finishedAt.HasValue)
			{
				if (!(now >= finishedAt.GetValueOrDefault().AddSeconds(rules.MovieSeconds)))
				{
					return members.Values.Where((Member m) => !m.Expired).All((Member m) => movieFinished.Contains(m.Character));
				}
				return true;
			}
		}
		return false;
	}

	public bool FreezeDraw(byte[] value)
	{
		if (State != RunState.Succeeded || value.Length == 0)
		{
			return false;
		}
		if (rewardDraw.Length != 0)
		{
			return ((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value);
		}
		rewardDraw = value.ToArray();
		return true;
	}

	public bool CommitReward(byte[] value, DateTimeOffset now)
	{
		if (!ResultReady(now) || rewardDraw.Length == 0 || value.Length == 0)
		{
			return false;
		}
		frozenReward = value.ToArray();
		State = RunState.Result;
		return true;
	}

	public bool Acknowledge(long actor)
	{
		if (State != RunState.Result || !Online(actor))
		{
			return false;
		}
		acknowledgements.Add(actor);
		if (members.Values.Where((Member m) => !m.Expired).All((Member m) => acknowledgements.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
		return true;
	}

	private static Member Copy(Member m)
	{
		return m with
		{
			DragonKills = m.DragonKills.ToArray()
		};
	}

	private static void ValidateRoster(PvfTotalWarCatalog rules, long leader, IReadOnlyList<Member> roster)
	{
		if (roster.Count < 1 || roster.Count > rules.PartyMaximum || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Character <= 0 || m.Account < 0 || m.Seat >= rules.PartyMaximum || m.Connection < 0 || (m.Connection == 0L && !m.DisconnectedAt.HasValue) || (m.Connection > 0 && m.DisconnectedAt.HasValue) || (m.Expired && m.Connection > 0) || m.LifeGeneration < 0 || (m.Dead && m.LifeGeneration == 0) || m.PotionsUsed < 0 || m.PotionsUsed > rules.PotionLimit || m.DragonKills.Distinct().Count() != m.DragonKills.Length || m.DragonKills.Any((int d) => (d < 1 || d > 3) ? true : false)) || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count || (from m in roster
			where m.Connection > 0
			select m.Connection).Distinct().Count() != Enumerable.Count(roster, (Member m) => m.Connection > 0))
		{
			throw new InvalidDataException("Invalid Total War roster");
		}
	}

	public void AddGroundDrops(PvfTotalWarCatalog.Cell cell, int slot, IReadOnlyList<GroundDrop> drops)
	{
		if (!sceneDeaths.Contains(new SceneDeath(cell, slot)) || drops.Any((GroundDrop d) => d.Cell != cell || d.MonsterSlot != slot || d.PickedSlot.HasValue) || groundDrops.Any((GroundDrop d) => d.Cell == cell && d.MonsterSlot == slot))
		{
			throw new InvalidDataException("Total War loot does not belong to a new scene death");
		}
		GroundDrop[] drops2 = groundDrops.Concat(drops).ToArray();
		ValidateGround(drops2);
		groundDrops.AddRange(drops.Select(CopyGround));
	}

	public bool PickGround(long character, long attempt, uint key, short slot, DateTimeOffset now)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Attempt != attempt || !Online(character) || members[character].Dead || (State == RunState.Fighting && Deadline <= now) || rewardDraw.Length != 0 || slot < 0)
		{
			return false;
		}
		int num = groundDrops.FindIndex((GroundDrop d) => d.Key == key && d.Character == character && d.Cell == Position && !d.PickedSlot.HasValue);
		if (num < 0)
		{
			return false;
		}
		groundDrops[num] = groundDrops[num] with
		{
			PickedSlot = slot
		};
		return true;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops)
	{
		if (drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || drops.Any((GroundDrop d) =>
		{
			if (d.Key != 0 && members.ContainsKey(d.Character) && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && sceneDeaths.Contains(new SceneDeath(d.Cell, d.MonsterSlot)) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
				{
					if (BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) == 0)
					{
						return BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(6)) == 0;
					}
					return false;
				}
			}
			return true;
		}))
		{
			throw new InvalidDataException("Invalid Total War ground loot");
		}
	}

	private static GroundDrop CopyGround(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}

	public void BindScenes(SceneSet value)
	{
		if (State != RunState.Countdown || (object)scenes != null)
		{
			throw new InvalidDataException("Total War scenes are already frozen");
		}
		ValidateScenes(value);
		if (!((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(value.Origin).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(Battlefield.Capture())))
		{
			throw new InvalidDataException("Total War scene layout differs from admission");
		}
		scenes = CopyScenes(value);
	}

	public bool SceneActorAlive(PvfTotalWarCatalog.Cell cell, int slot)
	{
		int x = cell.X;
		bool flag = ((x < 0 || x > 6) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int y = cell.Y;
			bool flag3 = ((y < 0 || y > 6) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			return false;
		}
		if (slot < 0)
		{
			if (rules.Brutes.ContainsKey(-slot))
			{
				return Battlefield.Cells[cell.Y * 7 + cell.X].Brute == -slot;
			}
			return false;
		}
		SceneActor actor = scenes?.Rooms.SingleOrDefault((Scene r) => r.Cell == cell)?.Actors.SingleOrDefault((SceneActor a) => a.Slot == slot);
		if ((object)actor == null || sceneDeaths.Contains(new SceneDeath(cell, slot)))
		{
			return false;
		}
		if (rules.Brutes.Values.Any((PvfTotalWarCatalog.Actor b) => b.Monster == actor.Monster))
		{
			return false;
		}
		if (actor.Special)
		{
			return Battlefield.Actors(cell).Contains(actor.Monster);
		}
		return Battlefield.Cells[cell.Y * 7 + cell.X].Cleared == 0;
	}

	public bool SceneClear(PvfTotalWarCatalog.Cell cell)
	{
		Scene scene = scenes?.Rooms.SingleOrDefault((Scene r) => r.Cell == cell);
		if ((object)scene != null && Battlefield.Cells[cell.Y * 7 + cell.X].Brute == 0)
		{
			return scene.Actors.All((SceneActor a) => !a.Blocking || !SceneActorAlive(cell, a.Slot));
		}
		return false;
	}

	public bool RecordSceneKill(long actor, long attempt, PvfTotalWarCatalog.Cell cell, int slot, int monster, DateTimeOffset now)
	{
		if (!Live(actor, attempt, now) || Position != cell || !SceneActorAlive(cell, slot))
		{
			return false;
		}
		if (slot < 0)
		{
			if (rules.Brutes[-slot].Monster != monster || (object)RecordKill(actor, attempt, cell, monster, now) == null)
			{
				return false;
			}
			return sceneDeaths.Add(new SceneDeath(cell, slot));
		}
		SceneActor sceneActor = scenes.Rooms.Single((Scene r) => r.Cell == cell).Actors.Single((SceneActor a) => a.Slot == slot);
		if (sceneActor.Monster != monster || (sceneActor.Special && (object)RecordKill(actor, attempt, cell, monster, now) == null))
		{
			return false;
		}
		return sceneDeaths.Add(new SceneDeath(cell, slot));
	}

	private void ValidateScenes(SceneSet value)
	{
		TotalWarBattlefield totalWarBattlefield = TotalWarBattlefield.Restore(rules, value.Origin);
		HashSet<PvfTotalWarCatalog.Cell> hashSet = rules.Maps.Keys.Where((PvfTotalWarCatalog.Cell c) => rules.Layout[c.Y * 7 + c.X] != "." || c == rules.Result).ToHashSet();
		if (value.ContentFingerprint.Length != 64 || value.ContentFingerprint.Any((char c) => !Uri.IsHexDigit(c)) || value.Rooms.Length != hashSet.Count || !value.Rooms.Select((Scene r) => r.Cell).ToHashSet().SetEquals(hashSet) || value.Origin.Cells.Any((TotalWarCn115.Cell c) => c.Cleared != 0 || ((c.Named != 0) ? 1 : 0) + ((c.Brute != 0) ? 1 : 0) + ((c.Hidden != 0) ? 1 : 0) > 1) || value.Origin.Dragons.Length + value.Origin.Named.Length + value.Origin.Hidden.Length + value.Origin.Brutes.Length != 0)
		{
			throw new InvalidDataException("Invalid Total War initial scene manifest");
		}
		for (int num = 0; num < 49; num++)
		{
			TotalWarCn115.Cell cell = Battlefield.Cells[num];
			TotalWarCn115.Cell cell2 = value.Origin.Cells[num];
			if ((cell.Named != 0 && cell.Named != cell2.Named) || (cell.Hidden != 0 && cell.Hidden != cell2.Hidden))
			{
				throw new InvalidDataException("Total War surviving actors moved from admission");
			}
		}
		Scene[] rooms = value.Rooms;
		foreach (Scene room in rooms)
		{
			int[] special = totalWarBattlefield.Actors(room.Cell);
			if (room.Map != totalWarBattlefield.Map(room.Cell) || room.Actors.Length > 255 || !room.Actors.Select((SceneActor a) => a.Slot).SequenceEqual(Enumerable.Range(0, room.Actors.Length)) || room.Actors.Any((SceneActor a) => a.Monster <= 0 || a.Special != special.Contains(a.Monster)) || special.Any((int m) => room.Actors.Count((SceneActor a) => a.Monster == m) != 1))
			{
				throw new InvalidDataException("Total War scene actors differ from their frozen layout");
			}
		}
	}

	private static SceneSet CopyScenes(SceneSet value)
	{
		return value with
		{
			Origin = value.Origin with
			{
				Cells = value.Origin.Cells.ToArray(),
				Gauges = value.Origin.Gauges.ToArray(),
				InitialGauges = value.Origin.InitialGauges.ToArray(),
				Dragons = value.Origin.Dragons.ToArray(),
				Named = value.Origin.Named.ToArray(),
				Hidden = value.Origin.Hidden.ToArray(),
				Brutes = value.Origin.Brutes.ToArray(),
				Patrols = value.Origin.Patrols.ToArray()
			},
			Rooms = value.Rooms.Select((Scene r) => r with
			{
				Actors = r.Actors.ToArray()
			}).ToArray()
		};
	}
}
