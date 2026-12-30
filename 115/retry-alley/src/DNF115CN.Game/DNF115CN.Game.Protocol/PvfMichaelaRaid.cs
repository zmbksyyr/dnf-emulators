using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 米歇尔攻坚战（area 15）的现代 raid 入口表。
///
/// 证据链（详见 work\evidence\michaela_raid_entry.md）：
///  - 客户端 2026 内容 raid 不再登记在 etc/raid/raid.lst（该表止于 13 = InaeDuskWar），
///    与 etc/raid/chn_raidresetday.etc 的 [reset info list] 中多出的 14 / 15 对应；
///    [force reset info] 把 15 绑在 2026-10-15 06:00（米歇尔上线）上。
///  - 数据本体是编译表 contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp
///    （[CHANNEL TYPE] 121 / 126 见 [RAID LIST WINDOW DIFFICULTY INFO]），
///    与 Bakal/Asrahan 的 .etc 文本方言不同：没有 [INIT STATE]，没有 per-dungeon HP。
///  - 频道 121 的落点 etc/clientchannelinfo.etc: seriaRoomTown 244 / seriaRoomArea 0，
///    [WAITING ROOM] 244 2 与 town/michaelaoftheholyeye_raid.twn 的 area 2 一致。
///
/// 读取普通模式入口、阶段容器、开场预设与增益上限。
/// 审判模式使用独立脚本；本目录不负责伤害裁定、发奖或困难模式。
/// </summary>
public sealed partial class PvfMichaelaRaid
{
	/// <summary>raid 编号：chn_raidresetday.etc 的 reset 行 15 / force reset 15（无 raid.lst 行）。</summary>
	public const int RaidId = 15;

	public const string Root = "contents/2026/fallensaintmichaela/etc/";

	public const string NormalPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.normal.ctp";

	public const string SymbolsPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.symbol.ctp";

	public const string TimerPath = "contents/2026/fallensaintmichaela/etc/michaelaraid.timer.ctp";

	public const string RewardsPath = "contents/2026/fallensaintmichaela/etc/michaelaraidreward.ctp";

	/// <summary>chn_raidresetday.etc 中 15 的重置日（0=周日 … 6=周六，PVF 记为 6）。</summary>
	public const int ResetDay = 6;

	public PvfCompiledTable Normal { get; }

	public int PhaseMax { get; }

	public int RaidMemberMax { get; }

	public int RaidStartMinimumMember { get; }

	public int RaidPartyMax { get; }

	public int[] WaitingRoom { get; }

	public int[] RecruitingRoom { get; }

	public int[] WaitingRoomNpcs { get; }

	public int DisconnMemberWaitTime { get; }

	public int StartDelayTime { get; }

	public int PhaseTimeOver { get; }

	public int PhaseBreakTime { get; }

	public int[] MovieEndTime { get; }

	public int Retry { get; }

	public int WeeklyClearCount { get; }

	public int WeeklyRewardCount { get; }

	public int[] RevivalTime { get; }

	public int HomeDungeon { get; }

	public int FieldDungeon { get; }

	public IReadOnlyList<int> BossDungeons { get; }

	public int MinimumDungeonClears { get; }

	public int PhaseCoinLimit { get; }

	public string? PhaseName { get; }

	public int TriggerCount { get; }

	public int LocationCount { get; }

	public int DummyLocationCount { get; }

	public string Fingerprint { get; }

	/// <summary>可直接并入 PvfModernRaidCatalog 的入口条目（normal 难度）。</summary>
	public PvfModernRaidCatalog.Entry Entry { get; }

	public PvfMichaelaRaid(Func<string, PvfCompiledTable> read)
	{
		ArgumentNullException.ThrowIfNull(read, "read");
		Normal = Owned(read, NormalPath);
		PvfCompiledTable symbols = Owned(read, SymbolsPath);
		PvfCompiledTable timerTable = Owned(read, TimerPath);
		var timerIds = TimerIds(timerTable);

		PhaseMax = Scalar(Normal, -1, "[PHASE MAX]");
		if (PhaseMax != 1)
		{
			throw Bad("Unsupported multi-phase Michaela dialect");
		}
		RaidMemberMax = Positive(Scalar(Normal, -1, "[RAID MEMBER MAX]"));
		RaidStartMinimumMember = Positive(Scalar(Normal, -1, "[RAID START MINIMUM MEMBER]"));
		RaidPartyMax = Positive(Scalar(Normal, -1, "[RAID PARTY MAX]"));
		if (RaidStartMinimumMember > RaidMemberMax)
		{
			throw Bad("Minimum roster exceeds maximum");
		}
		WaitingRoom = Ints(Child(Normal, -1, "[WAITING ROOM]"));
		RecruitingRoom = Ints(Child(Normal, -1, "[RECRUITING ROOM]"));
		WaitingRoomNpcs = Ints(Child(Normal, -1, "[WAITING ROOM NPC]"));
		if (WaitingRoom.Length != 2 || RecruitingRoom.Length != 2)
		{
			throw Bad("Authored rooms are not (town, area) pairs");
		}
		DisconnMemberWaitTime = NonNegative(Scalar(Normal, -1, "[DISCONN MEMBER WAIT TIME]"));
		StartDelayTime = NonNegative(Scalar(Normal, -1, "[START DELAY TIME]"));
		PhaseTimeOver = NonNegative(Scalar(Normal, -1, "[PHASE TIME OVER]"));
		PhaseBreakTime = NonNegative(Scalar(Normal, -1, "[PHASE BREAK TIME]"));
		MovieEndTime = Ints(Child(Normal, -1, "[MOVIE END TIME]"));
		Retry = NonNegative(Scalar(Normal, -1, "[RETRY]"));
		WeeklyClearCount = NonNegative(Scalar(Normal, -1, "[WEEKLY CLEAR COUNT]"));
		WeeklyRewardCount = NonNegative(Scalar(Normal, -1, "[WEEKLY REWARD COUNT]"));
		RevivalTime = Ints(Child(Normal, -1, "[REVIVAL TIME]"));
		if (RevivalTime.Length == 0 || RevivalTime.Any((int n) => n < 0))
		{
			throw Bad("Invalid revival schedule");
		}
		HomeDungeon = Positive(Scalar(Normal, -1, "[HOME DUNGEON INDEX]"));
		FieldDungeon = Positive(Scalar(Normal, -1, "[FIELD DUNGEON INDEX]"));
		if (HomeDungeon == FieldDungeon)
		{
			throw Bad("Home and field dungeon coincide");
		}

		PvfCompiledRecord[] phases = Children(Normal, -1, "[PHASE]");
		if (phases.Length != PhaseMax)
		{
			throw Bad("Phase block count does not match PHASE MAX");
		}
		PvfCompiledRecord phase = phases[0];
		MinimumDungeonClears = NonNegative(Scalar(Normal, phase.Index, "[MINIMAL DUNGEON CLEAR COUNT]"));
		PhaseCoinLimit = NonNegative(Scalar(Normal, phase.Index, "[PHASE COIN LIMIT]"));
		PhaseName = OptText(Child(Normal, phase.Index, "[PHASE NAME]"));

		PvfCompiledRecord dungeonsBlock = Child(Normal, phase.Index, "[DUNGEONS]");
		PvfCompiledRecord[] dungeonRecords = Children(Normal, dungeonsBlock.Index, "[DUNGEON INFO]");
		if (dungeonRecords.Length == 0)
		{
			throw Bad("No authored dungeons");
		}
		PvfModernRaidCatalog.Dungeon[] dungeons = dungeonRecords.Select((PvfCompiledRecord r) => new PvfModernRaidCatalog.Dungeon(
			Index: Positive(Scalar(Normal, r.Index, "[INDEX]")),
			Type: OptText(OptChild(Normal, r.Index, "[TYPE]")),
			// Michaela CTP 方言没有 [INIT STATE]：状态由 [IF OBJECT STATE] 驱动的对象符号维护，
			// 见 etc/michaelaraid.normal.ctp 的 [MICHAELA ETC SYMBOL REFERENCE]。入口路径不读该字段。
			InitialState: "",
			PartyMax: OptScalar(Normal, r.Index, "[PARTY MAX]") ?? 0,
			MemberRetryTime: OptScalar(Normal, r.Index, "[MEMBER RETRY TIME]"),
			RetryTimeGroup: OptScalar(Normal, r.Index, "[RETRY TIME GROUP]"),
			HpSymbol: null,
			Hp: null)).ToArray();

		int[] homeMarks = dungeons.Where((PvfModernRaidCatalog.Dungeon d) => string.Equals(d.Type, "home", StringComparison.Ordinal)).Select((PvfModernRaidCatalog.Dungeon d) => d.Index).ToArray();
		int[] fieldMarks = dungeons.Where((PvfModernRaidCatalog.Dungeon d) => string.Equals(d.Type, "field", StringComparison.Ordinal)).Select((PvfModernRaidCatalog.Dungeon d) => d.Index).ToArray();
		if (homeMarks.Length != 1 || homeMarks[0] != HomeDungeon || fieldMarks.Length != 1 || fieldMarks[0] != FieldDungeon)
		{
			throw Bad("Dungeon types disagree with HOME/FIELD DUNGEON INDEX");
		}
		BossDungeons = Array.AsReadOnly(dungeons.Where((PvfModernRaidCatalog.Dungeon d) => string.Equals(d.Type, "boss", StringComparison.Ordinal)).Select((PvfModernRaidCatalog.Dungeon d) => d.Index).ToArray());

		PvfCompiledRecord locationsBlock = Child(Normal, phase.Index, "[LOCATIONS]");
		PvfModernRaidCatalog.Location[] locations = Children(Normal, locationsBlock.Index, "[LOCATION INFO]")
			.Where((PvfCompiledRecord r) => OptChild(Normal, r.Index, "[DUMMY]") == null)
			.Select((PvfCompiledRecord r) => BuildLocation(Normal, r))
			.ToArray();
		if (locations.Length == 0)
		{
			throw Bad("No authored locations");
		}
		LocationCount = locations.Length;
		DummyLocationCount = Children(Normal, locationsBlock.Index, "[LOCATION INFO]").Length - locations.Length;

		PvfCompiledRecord[] triggers = Children(Normal, phase.Index, "[TRIGGER]");
		PvfCompiledRecord[] behaviors = Children(Normal, phase.Index, "[BEHAVIOR]");
		if (triggers.Length != behaviors.Length)
		{
			throw Bad("Trigger/behavior count mismatch");
		}
		PvfModernRaidCatalog.Rule[] rules = triggers.Select((PvfCompiledRecord t, int i) => new PvfModernRaidCatalog.Rule(Sections(Normal, t, timerIds), Sections(Normal, behaviors[i], timerIds))).ToArray();
		TriggerCount = rules.Length;

		var dummySlots = Children(Normal, locationsBlock.Index, "[LOCATION INFO]")
            .Where(r => OptChild(Normal, r.Index, "[DUMMY]") != null)
            .Select(r => Scalar(Normal, r.Index, "[LOCATION INDEX]")).ToHashSet();
        var opening = Opening(read, locations, dungeons, dummySlots);
        string inputs = Hash(Normal.Sha256, timerTable.Sha256, symbols.Sha256, opening.ObjectsSha256, opening.BuffsSha256, "compiled-opening-v2");
        string phaseFingerprint = Hash(inputs, string.Join(",", dungeons.Select((PvfModernRaidCatalog.Dungeon d) => d.Index)) + "|" + string.Join(",", locations.Select((PvfModernRaidCatalog.Location l) => l.Index + ":" + l.DungeonIndex)));
		PvfModernRaidCatalog.Phase builtPhase = new PvfModernRaidCatalog.Phase(1, PhaseName, PhaseCoinLimit, MinimumDungeonClears, dungeons, rules, locations, phaseFingerprint)
		{
			RaidId = RaidId,
			MichaelaOpening = opening
		};

		var judgment = Judgment(read, inputs, timerIds);
		Fingerprint = Hash(inputs, phaseFingerprint, judgment.RulesFingerprint);
		Entry = new PvfModernRaidCatalog.Entry(
			Id: RaidId,
			Path: NormalPath,
			Family: PvfRaidDirectoryCatalog.Family.Michaela,
			PhaseMax: PhaseMax,
			RaidMemberMax: RaidMemberMax,
			RaidStartMinimumMember: RaidStartMinimumMember,
			WaitingRoom: WaitingRoom,
			RecruitingRoom: RecruitingRoom,
			WaitingRoomNpcs: WaitingRoomNpcs,
			RaidPartyMax: RaidPartyMax,
			HardRaidPartyMax: null,
			HardLimitFame: null,
			DisconnMemberWaitTime: DisconnMemberWaitTime,
			StartDelayTime: StartDelayTime,
			PhaseTimeOver: PhaseTimeOver,
			HardPhaseTimeOver: null,
			PhaseBreakTime: PhaseBreakTime,
			MovieEndTime: MovieEndTime,
			Retry: Retry,
			WeeklyClearCount: WeeklyClearCount,
			HardWeeklyClearCount: null,
			WeeklyRewardCount: WeeklyRewardCount,
			BiddingRewardCount: null,
			RevivalTime: RevivalTime,
			Phases: new[] { builtPhase },
			Locations: Array.Empty<PvfModernRaidCatalog.Location>(),
			RulesFingerprint: Fingerprint)
		{
			ModePhases = new Dictionary<string, PvfModernRaidCatalog.Phase[]>(StringComparer.Ordinal) { [PvfMichaelaJudgment.Mode] = new[] { judgment } },
			ResetDay = ResetDay,
			PartyCoinLimit = PhaseCoinLimit,
			EntryCosts = Array.Empty<PvfModernRaidCatalog.EntryCost>(),
			HardEntryCosts = Array.Empty<PvfModernRaidCatalog.EntryCost>(),
			ExtendedParty = false
		};
	}

	private PvfModernRaidCatalog.Location BuildLocation(PvfCompiledTable table, PvfCompiledRecord r)
	{
		PvfCompiledRecord? xy = OptChild(table, r.Index, "[LOCATION XY]") ?? OptChild(table, r.Index, "[LOCATION SPECIFIC XY]");
		int[] coordinates = Ints(xy);
		if (coordinates.Length != 2)
		{
			throw Bad("Location XY is not a pair");
		}
		PvfCompiledRecord? creatable = OptChild(table, r.Index, "[CREATABLE OBJECT]");
		int[] dungeonIndex = Ints(OptChild(table, r.Index, "[DUNGEON INDEX]"));
		if (dungeonIndex.Length > 1)
		{
			throw Bad("Ambiguous location dungeon");
		}
		return new PvfModernRaidCatalog.Location(
			Index: NonNegative(Scalar(table, r.Index, "[LOCATION INDEX]")),
			DungeonIndex: ((dungeonIndex.Length == 1) ? dungeonIndex[0] : HomeDungeon),
			Coordinates: coordinates,
			Type: OptText(OptChild(table, r.Index, "[LOCATION TYPE]")),
			MaxPlayer: OptScalar(table, r.Index, "[MAX PLAYER]"),
			CreatableObject: ((creatable != null) ? OptText(creatable) : null),
			CreatableObjectIds: ((creatable != null) ? Ints(creatable) : Array.Empty<int>()),
			MovableLocations: Ints(OptChild(table, r.Index, "[MOVABLE LOCATION]")),
			OppositeLocations: Ints(OptChild(table, r.Index, "[OPPOSITE LOCATION]")))
		{
			CreatableMonsters = Children(table, r.Index, "[CREATABLE MONSTER]").Select((PvfCompiledRecord m) => OptText(m) ?? throw Bad("Invalid creatable monster name")).ToArray()
		};
	}

	private static Dictionary<(string Main, string Sub), (int Kind, int Key)> TimerIds(PvfCompiledTable table)
	{
		var result = new Dictionary<(string Main, string Sub), (int Kind, int Key)>();
		var nativeIds = new HashSet<(int Kind, int Key)>();
		foreach (var record in Children(table, -1, "[TIMER]"))
		{
			var main = Child(table, record.Index, "[MAIN TYPE]");
			var sub = Child(table, record.Index, "[SUB TYPE]");
			if (main.Cells.Length != 2 || main.Cells[0].Number == null || main.Cells[1].Text == null || sub.Cells.Length % 2 != 0)
				throw Bad("Invalid named timer table");
			int kind = CellToken(main.Cells[0]).Bits;
			foreach (var pair in sub.Cells.Chunk(2))
			{
				PvfToken number = CellToken(pair[0]);
				if (pair[0].Number == null || pair[1].Text == null || kind < 0 || number.Bits < 0
					|| !nativeIds.Add((kind, number.Bits))
					|| !result.TryAdd((main.Cells[1].Text!, pair[1].Text!), (kind, number.Bits)))
					throw Bad("Duplicate or invalid named timer ID");
			}
		}
		return result;
	}

	private static PvfSection[] Sections(PvfCompiledTable t, PvfCompiledRecord record,
		IReadOnlyDictionary<(string Main, string Sub), (int Kind, int Key)> timerIds)
	{
		return Children(t, record.Index).Select(child =>
		{
			string name = Label(child.Name);
			if (name is "set timer" or "reset timer" or "check timer end")
			{
				int count = name == "set timer" ? 3 : 2;
				if (child.Cells.Length != count || child.Cells[0].Text == null || child.Cells[1].Text == null
					|| !timerIds.TryGetValue((child.Cells[0].Text!, child.Cells[1].Text!), out var id))
					throw Bad("Unknown compiled timer pair");
				return new PvfSection(name, new[] { new PvfToken(0, id.Kind), new PvfToken(0, id.Key) }
					.Concat(child.Cells.Skip(2).Select(CellToken)).ToArray());
			}
			return new PvfSection(name, child.Cells.Select(CellToken).ToArray());
		}).ToArray();
	}

	private static PvfToken CellToken(PvfCompiledCell cell)
	{
		if (cell.Tag - 4 <= 1 && cell.Number.HasValue)
		{
			double value = cell.Number.Value;
			if (!double.IsFinite(value) || value != Math.Truncate(value) || value < int.MinValue || value > int.MaxValue)
			{
				throw Bad("Non-integral cell in a raid rule");
			}
			return new PvfToken(0, (int)value);
		}
		if (cell.Tag - 1 <= 1 && !string.IsNullOrEmpty(cell.Text))
		{
			return new PvfToken(6, 0, cell.Text);
		}
		throw Bad("Unsupported rule cell tag " + cell.Tag);
	}

	private static string Label(string name)
	{
		string text = name.Trim();
		if (!text.StartsWith('[') || !text.EndsWith(']'))
		{
			throw Bad("Malformed field name " + name);
		}
		return text.Substring(1, text.Length - 2).Trim().ToLowerInvariant();
	}

	private static string Hash(params string[] parts)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(":", parts)))).ToLowerInvariant();
	}

	private static PvfCompiledTable Owned(Func<string, PvfCompiledTable> read, string path)
	{
		PvfCompiledTable table = read(path);
		if (table.Path != path || table.Header.Length != 9 || table.Header[0] != 1 || table.Header[1] != table.Records.Length)
		{
			throw Bad("Incompatible table " + path);
		}
		return table;
	}

	private static PvfCompiledRecord[] Children(PvfCompiledTable t, long parent, string? name = null)
	{
		return t.Records.Where((PvfCompiledRecord r) => r.Parent == parent && (name == null || r.Name == name)).ToArray();
	}

	private static PvfCompiledRecord? OptChild(PvfCompiledTable t, long parent, string name)
	{
		PvfCompiledRecord[] array = Children(t, parent, name);
		if (array.Length > 1)
		{
			throw Bad("Ambiguous field " + name);
		}
		return (array.Length == 0) ? null : array[0];
	}

	private static PvfCompiledRecord Child(PvfCompiledTable t, long parent, string name)
	{
		return OptChild(t, parent, name) ?? throw Bad("Missing field " + name);
	}

	private static int? OptScalar(PvfCompiledTable t, long parent, string name)
	{
		PvfCompiledRecord? record = OptChild(t, parent, name);
		if (record == null)
		{
			return null;
		}
		if (record.Cells.Length != 1)
		{
			throw Bad("Expected scalar " + name);
		}
		return Integer(record.Cells[0]);
	}

	private static int Scalar(PvfCompiledTable t, long parent, string name)
	{
		return OptScalar(t, parent, name) ?? throw Bad("Missing scalar " + name);
	}

	private static int[] Ints(PvfCompiledRecord? record)
	{
		if (record == null)
		{
			return Array.Empty<int>();
		}
		return record.Cells.Select(Integer).ToArray();
	}

	private static string? OptText(PvfCompiledRecord? record)
	{
		if (record == null)
		{
			return null;
		}
		if (record.Cells.Length != 1)
		{
			throw Bad("Expected text " + record.Name);
		}
		return Text(record.Cells[0]);
	}

	private static int Integer(PvfCompiledCell cell)
	{
		if (cell.Tag - 4 <= 1 && cell.Number.HasValue)
		{
			double value = cell.Number.Value;
			if (double.IsFinite(value) && value == Math.Truncate(value) && value >= int.MinValue && value <= int.MaxValue)
			{
				return (int)value;
			}
		}
		throw Bad("Expected exact integer");
	}

	private static string Text(PvfCompiledCell cell)
	{
		if (cell.Tag - 1 <= 1 && !string.IsNullOrEmpty(cell.Text))
		{
			return cell.Text;
		}
		throw Bad("Expected text cell");
	}

	private static int Positive(int n)
	{
		if (n <= 0)
		{
			throw Bad("Expected positive value");
		}
		return n;
	}

	private static int NonNegative(int n)
	{
		if (n < 0)
		{
			throw Bad("Expected nonnegative value");
		}
		return n;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela raid entry: " + reason);
	}
}
