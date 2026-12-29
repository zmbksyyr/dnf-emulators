using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidPhase
{
	public sealed record TimerState(int Kind, int Key, long DueMilliseconds, string? State)
	{
		public long? PausedAt { get; set; }

		public long WorldGeneration { get; set; }
	}

	public sealed record Effect(string Name, PvfToken[] Values)
	{
		public long? AtMilliseconds { get; set; }
	}

	public sealed record Checkpoint(string RulesFingerprint, long NowMilliseconds, bool Cleared, long Revision, Dictionary<int, string> DungeonStates, Dictionary<int, string> LocationStates, Dictionary<string, string> Objects, Dictionary<string, int> Symbols, TimerState[] Timers, string[] UnsupportedActions)
	{
		public bool Failed { get; set; }

		public Effect[] PendingEffects { get; set; } = Array.Empty<Effect>();

		public Dictionary<int, string> WorldMonsters { get; set; } = new Dictionary<int, string>();

		public WorldReservation[] WorldReservations { get; set; } = Array.Empty<WorldReservation>();

		public uint RandomState { get; set; } = 1u;

		public long WorldSerial { get; set; }

		public Dictionary<int, long> WorldGenerations { get; set; } = new Dictionary<int, long>();

		public Dictionary<int, long> EngagedWorldMonsters { get; set; } = new Dictionary<int, long>();

		public int AngerRemainder { get; set; }

		public NabelState? Nabel { get; set; }

		public InaeState? Inae { get; set; }
	}

	private sealed record Event(string Name, int A = 0, int B = 0, string Value = "");

	private sealed record Timer(long Due, string? State = null, long? PausedAt = null, long WorldGeneration = 0L);

	public sealed record InaeObject(string Id, int Location, long Generation, bool Placed, bool Dead, long Hp)
	{
		public Dictionary<long, long> Damage { get; set; } = new Dictionary<long, long>();

		public int RigidityPercent { get; set; }

		public int RigidityNativeState { get; set; }
	}

	public sealed record InaeState(InaeObject[] Objects, long Serial, int Intrusions, int CoinsGranted, int PenaltySeconds, Dictionary<int, int> Occupancy, Dictionary<int, long> PenaltyClocks, int[] PlagueLocations, int Rotation)
	{
		public long PausedMilliseconds { get; set; }

		public long StartedMilliseconds { get; set; }

		public InaeEncounter[] Encounters { get; set; } = Array.Empty<InaeEncounter>();
	}

	public sealed record InaeEncounter(int Location, long Generation, int[] Monsters, int[] Dead);

	public sealed record NabelObject(string Id, int Type, int Level, long Generation)
	{
		public int? Location { get; set; }

		public int? PreviousLocation { get; set; }

		public bool Placed { get; set; }

		public bool Dead { get; set; }

		public bool Battle { get; set; }

		public byte HoldingParty { get; set; }

		public bool Aim { get; set; }

		public int? AimTarget { get; set; }

		public bool ReadyAttack { get; set; }

		public bool Regenerating { get; set; }

		public bool Reserved { get; set; }

		public long? ReservedDue { get; set; }

		public bool Attacked { get; set; }

		public int HpLock { get; set; } = -1;

		public long[] Damage { get; set; } = new long[4];

		public long[] PartySessionOffset { get; set; } = new long[4];

		public long[] PartyLastReported { get; set; } = new long[4];
	}

	public sealed record NabelHeat(int Location, int Level, long ExpiresMilliseconds);

	public sealed record NabelState(NabelObject[] Objects, string[] Markers, Dictionary<string, int[]> SavedMarkers, NabelHeat[] Heat, byte[] AimableParties, Dictionary<string, int> BuffStock, string? Recent, long Serial, int DreamRemainder)
	{
		public byte GateKills { get; set; }

		public long BuffSerial { get; set; }

		public string? LastBuff { get; set; }

		public byte LastBuffParty { get; set; }
	}

	public sealed record WorldReservation(string Kind, int Location, string Monster, long DueMilliseconds, long Generation);

	private int angerRemainder;

	public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

	private readonly PvfModernRaidCatalog.Phase rules;

	private readonly Dictionary<int, string> dungeonStates;

	private readonly Dictionary<int, string> locationStates = new Dictionary<int, string>();

	private readonly Dictionary<string, string> objects = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, int> symbols = new Dictionary<string, int>(StringComparer.Ordinal);

	private readonly Dictionary<(int Kind, int Key), Timer> timers = new Dictionary<(int, int), Timer>();

	private readonly Queue<Event> events = new Queue<Event>();

	private readonly List<string> unsupported = new List<string>();

	private readonly List<Effect> effects = new List<Effect>();

	private bool draining;

	private long nowMilliseconds;

	private readonly Dictionary<int, InaeEncounter> inaeEncounters = new Dictionary<int, InaeEncounter>();

	private readonly Dictionary<string, InaeObject> inaeObjects = new Dictionary<string, InaeObject>(StringComparer.Ordinal);

	private readonly Dictionary<int, int> inaeOccupancy = new Dictionary<int, int>();

	private readonly Dictionary<int, long> inaePenaltyClocks = new Dictionary<int, long>();

	private readonly HashSet<int> inaePlague = new HashSet<int>();

	private long inaeSerial;

	private int inaeIntrusions;

	private int inaeCoins;

	private int inaePenalty;

	private int inaeRotation;

	private long inaePaused;

	private long inaeStarted;

	private static readonly HashSet<string> MistLifecycleActions = new HashSet<string> { "spawn asrahan monster", "return to village", "return to village from dungeon", "reset revival time", "reset retry dungeon time", "add remain time", "init divine beast" };

	private readonly Dictionary<string, NabelObject> nabelObjects = new Dictionary<string, NabelObject>(StringComparer.Ordinal);

	private readonly HashSet<string> nabelMarkers = new HashSet<string>(StringComparer.Ordinal);

	private readonly Dictionary<string, int[]> nabelSavedMarkers = new Dictionary<string, int[]>(StringComparer.Ordinal);

	private readonly Dictionary<int, NabelHeat> nabelHeat = new Dictionary<int, NabelHeat>();

	private readonly HashSet<byte> nabelAimable = new HashSet<byte>();

	private readonly Dictionary<string, int> nabelBuffs = new Dictionary<string, int>(StringComparer.Ordinal);

	private string? nabelRecent;

	private long nabelSerial;

	private int dreamRemainder;

	private long nabelBuffSerial;

	private string? nabelLastBuff;

	private byte nabelLastBuffParty;

	private readonly Dictionary<int, string> worldMonsters = new Dictionary<int, string>();

	private readonly Dictionary<int, long> worldGenerations = new Dictionary<int, long>();

	private readonly List<WorldReservation> worldReservations = new List<WorldReservation>();

	private uint randomState;

	private long worldSerial;

	private readonly Dictionary<int, long> engagedWorldMonsters = new Dictionary<int, long>();

	private readonly Dictionary<(int Kind, int Key), int> patrolTimers = new Dictionary<(int, int), int>();

	public PvfModernRaidCatalog.Phase Rules => rules;

	public bool Cleared { get; private set; }

	public bool Failed { get; private set; }

	public long Revision { get; private set; }

	public IReadOnlyDictionary<int, string> DungeonStates => dungeonStates;

	public IReadOnlyDictionary<int, string> LocationStates => locationStates;

	public IReadOnlyDictionary<string, string> Objects => objects;

	public IReadOnlyDictionary<string, int> Symbols => symbols;

	public IReadOnlyDictionary<(int Kind, int Key), DateTimeOffset> Timers => timers.ToDictionary((KeyValuePair<(int Kind, int Key), Timer> p) => p.Key, checked((KeyValuePair<(int Kind, int Key), Timer> p) =>
	{
		long due = p.Value.Due;
		long? pausedAt = p.Value.PausedAt;
		long num;
		if (pausedAt.HasValue)
		{
			long valueOrDefault = pausedAt.GetValueOrDefault();
			num = nowMilliseconds - valueOrDefault;
		}
		else
		{
			num = 0L;
		}
		return DateTimeOffset.FromUnixTimeMilliseconds(due + num);
	}));

	public IReadOnlyList<string> UnsupportedActions => unsupported.Distinct(StringComparer.Ordinal).Order().ToArray();

	public DateTimeOffset Now => DateTimeOffset.FromUnixTimeMilliseconds(nowMilliseconds);

	public bool IsInae => rules.Inae != null;

	public IReadOnlyDictionary<string, InaeObject> InaeObjects => inaeObjects;

	public IReadOnlySet<int> InaePlague => inaePlague;

	public IReadOnlyDictionary<int, InaeEncounter> InaeEncounters => inaeEncounters;

	public int InaeIntrusions => inaeIntrusions;

	public int InaeCoinsGranted => inaeCoins;

	public int InaePenaltySeconds => inaePenalty;

	public long InaePausedMilliseconds => inaePaused;

	private PvfInaeCatalog InaeRules => rules.Inae ?? throw new InvalidDataException("Not an Inae phase");

	public bool IsNabel => (object)rules.Nabel != null;

	public IReadOnlyDictionary<string, NabelObject> NabelObjects => nabelObjects;

	public IReadOnlySet<string> NabelMarkers => nabelMarkers;

	public IReadOnlyDictionary<int, NabelHeat> NabelHeatMarkers => nabelHeat;

	public IReadOnlyDictionary<string, int> NabelBuffStock => nabelBuffs;

	public (long Serial, string? Type, byte Party) NabelLastBuff => (Serial: nabelBuffSerial, Type: nabelLastBuff, Party: nabelLastBuffParty);

	private PvfNabelCatalog.ModeScript NabelScript => rules.Nabel ?? throw new InvalidDataException("Not an Artificial God phase");

	public IReadOnlyDictionary<int, string> WorldMonsters => worldMonsters;

	public IReadOnlyList<WorldReservation> WorldReservations => worldReservations.ToArray();

	public IReadOnlyDictionary<int, long> EngagedWorldMonsters => engagedWorldMonsters;

	private int BakalAngerSafeCap()
	{
		int cap = int.MaxValue;
		PvfModernRaidCatalog.Rule[] array = rules.Rules;
		for (int r = 0; r < array.Length; r++)
		{
			PvfModernRaidCatalog.Rule rule = array[r];
			if (!rule.Behavior.Any((PvfSection b) => b.Name == "fail phase"))
			{
				continue;
			}
			PvfSection[] trigger = rule.Trigger;
			for (int i = 0; i < trigger.Length; i++)
			{
				if (trigger[i].Name != "if" || ++i >= trigger.Length)
				{
					continue;
				}
				PvfSection sym = trigger[i];
				if (sym.Name != "bakal anger")
				{
					continue;
				}
				if (sym.Integers != null && sym.Integers.Length == 1 && sym.Integers[0] > 1)
				{
					cap = Math.Min(cap, sym.Integers[0] - 1);
				}
				else if (i + 1 < trigger.Length && trigger[i + 1].Integers != null && trigger[i + 1].Integers.Length == 1)
				{
					string op = trigger[i + 1].Name;
					int threshold = trigger[i + 1].Integers[0];
					if (op is ">=" or "=>" or "=" or "==" && threshold > 1)
					{
						cap = Math.Min(cap, threshold - 1);
					}
					else if (op == ">" && threshold >= 1)
					{
						cap = Math.Min(cap, threshold);
					}
				}
			}
		}
		if (cap < int.MaxValue)
		{
			return cap;
		}
		if (symbols.TryGetValue("max bakal anger", out int maxSym) && maxSym > 1)
		{
			return maxSym - 1;
		}
		if (symbols.TryGetValue("bakal anger max", out int angerMaxSym) && angerMaxSym > 1)
		{
			return angerMaxSym - 1;
		}
		if (symbols.TryGetValue("bakal max anger", out int bakalMaxSym) && bakalMaxSym > 1)
		{
			return bakalMaxSym - 1;
		}
		return 9999;
	}

	private long? NextAngerDue()
	{
		int num = Symbol("bakal anger per second");
		if (Cleared || Failed || num <= 0 || !symbols.ContainsKey("bakal anger"))
		{
			return null;
		}
		if (SquadFriendly.BlocksWipeFailure && Symbol("bakal anger") >= BakalAngerSafeCap())
		{
			return null;
		}
		if (SquadFriendly.Enabled)
		{
			double scale = SquadFriendly.EffectiveGaugeScale;
			if (scale <= 0.0)
			{
				return null;
			}
			long ms = Math.Max(1L, (long)Math.Ceiling((1000L - (long)angerRemainder) / (num * scale)));
			return checked(nowMilliseconds + ms);
		}
		checked
		{
			return nowMilliseconds + unchecked(checked(1000L - unchecked((long)angerRemainder) + num - 1) / num);
		}
	}

	private void AdvanceClock(long target)
	{
		long num = target - nowMilliseconds;
		int num2 = Symbol("bakal anger per second");
		nowMilliseconds = target;
		AdvanceNabelClock(num);
		AdvanceInaeClock(num);
		checked
		{
			if (num > 0 && !Cleared && !Failed && num2 > 0 && symbols.ContainsKey("bakal anger"))
			{
				int? angerCap = SquadFriendly.BlocksWipeFailure ? BakalAngerSafeCap() : null;
				if (!angerCap.HasValue || Symbol("bakal anger") < angerCap.Value)
				{
					long units = SquadFriendly.Enabled
						? (long)Math.Round(num * (double)num2 * SquadFriendly.EffectiveGaugeScale)
						: num * num2;
					long num3 = units + angerRemainder;
					angerRemainder = unchecked((int)(num3 % 1000));
					if (num3 >= 1000)
					{
						int nextAnger = Symbol("bakal anger") + (int)unchecked(num3 / 1000);
						if (angerCap.HasValue && nextAnger >= angerCap.Value)
						{
							nextAnger = angerCap.Value;
							angerRemainder = 0;
						}
						SetSymbol("bakal anger", nextAnger);
						Drain();
					}
				}
			}
		}
	}

	private void CalculateSymbolInterval(IReadOnlyList<PvfSection> actions, ref int index, bool subtractFromMaximum)
	{
		string name = actions[index].Name;
		int num = (subtractFromMaximum ? 4 : 3);
		if (index + num >= actions.Count || actions.Skip(index + 1).Take(num).Any((PvfSection s) => s.Values.Count != 0))
		{
			unsupported.Add(name + ":truncated");
			return;
		}
		string text = (subtractFromMaximum ? actions[++index].Name : null);
		string name2 = actions[++index].Name;
		string name3 = actions[++index].Name;
		string name4 = actions[++index].Name;
		IReadOnlyDictionary<string, int> ids = rules.Symbols.Ids;
		if (!ids.ContainsKey(name2) || (text != null && !ids.ContainsKey(text)) || !ids.TryGetValue(name3, out var value) || !ids.TryGetValue(name4, out var value2) || value2 < value || (long)value2 - (long)value + 1 > ids.Count)
		{
			unsupported.Add(name + ":unmapped-interval");
			return;
		}
		long num2 = 0L;
		for (long num3 = value; num3 <= value2; num3++)
		{
			if (!rules.Symbols.Names.TryGetValue((int)num3, out string value3))
			{
				unsupported.Add(name + ":unmapped-interval");
				return;
			}
			num2 += Symbol(value3);
		}
		SetSymbol(name2, checked((int)((text == null) ? num2 : Math.Max(0L, Symbol(text) - num2))));
	}

	public ModernRaidPhase(PvfModernRaidCatalog.Phase rules, DateTimeOffset now, uint seed = 1u, RaidSquadFriendlyOptions? squadFriendly = null)
		: this(rules, now.ToUnixTimeMilliseconds(), runInitial: true, seed, squadFriendly)
	{
	}

	private ModernRaidPhase(PvfModernRaidCatalog.Phase rules, long nowMilliseconds, bool runInitial, uint seed = 1u, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		this.rules = rules;
		IdentifyPatrolTimers();
		dungeonStates = rules.Dungeons.GroupBy((PvfModernRaidCatalog.Dungeon d) => d.Index).ToDictionary((IGrouping<int, PvfModernRaidCatalog.Dungeon> g) => g.Key, (IGrouping<int, PvfModernRaidCatalog.Dungeon> g) => g.First().InitialState);
		this.nowMilliseconds = nowMilliseconds;
		inaeStarted = nowMilliseconds;
		if (IsInae)
		{
			DateTime date = DateTimeOffset.FromUnixTimeMilliseconds(nowMilliseconds).ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6.0).Date;
			int num = rules.InaeResetDay ?? throw new InvalidDataException("Missing Inae weekly reset day");
			DateTime dateTime = date.AddDays(-((int)(date.DayOfWeek - num + 7) % 7));
			inaeRotation = checked((int)Math.Floor((dateTime - PvfInaeCatalog.RotationAnchorWeek).TotalDays / 7.0));
		}
		randomState = ((seed == 0) ? 1u : seed);
		if (runInitial)
		{
			Dispatch(new Event("initial"));
		}
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Rules.RulesFingerprint, nowMilliseconds, Cleared, Revision, dungeonStates.ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => p.Value), locationStates.ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => p.Value), objects.ToDictionary((KeyValuePair<string, string> p) => p.Key, (KeyValuePair<string, string> p) => p.Value, StringComparer.Ordinal), symbols.ToDictionary((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value, StringComparer.Ordinal), timers.Select((KeyValuePair<(int Kind, int Key), Timer> p) => new TimerState(p.Key.Kind, p.Key.Key, p.Value.Due, p.Value.State)
		{
			PausedAt = p.Value.PausedAt,
			WorldGeneration = p.Value.WorldGeneration
		}).ToArray(), UnsupportedActions.ToArray())
		{
			Failed = Failed,
			PendingEffects = effects.Select((Effect e) => e with
			{
				Values = e.Values.ToArray()
			}).ToArray(),
			WorldMonsters = worldMonsters.ToDictionary((KeyValuePair<int, string> p) => p.Key, (KeyValuePair<int, string> p) => p.Value),
			WorldReservations = worldReservations.ToArray(),
			RandomState = randomState,
			WorldSerial = worldSerial,
			WorldGenerations = worldGenerations.ToDictionary((KeyValuePair<int, long> p) => p.Key, (KeyValuePair<int, long> p) => p.Value),
			EngagedWorldMonsters = engagedWorldMonsters.ToDictionary((KeyValuePair<int, long> p) => p.Key, (KeyValuePair<int, long> p) => p.Value),
			AngerRemainder = angerRemainder,
			Nabel = (IsNabel ? CaptureNabel() : null),
			Inae = (IsInae ? CaptureInae() : null)
		};
	}

	public static ModernRaidPhase Restore(PvfModernRaidCatalog.Phase rules, Checkpoint saved, RaidSquadFriendlyOptions? squadFriendly = null)
	{
		bool flag = saved.RulesFingerprint != rules.RulesFingerprint || saved.NowMilliseconds < 0 || saved.Revision < 0;
		if (!flag)
		{
			int num = saved.AngerRemainder;
			bool flag2 = ((num < 0 || num >= 1000) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Modern raid phase checkpoint does not match its rules.");
		}
		HashSet<int> hashSet = rules.Dungeons.Select((PvfModernRaidCatalog.Dungeon d) => d.Index).ToHashSet();
		if (saved.DungeonStates.Count != hashSet.Count || !saved.DungeonStates.Keys.ToHashSet().SetEquals(hashSet) || (from t in saved.Timers
			group t by (Kind: t.Kind, Key: t.Key)).Any((IGrouping<(int Kind, int Key), TimerState> g) => g.Count() != 1) || (saved.Cleared && saved.Failed) || saved.PendingEffects.Length > 10000 || saved.PendingEffects.Any((Effect e) =>
		{
			long? atMilliseconds = e.AtMilliseconds;
			if (atMilliseconds.HasValue)
			{
				long valueOrDefault = atMilliseconds.GetValueOrDefault();
				if (valueOrDefault >= 0)
				{
					return valueOrDefault > saved.NowMilliseconds;
				}
				return true;
			}
			return false;
		}) || (!saved.Cleared && !saved.Failed && saved.Timers.Any((TimerState t) => !t.PausedAt.HasValue && t.DueMilliseconds < saved.NowMilliseconds)))
		{
			throw new InvalidDataException("Invalid modern raid phase checkpoint state.");
		}
		ModernRaidPhase modernRaidPhase = new ModernRaidPhase(rules, saved.NowMilliseconds, runInitial: false);
		modernRaidPhase.dungeonStates.Clear();
		foreach (KeyValuePair<int, string> dungeonState in saved.DungeonStates)
		{
			modernRaidPhase.dungeonStates.Add(dungeonState.Key, dungeonState.Value);
		}
		foreach (KeyValuePair<int, string> locationState in saved.LocationStates)
		{
			modernRaidPhase.locationStates[locationState.Key] = locationState.Value;
		}
		foreach (KeyValuePair<string, string> @object in saved.Objects)
		{
			modernRaidPhase.objects[@object.Key] = @object.Value;
		}
		foreach (KeyValuePair<string, int> symbol in saved.Symbols)
		{
			modernRaidPhase.symbols[symbol.Key] = symbol.Value;
		}
		TimerState[] array = saved.Timers;
		foreach (TimerState timerState in array)
		{
			modernRaidPhase.timers[(timerState.Kind, timerState.Key)] = new Timer(timerState.DueMilliseconds, timerState.State, timerState.PausedAt, timerState.WorldGeneration);
		}
		modernRaidPhase.unsupported.AddRange(saved.UnsupportedActions ?? Array.Empty<string>());
		modernRaidPhase.Cleared = saved.Cleared;
		modernRaidPhase.Failed = saved.Failed;
		modernRaidPhase.effects.AddRange(saved.PendingEffects.Select((Effect e) => e with
		{
			Values = e.Values.ToArray()
		}));
		modernRaidPhase.RestoreWorld(saved);
		modernRaidPhase.RestoreWorldCombat(saved);
		modernRaidPhase.RestoreNabel(saved.Nabel);
		modernRaidPhase.RestoreInae(saved.Inae);
		modernRaidPhase.angerRemainder = saved.AngerRemainder;
		modernRaidPhase.Revision = saved.Revision;
		modernRaidPhase.SquadFriendly = squadFriendly ?? RaidSquadFriendlyOptions.Official;
		return modernRaidPhase;
	}

	public int Symbol(string name)
	{
		return symbols.GetValueOrDefault(name);
	}

	public Effect[] TakeEffects()
	{
		Effect[] result = effects.ToArray();
		effects.Clear();
		return result;
	}

	internal Effect[] TakeEffects(string name)
	{
		Effect[] array = effects.Where((Effect e) => e.Name == name).ToArray();
		if (array.Length != 0)
		{
			effects.RemoveAll((Effect e) => e.Name == name);
			Revision++;
		}
		return array;
	}

	public bool EnterDungeon(int dungeon)
	{
		if (Cleared || Failed || dungeonStates.GetValueOrDefault(dungeon) != "open")
		{
			return false;
		}
		Dispatch(new Event("on enter dungeon", dungeon));
		return true;
	}

	public bool EnterMap(int map)
	{
		if (Cleared || Failed)
		{
			return false;
		}
		Dispatch(new Event("on enter map", map));
		return true;
	}

	public bool ClearLocation(int location)
	{
		if (Cleared || Failed)
		{
			return false;
		}
		Dispatch(new Event("on clear location", location));
		return true;
	}

	public bool ClearDungeon(int dungeon)
	{
		if (Cleared || Failed || !dungeonStates.ContainsKey(dungeon))
		{
			return false;
		}
		SetDungeonState(dungeon, "clear");
		Dispatch(new Event("on clear dungeon", dungeon));
		return true;
	}

	public bool KillBoss(int boss)
	{
		if (Cleared || Failed)
		{
			return false;
		}
		Dispatch(new Event("on kill boss", boss));
		return true;
	}

	public bool KillObject(string name)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		objects[name] = "dead";
		Revision++;
		Dispatch(new Event("on kill object in", 0, 0, name));
		return true;
	}

	public bool PlaceObject(string name)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		objects[name] = "live";
		Revision++;
		Dispatch(new Event("on place object", 0, 0, name));
		return true;
	}

	public bool AttackObject(string name)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(name) || !objects.ContainsKey(name))
		{
			return false;
		}
		Revision++;
		Dispatch(new Event("on attack object", 0, 0, name));
		return true;
	}

	public bool UpgradeObject(string name)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(name) || !objects.ContainsKey(name))
		{
			return false;
		}
		Revision++;
		Dispatch(new Event("on upgrade object", 0, 0, name));
		return true;
	}

	public bool HoldFail(int holdId = 0)
	{
		if (Cleared || Failed)
		{
			return false;
		}
		Dispatch(new Event("on hold fail", holdId));
		return true;
	}

	public bool GiveUpDungeon(int dungeon)
	{
		if (Cleared || Failed || !dungeonStates.ContainsKey(dungeon))
		{
			return false;
		}
		Dispatch(new Event("on giveup dungeon", dungeon));
		return true;
	}

	public bool ClearPhase()
	{
		if (Cleared || Failed)
		{
			return false;
		}
		Cleared = true;
		timers.Clear();
		worldReservations.Clear();
		engagedWorldMonsters.Clear();
		Revision++;
		return true;
	}

	public bool SetTimerValueFromSymbol(int kind, int key, string symbol)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(symbol))
		{
			return false;
		}
		int num = Symbol(symbol);
		if (num < 0)
		{
			return false;
		}
		checked
		{
			SetTimer(kind, key, nowMilliseconds + unchecked((long)num) * 1000L);
		}
		Revision++;
		return true;
	}

	public bool ApplySymbol(string name, int value)
	{
		if (Cleared || Failed || string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		SetSymbol(name, value);
		Drain();
		return true;
	}

	public void Advance(DateTimeOffset target)
	{
		long num = target.ToUnixTimeMilliseconds();
		if (num < nowMilliseconds)
		{
			return;
		}
		int num2 = 0;
		while (!Cleared && !Failed)
		{
			long? num3 = NextDue();
			if (!num3.HasValue)
			{
				break;
			}
			long due = num3.GetValueOrDefault();
			if (due > num)
			{
				break;
			}
			if (++num2 > 100000)
			{
				throw new InvalidOperationException("Modern raid timer cycle exceeded its bound.");
			}
			bool flag = NextAngerDue() == due;
			bool flag2 = NextNabelDue() == due;
			bool flag3 = NextInaeDue() == due;
			AdvanceClock(due);
			if ((Cleared || Failed) | flag)
			{
				continue;
			}
			if (flag2 | flag3)
			{
				Drain();
				if (!timers.Values.Any((Timer t) => !t.PausedAt.HasValue && t.Due == due) && !worldReservations.Any((WorldReservation r) => r.DueMilliseconds == due))
				{
					continue;
				}
			}
			WorldReservation worldReservation = worldReservations.FirstOrDefault((WorldReservation r) => r.DueMilliseconds == due);
			if ((object)worldReservation != null)
			{
				worldReservations.Remove(worldReservation);
				ExecuteWorldReservation(worldReservation);
				Drain();
				continue;
			}
			KeyValuePair<(int, int), Timer> keyValuePair = timers.Where((KeyValuePair<(int Kind, int Key), Timer> p) => !p.Value.PausedAt.HasValue && p.Value.Due == due).First();
			timers.Remove(keyValuePair.Key);
			Revision++;
			string state = keyValuePair.Value.State;
			if (state != null)
			{
				SetDungeonState(keyValuePair.Key.Item2, state);
				Drain();
			}
			else
			{
				Dispatch(new Event("check timer end", keyValuePair.Key.Item1, keyValuePair.Key.Item2));
			}
		}
		AdvanceClock(num);
		Drain();
	}

	private void Dispatch(Event value)
	{
		events.Enqueue(value);
		Drain();
	}

	private void Drain()
	{
		if (draining)
		{
			return;
		}
		draining = true;
		int num = 0;
		try
		{
			while (!Cleared && !Failed)
			{
				Event result;
				while (!Cleared && !Failed && events.TryDequeue(out result))
				{
					if (++num > 10000)
					{
						throw new InvalidOperationException("Modern raid trigger cycle exceeded its bound.");
					}
					for (int i = 0; i < rules.Rules.Length; i++)
					{
						if (Cleared)
						{
							break;
						}
						if (Failed)
						{
							break;
						}
						PvfModernRaidCatalog.Rule rule = rules.Rules[i];
						if (Matches(rule.Trigger, result))
						{
							Execute(rule.Behavior);
						}
					}
				}
				if (Cleared || Failed)
				{
					break;
				}
				int[] array = (from p in worldMonsters
					where symbols.TryGetValue(p.Value + " hp", out var value) && value <= 0
					select p.Key).ToArray();
				if (array.Length == 0)
				{
					break;
				}
				int[] array2 = array;
				foreach (int location in array2)
				{
					RemoveWorldMonster(location);
				}
			}
		}
		finally
		{
			draining = false;
			if (Cleared || Failed)
			{
				events.Clear();
				timers.Clear();
				worldReservations.Clear();
				engagedWorldMonsters.Clear();
			}
		}
	}

	private bool Matches(IReadOnlyList<PvfSection> trigger, Event value)
	{
		bool hasEvent = false;
		for (int i = 0; i < trigger.Count; i++)
		{
			PvfSection pvfSection = trigger[i];
			if (IsInae)
			{
				bool? flag = MatchInae(pvfSection);
				if (flag.HasValue)
				{
					if (flag != true)
					{
						return false;
					}
					continue;
				}
			}
			if (IsNabel)
			{
				bool? flag = MatchNabel(pvfSection, value, ref hasEvent);
				if (flag.HasValue)
				{
					if (flag != true)
					{
						return false;
					}
					continue;
				}
			}
			if (pvfSection.Name == "initial")
			{
				hasEvent = true;
				if (value.Name != "initial")
				{
					return false;
				}
				continue;
			}
			bool flag2;
			if (pvfSection.Name.StartsWith("on ", StringComparison.Ordinal) || pvfSection.Name == "check timer end")
			{
				hasEvent = true;
				if (pvfSection.Name != value.Name)
				{
					return false;
				}
				if (pvfSection.Name == "on change symbol")
				{
					if (++i >= trigger.Count || trigger[i].Name != value.Value)
					{
						return false;
					}
					continue;
				}
				if (pvfSection.Name == "on kill object in")
				{
					string[] array = (from t in pvfSection.Values
						where t.Text != null
						select t.Text).ToArray();
					if (array.Length != 0 && !array.Contains(value.Value, StringComparer.Ordinal))
					{
						return false;
					}
					continue;
				}
				switch (pvfSection.Name)
				{
				case "on place object":
				case "on attack object":
				case "on upgrade object":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				if (flag2)
				{
					string[] array2 = (from t in pvfSection.Values
						where t.Text != null
						select t.Text).ToArray();
					if (array2.Length != 0 && !array2.Contains(value.Value, StringComparer.Ordinal))
					{
						return false;
					}
				}
				else if ((pvfSection.Integers.Length != 0 && pvfSection.Integers[0] != value.A) || (pvfSection.Integers.Length > 1 && pvfSection.Integers[1] != value.B))
				{
					return false;
				}
				continue;
			}
			if (pvfSection.Name == "check dungeon state")
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int key = integers[0];
					if (!(dungeonStates.GetValueOrDefault(key) != pvfSection.Values.LastOrDefault()?.Text))
					{
						continue;
					}
				}
				return false;
			}
			if (pvfSection.Name == "check location state")
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int key2 = integers[0];
					if (!(locationStates.GetValueOrDefault(key2) != pvfSection.Values.LastOrDefault()?.Text))
					{
						continue;
					}
				}
				return false;
			}
			if (pvfSection.Name == "check object state")
			{
				string[] array3 = (from t in pvfSection.Values
					where t.Text != null
					select t.Text).ToArray();
				if (array3.Length == 0 || pvfSection.Integers.Length == 0 || objects.GetValueOrDefault(array3[0]) != array3.ElementAtOrDefault(1))
				{
					return false;
				}
				continue;
			}
			int num;
			int num3;
			string name;
			if (pvfSection.Name == "if")
			{
				if (++i >= trigger.Count)
				{
					return false;
				}
				PvfSection pvfSection2 = trigger[i];
				num = Symbol(pvfSection2.Name);
				int[] integers = pvfSection2.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num2 = integers[0];
					if (num != num2)
					{
						return false;
					}
					continue;
				}
				if (++i < trigger.Count)
				{
					integers = trigger[i].Integers;
					if (integers != null && integers.Length == 1)
					{
						num3 = integers[0];
						name = trigger[i].Name;
						if (name != null)
						{
							int length = name.Length;
							if (length == 1)
							{
								switch (name[0])
								{
								case '<':
									break;
								case '>':
									goto IL_0597;
								case '=':
									goto IL_05ae;
								default:
									goto IL_05c5;
								}
								flag2 = num < num3;
								goto IL_05c8;
							}
							if (length == 2)
							{
								switch (name[0])
								{
								case '<':
									break;
								case '=':
									goto IL_0542;
								case '>':
									goto IL_0560;
								case '!':
									goto IL_0570;
								default:
									goto IL_05c5;
								}
								if (name == "<=")
								{
									goto IL_058a;
								}
							}
						}
						goto IL_05c5;
					}
				}
				return false;
			}
			if (pvfSection.Name == "check dungeon type incount")
			{
				unsupported.Add(pvfSection.Name);
				return false;
			}
			unsupported.Add("predicate:" + pvfSection.Name);
			return false;
			IL_0570:
			if (!(name == "!="))
			{
				goto IL_05c5;
			}
			flag2 = num != num3;
			goto IL_05c8;
			IL_0597:
			flag2 = num > num3;
			goto IL_05c8;
			IL_05c5:
			flag2 = false;
			goto IL_05c8;
			IL_058a:
			flag2 = num <= num3;
			goto IL_05c8;
			IL_0542:
			if (name == "=<")
			{
				goto IL_058a;
			}
			if (name == "=>")
			{
				goto IL_05a1;
			}
			goto IL_05c5;
			IL_0560:
			if (name == ">=")
			{
				goto IL_05a1;
			}
			goto IL_05c5;
			IL_05a1:
			flag2 = num >= num3;
			goto IL_05c8;
			IL_05c8:
			if (!flag2)
			{
				return false;
			}
			continue;
			IL_05ae:
			flag2 = num == num3;
			goto IL_05c8;
		}
		if (!hasEvent && !(value.Name == "initial"))
		{
			if (value.Name == "on change symbol")
			{
				return trigger.Any((PvfSection s) => s.Name == value.Value);
			}
			return false;
		}
		return true;
	}

	private void Execute(IReadOnlyList<PvfSection> actions)
	{
		for (int i = 0; i < actions.Count; i++)
		{
			PvfSection pvfSection = actions[i];
			if ((IsInae && ExecuteInae(actions, ref i)) || (IsNabel && ExecuteNabel(actions, ref i)))
			{
				continue;
			}
			switch (pvfSection.Name)
			{
			case "set":
			{
				if (++i >= actions.Count)
				{
					unsupported.Add("set:truncated");
					break;
				}
				PvfSection pvfSection2 = actions[i];
				int[] integers = pvfSection2.Integers;
				if (integers != null && integers.Length == 1)
				{
					int value = integers[0];
					SetSymbol(pvfSection2.Name, value);
				}
				else if (++i < actions.Count)
				{
					string name3 = actions[i].Name;
					integers = actions[i].Integers;
					int num4;
					if (integers == null || integers.Length != 1)
					{
						num4 = ((i + 1 < actions.Count) ? Symbol(actions[++i].Name) : 0);
					}
					else
					{
						int num5 = integers[0];
						num4 = num5;
					}
					int num6 = num4;
					bool flag;
					switch (name3)
					{
					case "+":
					case "-":
					case "sub":
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (flag)
					{
						SetSymbol(pvfSection2.Name, checked((name3 == "+") ? (Symbol(pvfSection2.Name) + num6) : (Symbol(pvfSection2.Name) - num6)));
					}
					else
					{
						unsupported.Add("operator:" + name3);
					}
				}
				else
				{
					unsupported.Add("set:truncated");
				}
				break;
			}
			case "assign":
				if (i + 2 < actions.Count && actions[i + 1].Values.Count == 0 && actions[i + 2].Values.Count == 0)
				{
					SetSymbol(actions[++i].Name, Symbol(actions[++i].Name));
				}
				else
				{
					unsupported.Add("assign:truncated");
				}
				break;
			case "sub":
				if (i + 2 < actions.Count && actions[i + 1].Values.Count == 0 && actions[i + 2].Values.Count == 0)
				{
					string name = actions[++i].Name;
					string name2 = actions[++i].Name;
					SetSymbol(name, checked(Symbol(name) - Symbol(name2)));
				}
				else
				{
					unsupported.Add("sub:truncated");
				}
				break;
			case "sub max":
				CalculateSymbolInterval(actions, ref i, subtractFromMaximum: true);
				break;
			case "sum":
				CalculateSymbolInterval(actions, ref i, subtractFromMaximum: false);
				break;
			case "set dungeon state":
				SetDungeonState(pvfSection.Integers.FirstOrDefault(), pvfSection.Values.LastOrDefault()?.Text ?? "");
				break;
			case "reserve dungeon state":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 2)
				{
					int item = integers[0];
					int num = integers[1];
					if (num >= 0)
					{
						string text = pvfSection.Values.FirstOrDefault((PvfToken t) => t.Text != null)?.Text;
						if (text != null && text.Length > 0)
						{
							timers[(-1, item)] = new Timer(nowMilliseconds + (long)num * 1000L, text, null, 0L);
							break;
						}
					}
				}
				unsupported.Add(pvfSection.Name);
				break;
			}
			case "set timer":
			{
				int[] integers = pvfSection.Integers;
				checked
				{
					if (integers != null && integers.Length == 3)
					{
						int kind = integers[0];
						int key = integers[1];
						int num2 = integers[2];
						if (num2 >= 0)
						{
							SetTimer(kind, key, nowMilliseconds + unchecked((long)num2) * 1000L);
							goto IL_09c7;
						}
					}
					unsupported.Add(pvfSection.Name);
					goto IL_09c7;
				}
			}
			case "set timer value symbol":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 2)
				{
					int kind2 = integers[0];
					int key3 = integers[1];
					if (i + 1 < actions.Count && actions[i + 1].Values.Count == 0)
					{
						if (!SetTimerValueFromSymbol(kind2, key3, actions[++i].Name))
						{
							unsupported.Add(pvfSection.Name);
						}
						break;
					}
				}
				unsupported.Add(pvfSection.Name);
				break;
			}
			case "send raid set timer":
				if (pvfSection.Integers.Length == 4)
				{
					effects.Add(new Effect(pvfSection.Name, pvfSection.Values.ToArray()));
				}
				else
				{
					unsupported.Add("action:" + pvfSection.Name);
				}
				break;
			case "reset timer":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 2)
				{
					int item2 = integers[0];
					int item3 = integers[1];
					timers.Remove((item2, item3));
				}
				Revision++;
				break;
			}
			case "location state":
			case "set location state":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int key2 = integers[0];
					locationStates[key2] = pvfSection.Values.LastOrDefault()?.Text ?? "";
				}
				else
				{
					unsupported.Add(pvfSection.Name);
				}
				Revision++;
				break;
			}
			case "reserve new object in":
			case "place new object in":
				foreach (string item4 in from t in pvfSection.Values
					where t.Text != null
					select t.Text)
				{
					objects[item4] = "live";
				}
				Revision++;
				break;
			case "place object":
				foreach (string item5 in from t in pvfSection.Values
					where t.Text != null
					select t.Text)
				{
					objects[item5] = "live";
					events.Enqueue(new Event("on place object", 0, 0, item5));
				}
				Revision++;
				break;
			case "attack object":
				foreach (string item6 in from t in pvfSection.Values
					where t.Text != null
					select t.Text)
				{
					if (objects.ContainsKey(item6))
					{
						events.Enqueue(new Event("on attack object", 0, 0, item6));
					}
				}
				Revision++;
				break;
			case "upgrade object":
				foreach (string item7 in from t in pvfSection.Values
					where t.Text != null
					select t.Text)
				{
					if (objects.ContainsKey(item7))
					{
						events.Enqueue(new Event("on upgrade object", 0, 0, item7));
					}
				}
				Revision++;
				break;
			case "delete object":
			case "remove object":
				foreach (string item8 in from t in pvfSection.Values
					where t.Text != null
					select t.Text)
				{
					objects.Remove(item8);
				}
				Revision++;
				break;
			case "create random monster":
			case "reserve create monster":
			case "reserve delete monster":
			case "move random monster":
			case "awake random dragon":
			case "create monster":
			case "delete monster":
			case "move monster":
			case "increase bakal anger":
				if (!ExecuteWorld(pvfSection))
				{
					unsupported.Add("action:" + pvfSection.Name);
				}
				break;
			case "add bakal raid buff":
				effects.Add(new Effect(pvfSection.Name, pvfSection.Values.ToArray()));
				Revision++;
				break;
			case "increase bakall anger":
			case "increase coin limit":
			case "add coin limit":
			case "increase bakar anger":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num3 = integers[0];
					if ((pvfSection.Name == "increase bakall anger" || pvfSection.Name == "increase bakar anger") && num3 > 0)
					{
						num3 = SquadFriendly.ScaleGaugePenaltyInt(num3);
					}
					SetSymbol(pvfSection.Name, Symbol(pvfSection.Name) + num3);
				}
				else
				{
					unsupported.Add(pvfSection.Name);
				}
				break;
			}
			case "clear phase":
				ClearPhase();
				effects.Add(new Effect(pvfSection.Name, pvfSection.Values.ToArray()));
				break;
			case "fail phase":
				if (SquadFriendly.BlocksWipeFailure)
				{
					break;
				}
				Failed = true;
				Revision++;
				effects.Add(new Effect(pvfSection.Name, pvfSection.Values.ToArray()));
				break;
			case "kick out dungeon":
			case "kick out dungeon no penalty":
			case "move last bakal dungeon":
				effects.Add(new Effect(pvfSection.Name, pvfSection.Values.ToArray())
				{
					AtMilliseconds = nowMilliseconds
				});
				Revision++;
				break;
			case "giveup dungeon":
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int a = integers[0];
					Dispatch(new Event("on giveup dungeon", a));
				}
				else
				{
					unsupported.Add(pvfSection.Name);
				}
				break;
			}
			default:
				{
					if (!ExecuteMistMu(pvfSection) && !ExecuteMistLifecycle(pvfSection) && !ExecuteMistBeast(actions, ref i) && !ExecuteMistBuff(actions, ref i))
					{
						unsupported.Add("action:" + pvfSection.Name);
					}
					break;
				}
				IL_09c7:
				Revision++;
				break;
			}
		}
	}

	private void SetSymbol(string name, int value)
	{
		if (SquadFriendly.BlocksWipeFailure && name == "bakal anger")
		{
			value = Math.Min(value, BakalAngerSafeCap());
		}
		if (symbols.GetValueOrDefault(name) != value || !symbols.ContainsKey(name))
		{
			symbols[name] = value;
			Revision++;
			events.Enqueue(new Event("on change symbol", 0, 0, name));
		}
	}

	private void SetDungeonState(int dungeon, string state)
	{
		if (!dungeonStates.ContainsKey(dungeon) || state.Length == 0)
		{
			unsupported.Add("dungeon-state");
		}
		else if (!(dungeonStates[dungeon] == state))
		{
			dungeonStates[dungeon] = state;
			Revision++;
			events.Enqueue(new Event("on change dungeon state", dungeon));
		}
	}

	private InaeState CaptureInae()
	{
		return new InaeState(inaeObjects.Values.Select((InaeObject o) => o with
		{
			Damage = o.Damage.ToDictionary()
		}).ToArray(), inaeSerial, inaeIntrusions, inaeCoins, inaePenalty, inaeOccupancy.ToDictionary(), inaePenaltyClocks.ToDictionary(), inaePlague.Order().ToArray(), inaeRotation)
		{
			PausedMilliseconds = inaePaused,
			StartedMilliseconds = inaeStarted,
			Encounters = inaeEncounters.Values.Select((InaeEncounter e) => e with
			{
				Monsters = e.Monsters.ToArray(),
				Dead = e.Dead.ToArray()
			}).ToArray()
		};
	}

	private void RestoreInae(InaeState? state)
	{
		if (IsInae != ((object)state != null))
		{
			throw new InvalidDataException("Missing or unexpected Inae checkpoint");
		}
		if ((object)state == null)
		{
			return;
		}
		if (state.Serial < 0 || state.Intrusions < 0 || state.CoinsGranted < 0 || state.PenaltySeconds < 0 || state.Occupancy.Any((KeyValuePair<int, int> p) => !rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == p.Key) || p.Value < 0) || state.Objects.Select((InaeObject inaeObject) => inaeObject.Id).Distinct().Count() != state.Objects.Length)
		{
			throw new InvalidDataException("Invalid Inae checkpoint");
		}
		InaeObject[] array = state.Objects;
		foreach (InaeObject o in array)
		{
			bool flag = !InaeRules.Objects.TryGetValue(o.Id, out PvfInaeCatalog.ObjectRule value) || o.Generation <= 0 || o.Generation > state.Serial || o.Hp < 0 || o.Hp > value.StaticHp;
			if (!flag)
			{
				int rigidityPercent = o.RigidityPercent;
				bool flag2 = ((rigidityPercent < 0 || rigidityPercent > 100) ? true : false);
				flag = flag2;
			}
			if (flag || (o.Dead && o.Hp != 0L) || (o.Placed && !rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == o.Location)) || o.Damage.Any((KeyValuePair<long, long> p) => p.Key <= 0 || p.Value < 0))
			{
				throw new InvalidDataException("Invalid Inae object checkpoint");
			}
			inaeObjects.Add(o.Id, o with
			{
				Damage = o.Damage.ToDictionary()
			});
		}
		foreach (KeyValuePair<int, int> item in state.Occupancy)
		{
			inaeOccupancy.Add(item.Key, item.Value);
		}
		foreach (KeyValuePair<int, long> penaltyClock in state.PenaltyClocks)
		{
			inaePenaltyClocks.Add(penaltyClock.Key, penaltyClock.Value);
		}
		inaePlague.UnionWith(state.PlagueLocations);
		inaeSerial = state.Serial;
		inaeIntrusions = state.Intrusions;
		inaeCoins = state.CoinsGranted;
		inaePenalty = state.PenaltySeconds;
		inaeRotation = state.Rotation;
		inaePaused = state.PausedMilliseconds;
		inaeStarted = state.StartedMilliseconds;
		InaeEncounter[] encounters = state.Encounters;
		foreach (InaeEncounter encounter in encounters)
		{
			PvfModernRaidCatalog.Location location = rules.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == encounter.Location);
			if ((object)location == null || encounter.Generation <= 0 || encounter.Generation > inaeSerial || encounter.Monsters.Length == 0 || encounter.Monsters.Any((int m) => !location.CreatableObjectIds.Contains(m)) || encounter.Dead.Any((int i) => i < 0 || i >= encounter.Monsters.Length) || encounter.Dead.Distinct().Count() != encounter.Dead.Length || !inaeEncounters.TryAdd(encounter.Location, encounter with
			{
				Monsters = encounter.Monsters.ToArray(),
				Dead = encounter.Dead.ToArray()
			}))
			{
				throw new InvalidDataException("Invalid Inae encounter checkpoint");
			}
		}
	}

	private void AdvanceInaeClock(long elapsed)
	{
		if (!IsInae || Cleared || Failed || elapsed <= 0)
		{
			return;
		}
		int? inaeTimeLimitSeconds;
		checked
		{
			if (Symbol("pause timer") != 0)
			{
				inaePaused += elapsed;
				return;
			}
			if (Symbol("is boss spawned") == 0)
			{
				SetSymbol("boss upgrade level", (int)Math.Min(Symbol("boss spawn time"), unchecked(checked(nowMilliseconds - inaeStarted) / 1000)));
			}
			foreach (PvfInaeCatalog.ObjectRule value2 in InaeRules.Objects.Values)
			{
				PvfInaeCatalog.Group obj = InaeRules.GroupFor(value2.Id);
				if ((object)obj == null || !obj.PenaltyGroups.Contains(Symbol("penalty group")) || !inaeObjects.TryGetValue(value2.Id, out InaeObject value) || !value.Placed || value.Dead || (!obj.OccupyPenalty && inaeOccupancy.GetValueOrDefault(value.Location) != 0))
				{
					inaePenaltyClocks.Remove(value2.Type);
					continue;
				}
				long num = inaePenaltyClocks.GetValueOrDefault(value2.Type) + elapsed;
				long num2 = unchecked((long)obj.IntervalSeconds) * 1000L;
				int rawPenalty = (int)unchecked(num / num2) * obj.PenaltySeconds;
				inaePenalty += SquadFriendly.ScaleGaugePenaltyInt(rawPenalty);
				inaePenaltyClocks[value2.Type] = unchecked(num % num2);
			}
			inaeTimeLimitSeconds = rules.InaeTimeLimitSeconds;
		}
		if (inaeTimeLimitSeconds.HasValue && !SquadFriendly.BlocksWipeFailure)
		{
			int valueOrDefault = SquadFriendly.EffectiveRaidDurationSeconds(inaeTimeLimitSeconds.GetValueOrDefault());
			if (valueOrDefault > 0 && nowMilliseconds - inaeStarted - inaePaused + (long)inaePenalty * 1000L >= (long)valueOrDefault * 1000L)
			{
				Failed = true;
				Revision++;
			}
		}
	}

	private long? NextInaeDue()
	{
		if (!IsInae || Cleared || Failed)
		{
			return null;
		}
		return checked(nowMilliseconds + 1000);
	}

	public bool ClearInaePlague(int location)
	{
		if (!IsInae || Cleared || Failed || !inaePlague.Remove(location))
		{
			return false;
		}
		Revision++;
		return true;
	}

	public void AddInaePenalty(int seconds)
	{
		if (!IsInae || seconds < 0)
		{
			throw new InvalidDataException("Invalid Inae penalty");
		}
		checked
		{
			inaePenalty += seconds;
		}
		Revision++;
	}

	public void SetInaeOccupancy(IReadOnlyDictionary<int, int> occupancy)
	{
		if (!IsInae || occupancy.Any((KeyValuePair<int, int> p) => !rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == p.Key) || p.Value < 0))
		{
			throw new InvalidDataException("Invalid Inae occupancy");
		}
		KeyValuePair<int, int>[] array = inaeOccupancy.Where((KeyValuePair<int, int> p) => p.Value > 0 && occupancy.GetValueOrDefault(p.Key) == 0).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<int, int> keyValuePair = array[num];
			if (inaePlague.Contains(keyValuePair.Key) && inaeEncounters.TryGetValue(keyValuePair.Key, out InaeEncounter value))
			{
				inaeEncounters[keyValuePair.Key] = value with
				{
					Generation = ++inaeSerial,
					Dead = Array.Empty<int>()
				};
			}
		}
		inaeOccupancy.Clear();
		foreach (KeyValuePair<int, int> item in occupancy)
		{
			inaeOccupancy[item.Key] = item.Value;
		}
		Revision++;
	}

	public bool KillInaeObject(string id)
	{
		if (!IsInae || Cleared || Failed || !inaeObjects.TryGetValue(id, out InaeObject value) || !value.Placed || value.Dead)
		{
			return false;
		}
		PvfInaeCatalog.ObjectRule objectRule = InaeRules.Objects[id];
		PvfInaeCatalog.Group obj = InaeRules.GroupFor(id);
		inaeObjects[id] = value with
		{
			Dead = true,
			Hp = 0L
		};
		checked
		{
			if ((object)obj != null)
			{
				inaeIntrusions += ((rules.Symbols.Ids.GetValueOrDefault(id) == Symbol("enchanced sub boss")) ? obj.EnhancedIntrusions : obj.Intrusions);
			}
			SetSymbol("intrusion", inaeIntrusions);
			objects[id] = "dead";
		}
		Revision++;
		Dispatch(new Event("on kill object in", 0, 0, id));
		string sharedHp = objectRule.SharedHp;
		if (sharedHp != null && inaeObjects.TryGetValue(sharedHp, out InaeObject value2) && !value2.Dead)
		{
			KillInaeObject(sharedHp);
		}
		return true;
	}

	public bool ReportInaeDamage(long character, string id, long generation, long cumulative)
	{
		if (!IsInae || character <= 0 || cumulative < 0 || !inaeObjects.TryGetValue(id, out InaeObject value) || !value.Placed || value.Dead || value.Generation != generation)
		{
			return false;
		}
		if (cumulative == 0L)
		{
			return true;
		}
		long prev = value.Damage.GetValueOrDefault(character);
		long delta = (cumulative < prev) ? cumulative : (cumulative - prev);
		Dictionary<long, long> dictionary = value.Damage.ToDictionary();
		dictionary[character] = cumulative;
		long remainingHp = Math.Max(0L, value.Hp - Math.Min(value.Hp, delta));
		if (remainingHp <= 1L && delta > 0L)
		{
			remainingHp = 0L;
		}
		inaeObjects[id] = value with
		{
			Damage = dictionary,
			Hp = remainingHp
		};
		string sharedHp = InaeRules.Objects[id].SharedHp;
		if (sharedHp != null && inaeObjects.TryGetValue(sharedHp, out InaeObject value2))
		{
			inaeObjects[sharedHp] = value2 with
			{
				Hp = inaeObjects[id].Hp
			};
		}
		Revision++;
		return true;
	}

	public void ResetInaeCharacterDamage(long character)
	{
		if (!IsInae || character <= 0)
		{
			return;
		}
		bool changed = false;
		foreach (string key in inaeObjects.Keys.ToArray())
		{
			InaeObject obj = inaeObjects[key];
			if (obj.Damage.ContainsKey(character))
			{
				Dictionary<long, long> next = obj.Damage.ToDictionary();
				next.Remove(character);
				inaeObjects[key] = obj with
				{
					Damage = next
				};
				changed = true;
			}
		}
		if (changed)
		{
			Revision++;
		}
	}

	public bool SpendInaeIntrusion()
	{
		if (!IsInae || Cleared || Failed || inaeIntrusions <= 0)
		{
			return false;
		}
		inaeIntrusions--;
		SetSymbol("intrusion", inaeIntrusions);
		Revision++;
		return true;
	}

	public bool ReportInaeRigidity(string id, int percent, int nativeState)
	{
		bool flag = !IsInae;
		if (!flag)
		{
			bool flag2 = ((percent < 0 || percent > 100) ? true : false);
			flag = flag2;
		}
		if (flag || !inaeObjects.TryGetValue(id, out InaeObject value) || !value.Placed || value.Dead)
		{
			return false;
		}
		inaeObjects[id] = value with
		{
			RigidityPercent = percent,
			RigidityNativeState = nativeState
		};
		Revision++;
		return true;
	}

	public void RestoreInaeObject(string id, bool hp, bool rigidity)
	{
		if (!IsInae || !inaeObjects.TryGetValue(id, out InaeObject value) || !value.Placed || value.Dead)
		{
			throw new InvalidDataException("No live Inae object to restore");
		}
		inaeObjects[id] = value with
		{
			Hp = (hp ? InaeRules.Objects[id].StaticHp : value.Hp),
			Damage = (hp ? new Dictionary<long, long>() : value.Damage),
			RigidityPercent = ((!rigidity) ? value.RigidityPercent : 0)
		};
		Revision++;
	}

	public bool SpendInaeAirship(int location)
	{
		if (!IsInae || rules.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == location)?.Type != "STATHMOS" || Symbol("stathmos") <= 0)
		{
			return false;
		}
		SetSymbol("stathmos", 0);
		Drain();
		return true;
	}

	public void RefundInaeMove(bool stock, bool airship, int source)
	{
		if (!IsInae || (stock & airship))
		{
			throw new InvalidDataException("Invalid Inae move refund");
		}
		if (stock)
		{
			inaeIntrusions++;
			SetSymbol("intrusion", inaeIntrusions);
		}
		if (airship)
		{
			SetSymbol("stathmos", 1);
			locationStates[source] = "cleared";
			foreach (PvfModernRaidCatalog.Rule item in rules.Rules.Where((PvfModernRaidCatalog.Rule r) => r.Trigger.Any((PvfSection s) => s.Name == "stathmos")))
			{
				foreach (PvfSection item2 in item.Behavior.Where((PvfSection s) => s.Name == "set timer" && s.Integers.Length == 3))
				{
					timers.Remove((item2.Integers[0], item2.Integers[1]));
				}
			}
		}
		Revision++;
		Drain();
	}

	public bool KillInaeEncounter(int location, long generation, int index)
	{
		if (!inaeEncounters.TryGetValue(location, out InaeEncounter value) || value.Generation != generation || index < 0 || index >= value.Monsters.Length || value.Dead.Contains(index))
		{
			return false;
		}
		InaeEncounter inaeEncounter = value with { };
		int[] dead = value.Dead;
		int num = 0;
		int[] array = new int[1 + dead.Length];
		ReadOnlySpan<int> readOnlySpan = new ReadOnlySpan<int>(dead);
		readOnlySpan.CopyTo(new Span<int>(array).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		array[num] = index;
		inaeEncounter = inaeEncounter with { Dead = array };
		value = inaeEncounter;
		inaeEncounters[location] = value;
		Revision++;
		if (value.Dead.Length == value.Monsters.Length)
		{
			inaePlague.Remove(location);
			locationStates[location] = "cleared";
			Dispatch(new Event("on clear location", location));
		}
		return true;
	}

	private void CreateInaeEncounter(int location)
	{
		PvfModernRaidCatalog.Location source = rules.Locations.Single((PvfModernRaidCatalog.Location l) => l.Index == location);
		if (source.CreatableObject == null || !InaeRules.Objects.TryGetValue(source.CreatableObject, out PvfInaeCatalog.ObjectRule value) || source.CreatableObjectIds.Length == 0)
		{
			throw new InvalidDataException("Inae location has no authored encounter");
		}
		int[] monsters = (from _ in Enumerable.Range(0, value.Count)
			select source.CreatableObjectIds[Choose(source.CreatableObjectIds.Length)]).ToArray();
		inaeEncounters[location] = new InaeEncounter(location, ++inaeSerial, monsters, Array.Empty<int>());
		locationStates[location] = "open";
		Revision++;
	}

	private bool ExecuteInae(IReadOnlyList<PvfSection> actions, ref int index)
	{
		PvfSection pvfSection = actions[index];
		switch (pvfSection.Name)
		{
		case "place new object in":
		case "reserve new object in":
			foreach (string item in from t in pvfSection.Values
				where t.Text != null
				select t.Text)
			{
				PvfInaeCatalog.ObjectRule objectRule = InaeRules.Objects[item];
				bool flag = pvfSection.Name == "place new object in";
				int num5;
				int num6;
				if (flag && inaeObjects.TryGetValue(item, out InaeObject value2) && !value2.Placed && !value2.Dead)
				{
					num5 = (objectRule.Locations.Contains(value2.Location) ? 1 : 0);
					if (num5 != 0)
					{
						num6 = inaeObjects[item].Location;
						goto IL_030b;
					}
				}
				else
				{
					num5 = 0;
				}
				num6 = ((objectRule.Locations.Length != 0) ? objectRule.Locations[NextInaeRandom() % (uint)objectRule.Locations.Length] : 0);
				goto IL_030b;
				IL_030b:
				int location3 = num6;
				InaeObject value3 = ((num5 != 0) ? inaeObjects[item] with
				{
					Placed = true
				} : new InaeObject(item, location3, ++inaeSerial, flag, Dead: false, objectRule.StaticHp));
				inaeObjects[item] = value3;
				objects[item] = (flag ? "live" : "reserved");
				if (flag)
				{
					events.Enqueue(new Event("on place object", 0, 0, item));
				}
			}
			Revision++;
			return true;
		case "delete object":
		case "remove object":
			foreach (string item2 in from t in pvfSection.Values
				where t.Text != null
				select t.Text)
			{
				if (inaeObjects.TryGetValue(item2, out InaeObject value))
				{
					inaeObjects[item2] = value with
					{
						Placed = false
					};
				}
				objects.Remove(item2);
			}
			Revision++;
			return true;
		case "check object state":
			return false;
		case "weekly rotation symbol":
			if (++index < actions.Count)
			{
				int[] integers = actions[index].Integers;
				if (integers != null && integers.Length == 1)
				{
					int num3 = integers[0];
					if (num3 > 0 && index + num3 < actions.Count)
					{
						string name = actions[index].Name;
						string[] array = (from s in actions.Skip(index + 1).Take(num3)
							select s.Name).ToArray();
						int num4 = Array.IndexOf(array, "sponger");
						if (num4 < 0)
						{
							throw new InvalidDataException("Observed Inae rotation boss is absent from current PVF");
						}
						SetSymbol(name, rules.Symbols.Ids[array[((inaeRotation + num4) % num3 + num3) % num3]]);
						index += num3;
						return true;
					}
				}
			}
			throw new InvalidDataException("Invalid Inae weekly rotation");
		case "add coin limit":
		{
			int[] integers = pvfSection.Integers;
			if (integers != null && integers.Length == 1)
			{
				int num7 = integers[0];
				if (num7 >= 0)
				{
					checked
					{
						inaeCoins += num7;
					}
					Revision++;
					return true;
				}
			}
			throw new InvalidDataException("Invalid Inae coin grant");
		}
		case "piper action":
		{
			int penaltySeconds = InaeRules.Objects["piper summoned mon"].PenaltySeconds;
			checked
			{
				inaePenalty += inaePlague.Count * penaltySeconds;
				events.Enqueue(new Event("on piper summon"));
			}
			Revision++;
			return true;
		}
		case "piper summon mon":
		{
			if (inaeObjects.TryGetValue("piper", out InaeObject piper))
			{
				PvfModernRaidCatalog.Location location2 = rules.Locations.SingleOrDefault((PvfModernRaidCatalog.Location l) => l.Index == piper.Location);
				if ((object)location2 != null)
				{
					int[] integers = (pvfSection.Values.Any((PvfToken t) => t.Text == "opposite") ? location2.OppositeLocations : location2.MovableLocations);
					foreach (int num2 in integers)
					{
						if (inaePlague.Add(num2))
						{
							CreateInaeEncounter(num2);
						}
					}
				}
			}
			Revision++;
			return true;
		}
		case "spawn monster at location":
		{
			int[] integers = pvfSection.Integers;
			if (integers != null && integers.Length == 1)
			{
				int location = integers[0];
				CreateInaeEncounter(location);
				return true;
			}
			throw new InvalidDataException("Invalid Inae spawn location");
		}
		case "min stackable limit":
		case "min coin refill":
		case "notify location":
		case "reset stackable limit count":
			effects.Add(new Effect("inae " + pvfSection.Name, pvfSection.Values.ToArray())
			{
				AtMilliseconds = nowMilliseconds
			});
			Revision++;
			return true;
		default:
			return false;
		}
	}

	private uint NextInaeRandom()
	{
		randomState ^= randomState << 13;
		randomState ^= randomState >> 17;
		randomState ^= randomState << 5;
		return randomState;
	}

	public long SelectInaePlayer(IReadOnlyList<long> characters)
	{
		if (!IsInae || characters.Count == 0)
		{
			throw new InvalidDataException("No Inae players");
		}
		Revision++;
		return characters[Choose(characters.Count)];
	}

	private bool? MatchInae(PvfSection section)
	{
		if (section.Name != "check object state")
		{
			return null;
		}
		string[] array = (from t in section.Values
			where t.Text != null
			select t.Text).ToArray();
		if (array != null && array.Length == 2)
		{
			string key = array[0];
			if (array[1] == "live")
			{
				int[] integers = section.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num = integers[0];
					InaeObject value;
					return (inaeObjects.TryGetValue(key, out value) && value.Placed && !value.Dead) == (num != 0);
				}
			}
		}
		throw new InvalidDataException("Unsupported Inae object condition");
	}

	private bool ExecuteMistLifecycle(PvfSection action)
	{
		if (rules.RaidId != 11 || !MistLifecycleActions.Contains(action.Name))
		{
			return false;
		}
		int[] integers;
		if (action.Name == "add remain time")
		{
			integers = action.Integers;
			if (integers == null || integers.Length != 1 || integers[0] < 0)
			{
				goto IL_00ac;
			}
		}
		if (!(action.Name == "spawn asrahan monster"))
		{
			goto IL_0079;
		}
		integers = action.Integers;
		if (integers != null && integers.Length == 1)
		{
			int num = integers[0];
			if (num >= 1 && num <= 5)
			{
				goto IL_0079;
			}
		}
		goto IL_00ac;
		IL_00ad:
		int num2;
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2;
			switch (action.Name)
			{
			case "return to village":
			case "reset revival time":
			case "reset retry dungeon time":
			case "init divine beast":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2 && action.Values.Count != 0;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid authored Mist lifecycle action");
		}
		effects.Add(new Effect(action.Name, action.Values.ToArray())
		{
			AtMilliseconds = nowMilliseconds
		});
		Revision++;
		return true;
		IL_00ac:
		num2 = 1;
		goto IL_00ad;
		IL_0079:
		if (action.Name == "return to village from dungeon")
		{
			integers = action.Integers;
			num2 = ((integers == null || integers.Length != 1 || integers[0] <= 0) ? 1 : 0);
		}
		else
		{
			num2 = 0;
		}
		goto IL_00ad;
	}

	internal Effect[] TakeMistLifecycleEffects()
	{
		if (rules.RaidId != 11)
		{
			return Array.Empty<Effect>();
		}
		Effect[] array = effects.Where((Effect e) => MistLifecycleActions.Contains(e.Name) || e.Name == "mist beast earned").ToArray();
		if (array.Length != 0)
		{
			effects.RemoveAll((Effect e) => MistLifecycleActions.Contains(e.Name) || e.Name == "mist beast earned");
			Revision++;
		}
		return array;
	}

	private bool ExecuteMistBeast(IReadOnlyList<PvfSection> actions, ref int index)
	{
		if (rules.RaidId != 11 || actions[index].Name != "update divine beast")
		{
			return false;
		}
		if (index + 3 < actions.Count && actions[index + 1].Values.Count == 0 && actions[index + 2].Values.Count == 0)
		{
			int[] integers = actions[index + 3].Integers;
			if (integers != null && integers.Length == 1 && integers[0] > 0)
			{
				string name = actions[index + 1].Name;
				string name2 = actions[index + 2].Name;
				string name3 = actions[index + 3].Name;
				int num = actions[index + 3].Integers[0];
				index += 3;
				bool flag = !name3.EndsWith(" hp", StringComparison.Ordinal) || name2 != name3 + " backup";
				if (!flag)
				{
					bool flag2;
					switch (name)
					{
					case "sun":
					case "snow":
					case "wind":
					case "lightning":
					case "rain":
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
					throw new InvalidDataException("Mist beast operands are outside current COS");
				}
				string text = name3;
				string type = text.Substring(0, text.Length - 3);
				int num2 = Symbol(type + " max hp");
				int num3 = Symbol(name2);
				int num4 = Symbol(name3);
				if (num2 <= 0)
				{
					num2 = Symbol("monster max hp");
				}
				if (num2 <= 0 || num3 < 0 || num4 < 0 || num3 > num2 || num4 > num2)
				{
					return true;
				}
				if ((num2 - num4) / num <= (num2 - num3) / num)
				{
					return true;
				}
				PvfModernRaidCatalog.Dungeon dungeon = rules.Dungeons.Single((PvfModernRaidCatalog.Dungeon d) => d.Type == type);
				int bits = rules.Symbols.Ids[type + " charge"];
				int num5 = Symbol(name);
				if ((num5 < 0 || num5 > 4) ? true : false)
				{
					throw new InvalidDataException("Invalid current Mist element");
				}
				effects.Add(new Effect("mist beast earned", new PvfToken[3]
				{
					new PvfToken(0, dungeon.Index),
					new PvfToken(0, bits),
					new PvfToken(0, num5)
				})
				{
					AtMilliseconds = nowMilliseconds
				});
				Revision++;
				return true;
			}
		}
		throw new InvalidDataException("Invalid Mist beast operands");
	}

	private bool ExecuteMistBuff(IReadOnlyList<PvfSection> actions, ref int index)
	{
		if (rules.RaidId == 11)
		{
			PvfMistRaidBuffCatalog buffs = rules.MistBuffs;
			if (buffs != null)
			{
				if (actions[index].Name == "init asrahan buff group")
				{
					if (actions[index].Values.Count != 0)
					{
						throw new InvalidDataException("Invalid Mist buff group initialization operand");
					}
					string[] array = (from @group in Enumerable.Range(0, 6)
						select "floor1 buff group" + @group).ToArray();
					int[][] source = (from @group in Enumerable.Range(0, 6)
						select (from buff in ((@group < 3) ? buffs.Active : buffs.Passive).Values
							where buff.Group == @group
							orderby buff.Id
							select buff.Id).ToArray()).ToArray();
					if (array.Any((string name) => !rules.Symbols.Ids.TryGetValue(name, out var value2) || value2 <= 0) || source.Any((int[] group) => group.Length == 0))
					{
						throw new InvalidDataException("Incomplete Mist first-floor buff groups or symbols");
					}
					int[] array2 = source.Select((int[] group) => group[Choose(group.Length)]).ToArray();
					for (int num = 0; num < array.Length; num++)
					{
						SetSymbol(array[num], array2[num]);
					}
					return true;
				}
				if (actions[index].Name != "init floor1 active buff count")
				{
					return false;
				}
				if (index + 1 >= actions.Count || actions[index + 1].Name != "floor1 active buff count" || actions[index + 1].Values.Count != 0)
				{
					throw new InvalidDataException("Invalid Mist captain usage count operand");
				}
				if (buffs.Active.TryGetValue(Symbol("floor1 active buff"), out PvfMistRaidBuffCatalog.Buff value))
				{
					int? usageLimit = value.UsageLimit;
					if (usageLimit.HasValue && usageLimit.GetValueOrDefault() > 0)
					{
						SetSymbol(actions[++index].Name, value.UsageLimit.Value);
						return true;
					}
				}
				throw new InvalidDataException("Mist active selection has no current usage limit");
			}
		}
		return false;
	}

	private bool ExecuteMistMu(PvfSection action)
	{
		if (rules.RaidId != 11 || action.Name != "init asrahan mu hp lock")
		{
			return false;
		}
		if (action.Values.Count != 0 || rules.MistMuHpLocks == null)
		{
			throw new InvalidDataException("Mu HP lock initialization has no current COS vectors");
		}
		SetSymbol("mu hp lock", rules.MistMuHpLocks.ForPhase(Symbol("mu dungeon phase")).Count);
		return true;
	}

	internal void InitializeMistMuIdleClock()
	{
		if (rules.RaidId == 11 && !Cleared && !Failed && Symbol("floor") == 3 && Symbol("mu dungeon phase") == 1 && Symbol("mu dungeon battle state") == 0 && !timers.ContainsKey((42, 0)) && !timers.ContainsKey((43, 0)))
		{
			Dispatch(new Event("on change symbol", 0, 0, "mu dungeon battle state"));
		}
	}

	private PvfNabelCatalog.ObjectDefinition NabelDefinition(string id)
	{
		if (!NabelScript.Objects.TryGetValue(id, out PvfNabelCatalog.ObjectDefinition value))
		{
			throw new InvalidDataException("Unknown Nabel object " + id);
		}
		return value;
	}

	public static bool IsNabelField(int location)
	{
		if (location >= 100 && location <= 166)
		{
			return (location - 100) % 10 <= 6;
		}
		return false;
	}

	private static (int X, int Y) NabelXY(int location)
	{
		return (X: (location - 100) / 10, Y: (location - 100) % 10);
	}

	private static int NabelLocation(int x, int y)
	{
		return 100 + 10 * x + y;
	}

	private static IEnumerable<int> NabelField()
	{
		return Enumerable.Range(0, 7).SelectMany((int x) => from y in Enumerable.Range(0, 7)
			select NabelLocation(x, y));
	}

	public NabelState CaptureNabel()
	{
		return new NabelState((from o in nabelObjects.Values
			orderby o.Type
			select o with
			{
				Damage = o.Damage.ToArray(),
				PartySessionOffset = (o.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4],
				PartyLastReported = (o.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4]
			}).ToArray(), nabelMarkers.Order(StringComparer.Ordinal).ToArray(), nabelSavedMarkers.ToDictionary((KeyValuePair<string, int[]> p) => p.Key, (KeyValuePair<string, int[]> p) => p.Value.ToArray(), StringComparer.Ordinal), nabelHeat.Values.OrderBy((NabelHeat h) => h.Location).ToArray(), nabelAimable.Order().ToArray(), nabelBuffs.ToDictionary((KeyValuePair<string, int> p) => p.Key, (KeyValuePair<string, int> p) => p.Value, StringComparer.Ordinal), nabelRecent, nabelSerial, dreamRemainder)
		{
			GateKills = nabelGateKills,
			BuffSerial = nabelBuffSerial,
			LastBuff = nabelLastBuff,
			LastBuffParty = nabelLastBuffParty
		};
	}

	private void RestoreNabel(NabelState? saved)
	{
		if ((object)saved == null)
		{
			return;
		}
		bool flag = !IsNabel || saved.Serial < 0;
		if (!flag)
		{
			int num = saved.DreamRemainder;
			bool flag2 = ((num < 0 || num >= 1000) ? true : false);
			flag = flag2;
		}
		if (flag || saved.Objects.Any((NabelObject o) => !NabelScript.Objects.ContainsKey(o.Id) || o.Damage.Length != 4 || o.Generation <= 0 || o.Generation > saved.Serial) || saved.Objects.Select((NabelObject o) => o.Id).Distinct(StringComparer.Ordinal).Count() != saved.Objects.Length || saved.Markers.Any((string m) => !NabelScript.Markers.ContainsKey(m)) || saved.AimableParties.Any((byte p) => (p < 1 || p > 3) ? true : false) || saved.Heat.Any((NabelHeat h) =>
		{
			bool flag3 = !IsNabelField(h.Location);
			if (!flag3)
			{
				int level = h.Level;
				bool flag4 = ((level < 1 || level > 3) ? true : false);
				flag3 = flag4;
			}
			return flag3;
		}) || saved.BuffStock.Any((KeyValuePair<string, int> b) =>
		{
			PvfNabelCatalog? nabelRules = rules.NabelRules;
			PvfNabelCatalog.Buff value;
			return nabelRules == null || !nabelRules.Buffs.TryGetValue(b.Key, out value) || b.Value < 0 || b.Value > value.MaxStack;
		}))
		{
			throw new InvalidDataException("Invalid Nabel board checkpoint");
		}
		NabelObject[] array = saved.Objects;
		foreach (NabelObject nabelObject in array)
		{
			nabelObjects[nabelObject.Id] = nabelObject with
			{
				Damage = nabelObject.Damage.ToArray(),
				PartySessionOffset = (nabelObject.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4],
				PartyLastReported = (nabelObject.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4]
			};
		}
		nabelMarkers.UnionWith(saved.Markers);
		foreach (KeyValuePair<string, int[]> savedMarker in saved.SavedMarkers)
		{
			nabelSavedMarkers[savedMarker.Key] = savedMarker.Value.ToArray();
		}
		NabelHeat[] heat = saved.Heat;
		foreach (NabelHeat nabelHeat in heat)
		{
			this.nabelHeat[nabelHeat.Location] = nabelHeat;
		}
		nabelAimable.UnionWith(saved.AimableParties);
		foreach (KeyValuePair<string, int> item in saved.BuffStock)
		{
			nabelBuffs[item.Key] = item.Value;
		}
		RestoreGateKills(saved);
		nabelRecent = saved.Recent;
		nabelSerial = saved.Serial;
		dreamRemainder = saved.DreamRemainder;
		nabelBuffSerial = saved.BuffSerial;
		nabelLastBuff = saved.LastBuff;
		nabelLastBuffParty = saved.LastBuffParty;
	}

	public bool SetNabelParty(byte party, int location, int dungeon)
	{
		bool flag = Cleared || Failed || !IsNabel;
		if (!flag)
		{
			bool flag2 = ((party < 1 || party > 3) ? true : false);
			flag = flag2;
		}
		if (flag || location < 0 || dungeon < 0)
		{
			return false;
		}
		SetSymbol($"party{party} location", location);
		SetSymbol($"party{party} playing dungeon", dungeon);
		Drain();
		return true;
	}

	public void ActivateNabelParties(IReadOnlyCollection<byte> parties)
	{
		if (!Cleared && !Failed && IsNabel)
		{
			for (byte b = 1; b <= 3; b++)
			{
				SetSymbol($"is active party{b}", parties.Contains(b) ? 1 : 0);
			}
			SetSymbol("active party count", Enumerable.Count(parties, (byte p) => p >= 1 && p <= 3));
			Drain();
		}
	}

	public bool IsNabelLocked(int location)
	{
		if (IsNabel)
		{
			return Blocked(location);
		}
		return false;
	}

	public bool MeetNabelObject(byte party, string id)
	{
		bool flag = Cleared || Failed || !IsNabel;
		if (!flag)
		{
			bool flag2 = ((party < 1 || party > 3) ? true : false);
			flag = flag2;
		}
		if (flag || !nabelObjects.TryGetValue(id, out NabelObject value) || !value.Placed || value.Dead || (value.Battle && value.HoldingParty != party))
		{
			return false;
		}
		if (!value.Battle)
		{
			long[] offset = (value.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4];
			long[] lastReported = (value.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4];
			offset[party] = value.Damage[party];
			lastReported[party] = 0L;
			nabelObjects[id] = value with
			{
				Battle = true,
				HoldingParty = party,
				PartySessionOffset = offset,
				PartyLastReported = lastReported
			};
			Revision++;
		}
		Dispatch(new Event("on player meet object", 0, 0, id));
		return true;
	}

	public bool FailNabelHold(byte party, string id)
	{
		if (Cleared || Failed || !nabelObjects.TryGetValue(id, out NabelObject value) || !value.Battle || value.HoldingParty != party)
		{
			return false;
		}
		long[] offset = (value.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4];
		long[] lastReported = (value.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4];
		if (party < 4)
		{
			offset[party] = value.Damage[party];
			lastReported[party] = 0L;
		}
		nabelObjects[id] = value with
		{
			Battle = false,
			HoldingParty = 0,
			PartySessionOffset = offset,
			PartyLastReported = lastReported
		};
		Revision++;
		Dispatch(new Event("on hold fail", 0, 0, id));
		return true;
	}

	public bool KillNabelObject(byte party, string id)
	{
		if (Cleared || Failed || !nabelObjects.TryGetValue(id, out NabelObject value) || !value.Battle || value.HoldingParty != party || value.Dead || value.HpLock >= 0)
		{
			return false;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		// Normal PVF reacts to NA/AN form changes, not to intermediate deaths.
		// EL is different: the NA level-two rule itself places and upgrades EL.
		bool nextForm = NabelScript.Mode == "normal" && (id is "NA" or "AN") && value.Level < objectDefinition.MaxLevel;
		long[] array = value.Damage.ToArray();
		array[party] = Math.Max(array[party], objectDefinition.StaticHp - array.Sum() + array[party]);
		nabelObjects[id] = value with
		{
			Battle = false,
			HoldingParty = 0,
			Dead = !nextForm,
			// A new monster must not reuse the preceding form's kill receipt.
			Generation = nextForm ? checked(++nabelSerial) : value.Generation,
			Aim = false,
			ReadyAttack = false,
			Damage = array
		};
		foreach (int item in new int[4] { objectDefinition.HoldTk, objectDefinition.AttackTk, objectDefinition.AimTk, objectDefinition.AttackingTk }.Where((int t) => t != 0))
		{
			timers.Remove((item, item));
		}
		Revision++;
		effects.Add(new Effect("nabel kill", new PvfToken[2]
		{
			new PvfToken(6, 0, id),
			new PvfToken(0, party)
		})
		{
			AtMilliseconds = nowMilliseconds
		});
		if (nextForm)
		{
			Upgrade(id);
			Drain();
		}
		else
		{
			RememberGate(value);
			Dispatch(new Event("on kill object", 0, 0, id));
		}
		return true;
	}

	public bool ReportNabelDamage(byte party, string id, long total)
	{
		bool flag = Cleared || Failed;
		if (!flag)
		{
			bool flag2 = ((party < 1 || party > 3) ? true : false);
			flag = flag2;
		}
		if (flag || !nabelObjects.TryGetValue(id, out NabelObject value) || !value.Battle || value.HoldingParty != party)
		{
			return false;
		}
		long reported = (total == long.MinValue) ? long.MaxValue : Math.Abs(total);
		if (reported <= 0L)
		{
			return true;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		long[] offset = (value.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4];
		long[] lastReported = (value.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4];
		long prevParty = value.Damage[party];
		long prevOffset = offset[party];
		long prevReported = lastReported[party];
		if (reported < prevReported)
		{
			offset[party] = prevParty;
		}
		else if (offset[party] == 0L && prevReported == 0L && prevParty > 0L && reported < prevParty)
		{
			offset[party] = prevParty;
		}
		lastReported[party] = reported;
		long effectiveTotal;
		try
		{
			effectiveTotal = checked(offset[party] + reported);
		}
		catch (OverflowException)
		{
			effectiveTotal = long.MaxValue;
		}
		long lockFloor = LockFloor(value, objectDefinition);
		long otherParties = value.Damage.Where((long _, int i) => i != party).Sum();
		long val = Math.Max(0L, objectDefinition.StaticHp - lockFloor - otherParties);
		long num = Math.Clamp(effectiveTotal, prevParty, Math.Max(prevParty, val));
		if (value.HpLock < 0 && lockFloor == 0L && val > 0L && val - num <= 1L)
		{
			num = val;
		}
		if (num == prevParty && offset[party] == prevOffset && lastReported[party] == prevReported)
		{
			return true;
		}
		long[] array = value.Damage.ToArray();
		array[party] = num;
		nabelObjects[id] = value with
		{
			Damage = array,
			PartySessionOffset = offset,
			PartyLastReported = lastReported
		};
		Revision++;
		return true;
	}

	public bool UseNabelBuff(byte party, string type)
	{
		bool flag = Cleared || Failed || !IsNabel;
		if (!flag)
		{
			bool flag2 = ((party < 1 || party > 3) ? true : false);
			flag = flag2;
		}
		if (flag || nabelBuffs.GetValueOrDefault(type) <= 0)
		{
			return false;
		}
		nabelBuffs[type]--;
		nabelBuffSerial++;
		nabelLastBuff = type;
		nabelLastBuffParty = party;
		Revision++;
		effects.Add(new Effect("nabel buff", new PvfToken[2]
		{
			new PvfToken(6, 0, type),
			new PvfToken(0, party)
		})
		{
			AtMilliseconds = nowMilliseconds
		});
		return true;
	}

	private long LockFloor(NabelObject o, PvfNabelCatalog.ObjectDefinition definition)
	{
		if (o.HpLock < 0)
		{
			return 0L;
		}
		int[] array = (from l in definition.HpLocks
			where l.Level == o.Level
			select l.Hp).ToArray();
		return (o.HpLock < array.Length) ? array[o.HpLock] : 0;
	}

	private static string? NabelText(PvfSection section, int index = 0)
	{
		return (from t in section.Values
			where t.Text != null && t.Kind != 3
			select t.Text).ElementAtOrDefault(index);
	}

	private bool? MatchNabel(PvfSection section, Event value, ref bool hasEvent)
	{
		string name = section.Name;
		string text = NabelText(section);
		int value7;
		int value8;
		switch (name)
		{
		case "on player meet object":
		case "on place object":
		case "on attack object":
		case "on break hp lock":
		case "on hold fail":
		case "on kill object":
		case "on upgrade object":
			hasEvent = true;
			return value.Name == name && (text == null || value.Value == text);
		case "check not alive timer":
		{
			int[] integers = section.Integers;
			int value5;
			if (integers != null && integers.Length == 2)
			{
				int item = integers[0];
				int item2 = integers[1];
				value5 = ((!timers.ContainsKey((item, item2))) ? 1 : 0);
			}
			else
			{
				value5 = 0;
			}
			return (byte)value5 != 0;
		}
		case "is object level":
			if (text != null)
			{
				int[] integers = section.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num3 = integers[0];
					if (nabelObjects.TryGetValue(text, out NabelObject value6))
					{
						value7 = ((num3 < 0 || value6.Level == num3) ? 1 : 0);
						goto IL_024b;
					}
				}
			}
			value7 = 0;
			goto IL_024b;
		case "check object state":
		{
			string text2 = NabelText(section, 1);
			if (text != null && text2 != null)
			{
				int[] integers = section.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num4 = integers[0];
					return NabelHasState(text, text2) == (num4 != 0);
				}
			}
			return false;
		}
		case "is not max buff stack":
			if (text != null)
			{
				PvfNabelCatalog? nabelRules = rules.NabelRules;
				if (nabelRules != null && nabelRules.Buffs.TryGetValue(text, out PvfNabelCatalog.Buff value9))
				{
					value8 = ((nabelBuffs.GetValueOrDefault(text) < value9.MaxStack) ? 1 : 0);
					goto IL_02d5;
				}
			}
			value8 = 0;
			goto IL_02d5;
		default:
			{
				if (!name.StartsWith("trigger set : ", StringComparison.Ordinal))
				{
					return null;
				}
				hasEvent = true;
				if (text == null || !NabelScript.Objects.TryGetValue(text, out PvfNabelCatalog.ObjectDefinition value2))
				{
					return false;
				}
				nabelObjects.TryGetValue(text, out NabelObject value3);
				bool value4;
				int num2;
				switch (name)
				{
				case "trigger set : object attack condition":
					value4 = TimerEnd(value2.AttackTk) && (object)value3 != null && value3.Placed && !value3.Dead && !value3.Battle;
					break;
				case "trigger set : object reserved move time":
					value4 = TimerEnd(value2.PlaceTk) && (object)value3 != null;
					break;
				case "trigger set : object retry reserve time":
					value4 = TimerEnd(value2.RetryReserveTk) && (object)value3 != null;
					break;
				case "trigger set : siren head ready condition":
					value4 = TimerEnd(value2.AimTk) && (object)value3 != null && value3.Placed && !value3.Dead;
					break;
				case "trigger set : player holdable object":
					value4 = value.Name == "on player meet object" && value.Value == text && !timers.ContainsKey((value2.HoldTk, value2.HoldTk));
					break;
				case "trigger set : hold success":
					if (TimerEnd(value2.HoldTk) && (object)value3 != null)
					{
						int[] integers = section.Integers;
						if (integers != null && integers.Length == 1)
						{
							int num = integers[0];
							if (num >= 0)
							{
								num2 = ((value3.Level == num) ? 1 : 0);
								goto IL_04c4;
							}
						}
						num2 = 1;
					}
					else
					{
						num2 = 0;
					}
					goto IL_04c4;
				default:
					{
						value4 = false;
						break;
					}
					IL_04c4:
					value4 = (byte)num2 != 0;
					break;
				}
				return value4;
			}
			IL_02d5:
			return (byte)value8 != 0;
			IL_024b:
			return (byte)value7 != 0;
		}
		bool TimerEnd(int tk)
		{
			if (tk != 0 && value.Name == "check timer end" && value.A == tk)
			{
				return value.B == tk;
			}
			return false;
		}
	}

	private bool NabelHasState(string id, string state)
	{
		if (!nabelObjects.TryGetValue(id, out NabelObject value))
		{
			return false;
		}
		return state switch
		{
			"live" => value.Placed && !value.Dead, 
			"battle" => value.Battle, 
			"aim" => value.Aim, 
			"readyattack" => value.ReadyAttack, 
			"regenerating" => value.Regenerating, 
			_ => false, 
		};
	}

	private bool ExecuteNabel(IReadOnlyList<PvfSection> actions, ref int i)
	{
		PvfSection pvfSection = actions[i];
		string text = NabelText(pvfSection);
		switch (pvfSection.Name)
		{
		case "add buff usable count":
			if (text != null)
			{
				int[] integers = pvfSection.Integers;
				if (integers != null && integers.Length == 1)
				{
					int num3 = integers[0];
					PvfNabelCatalog? nabelRules = rules.NabelRules;
					if (nabelRules != null && nabelRules.Buffs.TryGetValue(text, out PvfNabelCatalog.Buff value5))
					{
						nabelBuffs[text] = Math.Clamp(nabelBuffs.GetValueOrDefault(text) + num3, 0, value5.MaxStack);
						Revision++;
					}
				}
			}
			return true;
		case "create new object":
		{
			string[] array = Names(pvfSection);
			foreach (string id4 in array)
			{
				Create(id4, placed: false);
			}
			return true;
		}
		case "place new object in":
		{
			string text3 = Choose(Names(pvfSection), random: false);
			if (text3 != null)
			{
				Create(text3, placed: true);
			}
			return true;
		}
		case "reserve new object in":
		{
			string text2 = Choose(Names(pvfSection), random: true);
			if (text2 != null)
			{
				Reserve(text2);
			}
			return true;
		}
		case "random level up or place new object":
			RandomLevelUpOrPlace(Names(pvfSection));
			return true;
		case "place object":
		{
			string[] array = Names(pvfSection);
			foreach (string id5 in array)
			{
				Move(id5);
			}
			return true;
		}
		case "place by save location":
		{
			string[] array = Names(pvfSection);
			foreach (string id3 in array)
			{
				PlaceBySavedLocation(id3);
			}
			return true;
		}
		case "l_formation":
			LFormation(Names(pvfSection));
			return true;
		case "upgrade object":
			foreach (string item in (from n in Names(pvfSection)
				select (!(n == "Recent")) ? n : nabelRecent).OfType<string>())
			{
				Upgrade(item);
			}
			return true;
		case "attack object":
		{
			string[] array = Names(pvfSection);
			foreach (string id7 in array)
			{
				Attack(id7);
			}
			return true;
		}
		case "aim object":
		{
			string[] array = Names(pvfSection);
			foreach (string id2 in array)
			{
				Aim(id2);
			}
			return true;
		}
		case "ready attack object":
		{
			string[] array = Names(pvfSection);
			foreach (string id in array)
			{
				ReadyAttack(id);
			}
			return true;
		}
		case "leave object":
			if (text != null)
			{
				Leave(text);
			}
			return true;
		case "remove object":
		{
			string[] array = Names(pvfSection);
			foreach (string id6 in array)
			{
				Remove(id6);
			}
			return true;
		}
		case "place marker":
			if (text != null && NabelScript.Markers.ContainsKey(text))
			{
				nabelMarkers.Add(text);
				Revision++;
			}
			return true;
		case "remove marker":
			if (text != null && nabelMarkers.Remove(text))
			{
				Revision++;
			}
			return true;
		case "save marker location":
		{
			if (text != null && NabelScript.Markers.TryGetValue(text, out PvfNabelCatalog.Marker value))
			{
				nabelSavedMarkers[text] = value.FixLocations.ToArray();
			}
			return true;
		}
		case "notify object":
			Revision++;
			return true;
		case "banish player":
			if (text != null)
			{
				Banish(text, NabelText(pvfSection, 1) ?? "normal nightmare");
			}
			return true;
		case "inc clear count":
		{
			if (text != null && nabelObjects.TryGetValue(text, out NabelObject value4) && value4.Battle)
			{
				effects.Add(new Effect("nabel clear count", new PvfToken[2]
				{
					new PvfToken(6, 0, text),
					new PvfToken(0, value4.HoldingParty)
				})
				{
					AtMilliseconds = nowMilliseconds
				});
			}
			return true;
		}
		case "get object timer":
		{
			string name = NabelOperand(actions, ref i);
			if (text != null && nabelObjects.ContainsKey(text) && NabelText(pvfSection, 1) == "hold remain")
			{
				int holdTk = NabelDefinition(text).HoldTk;
				long num = (timers.TryGetValue((holdTk, holdTk), out Timer value2) ? Math.Max(0L, (value2.Due - nowMilliseconds + 999) / 1000) : 0);
				SetSymbol(name, checked((int)num));
			}
			return true;
		}
		case "modify object timer":
		{
			int num4 = Symbol(NabelOperand(actions, ref i));
			if (text == null || !nabelObjects.ContainsKey(text))
			{
				return true;
			}
			int holdTk3 = NabelDefinition(text).HoldTk;
			checked
			{
				if (NabelText(pvfSection, 1) == "hold cleanup" && num4 <= 0)
				{
					timers.Remove((holdTk3, holdTk3));
				}
				else if (holdTk3 != 0 && num4 >= 0)
				{
					SetTimer(holdTk3, holdTk3, nowMilliseconds + unchecked((long)num4) * 1000L);
				}
			}
			Revision++;
			return true;
		}
		case "init hp lock":
		{
			// These two PVF operands are constants, not mutable raid symbols.
			int hpLock = NabelOperand(actions, ref i) switch
			{
				"const value 0" => 0,
				"const value 1" => 1,
				string symbol => Symbol(symbol)
			};
			if (text != null && nabelObjects.TryGetValue(text, out NabelObject value6))
			{
				nabelObjects[text] = value6 with
				{
					HpLock = TracksNabelGates && text == "NA" && value6.Level == 2 ? RemainingLocks(hpLock) : hpLock
				};
				Revision++;
			}
			return true;
		}
		case "break hp lock":
		{
			if (text != null && nabelObjects.TryGetValue(text, out NabelObject value3) && value3.HpLock >= 0)
			{
				nabelObjects[text] = value3 with
				{
					HpLock = TracksNabelGates && text == "NA" && value3.Level == 2 ? Math.Min(value3.HpLock, RemainingLocks(1)) : value3.HpLock - 1
				};
				Revision++;
				events.Enqueue(new Event("on break hp lock", 0, 0, text));
			}
			return true;
		}
		case "start aim":
		case "end aim":
			foreach (byte item2 in from n in Names(pvfSection)
				select n switch
				{
					"Party1" => (byte)1, 
					"Party2" => (byte)2, 
					"Party3" => (byte)3, 
					_ => (byte)0, 
				} into p
				where p > 0
				select p)
			{
				if ((pvfSection.Name == "start aim") ? nabelAimable.Add(item2) : nabelAimable.Remove(item2))
				{
					Revision++;
				}
			}
			return true;
		case "behavior set : hold object":
		{
			if (text != null && NabelScript.Objects.TryGetValue(text, out PvfNabelCatalog.ObjectDefinition value7) && value7.HoldTk != 0)
			{
				int[] integers = pvfSection.Integers;
				int num6;
				if (integers != null && integers.Length == 1)
				{
					int num5 = integers[0];
					num6 = num5;
				}
				else
				{
					num6 = -1;
				}
				int level = num6;
				checked
				{
					SetTimer(value7.HoldTk, value7.HoldTk, nowMilliseconds + unchecked((long)PvfNabelCatalog.ObjectDefinition.ByLevel(value7.HoldTv, level)) * 1000L);
				}
				Revision++;
			}
			return true;
		}
		case "behavior set : object ready":
			if (text != null)
			{
				ReadyAttack(text);
			}
			return true;
		case "behavior set : object aim and ready":
			if (text != null)
			{
				int holdTk2 = NabelDefinition(text).HoldTk;
				if (holdTk2 != 0)
				{
					timers.Remove((holdTk2, holdTk2));
				}
				Aim(text);
				ReadyAttack(text);
			}
			return true;
		case "behavior set : siren head aim":
			if (text != null)
			{
				Aim(text);
			}
			return true;
		case "behavior set : object attack timer done":
			if (text != null)
			{
				int attackTk = NabelDefinition(text).AttackTk;
				if (attackTk != 0)
				{
					timers.Remove((attackTk, attackTk));
				}
				Revision++;
			}
			return true;
		case "behavior set : object regen":
			if (text != null)
			{
				Regenerate(text);
			}
			return true;
		case "behavior set : object reserve move":
			if (text != null)
			{
				int[] integers = pvfSection.Integers;
				ReserveMove(text, integers != null && integers.Length == 1 && integers[0] == 1);
			}
			return true;
		default:
			return false;
		}
	}

	private static string NabelOperand(IReadOnlyList<PvfSection> actions, ref int i)
	{
		if (++i >= actions.Count || actions[i].Values.Count != 0)
		{
			throw new InvalidDataException("Nabel object timer/lock action requires a symbol operand");
		}
		return actions[i].Name;
	}

	private static string[] Names(PvfSection section)
	{
		return (from t in section.Values
			where t.Text != null && t.Kind != 3
			select t.Text).ToArray();
	}

	private string? Choose(string[] names, bool random)
	{
		string[] array = names.Where((string n) => NabelScript.Objects.ContainsKey(n) && (!nabelObjects.TryGetValue(n, out NabelObject value) || (value.Dead && !value.Placed && !value.Reserved && !value.Regenerating))).ToArray();
		if (random || names.Length > 1)
		{
			array = array.Where((string n) => names.Length == 1 || !NabelDefinition(n).Is("no random gen")).ToArray();
		}
		if (array.Length == 0)
		{
			return null;
		}
		if (array.Length != 1)
		{
			return array[Choose(array.Length)];
		}
		return array[0];
	}

	private NabelObject Create(string id, bool placed, int? level = null, int? location = null)
	{
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		int? num = level;
		int num2;
		if (!num.HasValue)
		{
			string createLevelReference = objectDefinition.CreateLevelReference;
			num2 = ((createLevelReference != null && nabelObjects.TryGetValue(createLevelReference, out NabelObject value)) ? value.Level : objectDefinition.StartingLevel);
		}
		else
		{
			num2 = num.GetValueOrDefault();
		}
		int requested = num2;
		NabelObject nabelObject = new NabelObject(id, objectDefinition.Type, objectDefinition.Level(requested), checked(++nabelSerial));
		if (placed)
		{
			int? location2 = location ?? Place(objectDefinition, objectDefinition.OnCreate, null);
			nabelObject = nabelObject with
			{
				Location = location2,
				Placed = location2.HasValue
			};
			nabelRecent = id;
		}
		nabelObjects[id] = nabelObject;
		Revision++;
		if (nabelObject.Placed)
		{
			events.Enqueue(new Event("on place object", 0, 0, id));
		}
		return nabelObject;
	}

	private void Reserve(string id)
	{
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		int num = Symbol("reserve level creating object");
		if (num > 0)
		{
			SetSymbol("reserve level creating object", 0);
		}
		if (!objectDefinition.Is("gen require field player") || Enumerable.Range(1, 3).Any((int p) => Symbol($"party{p} location") >= 100))
		{
			int? location = Place(objectDefinition, objectDefinition.OnCreate, null);
			if (location.HasValue)
			{
				checked
				{
					long value = nowMilliseconds + unchecked((long)Math.Max(0, objectDefinition.CreateTv)) * 1000L;
					nabelObjects[id] = new NabelObject(id, objectDefinition.Type, objectDefinition.Level((num > 0) ? num : objectDefinition.StartingLevel), ++nabelSerial)
					{
						Location = location,
						Reserved = true,
						ReservedDue = value
					};
				}
				Revision++;
			}
		}
	}

	private void CompleteReservations()
	{
		NabelObject[] array = (from o in nabelObjects.Values
			where o.Reserved && o.ReservedDue <= nowMilliseconds
			orderby o.ReservedDue, o.Type
			select o).ToArray();
		foreach (NabelObject nabelObject in array)
		{
			nabelObjects[nabelObject.Id] = nabelObject with
			{
				Reserved = false,
				ReservedDue = null,
				Placed = true
			};
			nabelRecent = nabelObject.Id;
			Revision++;
			events.Enqueue(new Event("on place object", 0, 0, nabelObject.Id));
		}
	}

	private long? NextReservationDue()
	{
		return (from o in nabelObjects.Values
			where o.Reserved
			select o.ReservedDue).Min();
	}

	private void Move(string id)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject value) && !value.Reserved)
		{
			PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
			int? num = Place(objectDefinition, (objectDefinition.OnMove.Length != 0) ? objectDefinition.OnMove : objectDefinition.OnCreate, value.Location);
			nabelObjects[id] = value with
			{
				Generation = value.Dead ? checked(++nabelSerial) : value.Generation,
                Damage = value.Dead ? new long[4] : value.Damage,
				PartySessionOffset = value.Dead ? new long[4] : ((value.PartySessionOffset is { Length: 4 } moveOff) ? moveOff : new long[4]),
				PartyLastReported = value.Dead ? new long[4] : ((value.PartyLastReported is { Length: 4 } moveLast) ? moveLast : new long[4]),
                PreviousLocation = (value.Location ?? value.PreviousLocation),
                Location = (num ?? value.Location ?? value.PreviousLocation),
				Placed = (num ?? value.Location ?? value.PreviousLocation).HasValue,
				Dead = false,
				Regenerating = false,
				Battle = false,
				HoldingParty = 0,
				Aim = false,
				ReadyAttack = false
			};
			nabelRecent = id;
			Revision++;
			events.Enqueue(new Event("on place object", 0, 0, id));
		}
	}

	private void PlaceBySavedLocation(string id)
	{
		int[] array = (from l in nabelSavedMarkers.Values.SelectMany((int[] v) => v)
			where !Occupied(l, id)
			select l).Order().ToArray();
		int? num = ((array.Length == 0) ? ((int?)null) : new int?(array[Choose(array.Length)]));
		if (nabelObjects.ContainsKey(id))
		{
			Move(id);
			return;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		string id2 = id;
		int? location = num ?? Place(objectDefinition, objectDefinition.OnCreate, null);
		Create(id2, placed: true, null, location);
	}

	private void LFormation(string[] names)
	{
		string[] array = names.Where((string n) => NabelScript.Objects.ContainsKey(n)).ToArray();
		if (array.Length == 0)
		{
			return;
		}
		int[][] array2 = new int[2][]
		{
			new int[4] { 100, 106, 160, 166 },
			new int[4] { 106, 100, 166, 160 }
		};
		int[] array3 = array2[Choose(array2.Length)];
		for (int num = 0; num < array.Length; num++)
		{
			int num2 = array3[num % array3.Length];
			if (!nabelObjects.TryGetValue(array[num], out NabelObject value) || !value.Placed || value.Dead)
			{
				string id = array[num];
				int? location = (Occupied(num2, array[num]) ? ((int?)null) : new int?(num2));
				Create(id, placed: true, null, location);
			}
		}
	}

	private void RandomLevelUpOrPlace(string[] names)
	{
		string[] array = names.Where((string n) => nabelObjects.TryGetValue(n, out NabelObject value) && value.Placed && !value.Dead && value.Level < NabelDefinition(n).MaxLevel).ToArray();
		string[] array2 = names.Where((string n) => NabelScript.Objects.ContainsKey(n) && !NabelDefinition(n).Is("no random gen") && (!nabelObjects.TryGetValue(n, out NabelObject value) || (!value.Placed && !value.Reserved))).ToArray();
		if (array.Length != 0)
		{
			Upgrade(array[Choose(array.Length)]);
		}
		else if (array2.Length != 0)
		{
			string id = array2[Choose(array2.Length)];
			Create(id, placed: true, (NabelScript.GraspingLevelUp > 0) ? new int?(1) : ((int?)null));
		}
	}

	private void Upgrade(string id)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject value))
		{
			PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
			if (value.Level < objectDefinition.MaxLevel)
			{
				nabelObjects[id] = value with
				{
					Level = value.Level + 1,
					HpLock = -1,
					Damage = new long[4],
					PartySessionOffset = new long[4],
					PartyLastReported = new long[4]
				};
				Revision++;
				events.Enqueue(new Event("on upgrade object", 0, 0, id));
			}
		}
	}

	private void Aim(string id)
	{
		if (!nabelObjects.TryGetValue(id, out NabelObject value) || !value.Placed || value.Dead)
		{
			return;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		int? aimTarget = value.Location;
		int[] aimRules = objectDefinition.AimRules;
		foreach (int key in aimRules)
		{
			if (!NabelScript.Groups.TryGetValue(key, out PvfNabelCatalog.ObjectGroup value2))
			{
				continue;
			}
			if (value2.Members.Any((string m) => m.StartsWith("Party", StringComparison.Ordinal)))
			{
				byte[] array = (from m in value2.Members
					select m switch
					{
						"Party1" => (byte)1, 
						"Party2" => (byte)2, 
						"Party3" => (byte)3, 
						_ => (byte)0, 
					} into p
					where p > 0 && nabelAimable.Contains(p) && IsNabelField(Symbol($"party{p} location"))
					select p).ToArray();
				aimTarget = ((array.Length == 0) ? ((int?)null) : new int?(Symbol($"party{array[Choose(array.Length)]} location")));
			}
			else
			{
				aimTarget = ((!value2.Members.Contains("Myself")) ? value2.Members.Select((string m) => nabelObjects.GetValueOrDefault(m)).FirstOrDefault((NabelObject m) => (object)m != null && m.Placed && !m.Dead)?.Location : value.Location);
			}
			break;
		}
		nabelObjects[id] = value with
		{
			Aim = aimTarget.HasValue,
			AimTarget = aimTarget
		};
		checked
		{
			if (objectDefinition.AimTk != 0 && objectDefinition.AimTv > 0 && aimTarget.HasValue)
			{
				SetTimer(objectDefinition.AimTk, objectDefinition.AimTk, nowMilliseconds + unchecked((long)objectDefinition.AimTv) * 1000L);
			}
		}
		Revision++;
	}

	private void ReadyAttack(string id)
	{
		if (!nabelObjects.TryGetValue(id, out NabelObject value) || !value.Placed || value.Dead)
		{
			return;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		int num;
		if (!value.Attacked)
		{
			int? firstAttackTv = objectDefinition.FirstAttackTv;
			if (firstAttackTv.HasValue)
			{
				int valueOrDefault = firstAttackTv.GetValueOrDefault();
				num = valueOrDefault;
				goto IL_0060;
			}
		}
		num = PvfNabelCatalog.ObjectDefinition.ByLevel(objectDefinition.AttackTv, value.Level);
		goto IL_0060;
		IL_0060:
		int num2 = num;
		nabelObjects[id] = value with
		{
			ReadyAttack = true
		};
		checked
		{
			if (objectDefinition.AttackTk != 0 && num2 > 0)
			{
				SetTimer(objectDefinition.AttackTk, objectDefinition.AttackTk, nowMilliseconds + unchecked((long)num2) * 1000L);
			}
		}
		Revision++;
	}

	private void Attack(string id)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject value) && !value.Dead)
		{
			PvfNabelCatalog.ObjectDefinition definition = NabelDefinition(id);
			int num = value.AimTarget ?? value.Location.GetValueOrDefault();
			int[] array = AttackArea(definition, value.Level, num);
			int[] array2 = array;
			foreach (int num2 in array2)
			{
				PvfNabelCatalog.Marker valueOrDefault = NabelScript.Markers.GetValueOrDefault("heat");
				int level = Math.Min(valueOrDefault?.MaxLevel ?? 3, (nabelHeat.TryGetValue(num2, out NabelHeat value2) ? value2.Level : 0) + 1);
				checked
				{
					nabelHeat[num2] = new NabelHeat(num2, level, nowMilliseconds + unchecked((long)(valueOrDefault?.DecayTime ?? 60)) * 1000L);
				}
			}
			nabelObjects[id] = value with
			{
				Attacked = true,
				Aim = false,
				ReadyAttack = false
			};
			Revision++;
			List<Effect> list = effects;
			List<PvfToken> list2 = new List<PvfToken>();
			list2.Add(new PvfToken(6, 0, id));
			list2.Add(new PvfToken(0, num));
			list2.AddRange(array.Select((int l) => new PvfToken(0, l)));
			list.Add(new Effect("nabel attack", list2.ToArray())
			{
				AtMilliseconds = nowMilliseconds
			});
			events.Enqueue(new Event("on attack object", 0, 0, id));
		}
	}

	private static int[] AttackArea(PvfNabelCatalog.ObjectDefinition definition, int level, int center)
	{
		if (definition.OnAttack.Length == 0 || !IsNabelField(center))
		{
			return Array.Empty<int>();
		}
		PvfNabelCatalog.PlacingRule rule = definition.OnAttack[Math.Clamp(level, 0, definition.OnAttack.Length - 1)];
		(int, int) tuple = NabelXY(center);
		int cx = tuple.Item1;
		int cy = tuple.Item2;
		int radius = ((rule.Operand.Length < 2) ? 1 : rule.Operand[1]);
		return NabelField().Where((int l) =>
		{
			(int X, int Y) tuple2 = NabelXY(l);
			int item = tuple2.X;
			int item2 = tuple2.Y;
			int num = Math.Abs(item - cx);
			int num2 = Math.Abs(item2 - cy);
			return rule.Op switch
			{
				"cross_burst" => (num == 0 || num2 == 0) && num + num2 <= radius, 
				"diagonal_burst" => num == num2 && num <= radius, 
				"cross_diagonal_burst" => Math.Max(num, num2) <= radius, 
				"xy_beam" => num == 0 || num2 == 0, 
				_ => false, 
			};
		}).ToArray();
	}

	private void Leave(string id)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject value))
		{
			nabelObjects[id] = value with
			{
				PreviousLocation = (value.Location ?? value.PreviousLocation),
				Location = null,
				Placed = false,
				Aim = false,
				ReadyAttack = false
			};
			Revision++;
		}
	}

	private void Remove(string id)
	{
		if (!nabelObjects.Remove(id, out NabelObject value))
		{
			return;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		foreach (int item in new int[6] { objectDefinition.HoldTk, objectDefinition.AttackTk, objectDefinition.AimTk, objectDefinition.AttackingTk, objectDefinition.PlaceTk, objectDefinition.RetryReserveTk }.Where((int t) => t != 0))
		{
			timers.Remove((item, item));
		}
		if (nabelRecent == id)
		{
			nabelRecent = null;
		}
		effects.Add(new Effect("nabel remove", new PvfToken[2]
		{
			new PvfToken(6, 0, id),
			new PvfToken(0, value.Type)
		})
		{
			AtMilliseconds = nowMilliseconds
		});
		Revision++;
	}

	private void Banish(string id, string kind)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject value) && value.Battle)
		{
			effects.Add(new Effect("nabel banish", new PvfToken[3]
			{
				new PvfToken(6, 0, id),
				new PvfToken(0, value.HoldingParty),
				new PvfToken(6, 0, kind)
			})
			{
				AtMilliseconds = nowMilliseconds
			});
			PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
			if (objectDefinition.HoldTk != 0)
			{
				timers.Remove((objectDefinition.HoldTk, objectDefinition.HoldTk));
			}
			long[] banishOffset = (value.PartySessionOffset is { Length: 4 } off) ? off.ToArray() : new long[4];
			long[] banishLast = (value.PartyLastReported is { Length: 4 } last) ? last.ToArray() : new long[4];
			if (value.HoldingParty is >= 1 and <= 3)
			{
				banishOffset[value.HoldingParty] = value.Damage[value.HoldingParty];
				banishLast[value.HoldingParty] = 0L;
			}
			nabelObjects[id] = value with
			{
				Battle = false,
				HoldingParty = 0,
				PartySessionOffset = banishOffset,
				PartyLastReported = banishLast
			};
			Revision++;
		}
	}

	private void Regenerate(string id)
	{
		if (!nabelObjects.TryGetValue(id, out NabelObject value))
		{
			return;
		}
		PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
		foreach (int item in new int[4] { objectDefinition.AimTk, objectDefinition.AttackTk, objectDefinition.AttackingTk, objectDefinition.HoldTk }.Where((int t) => t != 0))
		{
			timers.Remove((item, item));
		}
		nabelObjects[id] = value with
		{
			Regenerating = true,
			Dead = true,
			Placed = false,
			PreviousLocation = (value.Location ?? value.PreviousLocation),
			Location = null,
			Battle = false,
			HoldingParty = 0,
			Aim = false,
			ReadyAttack = false,
			Damage = new long[4],
			PartySessionOffset = new long[4],
			PartyLastReported = new long[4]
		};
		int val = PvfNabelCatalog.ObjectDefinition.ByLevel(objectDefinition.RegenTv, value.Level);
		checked
		{
			if (objectDefinition.PlaceTk != 0)
			{
				SetTimer(objectDefinition.PlaceTk, objectDefinition.PlaceTk, nowMilliseconds + unchecked((long)Math.Max(0, val)) * 1000L);
			}
		}
		Revision++;
	}

	private void ReserveMove(string id, bool leave)
	{
		if (nabelObjects.TryGetValue(id, out NabelObject _))
		{
			PvfNabelCatalog.ObjectDefinition objectDefinition = NabelDefinition(id);
			if (objectDefinition.AttackTk != 0)
			{
				timers.Remove((objectDefinition.AttackTk, objectDefinition.AttackTk));
			}
			if (leave)
			{
				Leave(id);
			}
			nabelObjects[id] = nabelObjects[id] with
			{
				Regenerating = false,
				ReadyAttack = false
			};
			checked
			{
				if (objectDefinition.PlaceTk != 0)
				{
					SetTimer(objectDefinition.PlaceTk, objectDefinition.PlaceTk, nowMilliseconds + unchecked((long)Math.Max(0, objectDefinition.PlaceTv)) * 1000L);
				}
			}
			Revision++;
		}
	}

	private bool Occupied(int location, string except)
	{
		return nabelObjects.Values.Any((NabelObject o) => o.Id != except && o.Location == location && (o.Placed || o.Reserved) && !o.Dead);
	}

	private bool Blocked(int location)
	{
		return nabelMarkers.Any((string m) => NabelScript.Markers.TryGetValue(m, out PvfNabelCatalog.Marker value) && value.FixLocations.Contains(location));
	}

	private int? Place(PvfNabelCatalog.ObjectDefinition definition, PvfNabelCatalog.PlacingRule[] rules, int? current)
	{
		foreach (PvfNabelCatalog.PlacingRule rule in rules)
		{
			int[] array = (from l in Candidates(definition, rule, current)
				where IsNabelField(l) && !Occupied(l, definition.Id) && l != current && (!Blocked(l) || (rule.Op == "random_preset" && rule.Locations.Length == 1))
				select l).Distinct().Order().ToArray();
			if (array.Length != 0)
			{
				return array[Choose(array.Length)];
			}
		}
		return null;
	}

	private IEnumerable<int> Candidates(PvfNabelCatalog.ObjectDefinition definition, PvfNabelCatalog.PlacingRule rule, int? current)
	{
		int min = ((rule.Operand.Length >= 1) ? rule.Operand[0] : 0);
		int max = ((rule.Operand.Length >= 2) ? rule.Operand[1] : min);
		switch (rule.Op)
		{
		case "random_preset":
		case "fix":
			return Pool();
		case "veto_plane":
		{
			(int X, int Y)[] anchors2 = Group().Select(NabelXY).ToArray();
			return Pool().Where((int l) =>
			{
				var (x, y) = NabelXY(l);
				return anchors2.All(((int X, int Y) a) => a.X != x && a.Y != y);
			});
		}
		case "distance":
		{
			int[] anchors = Group();
			if (anchors.Length == 0)
			{
				return Array.Empty<int>();
			}
			int lo = Math.Min(min, max);
			int hi = Math.Max(min, max);
			return from l in NabelField()
				where anchors.Any((int a) => Distance(a, l) >= lo && Distance(a, l) <= hi)
				select l;
		}
		case "prev_distance":
		{
			int[] anchors3 = PreviousGroup();
			if (anchors3.Length == 0)
			{
				return Array.Empty<int>();
			}
			return from l in NabelField()
				where anchors3.Any((int a) => Distance(a, l) >= min && Distance(a, l) <= max)
				select l;
		}
		case "straight_distance":
		{
			int[] anchors4 = Group();
			if (anchors4.Length == 0)
			{
				return Array.Empty<int>();
			}
			return from l in NabelField()
				where anchors4.Any((int a) =>
				{
					(int X, int Y) tuple = NabelXY(a);
					int item = tuple.X;
					int item2 = tuple.Y;
					(int X, int Y) tuple2 = NabelXY(l);
					int item3 = tuple2.X;
					int item4 = tuple2.Y;
					int num = Distance(a, l);
					return (item == item3 || item2 == item4) && num >= Math.Min(min, max) && num <= Math.Max(min, max);
				})
				select l;
		}
		case "mirror_xy":
			return Group().Select((int l) =>
			{
				var (num, num2) = NabelXY(l);
				return NabelLocation(6 - num, 6 - num2);
			});
		case "mirror_plane":
			return Group().SelectMany((int l) =>
			{
				var (num, num2) = NabelXY(l);
				return new int[2]
				{
					NabelLocation(6 - num, num2),
					NabelLocation(num, 6 - num2)
				};
			});
		default:
			return Array.Empty<int>();
		}
		static int Distance(int a, int b)
		{
			var (num, num2) = NabelXY(a);
			var (num3, num4) = NabelXY(b);
			return Math.Max(Math.Abs(num - num3), Math.Abs(num2 - num4));
		}
		int[] Group()
		{
			int? compareGroup = rule.CompareGroup;
			if (compareGroup.HasValue)
			{
				int valueOrDefault = compareGroup.GetValueOrDefault();
				if (NabelScript.Groups.TryGetValue(valueOrDefault, out PvfNabelCatalog.ObjectGroup group))
				{
					return (from m in @group.Members
						select nabelObjects.GetValueOrDefault(m) into o
						where (object)o != null && o.Location.HasValue && (@group.MemberStatus == null || (@group.MemberStatus == "live" && o.Placed && !o.Dead) || (@group.MemberStatus == "battle" && o.Battle))
						select o.Location.Value).ToArray();
				}
			}
			return Array.Empty<int>();
		}
		IEnumerable<int> Pool()
		{
			if (rule.Locations.Length == 0)
			{
				return NabelField();
			}
			return rule.Locations;
		}
		int[] PreviousGroup()
		{
			int? compareGroup = rule.CompareGroup;
			if (compareGroup.HasValue)
			{
				int valueOrDefault = compareGroup.GetValueOrDefault();
				if (NabelScript.Groups.TryGetValue(valueOrDefault, out PvfNabelCatalog.ObjectGroup value))
				{
					return value.Members.Select((string m) => nabelObjects.GetValueOrDefault(m)?.PreviousLocation ?? nabelObjects.GetValueOrDefault(m)?.Location).OfType<int>().ToArray();
				}
			}
			return Array.Empty<int>();
		}
	}

	private long? NextNabelDue()
	{
		if (!IsNabel || Cleared || Failed)
		{
			return null;
		}
		long? num = NextReservationDue();
		if (nabelHeat.Count != 0)
		{
			num = Min(num, nabelHeat.Values.Min((NabelHeat h) => h.ExpiresMilliseconds));
		}
		int num2 = Symbol("dream gauge per second");
		checked
		{
			if (num2 > 0 && symbols.ContainsKey("dream gauge") && Symbol("dream gauge") > 0)
			{
				if (SquadFriendly.Enabled)
				{
					double scale = SquadFriendly.EffectiveGaugeScale;
					if (scale > 0.0)
					{
						long ms = Math.Max(1L, (long)Math.Ceiling((1000L - (long)dreamRemainder) / (num2 * scale)));
						num = Min(num, nowMilliseconds + ms);
					}
				}
				else
				{
					num = Min(num, nowMilliseconds + unchecked(checked(1000L - unchecked((long)dreamRemainder) + num2 - 1) / num2));
				}
			}
			return num;
		}
		static long? Min(long? a, long b)
		{
			return (!a.HasValue) ? b : Math.Min(a.Value, b);
		}
	}

	private void AdvanceNabelClock(long elapsed)
	{
		if (!IsNabel || elapsed <= 0 || Cleared || Failed)
		{
			return;
		}
		int num = Symbol("dream gauge per second");
		NabelHeat[] array;
		checked
		{
			if (num > 0 && symbols.ContainsKey("dream gauge") && Symbol("dream gauge") > 0)
			{
				long units = SquadFriendly.Enabled
					? (long)Math.Round(elapsed * (double)num * SquadFriendly.EffectiveGaugeScale)
					: elapsed * num;
				long num2 = units + dreamRemainder;
				dreamRemainder = unchecked((int)(num2 % 1000));
				if (num2 >= 1000)
				{
					int floor = SquadFriendly.BlocksWipeFailure ? 1 : 0;
					SetSymbol("dream gauge", Math.Max(floor, Symbol("dream gauge") - (int)unchecked(num2 / 1000)));
				}
			}
			array = this.nabelHeat.Values.Where((NabelHeat h) => h.ExpiresMilliseconds <= nowMilliseconds).ToArray();
		}
		foreach (NabelHeat nabelHeat in array)
		{
			this.nabelHeat.Remove(nabelHeat.Location);
			Revision++;
		}
		CompleteReservations();
	}

	private long? NextDue()
	{
		return timers.Values.Where((Timer t) => !t.PausedAt.HasValue).Select((Func<Timer, long?>)((Timer t) => t.Due)).Concat(((IEnumerable<WorldReservation>)worldReservations).Select((Func<WorldReservation, long?>)((WorldReservation r) => r.DueMilliseconds)))
			.Append(NextAngerDue())
			.Append(NextNabelDue())
			.Append(NextInaeDue())
			.Min();
	}

	private int Choose(int count)
	{
		if (count <= 0)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		randomState ^= randomState << 13;
		randomState ^= randomState >> 17;
		randomState ^= randomState << 5;
		return (int)(randomState % (uint)count);
	}

	private bool ExecuteWorld(PvfSection action)
	{
		int[] integers = action.Integers;
		string[] array = (from t in action.Values
			where t.Text != null
			select t.Text).ToArray();
		switch (action.Name)
		{
		case "create monster":
			if (integers != null && integers.Length == 1)
			{
				int location = integers[0];
				if (array != null && array.Length == 1)
				{
					string name = array[0];
					return SpawnWorldMonster(location, name);
				}
			}
			break;
		case "reserve create monster":
		{
			if (integers == null || integers.Length != 1)
			{
				break;
			}
			int num2 = integers[0];
			if (num2 < 0 || array == null || array.Length != 1)
			{
				break;
			}
			string text = array[0];
			int[] array2 = (from l in rules.Locations
				where l.CreatableMonsters.Contains(text, StringComparer.Ordinal) && !worldMonsters.ContainsKey(l.Index) && !worldReservations.Any((WorldReservation r) => r.Kind == "create" && r.Location == l.Index)
				select l.Index).Order().ToArray();
			if (array2.Length == 0)
			{
				return true;
			}
			checked
			{
				worldReservations.Add(new WorldReservation("create", array2[Choose(array2.Length)], text, nowMilliseconds + unchecked((long)num2) * 1000L, 0L));
			}
			Revision++;
			return true;
		}
		case "reserve delete monster":
		{
			if (integers == null || integers.Length != 1)
			{
				break;
			}
			int num3 = integers[0];
			if (num3 < 0 || array == null || array.Length != 1)
			{
				break;
			}
			string text2 = array[0];
			checked
			{
				foreach (int item in from p in worldMonsters
					where p.Value == text2
					select p.Key)
				{
					worldReservations.Add(new WorldReservation("delete", item, text2, nowMilliseconds + unchecked((long)num3) * 1000L, worldGenerations[item]));
				}
			}
			Revision++;
			return true;
		}
		case "delete monster":
			if (integers != null && integers.Length == 1)
			{
				int location2 = integers[0];
				if (array.Length == 0)
				{
					RemoveWorldMonster(location2);
					return true;
				}
			}
			break;
		case "move monster":
		{
			if (integers == null || integers.Length != 2)
			{
				break;
			}
			int key2 = integers[0];
			int num8 = integers[1];
			if (array.Length == 0)
			{
				if (!rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == num8))
				{
					return false;
				}
				if (!worldMonsters.TryGetValue(key2, out string value) || worldMonsters.ContainsKey(num8))
				{
					return true;
				}
				worldMonsters.Remove(key2);
				worldMonsters.Add(num8, value);
				long value2 = worldGenerations[key2];
				worldGenerations.Remove(key2);
				worldGenerations.Add(num8, value2);
				effects.Add(new Effect(action.Name, action.Values.ToArray()));
				Revision++;
				return true;
			}
			break;
		}
		case "create random monster":
		{
			if (action.Values.Count < 3 || !action.Values[0].IsInteger || action.Values.Count % 2 != 1)
			{
				return false;
			}
			List<(string, int)> list = new List<(string, int)>();
			for (int num4 = 1; num4 < action.Values.Count; num4 += 2)
			{
				string text3 = action.Values[num4].Text;
				if (text3 == null || !action.Values[num4 + 1].IsInteger || action.Values[num4 + 1].Bits < 0)
				{
					return false;
				}
				list.Add((text3, action.Values[num4 + 1].Bits));
			}
			long num5 = ((IEnumerable<(string, int)>)list).Sum((Func<(string, int), long>)(((string Name, int Weight) c) => c.Weight));
			if ((num5 <= 0 || num5 > int.MaxValue) ? true : false)
			{
				return false;
			}
			if (worldMonsters.ContainsKey(action.Values[0].Bits))
			{
				return true;
			}
			int num6 = Choose((int)num5);
			foreach (var item2 in list)
			{
				if (num6 < item2.Item2)
				{
					return SpawnWorldMonster(action.Values[0].Bits, item2.Item1);
				}
				num6 -= item2.Item2;
			}
			return false;
		}
		case "awake random dragon":
		{
			if (integers == null || integers.Length != 1)
			{
				break;
			}
			int num7 = integers[0];
			if (num7 < 0)
			{
				break;
			}
			HashSet<string> awakeSymbols = (from s in rules.Rules.SelectMany((PvfModernRaidCatalog.Rule r) => r.Trigger)
				select s.Name into s
				where s.EndsWith(" awaken", StringComparison.Ordinal)
				select s).ToHashSet(StringComparer.Ordinal);
			KeyValuePair<int, string>[] array3 = (from p in worldMonsters
				where awakeSymbols.Contains(p.Value + " awaken") && Symbol(p.Value + " awaken") == 0 && Symbol(p.Value + " hp") > 0 && !worldReservations.Any((WorldReservation r) => r.Kind == "awake" && r.Monster == p.Value)
				orderby p.Key
				select p).ToArray();
			if (array3.Length == 0)
			{
				return true;
			}
			KeyValuePair<int, string> keyValuePair = array3[Choose(array3.Length)];
			checked
			{
				if (num7 == 0)
				{
					SetSymbol(keyValuePair.Value + " awaken", 1);
				}
				else
				{
					worldReservations.Add(new WorldReservation("awake", keyValuePair.Key, keyValuePair.Value, nowMilliseconds + unchecked((long)num7) * 1000L, worldGenerations[keyValuePair.Key]));
				}
			}
			Revision++;
			return true;
		}
		case "increase bakal anger":
		{
			if (integers == null || integers.Length != 2)
			{
				break;
			}
			int key = integers[0];
			int num = integers[1];
			if (num >= 0)
			{
				if (worldMonsters.ContainsKey(key))
				{
					int scaled = SquadFriendly.ScaleGaugePenaltyInt(num);
					int nextAnger = checked(Symbol("bakal anger") + scaled);
					if (SquadFriendly.BlocksWipeFailure)
					{
						nextAnger = Math.Min(nextAnger, BakalAngerSafeCap());
					}
					SetSymbol("bakal anger", nextAnger);
				}
				return true;
			}
			break;
		}
		}
		return false;
	}

	private bool SpawnWorldMonster(int location, string name)
	{
		if (!rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == location))
		{
			return false;
		}
		if (worldMonsters.TryGetValue(location, out string value))
		{
			return value == name;
		}
		worldMonsters.Add(location, name);
		worldGenerations.Add(location, checked(++worldSerial));
		objects[name] = "live";
		SetSymbol("is exist " + name, 1);
		effects.Add(new Effect("create monster", new PvfToken[2]
		{
			new PvfToken(0, location),
			new PvfToken(6, 0, name)
		}));
		Revision++;
		return true;
	}

	private bool RemoveWorldMonster(int location)
	{
		if (!worldMonsters.Remove(location, out string value))
		{
			return false;
		}
		long generation = worldGenerations[location];
		worldGenerations.Remove(location);
		DiscardPatrolTimers(location, generation);
		worldReservations.RemoveAll((WorldReservation r) =>
		{
			bool flag = r.Generation == generation;
			if (flag)
			{
				string kind = r.Kind;
				bool flag2 = ((kind == "delete" || kind == "awake") ? true : false);
				flag = flag2;
			}
			return flag;
		});
		if (!worldMonsters.ContainsValue(value))
		{
			objects[value] = "dead";
			SetSymbol("is exist " + value, 0);
		}
		effects.Add(new Effect("delete monster", new PvfToken[1]
		{
			new PvfToken(0, location)
		}));
		Revision++;
		return true;
	}

	public bool DefeatWorldMonster(int location, string expectedName)
	{
		if (Cleared || Failed || !worldMonsters.TryGetValue(location, out string value) || value != expectedName)
		{
			return false;
		}
		RemoveWorldMonster(location);
		Drain();
		return true;
	}

	private void ExecuteWorldReservation(WorldReservation pending)
	{
		if (pending.Kind == "create")
		{
			if (!SpawnWorldMonster(pending.Location, pending.Monster))
			{
				unsupported.Add("world:reserved-spawn");
			}
		}
		else
		{
			KeyValuePair<int, long> keyValuePair = worldGenerations.FirstOrDefault((KeyValuePair<int, long> p) => p.Value == pending.Generation);
			if (keyValuePair.Value != 0L && worldMonsters.GetValueOrDefault(keyValuePair.Key) == pending.Monster)
			{
				if (pending.Kind == "delete")
				{
					RemoveWorldMonster(keyValuePair.Key);
				}
				else if (pending.Kind == "awake" && Symbol(pending.Monster + " hp") > 0)
				{
					SetSymbol(pending.Monster + " awaken", 1);
				}
			}
		}
		Revision++;
	}

	private void RestoreWorld(Checkpoint saved)
	{
		if (saved.RandomState == 0 || saved.WorldSerial < 0 || saved.WorldReservations.Length > 10000 || (from r in saved.WorldReservations
			where r.Kind == "create"
			group r by r.Location).Any((IGrouping<int, WorldReservation> g) => g.Count() > 1) || !saved.WorldGenerations.Keys.ToHashSet().SetEquals(saved.WorldMonsters.Keys) || saved.WorldGenerations.Values.Any((long g) => g <= 0 || g > saved.WorldSerial) || saved.WorldGenerations.Values.Distinct().Count() != saved.WorldGenerations.Count || saved.WorldMonsters.Any((KeyValuePair<int, string> p) => !rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == p.Key) || string.IsNullOrWhiteSpace(p.Value)) || saved.WorldReservations.Any((WorldReservation r) =>
		{
			bool flag;
			switch (r.Kind)
			{
			case "create":
			case "delete":
			case "awake":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag || !rules.Locations.Any((PvfModernRaidCatalog.Location l) => l.Index == r.Location) || r.DueMilliseconds < saved.NowMilliseconds || string.IsNullOrWhiteSpace(r.Monster) || (r.Kind == "create" && r.Generation != 0L) || (r.Kind != "create" && (r.Generation <= 0 || !saved.WorldGenerations.Values.Contains(r.Generation)));
		}))
		{
			throw new InvalidDataException("Invalid modern raid world checkpoint");
		}
		foreach (KeyValuePair<int, string> worldMonster in saved.WorldMonsters)
		{
			worldMonsters.Add(worldMonster.Key, worldMonster.Value);
		}
		foreach (KeyValuePair<int, long> worldGeneration in saved.WorldGenerations)
		{
			worldGenerations.Add(worldGeneration.Key, worldGeneration.Value);
		}
		worldReservations.AddRange(saved.WorldReservations);
		randomState = saved.RandomState;
		worldSerial = saved.WorldSerial;
	}

	private void IdentifyPatrolTimers()
	{
		HashSet<int> locations = (from b in rules.Rules.SelectMany((PvfModernRaidCatalog.Rule r) => r.Behavior)
			where b.Name == "move monster" && b.Integers.Length == 2
			select b).SelectMany((PvfSection b) => b.Integers).ToHashSet();
		PvfModernRaidCatalog.Rule[] array = rules.Rules;
		foreach (PvfModernRaidCatalog.Rule rule in array)
		{
			PvfSection[] trigger = rule.Trigger;
			if (trigger == null || trigger.Length != 1)
			{
				continue;
			}
			PvfSection pvfSection = trigger[0];
			if ((object)pvfSection == null || !(pvfSection.Name == "check timer end"))
			{
				continue;
			}
			int[] integers = pvfSection.Integers;
			if (integers == null || integers.Length != 2)
			{
				continue;
			}
			int item = integers[0];
			int item2 = integers[1];
			PvfSection pvfSection2 = rule.Behavior.FirstOrDefault((PvfSection b) => b.Name == "move monster" && b.Integers.Length == 2);
			PvfSection pvfSection3 = rule.Behavior.FirstOrDefault((PvfSection b) =>
			{
				if (b.Name == "delete monster")
				{
					int[] integers2 = b.Integers;
					if (integers2 != null && integers2.Length == 1)
					{
						int slot = integers2[0];
						if (locations.Contains(slot))
						{
							return rule.Behavior.Any((PvfSection a) => a.Name == "increase bakal anger" && a.Integers.Length == 2 && a.Integers[0] == slot);
						}
					}
				}
				return false;
			});
			if ((object)pvfSection2 != null || (object)pvfSection3 != null)
			{
				int num2 = (pvfSection2 ?? pvfSection3).Integers[0];
				if (!patrolTimers.TryAdd((item, item2), num2) && patrolTimers[(item, item2)] != num2)
				{
					throw new InvalidDataException("Conflicting authored raid patrol timer ownership");
				}
			}
		}
	}

	private void SetTimer(int kind, int key, long due, string? state = null)
	{
		timers[(kind, key)] = ((state == null && patrolTimers.TryGetValue((kind, key), out var value) && engagedWorldMonsters.TryGetValue(value, out var value2)) ? new Timer(due, state, nowMilliseconds, value2) : new Timer(due, state, null, 0L));
	}

	public bool EngageWorldMonster(int location, long generation)
	{
		if (Cleared || Failed || !worldGenerations.TryGetValue(location, out var value) || value != generation)
		{
			return false;
		}
		if (engagedWorldMonsters.TryGetValue(location, out var value2))
		{
			return value2 == generation;
		}
		engagedWorldMonsters.Add(location, generation);
		foreach (var item in from p in patrolTimers
			where p.Value == location
			select p.Key)
		{
			if (timers.TryGetValue(item, out Timer value3))
			{
				timers[item] = value3 with
				{
					PausedAt = nowMilliseconds,
					WorldGeneration = generation
				};
			}
		}
		Revision++;
		return true;
	}

	public bool ReleaseWorldMonster(int location, long generation)
	{
		if (engagedWorldMonsters.GetValueOrDefault(location) != generation || generation <= 0)
		{
			return false;
		}
		engagedWorldMonsters.Remove(location);
		KeyValuePair<(int, int), Timer>[] array = timers.Where((KeyValuePair<(int Kind, int Key), Timer> p) => p.Value.WorldGeneration == generation).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			KeyValuePair<(int, int), Timer> keyValuePair = array[num];
			timers[keyValuePair.Key] = keyValuePair.Value with
			{
				Due = checked(keyValuePair.Value.Due + nowMilliseconds - keyValuePair.Value.PausedAt.Value),
				PausedAt = null,
				WorldGeneration = 0L
			};
		}
		Revision++;
		return true;
	}

	private void DiscardPatrolTimers(int location, long generation)
	{
		engagedWorldMonsters.Remove(location);
		(int, int)[] array = (from p in timers
			where p.Value.WorldGeneration == generation || patrolTimers.GetValueOrDefault(p.Key, -1) == location
			select p.Key).ToArray();
		foreach ((int, int) key in array)
		{
			timers.Remove(key);
		}
	}

	private void RestoreWorldCombat(Checkpoint saved)
	{
		if (((Cleared || Failed) && saved.EngagedWorldMonsters.Count != 0) || saved.EngagedWorldMonsters.Any((KeyValuePair<int, long> p) => !worldGenerations.TryGetValue(p.Key, out var value) || value != p.Value) || timers.Any((KeyValuePair<(int Kind, int Key), Timer> p) =>
		{
			long? pausedAt = p.Value.PausedAt;
			if (!pausedAt.HasValue)
			{
				if (p.Value.WorldGeneration == 0L)
				{
					if (patrolTimers.TryGetValue(p.Key, out var value))
					{
						return saved.EngagedWorldMonsters.ContainsKey(value);
					}
					return false;
				}
				return true;
			}
			long valueOrDefault = pausedAt.GetValueOrDefault();
			int value2;
			return p.Value.State != null || valueOrDefault < 0 || valueOrDefault > nowMilliseconds || p.Value.Due < valueOrDefault || !patrolTimers.TryGetValue(p.Key, out value2) || saved.EngagedWorldMonsters.GetValueOrDefault(value2) != p.Value.WorldGeneration || p.Value.WorldGeneration <= 0;
		}))
		{
			throw new InvalidDataException("Invalid modern raid patrol combat checkpoint");
		}
		foreach (KeyValuePair<int, long> engagedWorldMonster in saved.EngagedWorldMonsters)
		{
			engagedWorldMonsters.Add(engagedWorldMonster.Key, engagedWorldMonster.Value);
		}
	}
}
