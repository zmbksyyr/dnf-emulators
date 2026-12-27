using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RaidPhase
{
	public sealed record Checkpoint(long Now, bool Cleared, long Revision, Dictionary<string, int> Symbols, Dictionary<int, string> States, Dictionary<int, byte[]> Occupants, TimerView[] Timers, Effect[] Effects)
	{
		public int Version { get; set; } = 1;

		public string RulesHash { get; set; } = "";

		public ulong RandomState { get; set; }

		public long? OzmaCounterStartedAt { get; set; }

		public Dictionary<string, long> OzmaSpecialGenerations { get; set; } = new Dictionary<string, long>();

		public OzmaStateChange[] OzmaStateChanges { get; set; } = Array.Empty<OzmaStateChange>();

		public FiendWarArea[] FiendWarAreas { get; set; } = Array.Empty<FiendWarArea>();

		public bool FiendWarFailed { get; set; }

		public bool FiendWarSinglePlayer { get; set; }

		public bool SirocoSinglePlayer { get; set; }

		public int[] SirocoSoloClears { get; set; } = Array.Empty<int>();

		public Dictionary<string, long> AuthoredSets { get; set; } = new Dictionary<string, long>();

		public bool FiendWarBaseThreatened { get; set; }

		public long? FiendWarGroggyStarted { get; set; }

		public string[] FiendWarRecoveryReports { get; set; } = Array.Empty<string>();

		public Dictionary<string, long> FiendWarPlanetReports { get; set; } = new Dictionary<string, long>();

		public MerchantVisit? FiendWarMerchant { get; set; }

		public Dictionary<int, int> FiendWarPendingMoves { get; set; } = new Dictionary<int, int>();
	}

	public sealed record Effect(string Kind, int Dungeon, int Value = 0)
	{
		public long AtMilliseconds { get; set; }
	}

	public sealed record TimerView(int Kind, int Key, long DueMilliseconds, string? ReservedState);

	private sealed record Event(string Name, int A = 0, int B = 0, string Symbol = "");

	private sealed record Timer(long Due, string? State = null);

	public sealed record FiendWarArea(int Id, int Monster, int Enemy, bool Fighting)
	{
		public int ObjectiveEnemy { get; set; }
	}

	public sealed record MerchantVisit(int Area, long UntilMilliseconds);

	public sealed record OzmaStateChange(long Revision, int Dungeon, string Previous, string State);

	private static readonly JsonSerializerOptions RuleJson = new JsonSerializerOptions
	{
		NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
	};

	private readonly RaidRules.Phase _rules;

	private readonly Dictionary<string, int> _symbols = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly Dictionary<int, string> _states;

	private readonly Dictionary<int, HashSet<byte>> _occupants = new Dictionary<int, HashSet<byte>>();

	private readonly Dictionary<(int Kind, int Key), Timer> _timers = new Dictionary<(int, int), Timer>();

	private readonly Queue<Event> _events = new Queue<Event>();

	private readonly List<Effect> _effects = new List<Effect>();

	private long _now;

	private readonly HashSet<int> sirocoSoloClears = new HashSet<int>();

	private readonly Dictionary<string, long> authoredSets = new Dictionary<string, long>();

	private readonly Dictionary<int, FiendWarArea> _fiendAreas = new Dictionary<int, FiendWarArea>();

	private static readonly string[] FiendTimerNames = new string[11]
	{
		"move_enemy", "warning_enemy", "create_monster", "top_create_enemy", "mid_create_enemy", "bot_create_enemy", "activate_radar", "activate_battery", "top_restore_center", "mid_restore_center",
		"bot_restore_center"
	};

	private static readonly int[] FiendPlanetDigits = new int[4] { 1000, 100, 10, 1 };

	private readonly HashSet<string> _fiendRecoveryReports = new HashSet<string>();

	private readonly Dictionary<string, long> _fiendPlanetReports = new Dictionary<string, long>();

	private const int FiendMerchantTimer = 1011;

	private readonly Dictionary<int, int> _fiendPendingMoves = new Dictionary<int, int>();

	private readonly Dictionary<string, long> _ozmaSpecialGenerations = new Dictionary<string, long>(StringComparer.Ordinal);

	private readonly List<OzmaStateChange> ozmaStateChanges = new List<OzmaStateChange>();

	private const int PreyShipHealthTimer = 501;

	private const int PreyRaidTimerOffset = 10000;

	private static readonly (int Kind, int Key) PreyMerchantTimer = (Kind: 10001, Key: 150);

	private ulong _randomState;

	public bool SirocoSinglePlayer { get; internal set; }

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	public IReadOnlyDictionary<string, long> AuthoredSets => authoredSets;

	private bool IsSiroco
	{
		get
		{
			if (!_rules.IsOzma && !_rules.IsPrey)
			{
				return (object)_rules.FiendWar == null;
			}
			return false;
		}
	}

	public DateTimeOffset Now => DateTimeOffset.FromUnixTimeMilliseconds(_now);

	public bool Cleared { get; private set; }

	public long Revision { get; private set; }

	public IReadOnlyDictionary<string, int> Symbols => _symbols;

	public IReadOnlyDictionary<int, string> States => _states;

	public RaidRules.Phase Rules => _rules;

	public TimerView[] Timers => _timers.Select((KeyValuePair<(int Kind, int Key), Timer> t) => new TimerView(t.Key.Kind, t.Key.Key, t.Value.Due, t.Value.State)).ToArray();

	public int SharedBossRemainingHp => Math.Max(0, Symbol(_rules.IsOzma ? "ozma hp" : "siroco hp") - _rules.SharedBossDamage.Where((KeyValuePair<int, string> p) => _states.GetValueOrDefault(p.Key) == "open").Sum((KeyValuePair<int, string> p) => Symbol(p.Value)));

	public IReadOnlyDictionary<int, FiendWarArea> FiendWarAreas => _fiendAreas;

	public bool FiendWarFailed { get; private set; }

	public bool FiendWarBaseThreatened { get; private set; }

	public Effect[] FiendWarWarnings => (from e in _effects.Where((Effect e) =>
		{
			if (e.Kind == "warning enemy")
			{
				FiendWarArea? valueOrDefault = _fiendAreas.GetValueOrDefault(e.Dungeon);
				if ((object)valueOrDefault == null)
				{
					return false;
				}
				return valueOrDefault.Enemy > 0;
			}
			return false;
		})
		group e by e.Dungeon into g
		select g.MaxBy((Effect e) => e.AtMilliseconds)).ToArray();

	public long? FiendWarGroggyStarted { get; private set; }

	public bool FiendWarSinglePlayer { get; internal set; }

	private string? SingleFiendSide
	{
		get
		{
			if (!FiendWarSinglePlayer)
			{
				return null;
			}
			return (from p in _occupants
				where p.Value.Count > 0
				select FiendBossSide(p.Key)).SingleOrDefault((string s) => s != null);
		}
	}

	public MerchantVisit? FiendWarMerchant { get; private set; }

	public long? OzmaCounterStartedAt { get; private set; }

	public IReadOnlyList<OzmaStateChange> OzmaStateChanges => ozmaStateChanges;

	private int[] PreyFinalRoute => _rules.Prey.FinalRoute;

	public bool PreyFailed
	{
		get
		{
			if (_rules.IsPrey && _symbols.ContainsKey("slenikon hp"))
			{
				return Symbol("slenikon hp") <= 0;
			}
			return false;
		}
	}

	public TimerView[] VisibleTimers => (from t in Timers.Where((TimerView t) =>
		{
			int kind = t.Kind;
			if ((kind < 0 || kind > 255) && (!_rules.IsPrey || t.Kind != 500))
			{
				if (_rules.IsPrey)
				{
					kind = t.Kind;
					if (kind >= 10000)
					{
						return kind <= 10255;
					}
					return false;
				}
				return false;
			}
			return true;
		})
		select (t.Kind < 10000) ? t : t with
		{
			Kind = t.Kind - 10000
		}).ToArray();

	private static string RuleHash(RaidRules.Phase rules)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules, RuleJson)));
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(_now, Cleared, Revision, new Dictionary<string, int>(_symbols), new Dictionary<int, string>(_states), _occupants.ToDictionary((KeyValuePair<int, HashSet<byte>> p) => p.Key, (KeyValuePair<int, HashSet<byte>> p) => p.Value.ToArray()), Timers, _effects.ToArray())
		{
			RulesHash = RuleHash(_rules),
			RandomState = _randomState,
			OzmaCounterStartedAt = OzmaCounterStartedAt,
			OzmaSpecialGenerations = new Dictionary<string, long>(_ozmaSpecialGenerations),
			FiendWarAreas = _fiendAreas.Values.ToArray(),
			FiendWarFailed = FiendWarFailed,
			FiendWarBaseThreatened = FiendWarBaseThreatened,
			FiendWarGroggyStarted = FiendWarGroggyStarted,
			FiendWarRecoveryReports = _fiendRecoveryReports.ToArray(),
			FiendWarPlanetReports = new Dictionary<string, long>(_fiendPlanetReports),
			FiendWarMerchant = FiendWarMerchant,
			FiendWarPendingMoves = new Dictionary<int, int>(_fiendPendingMoves),
			FiendWarSinglePlayer = FiendWarSinglePlayer,
			SirocoSinglePlayer = SirocoSinglePlayer,
			SirocoSoloClears = sirocoSoloClears.ToArray(),
			AuthoredSets = new Dictionary<string, long>(authoredSets),
			OzmaStateChanges = ozmaStateChanges.ToArray()
		};
	}

	public static RaidPhase Restore(RaidRules.Phase rules, int route, Checkpoint saved, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		if (saved.Version != 1 || saved.RulesHash != RuleHash(rules) || saved.Revision < 0 || saved.Effects.Any((Effect e) => e.AtMilliseconds < 0 || e.AtMilliseconds > saved.Now))
		{
			throw new InvalidDataException("Raid checkpoint rules or version changed.");
		}
		if ((from result2 in saved.Occupants.Values.SelectMany((byte[] result2) => result2)
			group result2 by result2).Any((IGrouping<byte, byte> g) => g.Key == 0 || g.Count() > 1))
		{
			throw new InvalidDataException("A raid party cannot occupy multiple rooms.");
		}
		if (!rules.Dungeons.Select((RaidRules.Dungeon d) => d.Id).ToHashSet().SetEquals(saved.States.Keys) || saved.States.Values.Any((string s) =>
		{
			bool flag;
			switch (s)
			{
			case "open":
			case "close":
			case "hide":
			case "clear":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag;
		}))
		{
			throw new InvalidDataException("Siroco checkpoint does not match current PVF.");
		}
		RaidPhase result = new RaidPhase(rules, route, DateTimeOffset.FromUnixTimeMilliseconds(saved.Now), null, saved.RandomState, initialize: false, squadFriendly);
		result._events.Clear();
		result._effects.Clear();
		result._symbols.Clear();
		result._states.Clear();
		result._timers.Clear();
		foreach (KeyValuePair<string, int> symbol in saved.Symbols)
		{
			result._symbols.Add(symbol.Key, symbol.Value);
		}
		foreach (KeyValuePair<int, string> state in saved.States)
		{
			result._states.Add(state.Key, state.Value);
		}
		foreach (KeyValuePair<int, byte[]> p in saved.Occupants)
		{
			if (!saved.States.ContainsKey(p.Key) || p.Value.Any((byte v) => v == 0) || p.Value.Length > rules.Dungeons.Single((RaidRules.Dungeon d) => d.Id == p.Key).PartyLimit)
			{
				throw new InvalidDataException("Invalid Siroco occupancy.");
			}
			result._occupants.Add(p.Key, p.Value.ToHashSet());
		}
		TimerView[] timers = saved.Timers;
		foreach (TimerView timerView in timers)
		{
			result._timers.Add((timerView.Kind, timerView.Key), new Timer(timerView.DueMilliseconds, timerView.ReservedState));
		}
		result._effects.AddRange(saved.Effects);
		result.Cleared = saved.Cleared;
		result.Revision = saved.Revision;
		result.RestoreOzmaBoard(saved.OzmaStateChanges);
		result.ValidatePreyBoard();
		result.RestoreFiendWar(saved.FiendWarAreas, saved.FiendWarFailed);
		if (saved.FiendWarSinglePlayer)
		{
			FiendWarRules.Variant fiendWar = rules.FiendWar;
			if ((object)fiendWar == null || fiendWar.Guide)
			{
				throw new InvalidDataException("Single-player adaptation requires normal Fiend War");
			}
		}
		result.FiendWarSinglePlayer = saved.FiendWarSinglePlayer;
		if ((saved.SirocoSinglePlayer && (!result.IsSiroco || rules.Single)) || saved.SirocoSoloClears.Length != saved.SirocoSoloClears.Distinct().Count() || saved.SirocoSoloClears.Any((int d) =>
		{
			bool flag = !saved.SirocoSinglePlayer || !saved.States.ContainsKey(d);
			if (!flag)
			{
				string text = saved.States[d];
				bool flag2 = ((text == "clear" || text == "hide") ? true : false);
				flag = !flag2;
			}
			return flag;
		}) || saved.AuthoredSets.Any((KeyValuePair<string, long> keyValuePair) => (!result.IsSiroco && !rules.IsOzma) || keyValuePair.Value <= 0 || keyValuePair.Value > saved.Revision || !saved.Symbols.ContainsKey(keyValuePair.Key)))
		{
			throw new InvalidDataException("Invalid Siroco authored symbol or solo-clear checkpoint");
		}
		result.SirocoSinglePlayer = saved.SirocoSinglePlayer;
		result.sirocoSoloClears.UnionWith(saved.SirocoSoloClears);
		foreach (KeyValuePair<string, long> authoredSet in saved.AuthoredSets)
		{
			result.authoredSets.Add(authoredSet.Key, authoredSet.Value);
		}
		result.RestoreFiendWarMerchant(saved.FiendWarMerchant);
		result.RestoreFiendWarMoves(saved.FiendWarPendingMoves);
		if (saved.FiendWarBaseThreatened && ((object)rules.FiendWar == null || rules.FiendWar.Guide))
		{
			throw new InvalidDataException("Invalid Fiend War base warning history.");
		}
		result.FiendWarBaseThreatened = saved.FiendWarBaseThreatened;
		if (saved.FiendWarGroggyStarted.HasValue || saved.FiendWarRecoveryReports.Length != 0 || saved.FiendWarPlanetReports.Count > 0)
		{
			FiendWarRules.Variant fiendWar = rules.FiendWar;
			if ((object)fiendWar == null || fiendWar.Guide)
			{
				goto IL_076f;
			}
		}
		if (!(saved.FiendWarGroggyStarted > saved.Now) && !saved.FiendWarRecoveryReports.Any((string s) =>
		{
			bool flag = ((s == "top boss" || s == "bot boss") ? true : false);
			return !flag;
		}) && saved.FiendWarRecoveryReports.Distinct().Count() == saved.FiendWarRecoveryReports.Length && !saved.FiendWarPlanetReports.Any((KeyValuePair<string, long> keyValuePair) =>
		{
			string key = keyValuePair.Key;
			return (!(key == "top boss") && !(key == "bot boss")) || 1 == 0 || keyValuePair.Value > saved.Now;
		}))
		{
			result.FiendWarGroggyStarted = saved.FiendWarGroggyStarted;
			result._fiendRecoveryReports.UnionWith(saved.FiendWarRecoveryReports);
			foreach (KeyValuePair<string, long> fiendWarPlanetReport in saved.FiendWarPlanetReports)
			{
				result._fiendPlanetReports.Add(fiendWarPlanetReport.Key, fiendWarPlanetReport.Value);
			}
			long? ozmaCounterStartedAt = saved.OzmaCounterStartedAt;
			if (ozmaCounterStartedAt.HasValue)
			{
				long valueOrDefault = ozmaCounterStartedAt.GetValueOrDefault();
				if (!rules.IsOzma || valueOrDefault > saved.Now)
				{
					throw new InvalidDataException("Invalid Ozma counter start time.");
				}
			}
			result.OzmaCounterStartedAt = saved.OzmaCounterStartedAt;
			result._ozmaSpecialGenerations.Clear();
			foreach (KeyValuePair<string, long> ozmaSpecialGeneration in saved.OzmaSpecialGenerations)
			{
				if (!rules.IsOzma || !IsOzmaSpecialPattern(ozmaSpecialGeneration.Key) || ozmaSpecialGeneration.Value <= 0 || ozmaSpecialGeneration.Value > saved.Revision)
				{
					throw new InvalidDataException("Invalid Ozma special mechanism generation.");
				}
				result._ozmaSpecialGenerations.Add(ozmaSpecialGeneration.Key, ozmaSpecialGeneration.Value);
			}
			return result;
		}
		goto IL_076f;
		IL_076f:
		throw new InvalidDataException("Invalid Fiend War boss checkpoint.");
	}

	public RaidPhase(RaidRules.Phase rules, int singleType, DateTimeOffset now, IReadOnlyDictionary<string, int>? previous = null, ulong? randomSeed = null, RaidSquadFriendlyOptions? squadFriendly = null)
		: this(rules, singleType, now, previous, randomSeed, initialize: true, squadFriendly)
	{
	}

	private RaidPhase(RaidRules.Phase rules, int singleType, DateTimeOffset now, IReadOnlyDictionary<string, int>? previous, ulong? randomSeed, bool initialize, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		_rules = rules;
		if (rules.IsPrey && rules.Index == 1)
		{
			int[] array = rules.Prey?.FinalRoute;
			if (array == null || array.Length <= 0)
			{
				throw new InvalidDataException("Prey final route requires current-CN native evidence");
			}
		}
		_states = rules.Dungeons.ToDictionary((RaidRules.Dungeon d) => d.Id, (RaidRules.Dungeon d) => d.InitialState);
		_randomState = randomSeed ?? BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8));
		_now = now.ToUnixTimeMilliseconds();
		if (!initialize)
		{
			return;
		}
		if (rules.IsPrey && rules.Index == 1 && (previous == null || !previous.ContainsKey("slenikon hp") || !previous.ContainsKey("isys hp")))
		{
			throw new InvalidDataException("Prey final phase requires the previous phase's ship and boss HP.");
		}
		if ((rules.IsOzma || rules.IsPrey) && previous != null)
		{
			foreach (KeyValuePair<string, int> previou in previous)
			{
				_symbols[previou.Key] = previou.Value;
			}
		}
		RaidRules.Dungeon[] dungeons = rules.Dungeons;
		foreach (RaidRules.Dungeon dungeon in dungeons)
		{
			_symbols[dungeon.HpSymbol] = dungeon.Hp;
		}
		_symbols["single raid type"] = singleType;
		_now = now.ToUnixTimeMilliseconds();
		if ((object)rules.FiendWar != null)
		{
			InitializeFiendWar(singleType);
		}
		Dispatch(new Event("initial"));
		if (rules.IsPrey)
		{
			InitializePrey(singleType);
		}
	}

	public int Symbol(string key)
	{
		return _symbols.GetValueOrDefault(key);
	}

	public bool BossCompletionReady(int dungeon)
	{
		if (BossDefeatGroupReady(dungeon) && FiendWarBossCompletionReady(dungeon) && (!_rules.SharedBossDamage.ContainsKey(dungeon) || SharedBossRemainingHp <= ((_rules.IsOzma || IsSiroco) ? 1 : 0)) && (!_rules.IsOzma || !_rules.SharedBossDamage.ContainsKey(dungeon) || (Symbol("ozma 2phase") == 1 && Symbol("ozma deathless buff") == 0)))
		{
			if (_rules.IsOzma && Symbol("khazan deathless server check") != 0)
			{
				return _rules.Dungeons.FirstOrDefault((RaidRules.Dungeon d) => d.Id == dungeon)?.HpSymbol != "100000601 dgn hp";
			}
			return true;
		}
		return false;
	}

	public void BossKilled(int monster)
	{
		if (!Cleared)
		{
			Dispatch(new Event("on kill boss", monster));
		}
	}

	public string? BossDefeatSymbol(int dungeon)
	{
		return (from s in _rules.Rules.Where((RaidRules.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == "on giveup dungeon" && s.Integers.SequenceEqual(new int[1] { dungeon }))).SelectMany((RaidRules.Rule r) => r.Trigger)
			where s.Name.EndsWith(" kill boss monster", StringComparison.Ordinal) && s.Integers.SequenceEqual(new int[1] { 1 })
			select s.Name).Distinct().SingleOrDefault();
	}

	public bool BossDefeatGroupReady(int dungeon)
	{
		string symbol = BossDefeatSymbol(dungeon);
		if (symbol == null)
		{
			return true;
		}
		if (SirocoSinglePlayer)
		{
			return Symbol(symbol) == 1;
		}
		string[] array = (from s in _rules.Rules.Where((RaidRules.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == symbol) && r.Trigger.Any((PvfSection s) => s.Name == "on change symbol")).SelectMany((RaidRules.Rule r) => r.Trigger)
			where s.Name.EndsWith(" kill boss monster", StringComparison.Ordinal) && s.Integers.SequenceEqual(new int[1] { 1 })
			select s.Name).Distinct().ToArray();
		if (array.Length != 0)
		{
			return array.All((string s) => Symbol(s) == 1);
		}
		return false;
	}

	public bool CanEnter(int dungeon, byte party)
	{
		if (party != 0 && !Cleared && _states.GetValueOrDefault(dungeon) == "open")
		{
			RaidRules.Dungeon dungeon2 = _rules.Dungeons.FirstOrDefault((RaidRules.Dungeon d) => d.Id == dungeon);
			if ((object)dungeon2 != null && (!_occupants.TryGetValue(dungeon, out HashSet<byte> value) || value.Contains(party) || value.Count < dungeon2.PartyLimit))
			{
				return !_occupants.Any((KeyValuePair<int, HashSet<byte>> p) => p.Key != dungeon && p.Value.Contains(party));
			}
		}
		return false;
	}

	public bool Enter(int dungeon, byte party)
	{
		if (!CanEnter(dungeon, party))
		{
			return false;
		}
		if (!_occupants.TryGetValue(dungeon, out HashSet<byte> value))
		{
			value = (_occupants[dungeon] = new HashSet<byte>());
		}
		if (!value.Add(party))
		{
			return true;
		}
		if ((object)_rules.FiendWar != null)
		{
			FiendWarEnter(dungeon);
		}
		EnterPreyIsland(dungeon);
		Dispatch(new Event("on enter dungeon", dungeon));
		return true;
	}

	public bool CanTransfer(int from, int to, byte party)
	{
		if (!Cleared && from != to && party != 0)
		{
			HashSet<byte>? valueOrDefault = _occupants.GetValueOrDefault(from);
			if (valueOrDefault != null && valueOrDefault.Contains(party) && _states.GetValueOrDefault(to) == "open")
			{
				RaidRules.Dungeon dungeon = _rules.Dungeons.FirstOrDefault((RaidRules.Dungeon d) => d.Id == to);
				if ((object)dungeon != null)
				{
					return (_occupants.GetValueOrDefault(to)?.Count ?? 0) < dungeon.PartyLimit;
				}
			}
		}
		return false;
	}

	public bool EnterMap(int dungeon, byte party, int map)
	{
		if (Cleared || !_occupants.TryGetValue(dungeon, out HashSet<byte> value) || !value.Contains(party))
		{
			return false;
		}
		Dispatch(new Event("on enter map", map));
		if (FiendWarSinglePlayer)
		{
			StartFiendWarPlanets();
			Drain();
		}
		return true;
	}

	public bool CompleteDungeon(int dungeon, byte party)
	{
		if (Cleared || !BossCompletionReady(dungeon) || !_occupants.TryGetValue(dungeon, out HashSet<byte> value) || !value.Remove(party))
		{
			return false;
		}
		if (SirocoSinglePlayer)
		{
			sirocoSoloClears.Add(dungeon);
		}
		if ((object)_rules.FiendWar != null)
		{
			FiendWarClearArea(dungeon);
		}
		CompletePreyIsland(dungeon);
		if (_rules.IsOzma)
		{
			RaidRules.Dungeon dungeon2 = _rules.Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon);
			if ((object)dungeon2 != null && dungeon2.Hp == 1)
			{
				SetSymbol(dungeon2.HpSymbol, dungeon2.Hp);
			}
		}
		_events.Enqueue(new Event("on clear dungeon", dungeon));
		if (_states[dungeon] != "hide")
		{
			SetState(dungeon, "clear");
		}
		if (FiendWarSinglePlayer && FiendBossSide(dungeon) != null)
		{
			Cleared = true;
		}
		Drain();
		return true;
	}

	public bool Leave(int dungeon, byte party, bool forced = false)
	{
		if (!_occupants.TryGetValue(dungeon, out HashSet<byte> value) || !value.Remove(party))
		{
			return false;
		}
		if ((object)_rules.FiendWar != null)
		{
			FiendWarLeave(dungeon);
		}
		if (_rules.IsPrey && _rules.Prey.DefenceWeights.ContainsKey(dungeon))
		{
			foreach (int item in from a in Enumerable.Range(301, 16)
				where PreyAreaDungeon(a) == dungeon
				select a)
			{
				PreyDefenceMissed(item);
			}
		}
		Dispatch(new Event(ExitEvent(dungeon, forced), dungeon));
		return true;
	}

	public bool ApplyBattleSymbol(string name, int value)
	{
		if (Cleared || (!_rules.Rules.Any((RaidRules.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == name)) && !_symbols.ContainsKey(name)))
		{
			return false;
		}
		SetSymbol(name, value);
		Drain();
		return true;
	}

	public bool PulseBattleSymbol(string name)
	{
		if (Cleared)
		{
			return false;
		}
		if (Symbol(name) != 0)
		{
			SetSymbol(name, 0);
			Drain();
		}
		return ApplyBattleSymbol(name, 1);
	}

	public void Advance(DateTimeOffset now)
	{
		long target = now.ToUnixTimeMilliseconds();
		if (target < _now)
		{
			return;
		}
		int num = 0;
		while (_timers.Any((KeyValuePair<(int Kind, int Key), Timer> t) => t.Value.Due <= target) && !Cleared && !FiendWarFailed && !PreyFailed)
		{
			if (++num > 10000)
			{
				throw new InvalidOperationException("Siroco timer cycle exceeded its bound.");
			}
			KeyValuePair<(int, int), Timer> keyValuePair = (from t in _timers
				where t.Value.Due <= target
				orderby t.Value.Due
				select t).First();
			_now = keyValuePair.Value.Due;
			_timers.Remove(keyValuePair.Key);
			Revision++;
			if (_rules.IsPrey && keyValuePair.Key.Item1 == 501)
			{
				AdvancePreyHealth();
				continue;
			}
			if (_rules.IsPrey && keyValuePair.Key.Item1 >= 10000)
			{
				Dispatch(new Event("check raid timer end", keyValuePair.Key.Item1 - 10000, keyValuePair.Key.Item2));
				continue;
			}
			if ((object)_rules.FiendWar != null && keyValuePair.Key.Item1 == 1011)
			{
				RotateFiendWarMerchant();
				continue;
			}
			string state = keyValuePair.Value.State;
			if (state != null)
			{
				SetState(keyValuePair.Key.Item2, state);
				Drain();
			}
			else
			{
				Dispatch(new Event("check timer end", keyValuePair.Key.Item1, keyValuePair.Key.Item2));
			}
		}
		_now = target;
	}

	public Effect[] TakeEffects()
	{
		Effect[] result = _effects.ToArray();
		_effects.Clear();
		return result;
	}

	internal Effect[] TakeEffects(Func<Effect, bool> predicate)
	{
		Effect[] result = _effects.Where(predicate).ToArray();
		_effects.RemoveAll((Effect e) => predicate(e));
		return result;
	}

	internal Effect[] TakeEffects(string kind)
	{
		Effect[] result = _effects.Where((Effect e) => e.Kind == kind).ToArray();
		_effects.RemoveAll((Effect e) => e.Kind == kind);
		return result;
	}

	private void Dispatch(Event e)
	{
		_events.Enqueue(e);
		Drain();
	}

	private void Drain()
	{
		int num = 0;
		while (true)
		{
			if (_events.TryDequeue(out Event result) && !Cleared && !FiendWarFailed && !PreyFailed)
			{
				if (++num > 10000)
				{
					throw new InvalidOperationException("Siroco trigger cycle exceeded its bound.");
				}
				RaidRules.Rule[] rules = _rules.Rules;
				foreach (RaidRules.Rule rule in rules)
				{
					if (Matches(rule.Trigger, result))
					{
						Execute(rule.Behavior);
					}
				}
			}
			else if (!ResumeFiendWarMoves())
			{
				break;
			}
		}
		if (Cleared || FiendWarFailed || PreyFailed)
		{
			_events.Clear();
		}
	}

	private bool Matches(PvfSection[] conditions, Event e)
	{
		bool flag = false;
		for (int i = 0; i < conditions.Length; i++)
		{
			PvfSection pvfSection = conditions[i];
			int[] integers = pvfSection.Integers;
			if ((object)_rules.FiendWar != null && pvfSection.Name == "check area state")
			{
				if (FiendWarAreaState(integers.Single()) != pvfSection.Values.Last().Text)
				{
					return false;
				}
				continue;
			}
			if ((object)_rules.FiendWar != null && pvfSection.Name == "check timer end")
			{
				flag = true;
				if (e.Name != pvfSection.Name || e.A != FiendWarTimerKind(pvfSection.Values[0].Text) || e.B != integers.Single())
				{
					return false;
				}
				continue;
			}
			if (pvfSection.Name.StartsWith("on ", StringComparison.Ordinal) || pvfSection.Name == "check timer end" || (_rules.IsPrey && pvfSection.Name == "check raid timer end"))
			{
				flag = true;
				if (pvfSection.Name != e.Name)
				{
					return false;
				}
				if (pvfSection.Name == "on change symbol")
				{
					if (++i >= conditions.Length || conditions[i].Name != e.Symbol)
					{
						return false;
					}
				}
				else if ((integers.Length != 0 && integers[0] != e.A) || (integers.Length > 1 && integers[1] != e.B))
				{
					return false;
				}
				continue;
			}
			if (pvfSection.Name == "check dungeon state")
			{
				if (_states.GetValueOrDefault(integers.Single()) != pvfSection.Values.Last().Text)
				{
					return false;
				}
				continue;
			}
			if (pvfSection.Name == "check dungeon type incount")
			{
				string type = pvfSection.Values[0].Text;
				if (_rules.Dungeons.Where((RaidRules.Dungeon d) => d.Type == type).Sum((RaidRules.Dungeon d) => _occupants.GetValueOrDefault(d.Id)?.Count ?? 0) != integers.Single())
				{
					return false;
				}
				continue;
			}
			if (pvfSection.Name == "if")
			{
				if (++i >= conditions.Length)
				{
					throw new PvfFormatException("Truncated Siroco predicate.");
				}
				PvfSection pvfSection2 = conditions[i];
				int num = Symbol(pvfSection2.Name);
				int[] integers2 = pvfSection2.Integers;
				if (integers2 != null && integers2.Length == 1)
				{
					int num2 = integers2[0];
					if (num != num2)
					{
						return false;
					}
					continue;
				}
				if (++i < conditions.Length)
				{
					integers2 = conditions[i].Integers;
					if (integers2 != null && integers2.Length == 1)
					{
						int num3 = integers2[0];
						if (!(conditions[i].Name switch
						{
							"<=" => num <= num3, 
							">=" => num >= num3, 
							"<" => num < num3, 
							">" => num > num3, 
							"=" => num == num3, 
							"!=" => num != num3, 
							_ => throw new PvfFormatException("Unknown Siroco comparison."), 
						}))
						{
							return false;
						}
						continue;
					}
				}
				throw new PvfFormatException("Missing Siroco comparison operand.");
			}
			throw new PvfFormatException("Unsupported Siroco predicate [" + pvfSection.Name + "].");
		}
		if (!flag && !(e.Name == "initial") && (object)_rules.FiendWar == null)
		{
			if (_rules.IsPrey && e.Name == "on change symbol")
			{
				return conditions.Any((PvfSection s) => s.Name == e.Symbol);
			}
			return false;
		}
		return true;
	}

	private void Execute(PvfSection[] actions)
	{
		for (int i = 0; i < actions.Length; i++)
		{
			PvfSection pvfSection = actions[i];
			int[] integers = pvfSection.Integers;
			if (((object)_rules.FiendWar != null && ExecuteFiendWar(pvfSection)) || (_rules.IsPrey && ExecutePrey(actions, ref i)))
			{
				continue;
			}
			switch (pvfSection.Name)
			{
			case "set":
			{
				if (++i >= actions.Length)
				{
					throw new PvfFormatException("Truncated Siroco assignment.");
				}
				PvfSection pvfSection2 = actions[i];
				int[] integers2 = pvfSection2.Integers;
				if (integers2 != null && integers2.Length == 1)
				{
					int value = integers2[0];
					SetSymbol(pvfSection2.Name, value, authored: true);
					break;
				}
				if (++i >= actions.Length)
				{
					throw new PvfFormatException("Truncated Siroco arithmetic.");
				}
				string name = actions[i].Name;
				integers2 = actions[i].Integers;
				int num2;
				if (integers2 != null && integers2.Length == 1)
				{
					int num = integers2[0];
					num2 = num;
				}
				else
				{
					if (actions[i].Values.Count != 0 || i + 1 >= actions.Length || actions[i + 1].Values.Count != 0)
					{
						throw new PvfFormatException("Invalid Siroco arithmetic operand.");
					}
					num2 = Symbol(actions[++i].Name);
				}
				string name2 = pvfSection2.Name;
				checked
				{
					int value2;
					switch (name)
					{
					case "+":
						value2 = Symbol(pvfSection2.Name) + num2;
						break;
					case "-":
					case "sub":
						value2 = Symbol(pvfSection2.Name) - num2;
						break;
					default:
						throw new PvfFormatException("Unknown Siroco arithmetic.");
					}
					SetSymbol(name2, value2, authored: true);
					break;
				}
			}
			case "sub":
			{
				if (i + 2 >= actions.Length || actions[i + 1].Values.Count != 0 || actions[i + 2].Values.Count != 0)
				{
					throw new PvfFormatException("Invalid Siroco symbol subtraction.");
				}
				string name3 = actions[++i].Name;
				string name4 = actions[++i].Name;
				SetSymbol(name3, checked(Symbol(name3) - Symbol(name4)), authored: true);
				break;
			}
			case "set dungeon state":
				SetState(integers.Single(), pvfSection.Values.Last().Text);
				break;
			case "reserve dungeon state":
				checked
				{
					_timers[(-1, integers[0])] = new Timer(_now + unchecked((long)integers[1]) * 1000L, pvfSection.Values[1].Text);
				}
				Revision++;
				break;
			case "set timer":
				if (integers != null && integers.Length == 3)
				{
					int item = integers[0];
					int item2 = integers[1];
					int num3 = integers[2];
					if (num3 > 0)
					{
						checked
						{
							_timers[(item, item2)] = new Timer(_now + unchecked((long)num3) * 1000L);
						}
						Revision++;
						break;
					}
				}
				throw new PvfFormatException("Invalid Siroco timer.");
			case "reset timer":
				if (_timers.Remove((integers[0], integers[1])))
				{
					Revision++;
				}
				break;
			case "kick out dungeon":
			case "kick out dungeon no penalty":
				Evict(integers.Single());
				_effects.Add(new Effect(pvfSection.Name, integers.Single()));
				break;
			case "kick out character":
				Evict(null);
				_effects.Add(new Effect(pvfSection.Name, integers.FirstOrDefault()));
				break;
			case "set boss type":
				ConfigureBossForms(rotate: false);
				break;
			case "change boss type":
				ConfigureBossForms(rotate: true);
				break;
			case "clear phase":
				Cleared = true;
				Revision++;
				_effects.Add(new Effect("clear phase", _rules.Index));
				break;
			default:
				if (!_rules.IsOzma || !ExecuteOzma(actions, ref i))
				{
					throw new PvfFormatException("Unsupported raid action [" + pvfSection.Name + "].");
				}
				break;
			}
		}
	}

	private void SetSymbol(string name, int value, bool authored = false)
	{
		if (SirocoSinglePlayer && value == 0 && sirocoSoloClears.Any((int d) => BossDefeatSymbol(d) == name))
		{
			return;
		}
		bool flag = _symbols.TryGetValue(name, out var value2) && value2 == value;
		if (authored && (IsSiroco || _rules.IsOzma))
		{
			authoredSets[name] = authoredSets.GetValueOrDefault(name) + 1;
			Revision++;
			if (flag && IsSiroco)
			{
				_events.Enqueue(new Event("on change symbol", 0, 0, name));
				if (name == "kick out character" && value != 0)
				{
					Evict(null);
					_effects.Add(new Effect("kick out character", 0, value));
				}
				return;
			}
		}
		if (!flag)
		{
			_symbols[name] = value;
			Revision++;
			_events.Enqueue(new Event("on change symbol", 0, 0, name));
			FiendWarSymbolChanged(name, value);
			PreySymbolChanged(name, value);
			if (_rules.IsOzma && value2 == 0 && value > 0 && IsOzmaSpecialPattern(name))
			{
				_ozmaSpecialGenerations[name] = Revision;
			}
			if (_rules.IsOzma && _rules.Single && name == "ozma pattern emblem start" && value > 0)
			{
				SetSymbol("pattern success count", 1);
			}
			if (name == "kick out character" && value != 0)
			{
				Evict(null);
				_effects.Add(new Effect("kick out character", 0, value));
			}
		}
	}

	private void Evict(int? dungeon)
	{
		KeyValuePair<int, HashSet<byte>>[] array = _occupants.Where((KeyValuePair<int, HashSet<byte>> p) => !dungeon.HasValue || p.Key == dungeon).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<int, HashSet<byte>> keyValuePair = array[num];
			if ((object)_rules.FiendWar != null && keyValuePair.Value.Count > 0)
			{
				FiendWarLeave(keyValuePair.Key);
			}
			_occupants.Remove(keyValuePair.Key);
			foreach (byte item in keyValuePair.Value)
			{
				_ = item;
				_events.Enqueue(new Event(ExitEvent(keyValuePair.Key, forced: true), keyValuePair.Key));
			}
		}
	}

	private void ConfigureBossForms(bool rotate)
	{
		int[] bossForms = _rules.BossForms;
		if (bossForms.Length == 0)
		{
			throw new PvfFormatException("No authored Siroco boss forms.");
		}
		if (!rotate)
		{
			int[] array = bossForms.OrderBy((int _) => NextRandom()).ToArray();
			for (int num = 1; num <= 3; num++)
			{
				SetSymbol($"truecoffin{num} type", array[(num - 1) % array.Length]);
				SetSymbol($"truecoffin{num} damage", 0);
			}
			string aligned = _rules.ResonanceTypeSymbol;
			int[] array2 = ((aligned != null) ? bossForms.Where((int f) => f != Symbol(aligned)).ToArray() : bossForms);
			SetSymbol("origin type", array2[NextRandom(array2.Length)]);
		}
		else
		{
			int[] array3 = (from i in Enumerable.Range(1, 3)
				select Symbol($"truecoffin{i} type")).ToArray();
			for (int num2 = 1; num2 <= 3; num2++)
			{
				SetSymbol($"truecoffin{num2} type", array3[(num2 + 1) % 3]);
			}
		}
		if (!_rules.Single)
		{
			UpdateMatching();
		}
	}

	private void UpdateMatching()
	{
		string resonanceTypeSymbol = _rules.ResonanceTypeSymbol;
		SetSymbol("matching siroco type", (resonanceTypeSymbol != null && Symbol(resonanceTypeSymbol) == Symbol("origin type")) ? 1 : 0);
	}

	private void SetState(int dungeon, string state)
	{
		if (SirocoSinglePlayer && state != "hide" && sirocoSoloClears.Contains(dungeon))
		{
			state = "clear";
		}
		bool flag = !_states.TryGetValue(dungeon, out string value);
		if (!flag)
		{
			bool flag2;
			switch (state)
			{
			case "open":
			case "hide":
			case "close":
			case "clear":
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
			throw new PvfFormatException("Siroco state refers to an invalid dungeon or state.");
		}
		if (!(value == state))
		{
			_states[dungeon] = state;
			Revision++;
			if (_rules.IsOzma)
			{
				ozmaStateChanges.Add(new OzmaStateChange(Revision, dungeon, value, state));
			}
			_events.Enqueue(new Event("on change dungeon state", dungeon));
		}
	}

	public bool FiendWarBossCompletionReady(int dungeon)
	{
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		if ((object)fiendWar == null || fiendWar.Guide)
		{
			return true;
		}
		string text = fiendWar.Areas.SingleOrDefault((FiendWarRules.Area a) => a.Dungeon == dungeon)?.Roles.SingleOrDefault((string r) => (r == "top boss area" || r == "bot boss area") ? true : false);
		if (text != null)
		{
			string text2 = text;
			if (Symbol(text2.Substring(0, text2.Length - 5) + " state") == 9)
			{
				if (!FiendWarSinglePlayer)
				{
					if (Symbol("top boss hp") == 0)
					{
						return Symbol("bot boss hp") == 0;
					}
					return false;
				}
				text2 = text;
				return Symbol(text2.Substring(0, text2.Length - 5) + " hp") == 0;
			}
			return false;
		}
		return true;
	}

	public static int FiendWarTimerKind(string name)
	{
		int num = Array.IndexOf(FiendTimerNames, name);
		if (num < 0)
		{
			throw new PvfFormatException("Unsupported Fiend War timer " + name + ".");
		}
		return 1000 + num;
	}

	private void InitializeFiendWar(int route)
	{
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		FiendWarRules.Area[] areas = fiendWar.Areas;
		foreach (FiendWarRules.Area area in areas)
		{
			_fiendAreas.Add(area.Id, new FiendWarArea(area.Id, 0, 0, Fighting: false));
		}
		if (!fiendWar.Guide)
		{
			(string, int)[] array = new (string, int)[2]
			{
				("outpost area", 7),
				("command center area", 10)
			};
			for (int i = 0; i < array.Length; i++)
			{
				(string, int) tuple = array[i];
				string role = tuple.Item1;
				int item = tuple.Item2;
				FiendWarRules.Area[] array2 = (from a in fiendWar.Areas
					where a.Roles.Any((string r) => r.EndsWith(role, StringComparison.Ordinal))
					orderby a.Id
					select a).ToArray();
				int[] array3 = (from _ in Enumerable.Range(item, array2.Length)
					orderby NextRandom()
					select _).ToArray();
				for (int num = 0; num < array2.Length; num++)
				{
					_fiendAreas[array2[num].Id] = _fiendAreas[array2[num].Id] with
					{
						ObjectiveEnemy = array3[num]
					};
				}
			}
			areas = fiendWar.Areas;
			foreach (FiendWarRules.Area area2 in areas)
			{
				int num2;
				if (area2.Roles.Contains("radar area"))
				{
					num2 = 5;
				}
				else
				{
					num2 = (area2.Roles.Contains("battery area") ? 6 : (area2.Roles.Any((string r) => (r == "top boss area" || r == "bot boss area") ? true : false) ? 13 : 0));
				}
				if (num2 != 0)
				{
					_fiendAreas[area2.Id] = _fiendAreas[area2.Id] with
					{
						ObjectiveEnemy = num2
					};
				}
			}
		}
		if (fiendWar.Guide)
		{
			_events.Enqueue(new Event("on change symbol", 0, 0, "single raid type"));
		}
	}

	public string FiendWarAreaState(int area)
	{
		FiendWarArea fiendWarArea = _fiendAreas[area];
		if ((object)fiendWarArea != null)
		{
			if (fiendWarArea.Monster > 0)
			{
				if (fiendWarArea.Enemy > 0)
				{
					return "enemy_monster";
				}
				return "monster";
			}
			if (fiendWarArea.Enemy > 0)
			{
				return "enemy";
			}
		}
		return "empty";
	}

	public int FiendWarObjective(int id)
	{
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		if ((object)fiendWar == null || fiendWar.Guide || !fiendWar.Areas.Single((FiendWarRules.Area a) => a.Id == id).Roles.Any((string role) =>
		{
			string text;
			if ((!(role == "radar area") && !(role == "battery area")) || 1 == 0)
			{
				RaidPhase raidPhase = this;
				text = role;
				return raidPhase.Symbol(text.Substring(0, text.Length - 5) + " state") == 1;
			}
			RaidPhase raidPhase2 = this;
			text = role;
			return raidPhase2.Symbol(text.Substring(0, text.Length - 5) + " state") == 0;
		}))
		{
			return 0;
		}
		return _fiendAreas[id].ObjectiveEnemy;
	}

	public int FiendWarMaze(int dungeon, int route)
	{
		FiendWarRules.Variant variant = _rules.FiendWar ?? throw new InvalidOperationException("Not a Fiend War phase.");
		if (variant.Guide)
		{
			return route;
		}
		FiendWarRules.Area area = variant.Areas.Single((FiendWarRules.Area a) => a.Dungeon == dungeon);
		FiendWarArea fiendWarArea = _fiendAreas[area.Id];
		int num = FiendWarObjective(area.Id);
		if (num == 0)
		{
			num = fiendWarArea.Enemy;
		}
		switch (num)
		{
		case 1:
		case 2:
		case 3:
		case 4:
			return num - 1;
		case 5:
		case 6:
		case 13:
			return 0;
		case 7:
		case 8:
		case 9:
			return num - 7;
		case 10:
		case 11:
		case 12:
			return num - 10;
		case 0:
		{
			int monster = fiendWarArea.Monster;
			if ((uint)(monster - 1) <= 1u)
			{
				return fiendWarArea.Monster + 3;
			}
			break;
		}
		}
		throw new InvalidOperationException("Fiend War area has no owned encounter maze.");
	}

	public bool FiendWarHasEncounter(int id)
	{
		FiendWarRules.Area area = _rules.FiendWar?.Areas.SingleOrDefault((FiendWarRules.Area a) => a.Id == id);
		if ((object)area == null || area.Dungeon <= 0)
		{
			return false;
		}
		if (area.Roles.Any((string r) => (r == "top boss area" || r == "bot boss area") ? true : false))
		{
			string text = area.Roles.Single((string r) => r.EndsWith("boss area", StringComparison.Ordinal));
			return Symbol(text.Substring(0, text.Length - 5) + " state") == 1;
		}
		FiendWarArea fiendWarArea = _fiendAreas[id];
		if ((object)fiendWarArea == null || (fiendWarArea.Monster <= 0 && fiendWarArea.Enemy <= 0) || 1 == 0)
		{
			return area.Roles.Any((string role) =>
			{
				string text2;
				if ((!(role == "radar area") && !(role == "battery area")) || 1 == 0)
				{
					if (role.EndsWith("outpost area", StringComparison.Ordinal) || role.EndsWith("command center area", StringComparison.Ordinal))
					{
						RaidPhase raidPhase = this;
						text2 = role;
						return raidPhase.Symbol(text2.Substring(0, text2.Length - 5) + " state") == 1;
					}
					return false;
				}
				RaidPhase raidPhase2 = this;
				text2 = role;
				return raidPhase2.Symbol(text2.Substring(0, text2.Length - 5) + " state") == 0;
			});
		}
		return true;
	}

	private void FiendWarLeave(int dungeon)
	{
		ResetFiendWarBoss(dungeon);
		FiendWarRules.Area area = _rules.FiendWar.Areas.Single((FiendWarRules.Area a) => a.Dungeon == dungeon);
		ChangeFiendArea(_fiendAreas[area.Id] with
		{
			Fighting = false
		});
		_events.Enqueue(new Event("on giveup area", area.Id));
	}

	private void ChangeFiendArea(FiendWarArea next)
	{
		if (!_fiendAreas.TryGetValue(next.Id, out FiendWarArea value))
		{
			throw new PvfFormatException("Unknown Fiend War area.");
		}
		if (next == value)
		{
			return;
		}
		string text = FiendWarAreaState(next.Id);
		_fiendAreas[next.Id] = next;
		Revision++;
		if (next.Monster > 0 || next.Enemy > 0)
		{
			int dungeon = _rules.FiendWar.Areas.Single((FiendWarRules.Area a) => a.Id == next.Id).Dungeon;
			if (dungeon > 0 && _states.GetValueOrDefault(dungeon) == "clear")
			{
				SetState(dungeon, "open");
			}
		}
		if (text != FiendWarAreaState(next.Id))
		{
			_events.Enqueue(new Event("on change area state", next.Id));
		}
		SetSymbol("alive monster count", Enumerable.Count(_fiendAreas.Values, (FiendWarArea a) => a.Monster > 0));
	}

	private int WeightedFiendEnemy()
	{
		int[][] enemyWeights = _rules.FiendWar.EnemyWeights;
		int num = enemyWeights.Sum((int[] r) => r[1]);
		if (num <= 0 || enemyWeights.Any((int[] r) => r[0] <= 0 || r[1] < 0))
		{
			throw new PvfFormatException("Invalid Fiend War enemy weights.");
		}
		int num2 = NextRandom(num);
		int[][] array = enemyWeights;
		foreach (int[] array2 in array)
		{
			if (num2 < array2[1])
			{
				return array2[0];
			}
			num2 -= array2[1];
		}
		throw new InvalidOperationException("Fiend War enemy roll exhausted.");
	}

	private void FiendWarEnter(int dungeon)
	{
		FiendWarRules.Area area = _rules.FiendWar.Areas.Single((FiendWarRules.Area a) => a.Dungeon == dungeon);
		ChangeFiendArea(_fiendAreas[area.Id] with
		{
			Fighting = true
		});
		int[] array = new int[2]
		{
			FiendWarTimerKind("move_enemy"),
			FiendWarTimerKind("warning_enemy")
		};
		foreach (int item in array)
		{
			if (_timers.Remove((item, area.Id)))
			{
				Revision++;
			}
		}
	}

	private void FiendWarClearArea(int dungeon)
	{
		FiendWarRules.Area area = _rules.FiendWar.Areas.Single((FiendWarRules.Area a) => a.Dungeon == dungeon);
		ChangeFiendArea(_fiendAreas[area.Id] with
		{
			Enemy = 0,
			Monster = 0,
			Fighting = false
		});
		(int, int)[] array = _timers.Keys.Where(((int Kind, int Key) t) => t.Kind >= 1000 && t.Key == area.Id).ToArray();
		foreach ((int, int) key in array)
		{
			_timers.Remove(key);
		}
		string[] roles = area.Roles;
		foreach (string text in roles)
		{
			if ((text == "radar area" || text == "battery area") ? true : false)
			{
				string text2 = text;
				SetSymbol(text2.Substring(0, text2.Length - 5) + " state", 1);
			}
			else if (text.EndsWith("outpost area", StringComparison.Ordinal) || text.EndsWith("command center area", StringComparison.Ordinal))
			{
				string text2 = text;
				SetSymbol(text2.Substring(0, text2.Length - 5) + " state", 0);
			}
		}
	}

	private void FiendWarSymbolChanged(string symbol, int value)
	{
		if ((object)_rules.FiendWar == null)
		{
			return;
		}
		foreach (FiendWarRules.Area item in _rules.FiendWar.Areas.Where((FiendWarRules.Area a) => a.Dungeon > 0 && a.Roles.Any((string r) => r.Substring(0, r.Length - 5) + " state" == symbol)))
		{
			string text = symbol;
			bool flag = ((text == "radar state" || text == "battery state") ? true : false);
			if ((flag ? (value == 0) : (value == 1)) && _states[item.Dungeon] == "clear")
			{
				SetState(item.Dungeon, "open");
			}
		}
	}

	public bool FiendWarCanMove(int from, int to)
	{
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		if ((object)fiendWar != null && !Cleared && !FiendWarFailed)
		{
			FiendWarRules.Area? area = fiendWar.Areas.FirstOrDefault((FiendWarRules.Area a) => a.Id == from);
			if ((object)area != null && area.Neighbours.Contains(to) && fiendWar.Areas.Any((FiendWarRules.Area a) => a.Id == to) && !FiendWarHasEncounter(from))
			{
				FiendWarArea? valueOrDefault = _fiendAreas.GetValueOrDefault(from);
				if ((object)valueOrDefault == null || !valueOrDefault.Fighting)
				{
					if (fiendWar.Areas.Single((FiendWarRules.Area a) => a.Id == to).Roles.Any((string r) => (r == "top boss area" || r == "bot boss area") ? true : false))
					{
						if (Symbol("top command center state") == 0 && Symbol("mid command center state") == 0)
						{
							return Symbol("bot command center state") == 0;
						}
						return false;
					}
					return true;
				}
			}
		}
		return false;
	}

	private bool ExecuteFiendWar(PvfSection action)
	{
		int[] integers = action.Integers;
		switch (action.Name)
		{
		case "set timer":
			if (integers != null && integers.Length == 2)
			{
				int item = integers[0];
				int num = integers[1];
				if (num > 0)
				{
					string text = action.Values[0].Text;
					if (text != null)
					{
						int effectiveNum = (text is "move_enemy" or "warning_enemy" or "create_monster" or "top_create_enemy" or "mid_create_enemy" or "bot_create_enemy")
							? SquadFriendly.EffectiveWipeTimerSeconds(num)
							: num;
						checked
						{
							_timers[(FiendWarTimerKind(text), item)] = new Timer(_now + unchecked((long)effectiveNum) * 1000L);
						}
						Revision++;
						return true;
					}
				}
			}
			throw new PvfFormatException("Invalid Fiend War timer.");
		case "reset timer":
			if (_timers.Remove((FiendWarTimerKind(action.Values[0].Text), integers.Single())))
			{
				Revision++;
			}
			return true;
		case "create enemy":
		{
			FiendWarArea fiendWarArea = _fiendAreas[integers.Single()];
			if (fiendWarArea.Enemy == 0)
			{
				ChangeFiendArea(fiendWarArea with
				{
					Enemy = WeightedFiendEnemy()
				});
			}
			return true;
		}
		case "single create enemy":
			ChangeFiendArea(_fiendAreas[integers[0]] with
			{
				Enemy = integers[1]
			});
			return true;
		case "single create monster":
			ChangeFiendArea(_fiendAreas[integers[0]] with
			{
				Monster = integers[1]
			});
			return true;
		case "delete monster":
			ChangeFiendArea(_fiendAreas[integers.Single()] with
			{
				Monster = 0
			});
			return true;
		case "move enemy":
			MoveFiendWarEnemy(integers[0], integers[1]);
			return true;
		case "delete all enemy":
		{
			_fiendPendingMoves.Clear();
			FiendWarArea[] array = _fiendAreas.Values.ToArray();
			foreach (FiendWarArea fiendWarArea2 in array)
			{
				ChangeFiendArea(fiendWarArea2 with
				{
					Enemy = 0
				});
			}
			(int, int)[] array2 = _timers.Keys.Where(((int Kind, int Key) t) => t.Kind >= 1000).ToArray();
			foreach ((int, int) key in array2)
			{
				_timers.Remove(key);
			}
			FiendWarMerchant = null;
			return true;
		}
		case "fail fiendwar":
			if (SquadFriendly.BlocksWipeFailure)
			{
				return true;
			}
			if (!FiendWarFailed)
			{
				FiendWarFailed = true;
				Revision++;
				_effects.Add(new Effect(action.Name, 0));
			}
			_fiendPendingMoves.Clear();
			FiendWarMerchant = null;
			_timers.Remove((1011, 0));
			return true;
		case "warning enemy":
			if (integers.Single() == _rules.FiendWar.WaitingArea && !FiendWarBaseThreatened)
			{
				FiendWarBaseThreatened = true;
				Revision++;
			}
			_effects.Add(new Effect(action.Name, integers.Single())
			{
				AtMilliseconds = _now
			});
			return true;
		case "create merchant":
			RotateFiendWarMerchant();
			return true;
		case "create monsters":
			foreach (FiendWarRules.Area item2 in (from _ in _rules.FiendWar.Areas.Where((FiendWarRules.Area a) =>
				{
					if (a.Dungeon > 0 && a.Roles.Length == 0)
					{
						FiendWarArea fiendWarArea3 = _fiendAreas[a.Id];
						if ((object)fiendWarArea3 != null && fiendWarArea3.Monster == 0)
						{
							return !fiendWarArea3.Fighting;
						}
						return false;
					}
					return false;
				})
				orderby NextRandom()
				select _).ToArray().Take(Math.Max(0, 3 - Symbol("alive monster count"))))
			{
				ChangeFiendArea(_fiendAreas[item2.Id] with
				{
					Monster = NextRandom(1, 3)
				});
			}
			return true;
		case "boss pattern init":
			StartFiendWarPlanets();
			return true;
		default:
			return false;
		}
	}

	private void RestoreFiendWar(FiendWarArea[] areas, bool failed)
	{
		if ((object)_rules.FiendWar == null)
		{
			if ((areas.Length != 0) | failed)
			{
				throw new InvalidDataException("Unexpected Fiend War checkpoint.");
			}
			return;
		}
		if (!areas.Select((FiendWarArea a) => a.Id).ToHashSet().SetEquals(_rules.FiendWar.Areas.Select((FiendWarRules.Area a) => a.Id)) || areas.Select((FiendWarArea a) => a.Id).Distinct().Count() != areas.Length || areas.Any((FiendWarArea a) =>
		{
			int monster = a.Monster;
			bool flag = ((monster < 0 || monster > 2) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int enemy = a.Enemy;
				bool flag3 = ((enemy < 0 || enemy > 13) ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2;
			if (!flag4)
			{
				int enemy = a.ObjectiveEnemy;
				bool flag3 = ((enemy < 0 || enemy > 13) ? true : false);
				flag4 = flag3;
			}
			return flag4 || (_rules.FiendWar.Guide && a.ObjectiveEnemy != 0);
		}))
		{
			throw new InvalidDataException("Invalid Fiend War area checkpoint.");
		}
		_fiendAreas.Clear();
		foreach (FiendWarArea fiendWarArea in areas)
		{
			_fiendAreas.Add(fiendWarArea.Id, fiendWarArea);
		}
		FiendWarFailed = failed;
	}

	private string? FiendBossSide(int dungeon)
	{
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		if ((object)fiendWar == null || fiendWar.Guide)
		{
			return null;
		}
		FiendWarRules.Area? area = fiendWar.Areas.SingleOrDefault((FiendWarRules.Area a) => a.Dungeon == dungeon);
		if ((object)area == null)
		{
			return null;
		}
		string? text = area.Roles.SingleOrDefault((string r) => (r == "top boss area" || r == "bot boss area") ? true : false);
		if (text == null)
		{
			return null;
		}
		string text2 = text;
		return text2.Substring(0, text2.Length - 5);
	}

	public bool FiendWarBossInDamagePhase(int dungeon)
	{
		string text = FiendBossSide(dungeon);
		if (text != null)
		{
			return Symbol(text + " state") == 9;
		}
		return false;
	}

	private void StartFiendWarPlanets()
	{
		string singleFiendSide = SingleFiendSide;
		FiendWarRules.Variant fiendWar = _rules.FiendWar;
		if ((object)fiendWar == null || fiendWar.Guide || Symbol("boss pattern state") != 0)
		{
			return;
		}
		bool num;
		if (!FiendWarSinglePlayer)
		{
			if (Symbol("top boss state") != 4)
			{
				return;
			}
			num = Symbol("bot boss state") != 4;
		}
		else
		{
			if (singleFiendSide == null)
			{
				return;
			}
			num = Symbol(singleFiendSide + " state") != 4;
		}
		if (!num)
		{
			FiendWarGroggyStarted = null;
			_fiendRecoveryReports.Clear();
			_fiendPlanetReports.Clear();
			SetSymbol("kick out character", 0);
			SetSymbol("boss pattern state", 1111);
			if (singleFiendSide != null)
			{
				AssignFiendPlanet(singleFiendSide);
				return;
			}
			AssignFiendPlanet("top boss");
			AssignFiendPlanet("bot boss");
		}
	}

	private void AssignFiendPlanet(string side)
	{
		string other = ((side == "top boss") ? "bot boss" : "top boss");
		int remaining = Symbol("boss pattern state");
		int[] array = (from s in Enumerable.Range(5, 4)
			where remaining / FiendPlanetDigits[s - 5] % 10 == 1 && (FiendWarSinglePlayer || Symbol(other + " state") != s)
			select s).ToArray();
		SetSymbol(side + " state", (array.Length == 0) ? 4 : array[NextRandom(array.Length)]);
	}

	public bool ReportFiendWarBoss(int dungeon, byte party, byte kind, byte value, int groggyMilliseconds)
	{
		string text;
		if (!Cleared && !FiendWarFailed && groggyMilliseconds > 0 && value <= 100)
		{
			text = FiendBossSide(dungeon);
			if (text != null)
			{
				HashSet<byte>? valueOrDefault = _occupants.GetValueOrDefault(dungeon);
				if (valueOrDefault != null && valueOrDefault.Contains(party))
				{
					int num = Symbol(text + " state");
					if (kind == 1)
					{
						bool flag = value != num;
						if (!flag)
						{
							bool flag2 = ((num < 5 || num > 8) ? true : false);
							flag = flag2;
						}
						if (flag)
						{
							return false;
						}
						int num2 = FiendPlanetDigits[num - 5];
						int num3 = Symbol("boss pattern state");
						if (num3 / num2 % 10 != 1)
						{
							return false;
						}
						_fiendPlanetReports[text] = _now;
						SetSymbol("boss pattern state", num3 - num2);
						SetSymbol(text + " state", 4);
						if (num3 == num2)
						{
							FiendWarGroggyStarted = _now;
							_fiendRecoveryReports.Clear();
							if (FiendWarSinglePlayer)
							{
								SetSymbol(text + " state", 9);
							}
							else
							{
								SetSymbol("top boss state", 9);
								SetSymbol("bot boss state", 9);
							}
						}
						else
						{
							AssignFiendPlanet(text);
						}
						goto IL_0280;
					}
					if ((kind == 0 || kind == 2) ? true : false)
					{
						if (num == 9)
						{
							long? fiendWarGroggyStarted = FiendWarGroggyStarted;
							if (fiendWarGroggyStarted.HasValue)
							{
								long valueOrDefault2 = fiendWarGroggyStarted.GetValueOrDefault();
								if (value <= Symbol(text + " hp"))
								{
									if (kind == 2 && (_now < valueOrDefault2 + groggyMilliseconds || !_fiendRecoveryReports.Add(text)))
									{
										return false;
									}
									if (kind == 0 && _fiendRecoveryReports.Contains(text))
									{
										return false;
									}
									SetSymbol(text + " hp", value);
									if (kind == 2)
									{
										SetSymbol(text + " view hp", value);
									}
									if (_fiendRecoveryReports.Count == (FiendWarSinglePlayer ? 1 : 2))
									{
										bool num4;
										if (!FiendWarSinglePlayer)
										{
											if (Symbol("top boss hp") != 0)
											{
												goto IL_023f;
											}
											num4 = Symbol("bot boss hp") != 0;
										}
										else
										{
											num4 = value != 0;
										}
										if (num4)
										{
											goto IL_023f;
										}
									}
									goto IL_0280;
								}
							}
						}
						return false;
					}
					return false;
				}
			}
		}
		return false;
		IL_023f:
		if (FiendWarSinglePlayer)
		{
			SetSymbol(text + " state", 4);
		}
		else
		{
			SetSymbol("top boss state", 4);
			SetSymbol("bot boss state", 4);
		}
		StartFiendWarPlanets();
		goto IL_0280;
		IL_0280:
		Drain();
		return true;
	}

	private void ResetFiendWarBoss(int dungeon)
	{
		if (FiendBossSide(dungeon) != null)
		{
			FiendWarGroggyStarted = null;
			_fiendRecoveryReports.Clear();
			_fiendPlanetReports.Clear();
			SetSymbol("boss pattern state", 0);
			SetSymbol("top boss state", 3);
			SetSymbol("bot boss state", 3);
		}
	}

	private void RotateFiendWarMerchant()
	{
		FiendWarRules.Variant rules = _rules.FiendWar;
		if ((object)rules == null || rules.Guide || Cleared || FiendWarFailed)
		{
			return;
		}
		int[][] merchantWeights = rules.MerchantWeights;
		if (merchantWeights.Length == 0 || merchantWeights.Any((int[] r) =>
		{
			bool flag = r.Length != 3;
			if (!flag)
			{
				int num5 = r[0];
				bool flag2 = ((num5 < 0 || num5 > 1) ? true : false);
				flag = flag2;
			}
			return flag || r[1] <= 0 || r[2] < 0;
		}) || rules.MerchantPositions.Length == 0 || rules.MerchantPositions.Any((int[] p) => p.Length != 3 || !rules.Areas.Any((FiendWarRules.Area a) => a.Id == p[0]) || p[1] < 0 || p[2] < 0))
		{
			throw new PvfFormatException("Invalid Fiend War merchant configuration.");
		}
		int num = merchantWeights.Sum((int[] r) => r[2]);
		if (num <= 0)
		{
			throw new PvfFormatException("Empty Fiend War merchant weights.");
		}
		int num2 = NextRandom(num);
		int[] array = merchantWeights[^1];
		int[][] array2 = merchantWeights;
		foreach (int[] array3 in array2)
		{
			if (num2 < array3[2])
			{
				array = array3;
				break;
			}
			num2 -= array3[2];
		}
		int[] array4 = (from id in rules.MerchantPositions.Select((int[] p) => p[0]).Distinct()
			where !_fiendAreas[id].Fighting
			select id).ToArray();
		int area = ((array[0] == 1 && array4.Length != 0) ? array4[NextRandom(array4.Length)] : 0);
		checked
		{
			long num4 = _now + unchecked((long)array[1]) * 1000L;
			FiendWarMerchant = new MerchantVisit(area, num4);
			_timers[(1011, 0)] = new Timer(num4);
		}
		Revision++;
	}

	public bool FiendWarMerchantAvailable(int area, DateTimeOffset now)
	{
		if (!Cleared && !FiendWarFailed)
		{
			MerchantVisit fiendWarMerchant = FiendWarMerchant;
			if ((object)fiendWarMerchant != null && fiendWarMerchant.Area > 0 && fiendWarMerchant.Area == area)
			{
				return fiendWarMerchant.UntilMilliseconds > now.ToUnixTimeMilliseconds();
			}
		}
		return false;
	}

	private void RestoreFiendWarMerchant(MerchantVisit? visit)
	{
		if ((object)visit != null)
		{
			FiendWarRules.Variant fiendWar = _rules.FiendWar;
			if ((object)fiendWar == null || fiendWar.Guide || visit.UntilMilliseconds <= _now || (visit.Area != 0 && !fiendWar.MerchantPositions.Any((int[] p) => p[0] == visit.Area)) || !_timers.TryGetValue((1011, 0), out Timer value) || value.Due != visit.UntilMilliseconds)
			{
				throw new InvalidDataException("Invalid Fiend War merchant checkpoint.");
			}
		}
		FiendWarMerchant = visit;
	}

	private void MoveFiendWarEnemy(int from, int to)
	{
		FiendWarArea fiendWarArea = _fiendAreas[from];
		FiendWarArea fiendWarArea2 = _fiendAreas[to];
		if (fiendWarArea.Enemy == 0)
		{
			_fiendPendingMoves.Remove(from);
			return;
		}
		if (fiendWarArea.Fighting || fiendWarArea2.Enemy > 0)
		{
			_fiendPendingMoves[from] = to;
			Revision++;
			return;
		}
		_fiendPendingMoves.Remove(from);
		ChangeFiendArea(fiendWarArea with
		{
			Enemy = 0
		});
		ChangeFiendArea(fiendWarArea2 with
		{
			Enemy = fiendWarArea.Enemy
		});
		if (fiendWarArea2.Fighting)
		{
			_effects.Add(new Effect("kick out dungeon", _rules.FiendWar.Areas.Single((FiendWarRules.Area a) => a.Id == to).Dungeon));
		}
	}

	private bool ResumeFiendWarMoves()
	{
		if ((object)_rules.FiendWar == null || Cleared || FiendWarFailed)
		{
			return false;
		}
		bool result = false;
		KeyValuePair<int, int>[] array = _fiendPendingMoves.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			KeyValuePair<int, int> keyValuePair = array[i];
			if (_fiendAreas[keyValuePair.Key].Enemy == 0)
			{
				_fiendPendingMoves.Remove(keyValuePair.Key);
				Revision++;
				result = true;
			}
			else if (!_fiendAreas[keyValuePair.Key].Fighting && _fiendAreas[keyValuePair.Value].Enemy == 0)
			{
				MoveFiendWarEnemy(keyValuePair.Key, keyValuePair.Value);
				result = true;
			}
		}
		return result;
	}

	private void RestoreFiendWarMoves(IReadOnlyDictionary<int, int> moves)
	{
		if (moves.Any((KeyValuePair<int, int> p) => (object)_rules.FiendWar == null || !_fiendAreas.ContainsKey(p.Key) || !_fiendAreas.ContainsKey(p.Value) || _fiendAreas[p.Key].Enemy == 0 || !_rules.Rules.SelectMany((RaidRules.Rule r) => r.Behavior).Any((PvfSection a) => a.Name == "move enemy" && a.Integers.SequenceEqual(new int[2] { p.Key, p.Value }))))
		{
			throw new InvalidDataException("Invalid Fiend War pending movement.");
		}
		foreach (KeyValuePair<int, int> move in moves)
		{
			_fiendPendingMoves.Add(move.Key, move.Value);
		}
	}

	private string ExitEvent(int dungeon, bool forced)
	{
		if (!forced || (!_rules.IsOzma && !_rules.IsPrey))
		{
			return "on giveup dungeon";
		}
		if (!_rules.IsOzma || Has("on kick out dungeon") || !Has("on giveup dungeon"))
		{
			return "on kick out dungeon";
		}
		return "on giveup dungeon";
		bool Has(string name)
		{
			return _rules.Rules.Any((RaidRules.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == name && s.Integers.SequenceEqual(new int[1] { dungeon })));
		}
	}

	internal static bool IsOzmaSpecialPattern(string name)
	{
		if (name == "ozma pattern counter start" || name == "ozma pattern bwhall start")
		{
			return true;
		}
		return false;
	}

	public long OzmaSpecialGeneration(string name)
	{
		return _ozmaSpecialGenerations.GetValueOrDefault(name);
	}

	private bool ExecuteOzma(PvfSection[] actions, ref int i)
	{
		PvfSection pvfSection = actions[i];
		switch (pvfSection.Name)
		{
		case "sub max":
		{
			if (i + 4 >= actions.Length || actions.Skip(i + 1).Take(4).Any((PvfSection s) => s.Values.Count != 0))
			{
				throw new PvfFormatException("Truncated Ozma shared-HP expression.");
			}
			string name = actions[++i].Name;
			string name2 = actions[++i].Name;
			string name3 = actions[++i].Name;
			string name4 = actions[++i].Name;
			string[] array = _rules.SharedBossDamage.Values.Distinct().ToArray();
			int num = Array.IndexOf(array, name3);
			int num2 = Array.IndexOf(array, name4);
			if (num < 0 || num2 < num)
			{
				throw new PvfFormatException("Invalid Ozma damage interval.");
			}
			SetSymbol(name2, Math.Max(0, checked(Symbol(name) - ((IEnumerable<string>)array[num..(num2 + 1)]).Sum((Func<string, int>)Symbol))));
			return true;
		}
		case "kick out dungeon clear":
		{
			int dungeon = pvfSection.Integers.Single();
			SetState(dungeon, "clear");
			_effects.Add(new Effect(pvfSection.Name, dungeon));
			return true;
		}
		case "init sanity":
		case "set sanity max":
		case "sanity gage recovery":
		case "sanity gage recovery always":
		case "sanity gage full recovery":
			_effects.Add(new Effect(pvfSection.Name, 0, pvfSection.Integers.FirstOrDefault())
			{
				AtMilliseconds = _now
			});
			return true;
		case "ozma pattern emble advent random party":
			StartOzmaEmblem();
			return true;
		case "ozma pattern counter start time":
			OzmaCounterStartedAt = _now;
			Revision++;
			return true;
		case "ozma last pattern start":
			RestartOzmaPattern();
			return true;
		default:
			return false;
		}
	}

	private void StartOzmaEmblem()
	{
		byte[] array = _occupants.Where((KeyValuePair<int, HashSet<byte>> p) => _rules.SharedBossDamage.ContainsKey(p.Key)).SelectMany((KeyValuePair<int, HashSet<byte>> p) => p.Value).Distinct()
			.Order()
			.ToArray();
		if (array.Length != 0)
		{
			SetSymbol("ozma pattern emblem start", array[NextRandom(array.Length)]);
			SetSymbol("pattern success count", array.Length - 1);
			if (array.Length == 1)
			{
				_events.Enqueue(new Event("on change symbol", 0, 0, "pattern success count"));
			}
		}
	}

	private void RestartOzmaPattern()
	{
		if (Symbol("ozma pattern cur timer") != 0 || _rules.OzmaPatternStarts.Values.Any((string name) => Symbol(name) > 0))
		{
			return;
		}
		if (_rules.OzmaPatternStarts.TryGetValue(Symbol("ozma pattern"), out string value))
		{
			if (value == "ozma pattern emblem start")
			{
				StartOzmaEmblem();
			}
			else
			{
				SetSymbol(value, 1);
			}
			return;
		}
		foreach (RaidRules.Rule item3 in _rules.Rules.Where((RaidRules.Rule r) => Enumerable.Range(1, r.Trigger.Length - 1).Any((int i) => r.Trigger[i - 1].Name == "on change symbol" && r.Trigger[i].Name == "ozma 2phase") && r.Trigger.Any((PvfSection s) => s.Name == "ozma 2phase" && s.Integers.SequenceEqual(new int[1] { 1 }))))
		{
			foreach (PvfSection item4 in item3.Behavior.Where((PvfSection s) => s.Name == "set timer"))
			{
				int[] integers = item4.Integers;
				if (integers != null && integers.Length == 3)
				{
					int item = integers[0];
					int item2 = integers[1];
					int num = integers[2];
					if (num > 0)
					{
						checked
						{
							_timers[(item, item2)] = new Timer(_now + unchecked((long)num) * 1000L);
						}
						Revision++;
					}
				}
			}
		}
	}

	private void RestoreOzmaBoard(OzmaStateChange[] changes)
	{
		long num = 0L;
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		foreach (OzmaStateChange ozmaStateChange in changes)
		{
			bool flag = !_rules.IsOzma || ozmaStateChange.Revision <= num || ozmaStateChange.Revision > Revision || !_states.ContainsKey(ozmaStateChange.Dungeon) || ozmaStateChange.Previous == ozmaStateChange.State;
			if (!flag)
			{
				bool flag2;
				switch (ozmaStateChange.Previous)
				{
				case "open":
				case "close":
				case "hide":
				case "clear":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2;
				switch (ozmaStateChange.State)
				{
				case "open":
				case "close":
				case "hide":
				case "clear":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag3 = !flag2;
			}
			if (flag3 || (dictionary.TryGetValue(ozmaStateChange.Dungeon, out var value) && value != ozmaStateChange.Previous))
			{
				throw new InvalidDataException("Invalid Ozma dungeon transition checkpoint");
			}
			num = ozmaStateChange.Revision;
			dictionary[ozmaStateChange.Dungeon] = ozmaStateChange.State;
		}
		if (dictionary.Any((KeyValuePair<int, string> p) => _states[p.Key] != p.Value))
		{
			throw new InvalidDataException("Ozma transitions do not match the dungeon board");
		}
		ozmaStateChanges.AddRange(changes);
	}

	public bool PreyMerchantAvailable(DateTimeOffset now)
	{
		if (_rules.IsPrey && Symbol("merchant") != 0 && _timers.TryGetValue(PreyMerchantTimer, out Timer value))
		{
			return value.Due > now.ToUnixTimeMilliseconds();
		}
		return false;
	}

	public int PreyAreaDungeon(int area)
	{
		if (!_rules.IsPrey || area < 301 || area > 320)
		{
			return 0;
		}
		return Symbol($"area_{area - 300}");
	}

	private int PreyDungeonType(int dungeon)
	{
		return _rules.Dungeons.FirstOrDefault((RaidRules.Dungeon d) => d.Id == dungeon)?.Type switch
		{
			"magic tower" => 1, 
			"garden" => 2, 
			"big garden" => 3, 
			"sanctuary" => 4, 
			"slenikon defence" => 5, 
			_ => 0, 
		};
	}

	private void PreySymbolChanged(string name, int dungeon)
	{
		if (_rules.IsPrey && name.StartsWith("area_", StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out var result) && result >= 1 && result <= 20)
		{
			SetSymbol($"area_{result}_dgn_type", PreyDungeonType(dungeon));
		}
	}

	internal void CarryPreyRaidTimers(RaidPhase? previous)
	{
		if (!_rules.IsPrey || previous == null)
		{
			return;
		}
		foreach (KeyValuePair<(int, int), Timer> item in previous._timers.Where((KeyValuePair<(int Kind, int Key), Timer> t) => t.Key.Kind >= 10000))
		{
			if (item.Value.Due <= _now)
			{
				Dispatch(new Event("check raid timer end", item.Key.Item1 - 10000, item.Key.Item2));
			}
			else
			{
				_timers[item.Key] = item.Value;
			}
			Revision++;
		}
		ReconcilePreyMerchant(active: true);
	}

	internal void ReconcilePreyMerchant(bool active, DateTimeOffset? now = null)
	{
		if (_rules.IsPrey && (!active || !_timers.TryGetValue(PreyMerchantTimer, out Timer value) || (now.HasValue && value.Due <= now.Value.ToUnixTimeMilliseconds())))
		{
			if (_timers.Remove(PreyMerchantTimer))
			{
				Revision++;
			}
			SetSymbol("merchant", 0);
			Drain();
		}
	}

	public bool PreyDungeonOnRoute(int dungeon)
	{
		if (_rules.IsPrey)
		{
			return _rules.Prey.SingleRoutes.GetValueOrDefault(dungeon, Symbol("single raid type")) == Symbol("single raid type");
		}
		return true;
	}

	public bool ReportPreyBoss(int dungeon, byte party, string name, int value)
	{
		if (_rules.IsPrey && !Cleared && !PreyFailed && !(_rules.Dungeons.FirstOrDefault((RaidRules.Dungeon d) => d.Id == dungeon)?.Type != "boss"))
		{
			HashSet<byte>? valueOrDefault = _occupants.GetValueOrDefault(dungeon);
			if (valueOrDefault != null && valueOrDefault.Contains(party))
			{
				if (name == "isys hp in dungeon" && value >= 0 && value <= Symbol(name))
				{
					return ApplyBattleSymbol(name, value);
				}
				bool flag = ((name == "isys pattern" || name == "isys incoming") ? true : false);
				bool flag2 = flag;
				if (flag2)
				{
					bool flag3 = (uint)value <= 1u;
					flag2 = flag3;
				}
				if (flag2)
				{
					return ApplyBattleSymbol(name, value);
				}
				return false;
			}
		}
		return false;
	}

	private void EnterPreyIsland(int dungeon)
	{
		if (_rules.IsPrey && !(_rules.Dungeons.First((RaidRules.Dungeon d) => d.Id == dungeon).Type != "boss"))
		{
			SetSymbol("isys hp in dungeon", Symbol("isys hp"));
			SetSymbol("isys incoming", 0);
			SetSymbol("isys pattern", 0);
		}
	}

	private void InitializePrey(int route)
	{
		RaidRules.PreyPhaseRules rules = _rules.Prey;
		if (_rules.Index == 0)
		{
			SetSymbol("slenikon hp", rules.MaximumShipHp);
			foreach (KeyValuePair<int, int> item in rules.SingleRoutes.Where((KeyValuePair<int, int> p) => p.Value != route))
			{
				SetState(item.Key, "hide");
			}
			RaidRules.Dungeon[] array = (from d in _rules.Dungeons
				where d.Type != "slenikon defence" && PreyDungeonOnRoute(d.Id)
				orderby Enumerable.Count(rules.BoardDungeons, (KeyValuePair<int, int[]> p) => p.Value.Contains(d.Id))
				select d).ThenBy((RaidRules.Dungeon _) => NextRandom()).ToArray();
			for (int num = 1; num <= 16; num++)
			{
				SetSymbol($"area_{num}", 0);
			}
			RaidRules.Dungeon[] array2 = array;
			foreach (RaidRules.Dungeon dungeon in array2)
			{
				int[] array3 = rules.BoardDungeons.Keys.Where((int a) => PreyAreaDungeon(a) == 0 && rules.Allows(a, dungeon.Id)).Order().ToArray();
				if (array3.Length == 0)
				{
					throw new PvfFormatException("No compatible Prey island slot.");
				}
				SetSymbol($"area_{array3[NextRandom(array3.Length)] - 300}", dungeon.Id);
			}
			int num3 = rules.BoardDungeons.Keys.Order().FirstOrDefault((int a) => PreyAreaDungeon(a) == 0 && rules.DefenceWeights.Keys.Any((int d) => rules.Allows(a, d)));
			if (num3 == 0)
			{
				throw new PvfFormatException("No compatible Prey defence slot.");
			}
			SpawnPreyDefence(num3);
			SetSymbol("prepare raid", 1);
			Drain();
		}
		_timers[(501, 0)] = new Timer(checked(_now + PreyHealthTickMilliseconds()));
		ValidatePreyBoard();
		Revision++;
	}

	private void ValidatePreyBoard()
	{
		if (!_rules.IsPrey)
		{
			return;
		}
		RaidRules.PreyPhaseRules prey = _rules.Prey;
		HashSet<int> placed = new HashSet<int>();
		foreach (int key in prey.BoardDungeons.Keys)
		{
			int num = PreyAreaDungeon(key);
			if (!_symbols.ContainsKey($"area_{key - 300}") || !prey.Allows(key, num) || (num != 0 && (!PreyDungeonOnRoute(num) || !placed.Add(num))) || !_symbols.TryGetValue($"area_{key - 300}_dgn_type", out var value) || value != PreyDungeonType(num))
			{
				throw new InvalidDataException("Prey checkpoint contains an incompatible island.");
			}
		}
		if (!_rules.Dungeons.Any((RaidRules.Dungeon d) => d.Type != "slenikon defence" && PreyDungeonOnRoute(d.Id) && !placed.Contains(d.Id)))
		{
			return;
		}
		throw new InvalidDataException("Prey checkpoint lost a fixed island.");
	}

	private bool ExecutePrey(PvfSection[] actions, ref int i)
	{
		PvfSection obj = actions[i];
		int[] integers = obj.Integers;
		switch (obj.Name)
		{
		case "assign":
		{
			if (i + 2 >= actions.Length || actions[i + 1].Values.Count != 0 || actions[i + 2].Values.Count != 0)
			{
				throw new PvfFormatException("Invalid Prey symbol assignment.");
			}
			string name = actions[++i].Name;
			string name2 = actions[++i].Name;
			SetSymbol(name, Symbol(name2));
			return true;
		}
		case "slenikon":
			StepPreyShip();
			return true;
		case "reserve spawn":
			checked
			{
				if (integers != null && integers.Length == 2)
				{
					int dungeon = integers[0];
					int num = integers[1];
					if (num > 0)
					{
						int[] array = (from a in Enumerable.Range(301, 16)
							where PreyAreaDungeon(a) == 0 && _rules.Prey.DefenceWeights.Keys.Any((int d) => _rules.Prey.Allows(a, d))
							select a).ToArray();
						int value = ((array.Length != 0) ? array[NextRandom(array.Length)] : 0);
						SetSymbol(PreyTowerSymbol(dungeon, "position"), value);
						SetSymbol(PreyTowerSymbol(dungeon, "time"), (int)(unchecked(_now / 1000) + num));
						return true;
					}
				}
				throw new PvfFormatException("Invalid Prey spawn reservation.");
			}
		case "spawn":
		{
			int num5 = Symbol(PreyTowerSymbol(integers.Single(), "position"));
			if (num5 != 0 && PreyAreaDungeon(num5) == 0)
			{
				SpawnPreyDefence(num5);
				if (PreyAreaDungeon(num5) != 0)
				{
					SetSymbol("server prey spawned defences", Symbol("server prey spawned defences") + 1);
				}
			}
			return true;
		}
		case "raid timer":
		{
			int num2 = default;
			int item = default;
			int num3 = default;
			int num4;
			if (integers != null && integers.Length == 3)
			{
				num2 = integers[0];
				item = integers[1];
				num3 = integers[2];
				num4 = 1;
			}
			else
			{
				num4 = 0;
			}
			bool flag = num4 == 0;
			if (!flag)
			{
				bool flag2 = ((num2 < 0 || num2 > 255) ? true : false);
				flag = flag2;
			}
			if (flag || num3 <= 0)
			{
				throw new PvfFormatException("Invalid Prey raid timer.");
			}
			_timers[(10000 + num2, item)] = new Timer(checked(_now + unchecked((long)num3) * 1000L));
			Revision++;
			return true;
		}
		case "reset raid timer":
			if (_timers.Remove((10000 + integers[0], integers[1])))
			{
				Revision++;
			}
			return true;
		default:
			return false;
		}
	}

	private string PreyTowerSymbol(int dungeon, string suffix)
	{
		return _rules.Dungeons.Single((RaidRules.Dungeon d) => d.Id == dungeon).HpSymbol.Replace(" dgn hp", " magic tower spawn " + suffix, StringComparison.Ordinal);
	}

	private void SpawnPreyDefence(int area)
	{
		KeyValuePair<int, int>[] array = (from p in _rules.Prey.DefenceWeights
			where _rules.Prey.Allows(area, p.Key)
			where !_occupants.TryGetValue(p.Key, out HashSet<byte> value) || value.Count == 0
			where !Enumerable.Range(301, 16).Any((int a) => PreyAreaDungeon(a) == p.Key)
			select p).ToArray();
		int num = array.Sum((KeyValuePair<int, int> p) => p.Value);
		if (num == 0)
		{
			return;
		}
		int num2 = NextRandom(num);
		KeyValuePair<int, int>[] array2 = array;
		for (int num3 = 0; num3 < array2.Length; num3++)
		{
			KeyValuePair<int, int> keyValuePair = array2[num3];
			if (num2 < keyValuePair.Value)
			{
				SetSymbol($"area_{area - 300}", keyValuePair.Key);
				SetState(keyValuePair.Key, "open");
				break;
			}
			num2 -= keyValuePair.Value;
		}
	}

	private void StepPreyShip()
	{
		int from = Symbol("slenikon from area");
		int at = Symbol("slenikon to area");
		int value;
		if (_rules.Index == 0)
		{
			value = ((at == 316) ? 301 : (at + 1));
		}
		else
		{
			int num = Enumerable.Range(0, PreyFinalRoute.Length).FirstOrDefault((int i) => (from == 0 || PreyFinalRoute[i] == from) && PreyFinalRoute[(i + 1) % PreyFinalRoute.Length] == at, -1);
			if (num < 0)
			{
				throw new PvfFormatException("Invalid Prey ship route.");
			}
			value = PreyFinalRoute[(num + 2) % PreyFinalRoute.Length];
		}
		SetSymbol("slenikon from area", at);
		SetSymbol("slenikon to area", value);
		checked
		{
			SetSymbol("slenikon arrival time", (int)(unchecked(_now / 1000) + Symbol("slenikon speed")));
			if (from != 0 || _rules.Index == 1)
			{
				_effects.Add(new Effect("prey arrival", PreyAreaDungeon(at), at)
				{
					AtMilliseconds = _now
				});
			}
		}
	}

	private long PreyHealthTickMilliseconds()
	{
		if (!SquadFriendly.Enabled)
		{
			return 1000L;
		}
		double scale = SquadFriendly.EffectiveGaugeScale;
		if (scale <= 0.0)
		{
			return 60000L;
		}
		return Math.Clamp((long)Math.Round(1000.0 / scale), 1000L, 600000L);
	}

	private void AdvancePreyHealth()
	{
		if (Symbol("slenikon invincibility") == 0 && (!SquadFriendly.Enabled || SquadFriendly.EffectiveGaugeScale > 0.0))
		{
			DamagePreyShip(_rules.Prey.Drain, scaleAmount: false);
		}
		if (!PreyFailed)
		{
			_timers[(501, 0)] = new Timer(checked(_now + PreyHealthTickMilliseconds()));
		}
		Drain();
	}

	private void DamagePreyShip(int amount, bool scaleAmount = true)
	{
		int effective = scaleAmount ? SquadFriendly.ScaleGaugePenaltyInt(amount) : amount;
		int floor = SquadFriendly.BlocksWipeFailure ? 1 : 0;
		int current = Symbol("slenikon hp");
		int next = (effective <= 0) ? current : Math.Max(floor, current - effective);
		SetSymbol("slenikon hp", next);
		SetSymbol("slenikon armor level", _rules.Prey.ArmorBoundaries.Count((int h) => Symbol("slenikon hp") <= h));
	}

	public void PreyDefenceMissed(int area)
	{
		if (!_rules.IsPrey || _rules.Index != 0 || Cleared || PreyFailed)
		{
			return;
		}
		int key = PreyAreaDungeon(area);
		if (_rules.Prey.DefenceWeights.ContainsKey(key) && !(_states[key] != "open"))
		{
			HashSet<byte>? valueOrDefault = _occupants.GetValueOrDefault(key);
			if (valueOrDefault == null || valueOrDefault.Count <= 0)
			{
				DamagePreyShip(_rules.Prey.DefenceFailure);
				SetSymbol($"area_{area - 300}", 0);
				Drain();
			}
		}
	}

	private void CompletePreyIsland(int dungeon)
	{
		if (!_rules.IsPrey || _rules.Index != 0 || !_rules.Prey.DefenceWeights.ContainsKey(dungeon))
		{
			return;
		}
		foreach (int item in from a in Enumerable.Range(301, 16)
			where PreyAreaDungeon(a) == dungeon
			select a)
		{
			SetSymbol($"area_{item - 300}", 0);
		}
	}

	private uint NextRandomBits()
	{
		ulong num = (_randomState += 11400714819323198485uL);
		long num2 = (long)(num ^ (num >> 30)) * -4658895280553007687L;
		long num3 = (num2 ^ (num2 >>> 27)) * -7723592293110705685L;
		return (uint)((ulong)(num3 ^ (num3 >>> 31)) >> 32);
	}

	private int NextRandom(int maximum = int.MaxValue)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum, "maximum");
		uint num = (uint)(-maximum) % (uint)maximum;
		uint num2;
		do
		{
			num2 = NextRandomBits();
		}
		while (num2 < num);
		return (int)(num2 % (uint)maximum);
	}

	private int NextRandom(int minimum, int maximum)
	{
		return checked(minimum + NextRandom(maximum - minimum));
	}
}
