using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class TayberrsRun
{
	public sealed record Checkpoint(Guid Id, string RulesHash, int Dungeon, int DisconnectSeconds, long Leader, long Attempt, RunState State, Member[] Members, SemiraidEncounter.Checkpoint Encounter, DateTimeOffset? StartedAt, DateTimeOffset? SucceededAt, long[] Participants, bool CardsFrozen, Cards[] Cards, long[] FreeClaims, long[] PaidClaims, long[] Exited)
	{
		public GroundDrop[] Ground { get; set; } = Array.Empty<GroundDrop>();

		public SemiraidEncounter.Death[] RolledDeaths { get; set; } = Array.Empty<SemiraidEncounter.Death>();

		public EntryContext? Entry { get; set; }

		public long ActorAttempt { get; set; }

		public int ActorStart { get; set; }

		public int ActorNext { get; set; }
	}

	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Succeeded,
		Complete,
		Abandoned
	}

	public sealed record Member(long Account, long Character, long Connection, byte Seat)
	{
		public DateTimeOffset? DisconnectedAt { get; set; }

		public bool Expired { get; set; }

		public bool Dead { get; set; }

		public int LifeGeneration { get; set; }

		public int CoinsUsed { get; set; }

		public uint MonsterExperience { get; set; }

		public uint BossExperience { get; set; }

		public ushort X { get; set; }

		public ushort Y { get; set; }
	}

	public sealed record Cards(long Character, byte Level, bool Eligible, Cn115ContentRewards.Draw[] Free, Cn115ContentRewards.Draw[] Paid, uint Price);

	public sealed record ReturnTown(long Character, uint Town, uint Area, ushort X, ushort Y);

	public sealed record EntryContext(byte Server, byte Channel, LegionRun.RecruitmentState? Party, ReturnTown[] Returns)
	{
		public EntryContext Copy()
		{
			return this with
			{
				Party = Party?.Copy(),
				Returns = Returns.ToArray()
			};
		}
	}

	public sealed record GroundDrop(long Character, uint Key, int Room, int Layer, int MonsterSlot, byte[] Core, short? PickedSlot = null);

	private readonly PvfTayberrsCatalog catalog;

	private readonly Dictionary<long, Member> members = new Dictionary<long, Member>();

	private readonly HashSet<long> participants = new HashSet<long>();

	private readonly HashSet<long> freeClaims = new HashSet<long>();

	private readonly HashSet<long> paidClaims = new HashSet<long>();

	private readonly HashSet<long> exited = new HashSet<long>();

	private Cards[] cards = Array.Empty<Cards>();

	private readonly List<GroundDrop> ground = new List<GroundDrop>();

	private readonly HashSet<SemiraidEncounter.Death> rolledDeaths = new HashSet<SemiraidEncounter.Death>();

	public EntryContext? Entry { get; set; }

	public Guid Id { get; private set; } = Guid.NewGuid();

	public string RulesHash => catalog.Fingerprint;

	public PvfTayberrsCatalog.Variant Mode { get; }

	public int DisconnectSeconds { get; }

	public long Leader { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public RunState State { get; private set; }

	public bool Closed
	{
		get
		{
			RunState state = State;
			if ((uint)(state - 4) <= 1u)
			{
				return true;
			}
			return false;
		}
	}

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? SucceededAt { get; private set; }

	public SemiraidEncounter Encounter { get; private set; }

	public IReadOnlyList<Member> Members => members.Values.OrderBy((Member m) => m.Seat).ToArray();

	public IReadOnlySet<long> Participants => participants.ToHashSet();

	public IReadOnlySet<long> FreeClaims => freeClaims.ToHashSet();

	public IReadOnlySet<long> PaidClaims => paidClaims.ToHashSet();

	public IReadOnlySet<long> Exited => exited.ToHashSet();

	public Cards[] FrozenCards => Copy(cards);

	public bool CardsFrozen { get; private set; }

	public IReadOnlyList<GroundDrop> GroundDrops => ground.Select(Copy).ToArray();

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Mode.Dungeon, DisconnectSeconds, Leader, Attempt, State, Members.ToArray(), Encounter.Capture(), StartedAt, SucceededAt, participants.Order().ToArray(), CardsFrozen, FrozenCards, freeClaims.Order().ToArray(), paidClaims.Order().ToArray(), exited.Order().ToArray())
		{
			Entry = Entry?.Copy(),
			ActorAttempt = ActorAttempt,
			ActorStart = ActorStart,
			ActorNext = ActorNext,
			Ground = GroundDrops.ToArray(),
			RolledDeaths = (from d in rolledDeaths
				orderby d.Room, d.Layer, d.Slot
				select d).ToArray()
		};
	}

	public static TayberrsRun Restore(PvfTayberrsCatalog catalog, PvfLegacyRaidScene scene, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		Member[] array = saved.Members.Select((Member m, int i) => new Member(m.Account, m.Character, i + 1, m.Seat)).ToArray();
		TayberrsRun run = new TayberrsRun(catalog, saved.Dungeon, scene, saved.Leader, array, saved.DisconnectSeconds)
		{
			Entry = saved.Entry?.Copy()
		};
		EntryContext entry = saved.Entry;
		bool flag = (object)entry != null;
		if (flag)
		{
			bool flag2 = entry.Returns.Length != array.Length || !entry.Returns.Select((ReturnTown r) => r.Character).ToHashSet().SetEquals(array.Select((Member m) => m.Character)) || entry.Returns.Any((ReturnTown r) => r.Town == 0 || r.Area == 255) || ((object)entry.Party == null && (array.Length != 1 || array[0].Seat != 0));
			if (!flag2)
			{
				LegionRun.RecruitmentState party = entry.Party;
				bool flag3 = (object)party != null;
				if (flag3)
				{
					bool flag4 = party.Server != entry.Server || party.Channel != entry.Channel || party.Options.Mode != 0;
					if (!flag4)
					{
						byte capacity = party.Options.Capacity;
						bool flag5 = ((capacity < 1 || capacity > 4) ? true : false);
						flag4 = flag5;
					}
					flag3 = flag4 || party.Options.SlotFilters.Length != 8 || array.Any((Member m) => m.Seat >= party.Options.Capacity);
				}
				flag2 = flag3;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("entry context");
		}
		if (saved.Id == Guid.Empty || saved.RulesHash != run.RulesHash || !Enum.IsDefined(saved.State) || saved.Attempt < 0 || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(saved.Encounter.Scene).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(scene)) || saved.Members.Any((Member m) =>
		{
			if (m.Connection >= 0 && m.Connection == 0 == m.DisconnectedAt.HasValue && (!m.Expired || m.Connection == 0L) && m.LifeGeneration >= 0 && (!m.Dead || m.LifeGeneration != 0) && m.CoinsUsed >= 0 && m.CoinsUsed <= m.LifeGeneration && (!m.Dead || m.CoinsUsed < m.LifeGeneration))
			{
				int? characterCoinLimitTime = run.Mode.CharacterCoinLimitTime;
				if (characterCoinLimitTime.HasValue && characterCoinLimitTime.GetValueOrDefault() >= 0)
				{
					characterCoinLimitTime = run.Mode.CharacterCoinLimit;
					if (characterCoinLimitTime.HasValue)
					{
						int valueOrDefault = characterCoinLimitTime.GetValueOrDefault();
						if (valueOrDefault >= 0)
						{
							return m.CoinsUsed > valueOrDefault;
						}
					}
				}
				return false;
			}
			return true;
		}) || (from m in saved.Members
			where m.Connection > 0
			select m.Connection).Distinct().Count() != saved.Members.Count((Member m) => m.Connection > 0) || new long[4][] { saved.Participants, saved.FreeClaims, saved.PaidClaims, saved.Exited }.Any((long[] a) => a.Distinct().Count() != a.Length || a.Any((long m) => !run.members.ContainsKey(m))))
		{
			throw Bad("checkpoint identity");
		}
		run.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		RunState state = saved.State;
		flag = (uint)(state - 3) <= 1u;
		bool flag6 = flag;
		flag = flag6 != run.Encounter.Defeated || flag6 != saved.SucceededAt.HasValue || flag6 != (saved.Participants.Length != 0) || (flag6 && (!saved.StartedAt.HasValue || saved.SucceededAt < saved.StartedAt)) || saved.StartedAt.HasValue != saved.Attempt > 0 || (saved.State == RunState.Ready && saved.StartedAt.HasValue);
		if (!flag)
		{
			state = saved.State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = flag2 && !saved.StartedAt.HasValue;
		}
		if (flag || (saved.Attempt == 0L && (saved.Encounter.Room != 0 || saved.Encounter.Layers.Count != 0 || saved.Encounter.Deaths.Length != 0 || saved.Members.Any((Member m) => m.LifeGeneration != 0))) || (!flag6 && (saved.CardsFrozen || saved.Cards.Length != 0 || saved.FreeClaims.Length != 0 || saved.PaidClaims.Length != 0 || saved.Exited.Length != 0)) || (!saved.CardsFrozen && (saved.Cards.Length != 0 || saved.FreeClaims.Length != 0 || saved.PaidClaims.Length != 0 || saved.Exited.Length != 0)) || saved.PaidClaims.Any((long m) => !saved.FreeClaims.Contains(m) || !saved.Cards.Any((Cards c) => c.Character == m && c.Paid.Length != 0)) || saved.Exited.Any((long m) => !saved.FreeClaims.Contains(m)) || (saved.State == RunState.Complete && saved.Members.Any((Member m) => !m.Expired && !saved.Exited.Contains(m.Character))))
		{
			throw Bad("checkpoint progression");
		}
		run.members.Clear();
		Member[] array2 = saved.Members;
		foreach (Member member in array2)
		{
			run.members.Add(member.Character, member);
		}
		run.participants.UnionWith(saved.Participants);
		if (saved.CardsFrozen)
		{
			run.ValidateCards(saved.Cards);
		}
		run.Id = saved.Id;
		run.State = saved.State;
		run.Attempt = saved.Attempt;
		run.StartedAt = saved.StartedAt;
		run.SucceededAt = saved.SucceededAt;
		if (saved.ActorAttempt < 0 || saved.ActorAttempt > saved.Attempt || (saved.ActorAttempt == 0L && (saved.ActorStart != 0 || saved.ActorNext != 0)) || (saved.ActorAttempt > 0 && (saved.ActorStart <= run.Members.Max((Member m) => m.Character) || saved.ActorNext > 65536 || saved.ActorNext != saved.ActorStart + scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length))))
		{
			throw Bad("actor reservation");
		}
		run.ActorAttempt = saved.ActorAttempt;
		run.ActorStart = saved.ActorStart;
		run.ActorNext = saved.ActorNext;
		run.cards = Copy(saved.Cards);
		run.CardsFrozen = saved.CardsFrozen;
		run.freeClaims.UnionWith(saved.FreeClaims);
		run.paidClaims.UnionWith(saved.PaidClaims);
		run.exited.UnionWith(saved.Exited);
		run.ValidateGround(saved.Ground, saved.RolledDeaths);
		run.ground.AddRange(saved.Ground.Select(Copy));
		run.rolledDeaths.UnionWith(saved.RolledDeaths);
		if (disconnect && !run.Closed)
		{
			array2 = run.members.Values.ToArray();
			foreach (Member member2 in array2)
			{
				if (!member2.Expired && !run.exited.Contains(member2.Character))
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

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Members.Max((Member m) => m.Character) || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = checked(first + num);
		return true;
	}

	public TayberrsRun(PvfTayberrsCatalog catalog, int dungeon, PvfLegacyRaidScene scene, long leader, IReadOnlyList<Member> roster, int disconnectSeconds)
	{
		this.catalog = catalog;
		Mode = catalog.Variants[dungeon];
		Leader = leader;
		DisconnectSeconds = disconnectSeconds;
		if (disconnectSeconds <= 0 || roster.Count < 1 || roster.Count > Mode.PartyLimit || !roster.Any((Member m) => m.Character == leader) || roster.Any((Member m) => m.Account < 0 || m.Character <= 0 || m.Connection <= 0 || m.Seat >= 4 || m.DisconnectedAt.HasValue || m.Expired || m.Dead || m.LifeGeneration != 0 || m.CoinsUsed != 0) || roster.Select((Member m) => m.Account).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Character).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Connection).Distinct().Count() != roster.Count || roster.Select((Member m) => m.Seat).Distinct().Count() != roster.Count)
		{
			throw Bad("roster");
		}
		if (scene.Profile.Id != dungeon || scene.Profile.Difficulty != Mode.Difficulty)
		{
			throw Bad("scene identity");
		}
		Encounter = new SemiraidEncounter(scene, requireClear: false, 0);
		foreach (Member item in roster)
		{
			members.Add(item.Character, item);
		}
	}

	private bool Online(long actor)
	{
		if (members.TryGetValue(actor, out Member value) && !value.Expired && value.Connection > 0 && !value.DisconnectedAt.HasValue)
		{
			return !exited.Contains(actor);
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

	public bool Owns(long account, long actor, long connection)
	{
		if (Online(actor) && members[actor].Account == account)
		{
			return members[actor].Connection == connection;
		}
		return false;
	}

	private bool Fighting(long actor, long connection, long attempt)
	{
		if (State == RunState.Fighting && Attempt == attempt && Online(actor))
		{
			return members[actor].Connection == connection;
		}
		return false;
	}

	public bool Start(long actor, DateTimeOffset now)
	{
		if (State != RunState.Ready || actor != Leader || !AllOnline())
		{
			return false;
		}
		StartedAt = now;
		Attempt = 1L;
		State = RunState.Fighting;
		return true;
	}

	public bool Resume(long actor)
	{
		if (State != RunState.Suspended || actor != Leader || !AllOnline())
		{
			return false;
		}
		Attempt++;
		State = RunState.Fighting;
		return true;
	}

	public bool Kill(long actor, long connection, long attempt, int room, int layer, int slot, uint monster, IReadOnlyCollection<long> present, DateTimeOffset now)
	{
		if (!Fighting(actor, connection, attempt) || members[actor].Dead || !present.Contains(actor) || present.Distinct().Count() != present.Count || present.Any((long p) => !Online(p)) || !Encounter.Kill(room, layer, slot, monster))
		{
			return false;
		}
		if (Encounter.Defeated)
		{
			participants.UnionWith(present);
			SucceededAt = now;
			State = RunState.Succeeded;
		}
		return true;
	}

	public void AddExperience(long actor, uint amount, bool boss)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || !Online(actor))
		{
			throw Bad("experience owner");
		}
		Member member = members[actor];
		members[actor] = checked(boss ? member with
		{
			BossExperience = member.BossExperience + amount
		} : member with
		{
			MonsterExperience = member.MonsterExperience + amount
		});
	}

	public bool Move(long actor, long connection, long attempt, int x, int y, bool nextLayer, bool allowUncleared = false)
	{
		if (Fighting(actor, connection, attempt) && actor == Leader && members.Values.Any((Member m) => Online(m.Character) && !m.Dead))
		{
			return Encounter.Move(x, y, nextLayer, allowUncleared);
		}
		return false;
	}

	public bool Die(long actor, long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(actor, connection, attempt) || members[actor].Dead || generation != members[actor].LifeGeneration + 1)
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

	public bool Revive(long actor, long connection, long attempt, int generation)
	{
		if (Fighting(actor, connection, attempt) && members[actor].Dead && generation == members[actor].LifeGeneration && Encounter.Current.CanRebirth != false)
		{
			int? characterCoinLimitTime = Mode.CharacterCoinLimitTime;
			if (characterCoinLimitTime.HasValue && characterCoinLimitTime.GetValueOrDefault() >= 0)
			{
				characterCoinLimitTime = Mode.CharacterCoinLimit;
				if (characterCoinLimitTime.HasValue)
				{
					int valueOrDefault = characterCoinLimitTime.GetValueOrDefault();
					if (valueOrDefault >= 0 && members[actor].CoinsUsed >= valueOrDefault)
					{
						goto IL_00b4;
					}
				}
			}
			members[actor] = members[actor] with
			{
				Dead = false,
				CoinsUsed = checked(members[actor].CoinsUsed + 1)
			};
			return true;
		}
		goto IL_00b4;
		IL_00b4:
		return false;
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
		if (Closed || connection <= 0 || !members.TryGetValue(actor, out Member value) || value.Account != account || value.Expired || exited.Contains(actor) || (value.Connection != 0L && value.Connection != connection) || members.Values.Any((Member m) => m.Character != actor && m.Connection == connection))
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
			if (!member.Expired && !exited.Contains(member.Character))
			{
				DateTimeOffset? disconnectedAt = member.DisconnectedAt;
				if (disconnectedAt.HasValue && now >= disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds))
				{
					members[member.Character] = member with
					{
						Expired = true
					};
				}
			}
		}
		if (State == RunState.Succeeded)
		{
			if (members.Values.All((Member m) => m.Expired || exited.Contains(m.Character)))
			{
				State = RunState.Complete;
			}
			else if (members[Leader].Expired || exited.Contains(Leader))
			{
				Leader = Members.First((Member m) => !m.Expired && !exited.Contains(m.Character)).Character;
			}
			return;
		}
		if (members.Values.All((Member m) => m.Expired))
		{
			State = RunState.Abandoned;
		}
		else if (members[Leader].Expired)
		{
			Leader = Members.First((Member m) => !m.Expired).Character;
		}
	}

	public bool Abandon(long actor)
	{
		bool flag = actor != Leader || !Online(actor);
		if (!flag)
		{
			RunState state = State;
			bool flag2 = (uint)state <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool Eligible(long actor)
	{
		if (participants.Contains(actor))
		{
			if (Mode.DeadNoReward)
			{
				return !members[actor].Dead;
			}
			return true;
		}
		return false;
	}

	public void FreezeCards(IReadOnlyList<Cards> drawn)
	{
		if (State != RunState.Succeeded || CardsFrozen)
		{
			throw Bad("card freeze state");
		}
		ValidateCards(drawn);
		cards = Copy(drawn.ToArray());
		CardsFrozen = true;
	}

	private void ValidateCards(IReadOnlyList<Cards> drawn)
	{
		if (drawn.Count != members.Count || !drawn.Select((Cards c) => c.Character).ToHashSet().SetEquals(members.Keys))
		{
			throw Bad("card roster");
		}
		foreach (Cards item in drawn)
		{
			Cn115ContentRewards.Validate(item.Free);
			Cn115ContentRewards.Validate(item.Paid);
			if (item.Level < Mode.Level || item.Eligible != Eligible(item.Character) || (!item.Eligible && (item.Free.Length != 0 || item.Paid.Length != 0 || item.Price != 0)) || (item.Paid.Length == 0 && item.Price != 0) || (item.Paid.Length != 0 && item.Price != catalog.PaidCost(item.Level)))
			{
				throw Bad("card eligibility/price");
			}
		}
	}

	public bool Claim(long actor, bool paid)
	{
		if (State != RunState.Succeeded || !CardsFrozen || !members.ContainsKey(actor) || exited.Contains(actor) || (paid && (!freeClaims.Contains(actor) || cards.Single((Cards c) => c.Character == actor).Paid.Length == 0)))
		{
			return false;
		}
		return (paid ? paidClaims : freeClaims).Add(actor);
	}

	public bool Exit(long actor)
	{
		if (State != RunState.Succeeded || !CardsFrozen || !freeClaims.Contains(actor) || !exited.Add(actor))
		{
			return false;
		}
		if (members.Values.All((Member m) => m.Expired || exited.Contains(m.Character)))
		{
			State = RunState.Complete;
		}
		else if (Leader == actor)
		{
			Leader = Members.First((Member m) => !m.Expired && !exited.Contains(m.Character)).Character;
		}
		return true;
	}

	private static T Copy<T>(T value)
	{
		return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value));
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Invalid Tayberrs " + detail);
	}

	public bool LootRolled(int room, int layer, int slot)
	{
		return rolledDeaths.Contains(new SemiraidEncounter.Death(room, layer, slot));
	}

	public void AddGroundDrops(int room, int layer, int slot, IReadOnlyList<GroundDrop> drops)
	{
		SemiraidEncounter.Death death = new SemiraidEncounter.Death(room, layer, slot);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Encounter.Scene.Profile.DisableDrop || room != Encounter.Room || layer != Encounter.Layer || !Encounter.Deaths.Contains(death) || rolledDeaths.Contains(death) || drops.Any((GroundDrop d) => d.Room != room || d.Layer != layer || d.MonsterSlot != slot || d.PickedSlot.HasValue || !Online(d.Character)))
		{
			throw Bad("loot death/owner");
		}
		ValidateGround(ground.Concat(drops).ToArray(), rolledDeaths.Append(death).ToArray());
		rolledDeaths.Add(death);
		ground.AddRange(drops.Select(Copy));
	}

	public bool PickGround(long actor, long connection, long attempt, uint key, short slot)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Succeeded) ? true : false);
		if (!flag || Attempt != attempt || !Online(actor) || members[actor].Connection != connection || (members[actor].Dead && State != RunState.Succeeded) || slot < 0)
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
		if (drops.Count > 2048 || drops.Select((GroundDrop d) => d.Key).Distinct().Count() != drops.Count || rolled.Distinct().Count() != rolled.Count || rolled.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d)) || ((drops.Count > 0 || rolled.Count > 0) && Encounter.Scene.Profile.DisableDrop) || drops.Any((GroundDrop d) =>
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
}
