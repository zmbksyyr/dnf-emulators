using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class BlackPurgatoryRun
{
	public sealed record Checkpoint(Guid Id, string RulesHash, int Mode, long Leader, RunState State, Member[] Members, BlackPurgatoryEncounter.Checkpoint Encounter, DateTimeOffset? StartedAt, DateTimeOffset? SucceededAt, long Attempt, int CoinsUsed, int Retreats, DateTimeOffset? RetreatedAt, DateTimeOffset? RetreatReadyAt, long[] Participants, long[] Movies, long[] Acknowledgements, byte[] RewardDraw, byte[] RewardPlan)
	{
		public bool? AdmissionCommitted { get; set; }

		public LegionRun.RecruitmentState? Recruitment { get; set; }

		public GroundDrop[] Ground { get; set; } = Array.Empty<GroundDrop>();

		public SemiraidEncounter.Death[] RolledDeaths { get; set; } = Array.Empty<SemiraidEncounter.Death>();
	}

	public enum RunState
	{
		Ready,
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

		public int ApcUsed { get; set; }

		public DateTimeOffset? ApcUsedAt { get; set; }

		public int ResetUsed { get; set; }
	}

	public sealed record GroundDrop(long Character, uint Key, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfBlackPurgatoryCatalog catalog;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> movies = new HashSet<long>();

	private readonly HashSet<long> acknowledgements = new HashSet<long>();

	private byte[] rewardDraw = Array.Empty<byte>();

	private byte[] rewardPlan = Array.Empty<byte>();

	private LegionRun.RecruitmentState? recruitment;

	private readonly List<GroundDrop> ground = new List<GroundDrop>();

	private readonly HashSet<SemiraidEncounter.Death> rolledDeaths = new HashSet<SemiraidEncounter.Death>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash { get; }

	public PvfBlackPurgatoryCatalog.Mode Mode { get; }

	public BlackPurgatoryEncounter Encounter { get; private set; }

	public long Leader { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? ReadyAt => StartedAt?.AddSeconds(catalog.EnterSeconds);

	public DateTimeOffset? Deadline => ReadyAt?.AddSeconds(Mode.Seconds);

	public DateTimeOffset? SucceededAt { get; private set; }

	public long Attempt { get; private set; }

	public int CoinsUsed { get; private set; }

	public int CoinLimit => Mode.CoinLimit;

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 6) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlySet<long> Participants => participants.ToHashSet();

	public IReadOnlySet<long> Acknowledgements => acknowledgements.ToHashSet();

	public byte[] RewardDraw => rewardDraw.ToArray();

	public byte[] RewardPlan => rewardPlan.ToArray();

	public LegionRun.RecruitmentState? Recruitment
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

	public int Retreats { get; private set; }

	public DateTimeOffset? RetreatedAt { get; private set; }

	public DateTimeOffset? RetreatReadyAt { get; private set; }

	public IReadOnlyList<GroundDrop> GroundDrops => ground.Select(CopyGround).ToArray();

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Mode.Id, Leader, State, Members.ToArray(), Encounter.Capture(), StartedAt, SucceededAt, Attempt, CoinsUsed, Retreats, RetreatedAt, RetreatReadyAt, participants.Order().ToArray(), movies.Order().ToArray(), acknowledgements.Order().ToArray(), RewardDraw, RewardPlan)
		{
			AdmissionCommitted = AdmissionCommitted,
			Recruitment = Recruitment,
			Ground = GroundDrops.ToArray(),
			RolledDeaths = (from d in rolledDeaths
				orderby d.Room, d.Layer, d.Slot
				select d).ToArray()
		};
	}

	public static BlackPurgatoryRun Restore(PvfBlackPurgatoryCatalog catalog, PvfLegacyRaidScene template, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		Member[] roster = saved.Members.Select((Member m, int i) => new Member(m.Account, m.Character, i + 1, m.Seat)).ToArray();
		BlackPurgatoryRun run = new BlackPurgatoryRun(catalog, saved.Mode, template, saved.Leader, roster, BlackPurgatoryLayout.Restore(catalog, saved.Encounter.Layout));
		if (saved.Id == Guid.Empty || saved.RulesHash != run.RulesHash || !Enum.IsDefined(saved.State) || saved.Attempt < 0 || saved.CoinsUsed < 0 || saved.Members.Any((Member m) => m.Connection < 0 || m.Connection == 0 != m.DisconnectedAt.HasValue || (m.Expired && m.Connection != 0L) || m.LifeGeneration < 0 || (m.Dead && m.LifeGeneration == 0)) || (from m in saved.Members
			where m.Connection > 0
			select m.Connection).Distinct().Count() != saved.Members.Count((Member m) => m.Connection > 0) || new long[3][] { saved.Participants, saved.Movies, saved.Acknowledgements }.Any((long[] a) => a.Distinct().Count() != a.Length || a.Any((long m) => !run.members.ContainsKey(m))))
		{
			throw Bad("checkpoint identity");
		}
		run.Encounter = BlackPurgatoryEncounter.Restore(catalog, template, saved.Encounter);
		Cn110ChallengeAdmission.ValidateSaved(saved.AdmissionCommitted, (int)saved.State);
		run.AdmissionCommitted = saved.AdmissionCommitted;
		run.StartedAt = saved.StartedAt;
		RunState state = saved.State;
		bool flag = (uint)(state - 4) <= 2u;
		bool flag2 = flag;
		state = saved.State;
		flag = (uint)(state - 5) <= 1u;
		bool flag3 = flag;
		flag = saved.CoinsUsed > run.CoinLimit || saved.CoinsUsed > saved.Members.Sum((Member m) => m.LifeGeneration) || flag2 != run.Encounter.Complete || flag2 != saved.SucceededAt.HasValue || (flag2 && (saved.Participants.Length == 0 || saved.SucceededAt < run.ReadyAt || saved.SucceededAt >= run.Deadline));
		if (!flag)
		{
			state = saved.State;
			bool flag4 = ((state == RunState.Ready || state == RunState.Abandoned) ? true : false);
			flag = !flag4 && !saved.StartedAt.HasValue;
		}
		bool flag5 = flag || (saved.StartedAt.HasValue && saved.Members.Length < run.Mode.MinimumMembers) || (saved.State == RunState.Ready && (saved.StartedAt.HasValue || saved.Attempt != 0L)) || (saved.State == RunState.Countdown && saved.Attempt != 0);
		if (!flag5)
		{
			state = saved.State;
			bool flag4 = (uint)(state - 2) <= 4u;
			flag5 = flag4 && saved.Attempt == 0;
		}
		if (flag5 || (saved.Attempt == 0L && (saved.Encounter.Combat.Deaths.Length != 0 || saved.Encounter.Combat.Room != 0 || saved.CoinsUsed != 0 || saved.Members.Any((Member m) => m.LifeGeneration != 0 || m.ResetUsed != 0 || m.ApcUsed != 0))) || (!flag2 && (saved.Participants.Length != 0 || saved.Movies.Length != 0 || saved.RewardDraw.Length != 0 || saved.RewardPlan.Length != 0)) || flag3 != (saved.RewardPlan.Length != 0) || (flag3 && saved.RewardDraw.Length == 0) || (!flag3 && saved.Acknowledgements.Length != 0) || (saved.State == RunState.Complete && saved.Members.Any((Member m) => !m.Expired && !saved.Acknowledgements.Contains(m.Character))))
		{
			throw Bad("checkpoint progression");
		}
		if (saved.Retreats >= 0 && saved.Retreats <= run.Mode.RetreatSeconds.Length)
		{
			DateTimeOffset? retreatedAt = saved.RetreatedAt;
			if (!retreatedAt.HasValue)
			{
				goto IL_070c;
			}
			DateTimeOffset valueOrDefault = retreatedAt.GetValueOrDefault();
			if (saved.Attempt != 0L)
			{
				DateTimeOffset value = valueOrDefault;
				retreatedAt = run.ReadyAt;
				if (!(value < retreatedAt))
				{
					value = valueOrDefault;
					retreatedAt = run.Deadline;
					if (!(value >= retreatedAt) && !(saved.RetreatReadyAt != valueOrDefault.AddSeconds((saved.Retreats != 0) ? run.Mode.RetreatSeconds[saved.Retreats - 1] : 0)))
					{
						goto IL_070c;
					}
				}
			}
		}
		goto IL_0763;
		IL_070c:
		if ((saved.RetreatedAt.HasValue || (saved.Retreats == 0 && !saved.RetreatReadyAt.HasValue)) && !saved.Members.Any((Member m) =>
		{
			if (m.ResetUsed >= 0 && m.ResetUsed <= run.Mode.ResetSkillLimit && m.ApcUsed >= 0 && m.ApcUsed <= (run.Encounter.Apc?.Uses ?? 0) && m.ApcUsed > 0 == m.ApcUsedAt.HasValue)
			{
				DateTimeOffset? apcUsedAt = m.ApcUsedAt;
				if (apcUsedAt.HasValue)
				{
					DateTimeOffset valueOrDefault2 = apcUsedAt.GetValueOrDefault();
					DateTimeOffset value2 = valueOrDefault2;
					apcUsedAt = run.ReadyAt;
					if (!(value2 < apcUsedAt))
					{
						value2 = valueOrDefault2;
						apcUsedAt = run.Deadline;
						if (!(value2 >= apcUsedAt))
						{
							value2 = valueOrDefault2;
							apcUsedAt = saved.SucceededAt;
							return value2 > apcUsedAt;
						}
					}
					return true;
				}
				return false;
			}
			return true;
		}))
		{
			run.Id = saved.Id;
			run.State = saved.State;
			run.SucceededAt = saved.SucceededAt;
			run.Attempt = saved.Attempt;
			run.CoinsUsed = saved.CoinsUsed;
			run.Retreats = saved.Retreats;
			run.RetreatedAt = saved.RetreatedAt;
			run.RetreatReadyAt = saved.RetreatReadyAt;
			run.members.Clear();
			Member[] array = saved.Members;
			foreach (Member member in array)
			{
				run.members.Add(member.Character, member);
			}
			run.participants.UnionWith(saved.Participants);
			run.movies.UnionWith(saved.Movies);
			run.acknowledgements.UnionWith(saved.Acknowledgements);
			run.rewardDraw = saved.RewardDraw.ToArray();
			run.rewardPlan = saved.RewardPlan.ToArray();
			run.recruitment = saved.Recruitment?.Copy();
			run.ValidateGround(saved.Ground, saved.RolledDeaths);
			run.ground.AddRange(saved.Ground.Select(CopyGround));
			run.rolledDeaths.UnionWith(saved.RolledDeaths);
			if (disconnect && !run.Closed)
			{
				array = run.members.Values.ToArray();
				foreach (Member member2 in array)
				{
					if (!member2.Expired)
					{
						run.members[member2.Character] = member2 with
						{
							Connection = 0L,
							DisconnectedAt = (member2.DisconnectedAt ?? now)
						};
					}
				}
				if (run.State == RunState.Fighting)
				{
					run.State = RunState.Suspended;
					run.Attempt++;
				}
			}
			return run;
		}
		goto IL_0763;
		IL_0763:
		throw Bad("checkpoint clocks");
	}

	public BlackPurgatoryRun(PvfBlackPurgatoryCatalog catalog, int mode, PvfLegacyRaidScene template, long leader, IReadOnlyList<Member> roster, BlackPurgatoryLayout layout)
	{
		this.catalog = catalog;
		Mode = catalog.Modes[mode];
		Leader = leader;
		int capacity = 4;
		if (roster.Count < 1 || roster.Count > capacity || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.Seat >= capacity || m.DisconnectedAt.HasValue || m.Expired || m.Dead || m.LifeGeneration != 0 || m.ApcUsed != 0 || m.ApcUsedAt.HasValue || m.ResetUsed != 0) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count)
		{
			throw Bad("roster");
		}
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
		if (layout.Mode != mode)
		{
			throw Bad("mode/layout mismatch");
		}
		Encounter = new BlackPurgatoryEncounter(catalog, layout, template);
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { catalog.Fingerprint, template }))).ToLowerInvariant();
	}

	private bool Online(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && !value.Expired && !value.DisconnectedAt.HasValue)
		{
			return value.Connection > 0;
		}
		return false;
	}

	public bool Owns(long account, long actor, long connection)
	{
		if (Online(actor) && members[actor].Account == account)
		{
			return members[actor].Connection == connection;
		}
		return false;
	}

	private bool AllOnline()
	{
		if (members.Values.Any((Member m) => !m.Expired))
		{
			return members.Values.Where((Member m) => !m.Expired).All((Member m) => Online(m.Character));
		}
		return false;
	}

	private bool Current(long actor, long connection, long attempt)
	{
		if (State == RunState.Fighting && Attempt == attempt && Online(actor))
		{
			return members[actor].Connection == connection;
		}
		return false;
	}

	public bool Start(long actor, DateTimeOffset now)
	{
		if (State != RunState.Ready || actor != Leader || members.Count < Mode.MinimumMembers || !AllOnline())
		{
			return false;
		}
		StartedAt = now;
		State = RunState.Countdown;
		return true;
	}

	public bool Kill(long actor, long connection, long attempt, int room, int layer, int slot, uint monster, DateTimeOffset now)
	{
		Advance(now);
		int count = Encounter.RescuedMaps.Count;
		if (!Current(actor, connection, attempt) || !Encounter.Kill(room, layer, slot, monster))
		{
			return false;
		}
		if (Encounter.RescuedMaps.Count != count)
		{
			Member[] array = members.Values.ToArray();
			foreach (Member member in array)
			{
				members[member.Character] = member with
				{
					ApcUsed = 0,
					ApcUsedAt = null
				};
			}
		}
		if (Encounter.Complete)
		{
			participants.UnionWith(from m in members.Values
				where Online(m.Character)
				select m.Character);
			SucceededAt = now;
			State = RunState.Succeeded;
		}
		return true;
	}

	public bool Move(long actor, long connection, long attempt, int x, int y, DateTimeOffset now, bool nextLayer = false, bool allowUncleared = false)
	{
		Advance(now);
		if (Current(actor, connection, attempt) && actor == Leader && members.Values.Any((Member m) => Online(m.Character) && !m.Dead))
		{
			return Encounter.Move(x, y, nextLayer, allowUncleared);
		}
		return false;
	}

	public bool UseApc(long actor, long connection, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (Current(actor, connection, attempt) && !members[actor].Dead)
		{
			PvfBlackPurgatoryCatalog.Apc apc = Encounter.Apc;
			if ((object)apc != null)
			{
				Member member = members[actor];
				if (member.ApcUsed < apc.Uses)
				{
					DateTimeOffset? apcUsedAt = member.ApcUsedAt;
					if (!apcUsedAt.HasValue || !(apcUsedAt.GetValueOrDefault().AddMilliseconds(apc.CooldownMilliseconds) > now))
					{
						members[actor] = member with
						{
							ApcUsed = member.ApcUsed + 1,
							ApcUsedAt = now
						};
						return true;
					}
				}
				return false;
			}
		}
		return false;
	}

	public bool ResetSkills(long actor, long connection, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (!Current(actor, connection, attempt) || members[actor].Dead || members[actor].ResetUsed >= Mode.ResetSkillLimit)
		{
			return false;
		}
		Member member = members[actor];
		members[actor] = member with
		{
			ResetUsed = member.ResetUsed + 1
		};
		return true;
	}

	public bool Die(long actor, long connection, long attempt, int generation, ushort x, ushort y, DateTimeOffset now)
	{
		Advance(now);
		if (!Current(actor, connection, attempt) || members[actor].Dead || generation != members[actor].LifeGeneration + 1)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Dead = true,
			LifeGeneration = generation,
			X = x,
			Y = y
		};
		return true;
	}

	public bool Revive(long actor, long connection, long attempt, int generation, DateTimeOffset now)
	{
		Advance(now);
		if (!Current(actor, connection, attempt) || !members[actor].Dead || generation != members[actor].LifeGeneration || CoinsUsed >= CoinLimit || Encounter.Current.CanRebirth == false)
		{
			return false;
		}
		CoinsUsed++;
		members[actor] = members[actor] with
		{
			Dead = false
		};
		return true;
	}

	public bool Suspend(long actor, long connection, long attempt, DateTimeOffset now)
	{
		Advance(now);
		if (!Current(actor, connection, attempt) || actor != Leader)
		{
			return false;
		}
		Retreats = Math.Min(Mode.RetreatSeconds.Length, Retreats + 1);
		RetreatedAt = now;
		RetreatReadyAt = now.AddSeconds((Retreats != 0) ? Mode.RetreatSeconds[Retreats - 1] : 0);
		State = RunState.Suspended;
		Attempt++;
		return true;
	}

	public bool Resume(long actor, DateTimeOffset now)
	{
		Advance(now);
		if (State != RunState.Suspended || actor != Leader || !AllOnline() || RetreatReadyAt > now)
		{
			return false;
		}
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			if (!member.Expired)
			{
				members[member.Character] = member with
				{
					Dead = false
				};
			}
		}
		State = RunState.Fighting;
		Attempt++;
		return true;
	}

	public bool Disconnect(long actor, long connection, DateTimeOffset now)
	{
		if (Closed || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		members[actor] = members[actor] with
		{
			Connection = 0L,
			DisconnectedAt = now
		};
		if (State == RunState.Fighting)
		{
			State = RunState.Suspended;
			Attempt++;
		}
		return true;
	}

	public bool Reconnect(long account, long actor, long connection, DateTimeOffset now)
	{
		Advance(now);
		if (Closed || connection <= 0 || !members.TryGetValue(actor, out Member value) || value.Account != account || value.Expired || (!value.DisconnectedAt.HasValue && value.Connection != connection) || members.Values.Any((Member n) => n.Character != actor && n.Connection == connection))
		{
			return false;
		}
		members[actor] = value with
		{
			Connection = connection,
			DisconnectedAt = null
		};
		return true;
	}

	public void Advance(DateTimeOffset now)
	{
		if (Closed)
		{
			return;
		}
		Member[] array = members.Values.ToArray();
		foreach (Member member in array)
		{
			if (!member.Expired)
			{
				DateTimeOffset? disconnectedAt = member.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(catalog.DisconnectSeconds))
				{
					members[member.Character] = member with
					{
						Connection = 0L,
						Expired = true
					};
				}
			}
		}
		if (members[Leader].Expired)
		{
			Member member2 = Members.FirstOrDefault((Member m) => !m.Expired);
			if ((object)member2 != null)
			{
				Leader = member2.Character;
			}
		}
		if (State == RunState.Countdown && members.Values.Any((Member m) => m.Expired))
		{
			State = RunState.Abandoned;
			Attempt++;
			return;
		}
		RunState state = State;
		bool flag = (uint)state <= 3u;
		if (flag && (members.Values.All((Member m) => m.Expired) || Deadline <= now))
		{
			State = RunState.Abandoned;
			Attempt++;
			return;
		}
		if (State == RunState.Countdown)
		{
			DateTimeOffset? disconnectedAt = ReadyAt;
			DateTimeOffset dateTimeOffset = now;
			if (disconnectedAt.HasValue && disconnectedAt.GetValueOrDefault() <= dateTimeOffset && AllOnline())
			{
				State = RunState.Fighting;
				Attempt++;
			}
		}
		if (State == RunState.Result && members.Values.All((Member m) => m.Expired || acknowledgements.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
	}

	public void FreezeDraw(byte[] draw)
	{
		if (State != RunState.Succeeded || draw.Length == 0 || (rewardDraw.Length != 0 && !((ReadOnlySpan<byte>)rewardDraw.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)draw)))
		{
			throw Bad("reward reroll/timing");
		}
		rewardDraw = draw.ToArray();
	}

	public void CommitReward(byte[] plan)
	{
		if (State != RunState.Succeeded || rewardDraw.Length == 0 || plan.Length == 0)
		{
			throw Bad("reward commitment");
		}
		rewardPlan = plan.ToArray();
		State = RunState.Result;
	}

	public bool FinishMovie(long actor, long connection)
	{
		RunState state = State;
		bool flag = (uint)(state - 4) <= 1u;
		if (!flag || !Online(actor) || members[actor].Connection != connection)
		{
			return false;
		}
		movies.Add(actor);
		return true;
	}

	internal bool FinishedMovie(long actor) => movies.Contains(actor);

	public bool MovieReady(long actor, DateTimeOffset now)
	{
		RunState state = State;
		if ((uint)(state - 5) <= 1u)
		{
			if (!movies.Contains(actor))
			{
				DateTimeOffset? succeededAt = SucceededAt;
				if (!succeededAt.HasValue)
				{
					return false;
				}
				return succeededAt.GetValueOrDefault().AddSeconds(catalog.MovieSeconds) <= now;
			}
			return true;
		}
		return false;
	}

	public bool Acknowledge(long actor, long connection, DateTimeOffset now)
	{
		if (State != RunState.Result || !Online(actor) || members[actor].Connection != connection || !MovieReady(actor, now))
		{
			return false;
		}
		acknowledgements.Add(actor);
		Advance(now);
		return true;
	}

	public bool Abandon(long actor)
	{
		RunState state = State;
		bool flag = (uint)state <= 3u;
		if (!flag || actor != Leader || !Online(actor))
		{
			return false;
		}
		State = RunState.Abandoned;
		Attempt++;
		return true;
	}

	public bool LeaveCamp(long actor, long connection, DateTimeOffset now, bool cancelLoading = false)
	{
		bool flag = !Online(actor) || members[actor].Connection != connection;
		if (!flag)
		{
			bool flag2;
			switch (State)
			{
			case RunState.Ready:
			case RunState.Countdown:
			case RunState.Suspended:
			case RunState.Result:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2 && (!cancelLoading || State != RunState.Fighting);
		}
		if (flag)
		{
			return false;
		}
		RunState state = State;
		members[actor] = members[actor] with
		{
			Expired = true,
			Connection = 0L,
			DisconnectedAt = now
		};
		if (actor == Leader)
		{
			Member member = Members.FirstOrDefault((Member m) => !m.Expired);
			if ((object)member != null)
			{
				Leader = member.Character;
			}
		}
		if ((uint)state <= 1u)
		{
			State = RunState.Abandoned;
			Attempt++;
		}
		else if (state == RunState.Fighting)
		{
			State = RunState.Suspended;
			Attempt++;
		}
		Advance(now);
		return true;
	}

	public int Remaining(DateTimeOffset now)
	{
		DateTimeOffset? deadline = Deadline;
		if (deadline.HasValue)
		{
			DateTimeOffset valueOrDefault = deadline.GetValueOrDefault();
			return Math.Max(0, (int)(valueOrDefault - (SucceededAt ?? now)).TotalSeconds);
		}
		return Mode.Seconds;
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid BlackPurgatory run " + why);
	}

	public bool LootRolled(int room, int layer, int slot)
	{
		return rolledDeaths.Contains(new SemiraidEncounter.Death(room, layer, slot));
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		SemiraidEncounter.Death death = new SemiraidEncounter.Death(room, -1, slot);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Encounter.Scene.Profile.DisableDrop || room != Encounter.Room || layer != Encounter.Layer || !Encounter.Deaths.Contains(death) || ClearTrigger(death) || rolledDeaths.Contains(death) || drops.Any((GroundDrop d) => d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || !Online(d.Character)))
		{
			throw Bad("loot death/owner");
		}
		ValidateGround(ground.Concat(drops).ToArray(), rolledDeaths.Append(death).ToArray());
		rolledDeaths.Add(death);
		ground.AddRange(drops.Select(CopyGround));
	}

	public bool PickGround(long actor, long connection, long attempt, uint key, short slot, DateTimeOffset now)
	{
		Advance(now);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || (uint)(state - 4) <= 1u) ? true : false);
		if (!flag || acknowledgements.Contains(actor) || Attempt != attempt || !Online(actor) || members[actor].Connection != connection || (members[actor].Dead && State != RunState.Result) || slot < 0)
		{
			return false;
		}
		int num = ground.FindIndex((GroundDrop d) => d.Character == actor && d.Key == key && d.Room == Encounter.Room && d.Layer == Encounter.Layer && !d.PickedSlot.HasValue);
		if (num < 0)
		{
			return false;
		}
		ground[num] = ground[num] with
		{
			PickedSlot = slot
		};
		return true;
	}

	private void ValidateGround(IReadOnlyList<GroundDrop> drops, IReadOnlyList<SemiraidEncounter.Death> rolled)
	{
		if (drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || rolled.Distinct().Count() != rolled.Count || rolled.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d) || ClearTrigger(d)) || ((drops.Count > 0 || rolled.Count > 0) && Encounter.Scene.Profile.DisableDrop) || drops.Any((GroundDrop d) =>
		{
			uint key = d.Key;
			bool flag = ((key == 0 || key == uint.MaxValue) ? true : false);
			if (!flag && members.ContainsKey(d.Character) && rolled.Contains(new SemiraidEncounter.Death(d.Room, d.Layer, d.MonsterSlot)) && d.Core.Length == 212)
			{
				short? pickedSlot = d.PickedSlot;
				if ((!pickedSlot.HasValue || pickedSlot.GetValueOrDefault() >= 0) && BinaryPrimitives.ReadUInt32LittleEndian(d.Core.AsSpan(2)) != uint.MaxValue)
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
			throw Bad("ground checkpoint");
		}
	}

	private bool ClearTrigger(SemiraidEncounter.Death death)
	{
		QuestAdventureRoom questAdventureRoom = Encounter.Scene.Profile.Rooms[death.Room];
		QuestAdventureRoom questAdventureRoom2 = ((death.Layer < 0) ? questAdventureRoom : questAdventureRoom.Layers[death.Layer]);
		return catalog.ClearTriggers.Contains(checked((int)BinaryPrimitives.ReadUInt32LittleEndian(questAdventureRoom2.Map.Records[death.Slot].AsSpan(8))));
	}

	private static GroundDrop CopyGround(GroundDrop d)
	{
		return d with
		{
			Core = d.Core.ToArray()
		};
	}
}
