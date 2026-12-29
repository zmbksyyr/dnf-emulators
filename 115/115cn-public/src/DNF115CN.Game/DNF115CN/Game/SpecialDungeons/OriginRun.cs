using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class OriginRun
{
	public enum RunState
	{
		Ready,
		Fighting,
		Suspended,
		Result,
		Complete,
		Abandoned
	}

	public enum Outcome
	{
		None,
		Settled,
		Renewed
	}

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record Award(int Item, int Count);

	public sealed record Kept(int Generation, int Cycle, int Soul, int Shown, int Solidarity, int[] Slots, int[] Chosen)
	{
		public bool IsEmpty => Cycle == 0;

		public static Kept None(int generation)
		{
			return new Kept(generation, 0, 0, 0, 0, new int[4], Array.Empty<int>());
		}
	}

	public sealed record Checkpoint(Guid Id, SpecialDungeonOwner Owner, ReturnTown Town, byte Server, byte Channel, string Day, string Week, uint Seed, int DisconnectSeconds, Kept Carried, long Connection, long Attempt, long ActorAttempt, int ActorStart, int ActorNext, RunState State, DateTimeOffset? StartedAt, DateTimeOffset? DisconnectedAt, bool RoomLoaded, bool Dead, int LifeGeneration, int Revives, ushort LifeX, ushort LifeY, int Greed, int Next, int Floors, int Draws, int Soul, int Solidarity, int Shown, int MasteryRemain, bool MasteryPaid, int[] Slots, int[] Chosen, int[] Offer, bool CellCleared, Outcome Finished, Award[] Rewards, SemiraidEncounter.Checkpoint Encounter);

	public const int MaxFloors = 30;

	private readonly PvfOriginCatalog rules;

	private readonly Func<int, PvfLegacyRaidScene> scenes;

	private readonly List<int> chosen = new List<int>();

	private int[] slots = new int[4];

	private int[] offer = Array.Empty<int>();

	private Award[] rewards = Array.Empty<Award>();

	public Guid Id { get; private set; } = Guid.NewGuid();

	public SpecialDungeonOwner Owner { get; }

	public ReturnTown Town { get; }

	public byte Server { get; }

	public byte Channel { get; }

	public string Day { get; }

	public string Week { get; }

	public uint Seed { get; }

	public int DisconnectSeconds { get; }

	public Kept Carried { get; }

	public long Connection { get; private set; }

	public long Attempt { get; private set; }

	public long ActorAttempt { get; private set; }

	public int ActorStart { get; private set; }

	public int ActorNext { get; private set; }

	public RunState State { get; private set; }

	public DateTimeOffset? StartedAt { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public bool RoomLoaded { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public int Revives { get; private set; }

	public ushort LifeX { get; private set; }

	public ushort LifeY { get; private set; }

	public int Greed { get; private set; }

	public int Next { get; private set; }

	public int Floors { get; private set; }

	public int Draws { get; private set; }

	public int Soul { get; private set; }

	public int Solidarity { get; private set; }

	public int Shown { get; private set; }

	public int MasteryRemain { get; private set; }

	public bool MasteryPaid { get; private set; }

	public bool CellCleared { get; private set; }

	public Outcome Finished { get; private set; }

	public IReadOnlyList<int> Slots => slots;

	public IReadOnlyList<int> Chosen => chosen;

	public IReadOnlyList<int> Offer => offer;

	public IReadOnlyList<Award> Rewards => rewards;

	public SemiraidEncounter Encounter { get; private set; }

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

	public PvfOriginCatalog.Cell Cell => rules.Cells[Greed];

	public bool HasReaper => slots[0] != 0;

	public bool CanRetreat
	{
		get
		{
			if (HasReaper)
			{
				return Shown > Carried.Shown;
			}
			return false;
		}
	}

	public bool MustEnd
	{
		get
		{
			if (Solidarity > 0 && Shown < rules.MaxSelections)
			{
				return Floors >= 30;
			}
			return true;
		}
	}

	public bool CanRenew => Shown < rules.MaxSelections;

	private IEnumerable<PvfOriginCatalog.Card> Held => chosen.Select((int id) => rules.Cards[id]);

	private HashSet<string> Tags => Held.SelectMany((PvfOriginCatalog.Card c) => c.GainTags).ToHashSet(StringComparer.Ordinal);

	public Outcome AbnormalOutcome
	{
		get
		{
			if (!CanRenew)
			{
				if (!HasReaper)
				{
					return Outcome.None;
				}
				return Outcome.Settled;
			}
			return Outcome.Renewed;
		}
	}

	public OriginRun(PvfOriginCatalog rules, Func<int, PvfLegacyRaidScene> scenes, SpecialDungeonOwner owner, long connection, ReturnTown town, byte server, byte channel, string day, string week, uint seed, int disconnectSeconds, Kept carried)
	{
		this.rules = rules;
		this.scenes = scenes;
		Owner = owner;
		Connection = connection;
		Town = town;
		Server = server;
		Channel = channel;
		Day = day;
		Week = week;
		Seed = seed;
		DisconnectSeconds = disconnectSeconds;
		Carried = carried;
		Greed = rules.StartGreed;
		Next = rules.StartGreed;
		Solidarity = rules.DefaultSolidarity;
		Soul = carried.Soul;
		Shown = carried.Shown;
		slots = carried.Slots.ToArray();
		chosen.AddRange(carried.Chosen);
		Encounter = new SemiraidEncounter(scenes(rules.StartGreed), requireClear: true, 0);
		bool flag = owner.Account < 0;
		if (!flag)
		{
			long character = owner.Character;
			flag = ((character <= 0 || character > 65535) ? true : false);
		}
		if (flag || connection <= 0 || town.Town == 0 || town.Area == 255 || disconnectSeconds <= 0 || !DateOnly.TryParseExact(week, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result) || result.DayOfWeek != DayOfWeek.Thursday || !DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result2) || result2 < result || result2 > result.AddDays(6) || Encounter.Current.Map.MapId != rules.Cells[rules.StartGreed].Map || !Encounter.Cleared || !Valid(rules, carried))
		{
			throw Bad("entry");
		}
	}

	public static bool Valid(PvfOriginCatalog rules, Kept kept)
	{
		if (kept.Generation >= 0 && kept.Cycle >= 0 && kept.Soul >= 0 && kept.Shown >= 0 && kept.Shown < rules.MaxSelections && kept.Solidarity >= 0 && kept.Slots.Length == 4 && kept.Chosen.Length <= rules.MaxSelections && kept.Chosen.Distinct().Count() == kept.Chosen.Length && kept.Chosen.All(rules.Cards.ContainsKey) && kept.Slots[3] == 0 && kept.Chosen.All((int id) => rules.Cards[id].Type != "MASTERY") && kept.Slots.Select((int id, int slot) => (id: id, slot: slot)).All(((int id, int slot) p) => p.id == 0 || (kept.Chosen.Contains(p.id) && rules.Types.Single((PvfOriginCatalog.ContractType t) => t.Id == rules.Cards[p.id].Type).Slot == p.slot)))
		{
			if (kept.Cycle == 0)
			{
				if (kept.Shown == 0 && kept.Soul == 0 && kept.Chosen.Length == 0)
				{
					return kept.Solidarity == 0;
				}
				return false;
			}
			return true;
		}
		return false;
	}

	public static Random Random(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"origin:{seed}:{scope}"))));
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (!Closed && Owner == owner && connection > 0 && Connection == connection)
		{
			return !DisconnectedAt.HasValue;
		}
		return false;
	}

	private bool Fighting(long connection, long attempt)
	{
		if (State == RunState.Fighting && !Dead && Attempt == attempt)
		{
			return Owns(Owner, connection);
		}
		return false;
	}

	public bool Start(long connection, DateTimeOffset now)
	{
		if (State != RunState.Ready || !Owns(Owner, connection))
		{
			return false;
		}
		StartedAt = now;
		Attempt = 1L;
		State = RunState.Fighting;
		CellCleared = true;
		Next = Draw();
		return true;
	}

	public bool ReserveActors(int first)
	{
		int num = Encounter.Scene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Result) ? true : false);
		if (!flag || ActorAttempt == Attempt || first < ActorNext || first <= Owner.Character || first > 65535 - num + 1)
		{
			return false;
		}
		ActorAttempt = Attempt;
		ActorStart = first;
		ActorNext = first + num;
		return true;
	}

	public bool Load(long connection, long attempt)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Result) ? true : false);
		if (!flag || !Owns(Owner, connection) || attempt != Attempt)
		{
			return false;
		}
		RoomLoaded = true;
		return true;
	}

	private int Draw()
	{
		int num = Floors + ((Greed == rules.StartGreed || CellCleared) ? 1 : 2);
		PvfOriginCatalog.PoolRow[] array = rules.Pools[(num % rules.SwitchAfterPlays == 0) ? rules.SwitchPool : rules.DefaultPool].Where((PvfOriginCatalog.PoolRow r) => r.Greed != Greed).ToArray();
		if (array.Length == 0)
		{
			return rules.ResultGreed;
		}
		int num2 = Random(Seed, "draw:" + Draws++).Next(array.Sum((PvfOriginCatalog.PoolRow r) => r.Weight));
		PvfOriginCatalog.PoolRow[] array2 = array;
		foreach (PvfOriginCatalog.PoolRow poolRow in array2)
		{
			num2 -= poolRow.Weight;
			if (num2 < 0)
			{
				return poolRow.Greed;
			}
		}
		throw Bad("pool draw");
	}

	public bool Kill(long connection, long attempt, int slot, uint monster)
	{
		RunState state = State;
		bool flag = ((state == RunState.Fighting || state == RunState.Result) ? true : false);
		if (!flag || Dead || Attempt != attempt || !Owns(Owner, connection) || !RoomLoaded || !Encounter.Kill(0, -1, slot, monster))
		{
			return false;
		}
		if (State == RunState.Fighting && !CellCleared && Encounter.Cleared)
		{
			Clear();
		}
		return true;
	}

	private double Effects(string effect, int cell)
	{
		return Held.Where((PvfOriginCatalog.Card c) => c.Effect == effect && (c.EffectTargets.Length == 0 || c.EffectTargets.Contains(cell))).Sum((PvfOriginCatalog.Card c) => c.EffectValue);
	}

	private double Mastery(string effect, double none)
	{
		if (slots[3] != 0 && MasteryRemain > 0)
		{
			PvfOriginCatalog.Card card = rules.Cards[slots[3]];
			if ((object)card != null && card.Effect == effect)
			{
				return card.EffectValue;
			}
		}
		return none;
	}

	private void Clear()
	{
		PvfOriginCatalog.Cell cell = Cell;
		CellCleared = true;
		Floors++;
		checked
		{
			Soul += (int)Math.Floor((double)cell.SoulFragment * (100.0 + Effects("ADJUSTMENT_SOUL_FRAGMENT_MULT", cell.Greed)) / 100.0);
		}
		Solidarity = Solidarity - 1 + cell.Solidarity + (int)Effects("ADJUSTMENT_SOLIDARITY_BONUS", cell.Greed);
		if (MasteryRemain > 0 && --MasteryRemain == 0)
		{
			slots[3] = 0;
		}
		if (cell.Notice == 2 && Shown > 0)
		{
			Shown--;
		}
		if (cell.Contract && Shown < rules.MaxSelections)
		{
			offer = DrawOffer(Shown + 1 == rules.MaxSelections);
		}
		if (offer.Length == 0 && MustEnd)
		{
			Next = rules.ResultGreed;
		}
	}

	private int[] DrawOffer(bool final)
	{
		HashSet<string> tags = Tags;
		PvfOriginCatalog.Card[] held = Held.ToArray();
		List<PvfOriginCatalog.Card> list = (from c in rules.Cards.Values.Where(Available)
			orderby c.Id
			select c).ToList();
		if (final && !HasReaper)
		{
			list.RemoveAll((PvfOriginCatalog.Card c) => c.Type != rules.Types[0].Id);
		}
		Random random = Random(Seed, $"offer:{Carried.Cycle}:{Shown}:{Floors}");
		List<int> list2 = new List<int>();
		int num = (final ? 4 : 3);
		while (list2.Count < num && list.Count > 0)
		{
			long[] array = list.Select((PvfOriginCatalog.Card c) => (long)Math.Max(1, rules.Types.Single((PvfOriginCatalog.ContractType t) => t.Id == c.Type).BaseWeight) * (long)Math.Max(1, c.GradeMultiplier)).ToArray();
			long num2 = random.NextInt64(array.Sum());
			int num3;
			for (num3 = 0; num2 >= array[num3]; num3++)
			{
				num2 -= array[num3];
			}
			list2.Add(list[num3].Id);
			list.RemoveAt(num3);
		}
		return list2.ToArray();
		bool Available(PvfOriginCatalog.Card card)
		{
			PvfOriginCatalog.ContractType type = rules.Types.Single((PvfOriginCatalog.ContractType t) => t.Id == card.Type);
			if ((type.Unique && held.Any((PvfOriginCatalog.Card c) => c.Type == type.Id)) || (type.Unlock >= 0 && held.All((PvfOriginCatalog.Card c) => c.Type != rules.Types[type.Unlock].Id)))
			{
				return false;
			}
			if (card.RequiredTags.All(tags.Contains))
			{
				return !chosen.Contains(card.Id);
			}
			return false;
		}
	}

	public bool Choose(long connection, long attempt, int card)
	{
		if (!Fighting(connection, attempt) || offer.Length == 0 || (card != -1 && !offer.Contains(card)))
		{
			return false;
		}
		if (card != -1)
		{
			PvfOriginCatalog.Card picked = rules.Cards[card];
			int slot = rules.Types.Single((PvfOriginCatalog.ContractType t) => t.Id == picked.Type).Slot;
			if (slot == 3)
			{
				MasteryRemain = Math.Max(1, picked.LimitedFloors);
			}
			slots[slot] = card;
			chosen.Add(card);
		}
		offer = Array.Empty<int>();
		Shown++;
		if (MustEnd)
		{
			Next = rules.ResultGreed;
		}
		return true;
	}

	public bool Move(long connection, long attempt, int x, int y)
	{
		if (!Fighting(connection, attempt) || !RoomLoaded || !CellCleared || offer.Length != 0)
		{
			return false;
		}
		PvfOriginCatalog.Cell cell = rules.Cells.Values.SingleOrDefault((PvfOriginCatalog.Cell c) => c.X == x && c.Y == y);
		if ((object)cell == null || cell.Greed == Greed || (cell.Greed != Next && (cell.Greed != rules.ResultGreed || !CanRetreat)))
		{
			return false;
		}
		Greed = cell.Greed;
		Attempt++;
		RoomLoaded = false;
		Encounter = new SemiraidEncounter(scenes(Greed), requireClear: true, 0);
		if (Greed == rules.ResultGreed)
		{
			State = RunState.Result;
			CellCleared = true;
			Next = Greed;
			return true;
		}
		CellCleared = false;
		Next = Draw();
		if (Encounter.Cleared)
		{
			Clear();
		}
		return true;
	}

	public (int Base, int Renew, int Settle) Coins()
	{
		int num = (int)Math.Floor((double)rules.DefaultCoin * (1.0 + rules.CoinFactor * (double)Math.Max(0, Solidarity)));
		return (Base: rules.DefaultCoin, Renew: num, Settle: checked(num * (int)Mastery("MASTERY_COIN_MULT", 1.0)));
	}

	public (int Stage, int Count)? Stage()
	{
		if (!HasReaper)
		{
			return null;
		}
		PvfOriginCatalog.SoulCut[] array = rules.SoulCuts[rules.Cards[slots[0]].GainTags[0]];
		long soul = Soul + (long)Mastery("MASTERY_SOUL_FRAGMENT_GAIN", 0.0);
		int value = Array.FindLastIndex(array, (PvfOriginCatalog.SoulCut c) => c.Threshold <= soul) + (int)Mastery("MASTERY_SOUL_FRAGMENT_STAGE", 0.0);
		PvfOriginCatalog.SoulCut soulCut = array[Math.Clamp(value, 0, array.Length - 1)];
		return (soulCut.Stage, soulCut.Count);
	}

	public Award[] DrawRewards(Outcome outcome)
	{
		(int, int, int) tuple = Coins();
		List<Award> list = new List<Award>
		{
			new Award(rules.CoinItem, (outcome == Outcome.Settled) ? tuple.Item3 : tuple.Item2)
		};
		checked
		{
			if (outcome == Outcome.Settled)
			{
				(int, int)? tuple2 = Stage();
				if (tuple2.HasValue)
				{
					(int Stage, int Count) stage = tuple2.GetValueOrDefault();
					PvfOriginCatalog.Card card = rules.Cards[slots[0]];
					string category = card.GainTags[0];
					int key = ((slots[1] != 0) ? rules.Cards[slots[1]].RewardKey : ((int?)null)) ?? card.RewardKey.Value;
					Random random = Random(Seed, "reward");
					if (rules.RewardGroups.TryGetValue(key, out int[] value))
					{
						key = value[random.Next(value.Length)];
					}
					PvfOriginCatalog.RewardEntry[] array = rules.Rewards.Where((PvfOriginCatalog.RewardEntry r) => r.Category == category && r.RewardKey == key).ToArray();
					PvfOriginCatalog.RewardEntry rewardEntry = array.SingleOrDefault((PvfOriginCatalog.RewardEntry r) => r.Rarity == stage.Stage) ?? ((array.Length == 1) ? array[0] : null);
					if ((object)rewardEntry == null)
					{
						return list.ToArray();
					}
					int count = Math.Max(1, unchecked(checked(stage.Count * rewardEntry.Multiplier) / 100)) * Math.Max(1, (int)Mastery("MASTERY_SETTLE_COUNT", 1.0));
					list.Add(new Award(rewardEntry.Items[random.Next(rewardEntry.Items.Length)], count));
					return (from r in list
						group r by r.Item into g
						select new Award(g.Key, g.Sum((Award r) => r.Count))).ToArray();
				}
			}
			return list.ToArray();
		}
	}

	public Kept KeptAfter(Outcome outcome)
	{
		if (outcome == Outcome.Renewed)
		{
			return new Kept(Carried.Generation + 1, Carried.Cycle + 1, Soul, Shown, 0, new int[4]
			{
				slots[0],
				slots[1],
				slots[2],
				0
			}, chosen.Where((int id) => rules.Cards[id].Type != "MASTERY").ToArray());
		}
		return Kept.None(Carried.Generation + 1);
	}

	public bool Finish(Outcome outcome, Award[] granted)
	{
		return FinishCore(outcome, granted, requireRoomLoaded: true);
	}

	private bool FinishCore(Outcome outcome, Award[] granted, bool requireRoomLoaded)
	{
		if (Finished != Outcome.None || outcome == Outcome.None || !Same(granted, DrawRewards(outcome)) || (outcome == Outcome.Settled && !HasReaper) || (outcome == Outcome.Renewed && !CanRenew))
		{
			return false;
		}
		if (requireRoomLoaded && State == RunState.Result && !RoomLoaded)
		{
			return false;
		}
		rewards = granted.ToArray();
		Finished = outcome;
		offer = Array.Empty<int>();
		return true;
	}

	public bool Exit(long connection)
	{
		if (Closed || !Owns(Owner, connection) || (Finished == Outcome.None && AbnormalOutcome != Outcome.None))
		{
			return false;
		}
		State = RunState.Complete;
		return true;
	}

	public bool Abandon(long connection)
	{
		if (!Owns(Owner, connection) || State != RunState.Ready)
		{
			return false;
		}
		State = RunState.Abandoned;
		return true;
	}

	public bool Die(long connection, long attempt, int generation, ushort x, ushort y)
	{
		if (!Fighting(connection, attempt) || generation != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = generation;
		LifeX = x;
		LifeY = y;
		return true;
	}

	public bool Revive(long connection, long attempt, int generation)
	{
		if (State != RunState.Fighting || !Owns(Owner, connection) || Attempt != attempt || !Dead || generation != LifeGeneration || Encounter.Current.CanRebirth == false)
		{
			return false;
		}
		Dead = false;
		Revives++;
		return true;
	}

	public bool Disconnect(long connection, DateTimeOffset now)
	{
		if (!Owns(Owner, connection))
		{
			return false;
		}
		Connection = 0L;
		DisconnectedAt = now;
		RoomLoaded = false;
		if (State == RunState.Fighting)
		{
			State = RunState.Suspended;
		}
		return true;
	}

	public bool Expired(DateTimeOffset now)
	{
		if (!Closed)
		{
			DateTimeOffset? disconnectedAt = DisconnectedAt;
			if (disconnectedAt.HasValue)
			{
				return now >= disconnectedAt.GetValueOrDefault().AddSeconds(DisconnectSeconds);
			}
		}
		return false;
	}

	public bool Expire(DateTimeOffset now)
	{
		if (!Expired(now) || (Finished == Outcome.None && AbnormalOutcome != Outcome.None && StartedAt.HasValue))
		{
			return false;
		}
		State = ((!StartedAt.HasValue) ? RunState.Abandoned : RunState.Complete);
		return true;
	}

	public bool FinishAbnormal(Award[] granted)
	{
		if (Finished == Outcome.None)
		{
			Outcome abnormalOutcome = AbnormalOutcome;
			if (abnormalOutcome != Outcome.None && StartedAt.HasValue)
			{
				return FinishCore(abnormalOutcome, granted, requireRoomLoaded: false);
			}
		}
		return false;
	}

	public bool CloseOnLogin(SpecialDungeonOwner owner)
	{
		if (Closed || owner != Owner || Connection != 0L || !DisconnectedAt.HasValue || (Finished == Outcome.None && AbnormalOutcome != Outcome.None && StartedAt.HasValue))
		{
			return false;
		}
		State = ((!StartedAt.HasValue) ? RunState.Abandoned : RunState.Complete);
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, Owner, Town, Server, Channel, Day, Week, Seed, DisconnectSeconds, Carried, Connection, Attempt, ActorAttempt, ActorStart, ActorNext, State, StartedAt, DisconnectedAt, RoomLoaded, Dead, LifeGeneration, Revives, LifeX, LifeY, Greed, Next, Floors, Draws, Soul, Solidarity, Shown, MasteryRemain, MasteryPaid, slots.ToArray(), chosen.ToArray(), offer.ToArray(), CellCleared, Finished, rewards.ToArray(), Encounter.Capture());
	}

	public static OriginRun Restore(PvfOriginCatalog rules, Func<int, PvfLegacyRaidScene> scenes, Checkpoint saved, DateTimeOffset now, bool disconnect = true)
	{
		OriginRun originRun = new OriginRun(rules, scenes, saved.Owner, Math.Max(1L, saved.Connection), saved.Town, saved.Server, saved.Channel, saved.Day, saved.Week, saved.Seed, saved.DisconnectSeconds, saved.Carried);
		if (!rules.Cells.ContainsKey(saved.Greed) || !rules.Cells.ContainsKey(saved.Next) || saved.Slots.Length != 4 || saved.Chosen.Any((int id) => !rules.Cards.ContainsKey(id)) || saved.Chosen.Distinct().Count() != saved.Chosen.Length || saved.Offer.Any((int id) => !rules.Cards.ContainsKey(id)) || !saved.Carried.Chosen.SequenceEqual(saved.Chosen.Take(saved.Carried.Chosen.Length)) || saved.Slots.Where((int id) => id != 0).Any((int id) => !saved.Chosen.Contains(id)) || saved.Slots.Select((int id, int slot) => (id: id, slot: slot)).Any(((int id, int slot) p) => p.id != 0 && rules.Types.Single((PvfOriginCatalog.ContractType t) => t.Id == rules.Cards[p.id].Type).Slot != p.slot) || saved.MasteryRemain < 0 || saved.MasteryPaid || saved.MasteryRemain > 0 != (saved.Slots[3] != 0))
		{
			throw Bad("contract state");
		}
		PvfLegacyRaidScene pvfLegacyRaidScene = scenes(saved.Greed);
		if (!saved.Encounter.RequireClear || saved.Encounter.Room != 0 || saved.Encounter.Layers.Count != 0 || JsonSerializer.Serialize(pvfLegacyRaidScene) != JsonSerializer.Serialize(saved.Encounter.Scene))
		{
			throw Bad("scene");
		}
		originRun.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		int num = pvfLegacyRaidScene.Profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length);
		bool flag = saved.Greed == rules.ResultGreed;
		bool flag2 = saved.Id == Guid.Empty || !Enum.IsDefined(saved.State) || !Enum.IsDefined(saved.Finished) || saved.Connection < 0 || saved.Connection == 0 != saved.DisconnectedAt.HasValue || saved.Attempt < 0 || saved.StartedAt.HasValue != saved.Attempt > 0 || (saved.State == RunState.Ready && saved.StartedAt.HasValue);
		if (!flag2)
		{
			RunState state = saved.State;
			bool flag3 = (uint)(state - 1) <= 2u;
			flag2 = flag3 && !saved.StartedAt.HasValue;
		}
		bool flag4 = flag2 || (saved.State == RunState.Result && !flag);
		if (!flag4)
		{
			bool flag3 = flag;
			if (flag3)
			{
				RunState state = saved.State;
				bool flag5 = (uint)state <= 2u;
				flag3 = flag5;
			}
			flag4 = flag3;
		}
		bool flag6 = flag4 || saved.Finished == Outcome.None != (saved.Rewards.Length == 0) || (saved.RoomLoaded && saved.Connection == 0L) || saved.ActorAttempt < 0 || saved.ActorAttempt > saved.Attempt || (saved.ActorAttempt == 0L && (saved.ActorStart != 0 || saved.ActorNext != 0)) || (saved.ActorAttempt > 0 && (saved.ActorStart <= saved.Owner.Character || saved.ActorNext != saved.ActorStart + num || saved.ActorNext > 65536)) || saved.LifeGeneration < 0 || saved.Revives < 0 || saved.Revives > saved.LifeGeneration || (saved.Dead && saved.Revives >= saved.LifeGeneration) || saved.Floors < 0 || saved.Floors > 30 || saved.Draws < 0 || saved.Soul < saved.Carried.Soul || saved.Shown < 0 || saved.Shown > rules.MaxSelections || saved.Offer.Length > 4 || (saved.Offer.Length != 0 && (!saved.CellCleared || saved.Finished != Outcome.None));
		if (!flag6)
		{
			RunState state = saved.State;
			bool flag3 = (uint)(state - 1) <= 2u;
			flag6 = flag3 && saved.CellCleared != (flag || originRun.Encounter.Cleared);
		}
		if (flag6)
		{
			throw Bad("checkpoint");
		}
		originRun.Id = saved.Id;
		originRun.Connection = saved.Connection;
		originRun.Attempt = saved.Attempt;
		originRun.ActorAttempt = saved.ActorAttempt;
		originRun.ActorStart = saved.ActorStart;
		originRun.ActorNext = saved.ActorNext;
		originRun.State = saved.State;
		originRun.StartedAt = saved.StartedAt;
		originRun.DisconnectedAt = saved.DisconnectedAt;
		originRun.RoomLoaded = saved.RoomLoaded;
		originRun.Dead = saved.Dead;
		originRun.LifeGeneration = saved.LifeGeneration;
		originRun.Revives = saved.Revives;
		originRun.LifeX = saved.LifeX;
		originRun.LifeY = saved.LifeY;
		originRun.Greed = saved.Greed;
		originRun.Next = saved.Next;
		originRun.Floors = saved.Floors;
		originRun.Draws = saved.Draws;
		originRun.Soul = saved.Soul;
		originRun.Solidarity = saved.Solidarity;
		originRun.Shown = saved.Shown;
		originRun.MasteryRemain = saved.MasteryRemain;
		originRun.MasteryPaid = saved.MasteryPaid;
		originRun.slots = saved.Slots.ToArray();
		originRun.chosen.Clear();
		originRun.chosen.AddRange(saved.Chosen);
		originRun.offer = saved.Offer.ToArray();
		originRun.CellCleared = saved.CellCleared;
		originRun.Finished = saved.Finished;
		originRun.rewards = saved.Rewards.ToArray();
		if (saved.Finished != Outcome.None && !Same(saved.Rewards, originRun.DrawRewards(saved.Finished)))
		{
			throw Bad("rewards");
		}
		if (disconnect && !originRun.Closed && originRun.Connection > 0)
		{
			originRun.Disconnect(originRun.Connection, now);
		}
		return originRun;
	}

	private static bool Same(Award[] a, Award[] b)
	{
		if (a.Length == b.Length)
		{
			return a.Zip(b).All(((Award First, Award Second) p) => p.First == p.Second);
		}
		return false;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Tower of Origin run " + reason);
	}
}
