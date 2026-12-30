using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal sealed partial class PvfAdventureBuilder(PvfGameContent content, PvfAdventureTemplates templates)
{
	private sealed record QuestRule(int Dungeon, int Target, int Minimum, int Cinematic, int Difficulty, int HuntMonster = 0, bool AuthoredBoss = false, bool AutoExitCinematic = true, bool NpcScenario = false, PvfQuestObjectives.CheckpointTarget[]? Checkpoints = null, int? MazeStartIndex = null);

	internal sealed record Cell(int X, int Y, int Map, int Doors)
	{
		public (int, int) Key => (X, Y);

		public int[] Alternatives { get; init; } = Array.Empty<int>();

		public bool BossTemplate { get; init; }

		public int[] Layers { get; set; } = Array.Empty<int>();

		public int[][] Warps { get; set; } = Array.Empty<int[]>();
	}

	internal sealed record Maze((int, int) Start, (int, int) Boss, Cell[] Cells);

	internal sealed record Actors(byte[][] Records, ushort[] NonBlocking, ushort[] Signals);

	private sealed record Edge(bool Exists, short[] Position, uint[] Deaths, bool Live, bool Conditional = false);

	internal sealed record BakalGraph(Maze Maze, int[][] Arenas, int[][] MechanicRoutes, PvfBakalMapPhase[] MapPhases);

	private readonly Dictionary<uint, bool> checkpointDummies = new Dictionary<uint, bool>();

	private readonly Dictionary<string, PvfToken[]> scripts = new Dictionary<string, PvfToken[]>(StringComparer.Ordinal);

	private static readonly byte[] ObjectRaidDifficulties = new byte[4] { 0, 1, 2, 3 };

	private Dictionary<int, List<(int Id, PvfToken[] Tokens)>>? cinematics;

	private readonly List<string> missingStoryScripts = new List<string>();

	private readonly Dictionary<uint, bool> timedActors = new Dictionary<uint, bool>();

	private Dictionary<int, List<(int Id, PvfToken[] Tokens)>> Cinematics
	{
		get
		{
			if (cinematics != null)
			{
				return cinematics;
			}
			Dictionary<int, List<(int, PvfToken[])>> dictionary = new Dictionary<int, List<(int, PvfToken[])>>();
			foreach (var (item, text2) in content.Documents.Index("cinematic"))
			{
				PvfToken[] array;
				try
				{
					array = Read(content.Documents.Resolve("cinematic", text2));
				}
				catch (FileNotFoundException)
				{
					missingStoryScripts.Add(text2);
					continue;
				}
				if (Value(array, "[MAP]") is int key)
				{
					if (!dictionary.TryGetValue(key, out var value))
					{
						value = (dictionary[key] = new List<(int, PvfToken[])>());
					}
					value.Add((item, array));
				}
			}
			return cinematics = dictionary;
		}
	}

	private QuestAdventureRoom BindCheckpointSignals(QuestAdventureRoom room, PvfQuestObjectives.CheckpointTarget[] targets)
	{
		StartMapCn115.Body map = room.Map;
		ushort[] second = (from r in map.Records.Where(delegate(byte[] r)
			{
				byte b = r[13];
				bool flag = (uint)(b - 5) <= 4u;
				return !flag && targets.Any((PvfQuestObjectives.CheckpointTarget t) => t.Monster == BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) && (t.X == -1 || (t.X == map.Prefix[0] && t.Y == map.Prefix[1]))) && CheckpointDummy(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)));
			})
			select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToArray();
		return room with
		{
			NonBlockingEntities = room.NonBlockingEntities.Concat(second).Distinct().ToArray(),
			ClearSignalEntities = room.ClearSignalEntities.Concat(second).Distinct().ToArray()
		};
	}

	private bool CheckpointDummy(uint code)
	{
		if (checkpointDummies.TryGetValue(code, out var value))
		{
			return value;
		}
		checkpointDummies[code] = false;
		if (!content.Documents.Index("monster").TryGetValue(checked((int)code), out string value2))
		{
			return false;
		}
		string text = content.Documents.Resolve("monster", value2);
		PvfToken[] tokens = Read(text);
		PvfToken[] tokens2 = Relative(text, Value(tokens, "[proc action]") as string);
		return checkpointDummies[code] = TimedActor(code) && Nested(tokens2, "[BEHAVIOR]").Any(delegate(PvfToken[] b)
		{
			object obj = Value(b, "[SET TEAM]");
			List<object[]> value3;
			return obj is int && (int)obj == 0 && Sections(b).TryGetValue("[ADD CATEGORY]", out value3) && value3.Any((object[] c) => c != null && c.Length == 1 && c[0] is string text2 && text2 == "UNBEATABLE");
		});
	}

	private static void ValidateCheckpointBindings(QuestAdventureRoom[] rooms, PvfQuestObjectives.CheckpointTarget[] targets)
	{
		foreach (PvfQuestObjectives.CheckpointTarget target in targets)
		{
			if (!rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) => (target.X == -1 || (r.Map.Prefix[0] == target.X && r.Map.Prefix[1] == target.Y)) && r.Map.Records.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == target.Monster && r.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))))))
			{
				throw Bad("Checkpoint lacks an authored timed neutral actor at its PVF grid position");
			}
		}
	}

	internal static bool OnlyQuestMazes(PvfToken[] tokens)
	{
		int[] starts = (from p in tokens.Select((PvfToken token, int index) => (token: token, index: index))
			where p.token.Kind == 3 && p.token.Text == "[maze info]"
			select p.index).ToArray();
		if (starts.Length != 0)
		{
			return starts.Select((int start, int index) => Sections(tokens[start..((index + 1 < starts.Length) ? starts[index + 1] : tokens.Length)])).All((Dictionary<string, List<object[]>> fields) => fields.TryGetValue("[quest connection]", out var value) && value.Count > 0 && value.All((object[] row) => row.Length >= 2 && row[1] is int num && num > 0 && num <= 65535));
		}
		return false;
	}

	private IEnumerable<int> ScenarioQuestLinksFor(int dungeon)
	{
		if (ScenarioQuestLinks().TryGetValue(dungeon, out List<int> list))
		{
			return list;
		}
		return Array.Empty<int>();
	}

	private Dictionary<int, List<int>>? scenarioQuestLinks;

	/// <summary>
	/// 剧情副本（contents/*_scenario）的 .dgn 通常没有 [quest connection]，
	/// 连接关系只存在于任务侧：[type] `[clear a dungeon]` / `[monster kill checkpoint]` + [dungeon info] id。
	/// 这里从任务反推 dungeon -> quest[]，供 Build() 合成 [quest connection]。
	/// </summary>
	private Dictionary<int, List<int>> ScenarioQuestLinks()
	{
		if (scenarioQuestLinks != null)
		{
			return scenarioQuestLinks;
		}
		Dictionary<int, List<int>> dictionary = new Dictionary<int, List<int>>();
		foreach (int key in content.Documents.Index("quest").Keys)
		{
			Dictionary<string, List<object[]>> fields;
			try
			{
				fields = Sections(Read(PathFor("quest", key)));
			}
			catch
			{
				continue;
			}
			object[] row = One(fields, "[dungeon info]");
			if (row == null || row.Length != 2 || !(row[0] is int dungeon) || dungeon <= 0)
			{
				continue;
			}
			object[] type = One(fields, "[type]");
			string text = ((type != null && type.Length > 0) ? (type[0] as string) : null);
			if (text != "[clear a dungeon]" && text != "[monster kill checkpoint]")
			{
				continue;
			}
			if (!dictionary.TryGetValue(dungeon, out List<int> list))
			{
				dictionary[dungeon] = (list = new List<int>());
			}
			if (!list.Contains(key))
			{
				list.Add(key);
			}
		}
		return scenarioQuestLinks = dictionary;
	}

	private Dictionary<int, QuestRule> QuestRules()
	{
		Dictionary<int, QuestRule> dictionary = new Dictionary<int, QuestRule>();
		foreach (int key in content.Documents.Index("quest").Keys)
		{
			Dictionary<string, List<object[]>> fields = Sections(Read(PathFor("quest", key)));
			if (!Exactly("[grade]", new object[1] { "[epic]" }) && PvfQuestChain.VisibilityReason(JsonSerializer.SerializeToElement(fields)) != null)
			{
				object[] diagInfo = One(fields, "[dungeon info]");
				if (diagInfo != null && diagInfo.Length == 2 && diagInfo[0] is int diagDungeon && diagDungeon >= 100004400)
				{
					Console.Error.WriteLine("[scen] quest=" + key + " skipped by visibility, dungeon=" + diagDungeon + " reason=" + PvfQuestChain.VisibilityReason(JsonSerializer.SerializeToElement(fields)));
				}
				continue;
			}
			object[] array;
			if (fields.TryGetValue("[type]", out List<object[]> value) && value.Count == 2 && value[0].SequenceEqual(new object[1] { "[look cinematic]" }, null) && value[1].SequenceEqual(new object[1] { "arrive in town" }, null))
			{
				if (fields.ContainsKey("[dungeon info]"))
				{
					continue;
				}
				array = One(fields, "[int data]");
				if (array == null || array.Length != 1 || !(array[0] is int num))
				{
					continue;
				}
				array = One(fields, "[dungeon]");
				if (array != null && array.Length == 1 && array[0] is int dungeon && One(fields, "[int datas]").Length == 2)
				{
					array = One(fields, "[level]");
					if (array != null && array.Length == 2 && array[0] is int minimum && content.Documents.Index("cinematic").ContainsKey(num) && Value(Read(PathFor("cinematic", num)), "[MAP]") is int num2 && num2 > 0)
					{
						if (Exactly("[move to dungeon]", Array.Empty<object>()))
						{
							dictionary[key] = new QuestRule(dungeon, num2, minimum, num, 0);
						}
						else if (PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule is PvfQuestObjectives.Cinematic cinematic
							&& cinematic.Scene == num
							&& cinematic.Dungeon == dungeon
							&& cinematic.Entrance.HasValue
							&& One(fields, "[int datas]") is { Length: 2 } entranceData
							&& entranceData[0] is int entranceTown
							&& entranceData[1] is int entranceArea
							&& cinematic.Entrance.Value.Item1 == entranceTown
							&& cinematic.Entrance.Value.Item2 == entranceArea
							&& content.Documents.Index("dungeon").TryGetValue(dungeon, out _)
							&& Sections(Read(PathFor("dungeon", dungeon))).TryGetValue("[quest connection]", out List<object[]> connections)
							&& connections.Any((object[] row) => row.Length >= 2 && row[1] is int connectedQuest && connectedQuest == key))
						{
							// Bind town-arrival cinematics only when the QST and DGN independently author the same route.
							dictionary[key] = new QuestRule(dungeon, num2, minimum, num, cinematic.Difficulty, AutoExitCinematic: true);
						}
					}
				}
				continue;
			}
			if (PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule is PvfQuestObjectives.NpcRange npcRange)
			{
				PvfQuestObjectives.DungeonEntrance scenario = npcRange.Scenario;
				if ((object)scenario != null)
				{
					array = One(fields, "[level]");
					if (array != null && array.Length == 2 && array[0] is int minimum2)
					{
						dictionary[key] = new QuestRule(scenario.Dungeon, 0, minimum2, 0, 0, 0, AuthoredBoss: false, AutoExitCinematic: true, NpcScenario: true);
						continue;
					}
				}
			}
			if (Exactly("[type]", new object[1] { "[clear map]" }))
			{
				array = One(fields, "[dungeon info]");
				if (array != null && array.Length == 2 && array[0] is int dungeon2 && array[1] is int difficulty)
				{
					array = One(fields, "[int data]");
					if (array != null && array.Length == 1 && array[0] is int target)
					{
						array = One(fields, "[level]");
						if (array != null && array.Length == 2 && array[0] is int minimum3)
						{
							dictionary[key] = new QuestRule(dungeon2, target, minimum3, 0, difficulty);
							continue;
						}
					}
				}
			}
			// Checkpoint objectives must retain every authored target and lifecycle binding;
			// the typed checkpoint branch below is authoritative, never an AuthoredBoss fallback.
			if (Exactly("[type]", new object[1] { "[clear a dungeon]" }))
			{
				array = One(fields, "[dungeon info]");
				if (array != null && array.Length == 2 && array[0] is int clearDungeon)
				{
					int clearDifficulty = ((array[1] is int clearRaw && clearRaw >= 0) ? clearRaw : 0);
					array = One(fields, "[level]");
					if (array != null && array.Length == 2 && array[0] is int clearMinimum)
					{
						// [clear a dungeon] (sub type 6) names the dungeon, not a map: its terminal is the
						// dungeon's own [clear condition]. Without that target the rule could only enter on
						// the boss cell, which 100004482/100004485 never author.
						int clearTarget = ((clearDungeon > 0 && PvfNabelAdventure.IsScenarioDungeon((uint)clearDungeon)) ? ScenarioClearMap(clearDungeon) : 0);
						dictionary[key] = new QuestRule(clearDungeon, clearTarget, clearMinimum, 0, clearDifficulty, 0, AuthoredBoss: clearTarget == 0);
						continue;
					}
				}
			}
			// QST 2105 is the PVF's Halphas creature-evolution ClearDungeon task.
			// Its objective is [condition under clear] / subtype 6, not [clear a dungeon],
			// and DGN 7 already contains an authored ordinary maze and terminal boss map.
			// Keep this route exact: the reward remains independently unsupported by the
			// quest chain until creature-evolution commit/projection is implemented.
			if (key == 2105
				&& Exactly("[type]", new object[1] { "[condition under clear]" })
				&& One(fields, "[sub type]") is { Length: 1 } subtype && subtype[0] is int subtypeValue && subtypeValue == 6
				&& One(fields, "[int data]") is { Length: 2 } condition && condition[0] is int conditionDungeon && conditionDungeon == 7 && condition[1] is int conditionDifficulty && conditionDifficulty == -1
				&& One(fields, "[creature kind]") is { Length: 1 } creatureKind && creatureKind[0] is int creatureKindValue && creatureKindValue == 7
				&& One(fields, "[creature level]") is { Length: 1 } creatureLevel && creatureLevel[0] is int creatureLevelValue && creatureLevelValue == 15
				&& One(fields, "[reward type]") is { Length: 1 } rewardType && rewardType[0] is string rewardKind && rewardKind == "[creature evolution]"
				&& One(fields, "[reward int data]") is { Length: 1 } rewardData && rewardData[0] is int rewardEvolution && rewardEvolution == 8)
			{
				array = One(fields, "[level]");
				if (array != null && array.Length == 2 && array[0] is int halphasMinimum && array[1] is int halphasMaximum && halphasMinimum == 1 && halphasMaximum == 10000)
				{
					dictionary[key] = new QuestRule(7, 58582, halphasMinimum, 0, conditionDifficulty, 0, AuthoredBoss: false);
					continue;
				}
			}
			// Temple of Death side quest 22900 uses [clear dungeon index],
			// whose authored DGN is a single object-style maze without [maze info].
			// Keep this route explicit to the PVF target and reuse the normal
			// quest clear transaction/profile; no generic specialised fallback.
			if (key == 22900 && PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule is PvfQuestObjectives.ClearDungeon indexed
				&& indexed.Alternatives.Length == 1 && indexed.Alternatives[0].Dungeon == 100004134)
			{
				array = One(fields, "[level]");
				if (array != null && array.Length == 2 && array[0] is int templeMinimum)
				{
					dictionary[key] = new QuestRule(100004134, 100012756, templeMinimum, 0, indexed.Alternatives[0].Difficulty, 0, AuthoredBoss: false);
					continue;
				}
			}
			// PVF guide QST 23111 is exact ClearDungeon DGN 100003630 and
			// requires authored fame 101853.  Its DGN has three candidate starts;
			// the authored default is maze 0 at (0,2), with boss map 100014732.
			// Bind only the exact guide quest and first/default maze.
			if (key == 23111
				&& string.Equals(PathFor("quest", key), "contents/2026/castleoftheapostate/quest/guide/side_apostate.qst", StringComparison.OrdinalIgnoreCase)
				&& Exactly("[type]", new object[1] { "[clear dungeon index]" })
				&& One(fields, "[int data]") is { Length: 2 } apostateData2 && apostateData2[0] is int apostateDungeon2 && apostateDungeon2 == 100003630 && apostateData2[1] is int apostateCount2 && apostateCount2 == 1
				&& One(fields, "[dungeon info]") is { Length: 2 } apostateInfo2 && apostateInfo2[0] is int apostateInfoDungeon2 && apostateInfoDungeon2 == 100003630 && apostateInfo2[1] is int apostateDifficulty2 && apostateDifficulty2 == -1
				&& One(fields, "[fame value]") is { Length: 1 } fameRows2 && fameRows2[0] is int authoredFame2 && authoredFame2 == 101853
				&& One(fields, "[reward type]") is { Length: 1 } apostateReward2 && apostateReward2[0] is string apostateRewardType2 && apostateRewardType2 == "[item]"
				&& One(fields, "[reward int data]") is { Length: 2 } apostateRewardRow2 && apostateRewardRow2[0] is int apostateRewardItem2 && apostateRewardItem2 == 10421336 && apostateRewardRow2[1] is int apostateRewardCount2 && apostateRewardCount2 == 1
				&& One(fields, "[level]") is { Length: 2 } apostateLevel2 && apostateLevel2[0] is int apostateMinimum2)
			{
				dictionary[key] = new QuestRule(100003630, 100014732, apostateMinimum2, 0, -1, 0, AuthoredBoss: false, MazeStartIndex: 0);
				continue;
			}
			if (Exactly("[type]", new object[1] { "[look cinematic]" }))
			{
				array = One(fields, "[dungeon info]");
				if (array != null && array.Length == 2 && array[0] is int dungeon3 && array[1] is int difficulty2)
				{
					array = One(fields, "[int data]");
					if (array != null && array.Length == 1 && array[0] is int num3)
					{
						array = One(fields, "[level]");
						if (array != null && array.Length == 2 && array[0] is int minimum4 && content.Documents.Index("cinematic").ContainsKey(num3) && Value(Read(PathFor("cinematic", num3)), "[MAP]") is int num4 && num4 > 0)
						{
							dictionary[key] = new QuestRule(dungeon3, num4, minimum4, num3, difficulty2, 0, AuthoredBoss: false, AutoExitCinematic: false);
							continue;
						}
					}
				}
			}
			array = One(fields, "[level]");
			if (array != null && array.Length == 2 && array[0] is int minimum5)
			{
				PvfQuestObjectives.Objective rule = PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule;
				bool hasDungeonMaterialRoute = false;
				if (rule is PvfQuestObjectives.Collect dungeonCollect && dungeonCollect.Dungeon is int collectDungeon && collectDungeon > 0 && dungeonCollect.Items.Length != 0)
				{
					HashSet<uint> droppedItems = PvfQuestMaterialDrops.Read(JsonSerializer.SerializeToElement(fields))
						.Where((QuestMaterialDrop drop) => drop.Chance > 0 && drop.Count > 0 && drop.Limit > 0 && (drop.Dungeon == -1 || drop.Dungeon == collectDungeon))
						.Select((QuestMaterialDrop drop) => drop.Item).ToHashSet();
					hasDungeonMaterialRoute = dungeonCollect.Items.All((PvfQuestObjectives.ItemNeed need) => droppedItems.Contains(need.Item));
				}
				bool hasUnboundMaterialRoute = rule is PvfQuestObjectives.Collect { Dungeon: 0 } unboundCollect &&
					(unboundCollect.Npc.HasValue || PvfQuestMaterialDrops.Read(JsonSerializer.SerializeToElement(fields)).Length != 0);
				// Dungeon-bound collection routes are synthesized only when every required item has a matching PVF
				// monster-reward row for that dungeon; e.g. Stormpass quest 3292 uses dungeon 46.
				if (rule != null && (rule is PvfQuestObjectives.ClearRooms || hasUnboundMaterialRoute || hasDungeonMaterialRoute))
				{
					(int, int) tuple;
					if (!(rule is PvfQuestObjectives.ClearRooms clearRooms))
					{
						if (!(rule is PvfQuestObjectives.Collect { Dungeon: var dungeon4 } collect3))
						{
							throw Bad("Unexpected objective");
						}
						tuple = (dungeon4.Value, collect3.Difficulty);
					}
					else
					{
						tuple = (clearRooms.Dungeon, clearRooms.Difficulty);
					}
					(int, int) tuple2 = tuple;
					int item = tuple2.Item1;
					int item2 = tuple2.Item2;
					dictionary[key] = new QuestRule(item, 0, minimum5, 0, item2, 0, AuthoredBoss: true);
					continue;
				}
			}
			array = One(fields, "[level]");
			if (array != null && array.Length == 2 && array[0] is int minimum6 && PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule is PvfQuestObjectives.Checkpoints checkpoints && (Cn115CheckpointQuests.DefaultRouteSupported(checked((ushort)key), checkpoints) || (Cn115CheckpointQuests.Supported(checked((ushort)key), checkpoints) && templates.ExperimentalCheckpointQuests)))
			{
				dictionary[key] = new QuestRule(checkpoints.Dungeon, 0, minimum6, 0, checkpoints.Difficulty, checkpoints.Targets[^1].Monster, AuthoredBoss: false, AutoExitCinematic: true, NpcScenario: false, checkpoints.Targets);
				continue;
			}
			if (!Exactly("[type]", new object[1] { "[hunt monster]" }) && !Exactly("[type]", new object[1] { "[hunt enemy]" }))
			{
				continue;
			}
			array = One(fields, "[level]");
			if (array == null || array.Length != 2 || !(array[0] is int minimum7))
			{
				continue;
			}
			object[] array2 = One(fields, "[int data]");
			object obj;
			if (array2 != null && array2.Length == 4 && array2[0] is int && array2[1] is int && array2[2] is int)
			{
				obj = array2[3];
				if (obj is int && (int)obj == 1)
				{
					goto IL_08ba;
				}
			}
			if (array2 == null || array2.Length != 5 || !(array2[0] is int) || !(array2[1] is int) || !(array2[2] is int))
			{
				continue;
			}
			obj = array2[3];
			if (!(obj is int) || (int)obj != 1)
			{
				continue;
			}
			object obj2 = array2[4];
			if (!(obj2 is int) || (int)obj2 != 1)
			{
				continue;
			}
			goto IL_08ba;
			IL_08ba:
			if (array2[0] is int num5 && num5 > 0 && array2[1] is int num6 && num6 >= -1 && array2[2] is int num7 && num7 > 0 && (!fields.ContainsKey("[dungeon info]") || Exactly("[dungeon info]", new object[2] { num5, num6 })))
			{
				dictionary[key] = new QuestRule(num5, 0, minimum7, 0, num6, num7);
			}
			bool Exactly(string tag, params object[] values)
			{
				if (fields.TryGetValue(tag, out List<object[]> value2) && value2.Count == 1)
				{
					return value2[0].SequenceEqual(values, null);
				}
				return false;
			}
		}
		AddScenarioDungeonRules(dictionary);
		return dictionary;
	}

	








	private void AddScenarioDungeonRules(Dictionary<int, QuestRule> rules)
	{
		foreach (int key in content.Documents.Index("quest").Keys)
		{
			if (key <= 0 || key > 65535 || rules.ContainsKey(key))
			{
				continue;
			}
			Dictionary<string, List<object[]>> fields;
			try
			{
				fields = Sections(Read(PathFor("quest", key)));
			}
			catch (FileNotFoundException)
			{
				continue;
			}
			if (!fields.TryGetValue("[dungeon info]", out List<object[]> info) || info.Count != 1 || info[0].Length != 2 || !(info[0][0] is int dungeon) || dungeon <= 0 || !PvfNabelAdventure.IsScenarioDungeon((uint)dungeon))
			{
				continue;
			}
			bool epic = fields.TryGetValue("[grade]", out List<object[]> grade) && grade.Count == 1 && grade[0].SequenceEqual(new object[1] { "[epic]" }, null);
			if (!epic && PvfQuestChain.VisibilityReason(JsonSerializer.SerializeToElement(fields)) != null)
			{
				continue;
			}
			object[] level = One(fields, "[level]");
			if (level == null || level.Length != 2 || !(level[0] is int minimum))
			{
				continue;
			}
			int target = ScenarioClearMap(dungeon);
			rules[key] = new QuestRule(dungeon, target, minimum, 0, 0, 0, AuthoredBoss: target == 0);
		}
	}

	/// <summary>
	/// The authored terminal map of a dungeon's [clear condition]: the last map named by
	/// `[clear map]` `list` N m1..mN. Evidence (PVF, editor MCP read_file_slice of each dgn):
	/// 100004482 -> `list` 2 100014525 100014524 1, 100004485 -> 2 100014558 100014559 1,
	/// 100004488 -> 2 100014555 100014893 1, 100004489 -> 2 100014594 100015213 1; in every case the
	/// last id is the terminal map of the boss cell (its `layered` stack where one is authored).
	/// </summary>
	private static int ClearConditionMap(PvfToken[] tokens)
	{
		Dictionary<string, List<object[]>> fields = Sections(tokens);
		if (!fields.TryGetValue("[clear map]", out List<object[]> rows))
		{
			return 0;
		}
		int result = 0;
		foreach (object[] row in rows)
		{
			if (row.Length < 2 || !(row[1] is int count) || count <= 0)
			{
				continue;
			}
			for (int i = 2; i < row.Length && i < 2 + count; i++)
			{
				if (row[i] is int map && map > 0)
				{
					result = map;
				}
			}
		}
		return result;
	}

	/// <summary>Clear-condition terminal map of a scenario dungeon; 0 when it authors none.</summary>
	private int ScenarioClearMap(int dungeon)
	{
		if (dungeon <= 0 || !content.Documents.Index("dungeon").TryGetValue(dungeon, out string relative))
		{
			return 0;
		}
		try
		{
			return ClearConditionMap(Read(content.Documents.Resolve("dungeon", relative)));
		}
		catch (FileNotFoundException)
		{
			return 0;
		}
	}

	/// <summary>
	/// Door-grid cell that owns <paramref name="map"/> in the `[map specification]` list, walking the
	/// flat `kind x y id ...` stream one entry at a time (a row holds every cell of the dungeon, and a
	/// `layered` entry stacks its maps onto one cell).
	/// </summary>
	private static (int X, int Y)? CellOfMap(PvfToken[] tokens, int map)
	{
		if (map <= 0)
		{
			return null;
		}
		Dictionary<string, List<object[]>> fields = Sections(tokens);
		if (!fields.TryGetValue("[map specification]", out List<object[]> rows))
		{
			return null;
		}
		foreach (object[] row in rows)
		{
			int index = 0;
			while (index < row.Length)
			{
				if (!(row[index] is string kind))
				{
					index++;
					continue;
				}
				index++;
				List<int> values = new List<int>();
				while (index < row.Length && row[index] is int value)
				{
					values.Add(value);
					index++;
				}
				if (values.Count < 3)
				{
					continue;
				}
				bool mapped = ((kind == "map" || kind == "boss") ? values.Count == 3 && values[2] == map : kind == "layered" && values.Skip(2).Contains(map));
				if (mapped && values[0] >= 0 && values[1] >= 0)
				{
					return (values[0], values[1]);
				}
			}
		}
		return null;
	}

	private QuestAdventureRoom Room(Cell cell, int map, int basis, ref int sequence, bool story, PvfAdventureEnvelope envelope, int cinematic = 0, bool odyssey = false)
	{
		return RoomFromScript(cell, map, basis, ref sequence, story, envelope, cinematic, odyssey, Read(PathFor("map", map)));
	}

	private QuestAdventureRoom RoomFromScript(Cell cell, int map, int basis, ref int sequence, bool story, PvfAdventureEnvelope envelope, int cinematic, bool odyssey, PvfToken[] tokens)
	{
		QuestElevator questElevator = ElevatorOf(tokens);
		Actors actors;
		try
		{
			actors = ActorsOf(tokens, basis, sequence, story, odyssey, map);
		}
		catch (InvalidDataException ex)
		{
			throw Bad($"Map {map} actor data: {ex.Message}");
		}
		if ((object)questElevator != null)
		{
			actors = AddElevatorActors(actors, questElevator, sequence);
		}
		sequence += actors.Records.Length;
		if (cinematic != 0)
		{
			((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) tuple = Story(map);
			(int Id, PvfToken[] Tokens)[] item = tuple.Candidates;
			PvfToken[] item2 = tuple.Action;
			List<(int Id, PvfToken[] Tokens)>? valueOrDefault = Cinematics.GetValueOrDefault(map);
			bool flag = valueOrDefault != null && valueOrDefault.Any<(int, PvfToken[])>(((int Id, PvfToken[] Tokens) c) => c.Id == cinematic) && Nested(item2, "[TRIGGER]").Any((PvfToken[] t) => Value(t, "[ON END CINEMATIC]") is int num && num == cinematic);
			if ((!item.Any(((int Id, PvfToken[] Tokens) c) => c.Id == cinematic) && !flag) || !Has(item2, "[OUT DUNGEON]"))
			{
				throw Bad("Missing bound cinematic/town return");
			}
			actors = actors with
			{
				NonBlocking = actors.Records.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToArray()
			};
		}
		if (story && actors.Records.Length == actors.NonBlocking.Length && actors.Signals.Length == 0)
		{
			actors = actors with
			{
				Signals = TerminalSignals(map, actors)
			};
		}
		byte[] array = Convert.FromHexString(envelope.RoomPrefixHex);
		byte[] array2 = Convert.FromHexString(envelope.RoomTailHex);
		if (array.Length != 32 || array2.Length != 9 || array2.Take(3).Any((byte b) => b != 0))
		{
			throw Bad("Invalid CN115 adventure envelope");
		}
		checked
		{
			array[0] = (byte)cell.X;
			array[1] = (byte)cell.Y;
			return new QuestAdventureRoom(Convert.ToHexString(StartMapCn115.Build(new StartMapCn115.Body(array, (uint)map, actors.Records, array2[3], array2[4..]), compressed: true)), Compressed: true, actors.NonBlocking, envelope.RoomStatusHex)
			{
				Doors = cell.Doors,
				WarpTargets = cell.Warps,
				ClearSignalEntities = actors.Signals,
				LayerTransitionCinematics = story ? MapActionCinematics(map, tokens) : Array.Empty<uint>(),
				Elevator = questElevator,
				AutoMove = (AutoMoveOf(tokens) ?? (story ? ScriptedMove(cell, actors) : null)),
				CanRebirth = !Has(tokens, "[disable rebirth]")
			};
		}
	}

	private uint[] MapActionCinematics(int map, PvfToken[] mapTokens)
	{
		string actionPath = Value(mapTokens, "[basic action]") as string;
		if (string.IsNullOrWhiteSpace(actionPath))
		{
			return Array.Empty<uint>();
		}
		PvfToken[] action;
		try
		{
			action = Relative(PathFor("map", map), actionPath);
		}
		catch (FileNotFoundException)
		{
			return Array.Empty<uint>();
		}
		return action.Select((PvfToken token, int index) => (token, index))
			.Where(pair => pair.index > 0 && pair.token.Kind == 0 && pair.token.Bits > 0
				&& action[pair.index - 1].Text == "[CINEMATIC]")
			.Select(pair => checked((uint)pair.token.Bits))
			.Distinct()
			.ToArray();
	}

	private QuestAdventureProfile Profile(int dungeon, int index, Maze maze, int basis, int minimum, ushort quest, QuestAdventureRoom[] rooms, PvfAdventureEnvelope envelope)
	{
		return BuildProfile(dungeon, index, maze, basis, minimum, quest, rooms, envelope,
			Cn115DungeonKinds.ReadPvfType(Read(PathFor("dungeon", dungeon))));
	}

	private static QuestAdventureProfile BuildProfile(int dungeon, int index, Maze maze, int basis, int minimum,
		ushort quest, QuestAdventureRoom[] rooms, PvfAdventureEnvelope envelope, string? dungeonType)
	{
		bool flag = index > 255;
		if (!flag)
		{
			bool flag2 = ((basis < 1 || basis > 255) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((minimum < 1 || minimum > 255) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw Bad("Unsupported dungeon level/maze policy");
		}
		byte[] array = Convert.FromHexString(envelope.InfoHex);
		byte[] array2 = new byte[32];
		if (array.Length != 64)
		{
			throw Bad("Invalid CN115 dungeon info envelope");
		}
		checked
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)dungeon);
			array[7] = (byte)index;
			array[8] = (byte)maze.Boss.Item1;
			array[9] = (byte)maze.Boss.Item2;
			BinaryPrimitives.WriteUInt32LittleEndian(array2, (uint)dungeon);
			byte b;
			array2[10] = (b = byte.MaxValue);
			array2[9] = b;
			BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(16), quest);
		}
		return new QuestAdventureProfile((uint)dungeon, quest, envelope.SelectionHex, Convert.ToHexString(array2), Convert.ToHexString(array), envelope.LoadingAckHex, envelope.LoadingResultHex, envelope.ClearHex, envelope.ResultHex, envelope.RewardsHex, rooms, 0u)
		{
			MinimumLevel = (byte)minimum,
			BasisLevel = (byte)basis,
			DungeonType = dungeonType,
			Graph = (quest != 0)
		};
	}

	internal PvfAdventureCatalog RebindCachedCheckpoints(PvfAdventureCatalog catalog)
	{
		List<QuestAdventureProfile> profiles = new List<QuestAdventureProfile>();
		List<PvfAdventureExclusion> excluded = catalog.Excluded.ToList();
		foreach (QuestAdventureProfile cached in catalog.Quests)
		{
			QuestAdventureProfile profile = BindDungeonType(cached);
			if (profile.Quest is not (23053 or 23054 or 23055 or 23099 or 23105 or 23130))
			{
				profiles.Add(profile);
				continue;
			}
			PvfQuestObjectives.Objective objective = PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(Sections(Read(PathFor("quest", profile.Quest))))).Rule;
			if (objective is not PvfQuestObjectives.Checkpoints points || !Cn115CheckpointQuests.Supported(profile.Quest, points) || (!Cn115CheckpointQuests.DefaultRouteSupported(profile.Quest, points) && !templates.ExperimentalCheckpointQuests))
			{
				excluded.Add(new PvfAdventureExclusion(checked((int)profile.Id), Convert.FromHexString(profile.InfoHex)[7], profile.Quest, "Checkpoint objective requires its explicit experimental progress gate"));
				continue;
			}
			QuestAdventureRoom[] rooms = profile.Rooms.Select(r => BindCheckpointSignals(r, points.Targets) with
			{
				Layers = r.Layers.Select(layer => BindCheckpointSignals(layer, points.Targets)).ToArray()
			}).ToArray();
			uint terminalMonster = checked((uint)points.Targets[^1].Monster);
			QuestAdventureRoom terminal = rooms[^1].Scenes.Single(r => r.Map.Records.Any(a => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == terminalMonster));
			rooms[^1] = WithHuntSignal(rooms[^1], terminalMonster) with
			{
				Layers = rooms[^1].Layers.Select(r => WithHuntSignal(r, terminalMonster)).ToArray()
			};
			ValidateCheckpointBindings(rooms, points.Targets);
			PvfToken[] dungeon = Read(PathFor("dungeon", checked((int)profile.Id)));
			Dictionary<string, List<object[]>> fields = Sections(dungeon);
			profiles.Add(profile with
			{
				Rooms = rooms,
				ObjectiveMap = terminal.Map.MapId,
				ClearMap = terminal.Map.MapId,
				HuntMonster = terminalMonster,
				CheckpointTargets = points.Targets,
				DisableDrop = fields.ContainsKey("[disable drop item]"),
				DisableExperience = fields.ContainsKey("[disable exp]"),
				FreeSkillMaterials = Value(dungeon, "[free skill consume item]") is int free && free == 1,
				DisableCardReward = fields.ContainsKey("[disable clear reward]"),
				NoClearGold = fields.ContainsKey("[disable clear gold reward]") || fields.ContainsKey("[disable clear reward]")
			});
		}
		// Old JSON catalogs predate DungeonType. Rebind both sets from the pinned
		// PVF rather than accepting a missing or stale cached type as authoritative.
		var ordinary = catalog.Ordinary.Select(BindDungeonType).ToList();
		BindCourtyardWeekly(ordinary, excluded);
		BindUnlistedWeeklies(ordinary);
		BindWeeklyStraightRoutes(ordinary);
		BindWeeklyChallenge(ordinary, excluded);
		return catalog with { Ordinary = ordinary.ToArray(), Quests = profiles.ToArray(), Excluded = excluded.ToArray() };
	}

	// [SERVER_POLICY] The pinned inventory has both scripts, but neither list contains
	// the IDs. Resolve only these complete routes in memory; do not extend the raw indexes
	// or the generic adventure cache. No normal drops, card, gold or XP are enabled here.
	private void BindUnlistedWeeklies(List<QuestAdventureProfile> ordinary)
	{
		if (content.Source.Fingerprint != Cn115LocalActivityCalendar.Baseline) return;
		// Hope: non-hidden branches 0 -> 1 -> 4 -> 8. 550063 is an authored terminal
		// map, not the dummy boss coordinate. Restrict the doors to the four real pairs.
		Bind(8523, "dungeon/op_hope/op_hope.dgn", 95, 95, 2, 4,
		[
			(550040, 0, 1, 2, 21, "map/op_hope/eastslumber/op_eastslumber_0.map"),
			(550041, 0, 0, 8, 21, "map/op_hope/eastslumber/op_eastslumber_1.map"),
			(550043, 1, 1, 8, 20, "map/op_hope/keepercliff/op_keepercliff1.map"),
			(550045, 1, 2, 2, 19, "map/op_hope/keepercliff/op_keepercliff3.map"),
			(550052, 4, 1, 8, 20, "map/op_hope/echocave/op_echocave_1.map"),
			(550054, 4, 2, 2, 20, "map/op_hope/echocave/op_echocave_3.map"),
			(550062, 6, 2, 1, 22, "map/op_hope/dry_forest/op_d_f_1.map"),
			(550063, 7, 2, 4, 10, "map/op_hope/dry_forest/op_d_f_2.map")
		]);
		// Storm Lane: the owner intersection permits both directions. Use the local
		// dark/count orientation for 100000003, which is also in stormlane.etc.
		Bind(100000003, "dungeon/kcontents3/stormlane/dark/count.dgn", 135, 96, 4, 8,
		[
			(100000090, 0, 0, 8, 7, "map/kcontents3/stormlane/100000090.map"),
			(100000092, 0, 1, 3, 9, "map/kcontents3/stormlane/100000092.map"),
			(100000093, 1, 1, 5, 10, "map/kcontents3/stormlane/100000093.map"),
			(100000096, 2, 1, 5, 7, "map/kcontents3/stormlane/100000096.map"),
			(100000097, 3, 1, 12, 7, "map/kcontents3/stormlane/100000097.map"),
			(100000099, 3, 2, 2, 1, "map/kcontents3/stormlane/100000099.map")
		]);

		void Bind(int id, string file, int basis, int minimum, byte difficulty, int cost,
			(int Id, int X, int Y, int Doors, int Count, string File)[] path)
		{
			if (ordinary.Any(p => p.Id == id) || content.Documents.Index("dungeon").ContainsKey(id) || !content.Source.Contains(file)
				|| path.Any(p => content.Documents.Index("map").ContainsKey(p.Id) || !content.Source.Contains(p.File))) return;
			bool hope = id == 8523;
			var tokens = Read(file);
			var fields = Sections(tokens);
			if (One(fields, "[minimum required level]") is not [int min] || min != minimum ||
				One(fields, "[basis level]") is not [int level] || level != basis ||
				One(fields, "[designate dungeon difficulty]") is not [int forced] || forced != difficulty ||
				One(fields, "[difficulty]") is not [int diff] || diff != difficulty || fields.ContainsKey("[no fatigue]")) return;
			if (hope ? One(fields, "[operation hope dungeon]") is not [1] :
				!fields.ContainsKey("[storm lane dungeon]") || One(fields, "[use fatigue only start dungeon]") is not [8]) return;
			int[] starts = tokens.Select((t,i) => (t,i)).Where(v => v.t.Kind == 3 && v.t.Text == "[maze info]").Select(v => v.i).ToArray();
			if (starts.Length != (hope ? 5 : 1)) return;
			var first = tokens[starts[0]..(hope ? starts[1] : tokens.Length)];
			if (hope && One(Sections(first), "[clear map]") is not ["list", 3, 550059, 550061, 550063, 1]) return;
			var maze = MazeOf(first, warps: hope ? Warps(tokens) : null);
			if (maze.Start != (path[0].X, path[0].Y) || maze.Cells.Length != (hope ? 23 : 6) ||
				maze.Boss != (hope ? (8,1) : (3,2))) return;
			var rooms = new List<QuestAdventureRoom>();
			int sequence = 1;
			for (int i = 0; i < path.Length; i++)
			{
				var p = path[i];
				var cell = maze.Cells.SingleOrDefault(c => c.Key == (p.X,p.Y) && c.Map == p.Id);
				if (cell == null || (cell.Doors & p.Doors) != p.Doors) return;
				bool warp = hope && i is 1 or 3 or 5;
				if (warp ? cell.Warps is not [[int x, int y, ..]] || (x,y) != (path[i+1].X,path[i+1].Y) : cell.Warps.Length != 0) return;
				var script = Read(p.File);
				var owners = One(Sections(script), "[dungeon]");
				if (owners == null || !owners.Contains(id) || (hope && owners.Length != 1)) return;
				var room = RoomFromScript(cell with { Doors = p.Doors }, p.Id, basis, ref sequence, false, templates.Ordinary, 0, false, script);
				if (room.Map.Records.Length != p.Count) return;
				rooms.Add(room);
			}
			var route = BuildProfile(id, 0, maze with { Boss = (path[^1].X,path[^1].Y) }, basis, minimum, 0,
				rooms.ToArray(), templates.Ordinary, hope ? "operation hope dungeon" : "storm lane dungeon") with
			{
				EntryDifficulties = [difficulty], StartFatigue = cost, MinimumStartFatigue = cost,
				ClearMap = (uint)path[^1].Id, DisableDrop = true, DisableExperience = true, DisableCardReward = true, NoClearGold = true
			};
			ordinary.Add(route.SelectDifficulty(difficulty));
		}
	}

	// [SERVER_POLICY] The three assignments opt into a single horizontal route each.
	// Never publish inferred IDs to the global lists or enable fallback drops. The pinned
	// detective files are matched by their authored coordinates and owner, not the suffix.

	// [SERVER_POLICY] Require a complete pinned nine-stage set. The original scripts
	// suppress per-room fatigue; only the first admission charges the challenge cost.
	private void BindWeeklyChallenge(List<QuestAdventureProfile> ordinary, List<PvfAdventureExclusion> excluded)
	{
		if (content.Source.Fingerprint != Cn115LocalActivityCalendar.Baseline) return;
		var limits = Sections(Read("etc/dungeonetc/sirocochallenge.etc"));
		if (One(limits, "[limit level]") is not [100] || One(limits, "[need fatigue]") is not [30] ||
			One(limits, "[limit daily enter count]") is not [1] || One(limits, "[limit weekly enter count]") is not [2] ||
			One(limits, "[account character limit]") is not [3] || One(limits, "[ignore reward dungeon]") is not [100000539]) return;
		(string Dungeon, (int Actors, string Script)[] Rooms)[] stages =
		[
			("dungeon/kcontents2/siroco_challenge/1_gate_of_rules.dgn", [(0, "map/kcontents2/siroco_challenge/1_gate_of_rules/100001902.map"), (11, "map/kcontents2/siroco_challenge/1_gate_of_rules/100001903.map"), (1, "map/kcontents2/siroco_challenge/1_gate_of_rules/100001904.map")]),
			("dungeon/kcontents2/siroco_challenge/2_gate_of_intelligence.dgn", [(0, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001905.map"), (1, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001906.map"), (10, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001907.map"), (1, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001908.map"), (10, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001909.map"), (1, "map/kcontents2/siroco_challenge/2_gate_of_intelligence/100001910.map")]),
			("dungeon/kcontents2/siroco_challenge/3_gate_of_suffering.dgn", [(0, "map/kcontents2/siroco_challenge/3_gate_of_suffering/100001911.map"), (1, "map/kcontents2/siroco_challenge/3_gate_of_suffering/100001912.map"), (8, "map/kcontents2/siroco_challenge/3_gate_of_suffering/100001913.map"), (1, "map/kcontents2/siroco_challenge/3_gate_of_suffering/100001914.map")]),
			("dungeon/kcontents2/siroco_challenge/4_float_of_castle.dgn", [(0, "map/kcontents2/siroco_challenge/4_float_of_castle/100001915.map"), (1, "map/kcontents2/siroco_challenge/4_float_of_castle/100001916.map"), (8, "map/kcontents2/siroco_challenge/4_float_of_castle/100001917.map"), (1, "map/kcontents2/siroco_challenge/4_float_of_castle/100001918.map")]),
			("dungeon/kcontents2/siroco_challenge/5_gencoffin.dgn", [(0, "map/kcontents2/siroco_challenge/5_gencoffin/100001919.map"), (1, "map/kcontents2/siroco_challenge/5_gencoffin/100001920.map"), (1, "map/kcontents2/siroco_challenge/5_gencoffin/100001921.map"), (5, "map/kcontents2/siroco_challenge/5_gencoffin/100001922.map"), (1, "map/kcontents2/siroco_challenge/5_gencoffin/100001923.map")]),
			("dungeon/kcontents2/siroco_challenge/6_truecoffin_reste.dgn", [(0, "map/kcontents2/siroco_challenge/6_truecoffin_1/100001924.map"), (1, "map/kcontents2/siroco_challenge/6_truecoffin_1/100001925.map")]),
			("dungeon/kcontents2/siroco_challenge/7_truecoffin_leveche.dgn", [(0, "map/kcontents2/siroco_challenge/7_truecoffin_2/100001926.map"), (1, "map/kcontents2/siroco_challenge/7_truecoffin_2/100001927.map")]),
			("dungeon/kcontents2/siroco_challenge/8_truecoffin_ghili.dgn", [(0, "map/kcontents2/siroco_challenge/8_truecoffin_3/100001928.map"), (1, "map/kcontents2/siroco_challenge/8_truecoffin_3/100001929.map")]),
			("dungeon/kcontents2/siroco_challenge/9_incoffin.dgn", [(0, "map/kcontents2/siroco_challenge/9_incoffin/100001930.map"), (1, "map/kcontents2/siroco_challenge/9_incoffin/100001931.map")]),
		];
		var routes = new List<QuestAdventureProfile>();
		int map = 100001902;
		for (int i = 0; i < stages.Length; ++i)
		{
			int id = 100000531 + i;
			var stage = stages[i];
			if (ordinary.Any(p => p.Id == id) || excluded.Any(e => e.Dungeon == id && e.Quest == 0)) return;
			if (!PathFor("dungeon", id).Replace('\\', '/').Equals(stage.Dungeon, StringComparison.OrdinalIgnoreCase)) return;
			var tokens = Read(PathFor("dungeon", id));
			var fields = Sections(tokens);
			if (One(fields, "[basis level]") is not [135] || One(fields, "[minimum required level]") is not [100] ||
				One(fields, "[designate dungeon difficulty]") is not [2] || One(fields, "[difficulty]") is not [2] ||
				One(fields, "[limit party count]") is not [1] || One(fields, "[prohibit practice]") is not [1] ||
				!fields.ContainsKey("[challenge siroco dungeon]") || !fields.ContainsKey("[no fatigue]") ||
				!fields.ContainsKey("[disable clear reward]")) return;
			var maze = MazeOf(tokens);
			var cells = maze.Cells.OrderBy(c => c.X).ToArray();
			if (maze.Start != (0,0) || maze.Boss != (stage.Rooms.Length-1,0) || cells.Length != stage.Rooms.Length) return;
			int sequence = 1;
			var rooms = new List<QuestAdventureRoom>();
			for (int j = 0; j < cells.Length; ++j, ++map)
			{
				var cell = cells[j];
				int mask = j == 0 ? 1 : j == cells.Length-1 ? 4 : 5;
				if (cell.Key != (j,0) || cell.Map != map || cell.Doors != mask ||
					!PathFor("map", map).Replace('\\', '/').Equals(stage.Rooms[j].Script, StringComparison.OrdinalIgnoreCase) ||
					One(Sections(Read(PathFor("map", map))), "[dungeon]") is not [int owner] || owner != id) return;
				var room = Room(cell, map, 135, ref sequence, false, templates.Ordinary);
				if (room.Map.Records.Length != stage.Rooms[j].Actors) return;
				rooms.Add(room);
			}
			var route = Profile(id, 0, maze, 135, 100, 0, rooms.ToArray(), templates.Ordinary) with
			{
				EntryDifficulties = [2], ClearMap = (uint)(map-1), NoFatigue = i != 0,
				StartFatigue = i == 0 ? 30 : null, MinimumStartFatigue = i == 0 ? 30 : null,
				DisableDrop = true, DisableExperience = true, DisableCardReward = true, NoClearGold = true
			};
			routes.Add(route.SelectDifficulty(2));
		}
		if (map != 100001932 || routes.Count != 9) return;
		ordinary.AddRange(routes);
	}

	private void BindWeeklyStraightRoutes(List<QuestAdventureProfile> ordinary)
	{
		if (content.Source.Fingerprint != Cn115LocalActivityCalendar.Baseline) return;
		Bind(400000096, "dungeon/gcontents/191128_weekdungeon/chn_weekdungeon_400000096.dgn", 9, 1,
		[
			(400000466, 0, "map/gcontents/191128_weekdungeon/detective/weekd_(0,0)_detective_400000403.map"),
			(400000467, 4, "map/gcontents/191128_weekdungeon/detective/weekd_(1,0)_detective_400000404.map"),
			(400000468, 6, "map/gcontents/191128_weekdungeon/detective/weekd_(2,0)_detective_400000405.map"),
			(400000469, 7, "map/gcontents/191128_weekdungeon/detective/weekd_(3,0)_detective_400000406.map"),
			(400000470, 1, "map/gcontents/191128_weekdungeon/detective/weekd_(4,0)_detective_400000407.map")
		]);
		Bind(9650, "dungeon/kcontents3/worldboss_evil/world_evil_normal.dgn", 24, 1,
		[
			(653500, 0, "map/kcontents3/worldboss_evil/653500.map"),
			(653503, 6, "map/kcontents3/worldboss_evil/653503.map"),
			(653506, 1, "map/kcontents3/worldboss_evil/653506.map"),
			(653504, 7, "map/kcontents3/worldboss_evil/653504.map"),
			(653513, 1, "map/kcontents3/worldboss_evil/653513.map")
		]);
		Bind(100000199, "dungeon/kcontents3/cryptofpain/cryptofpain_challenge.dgn", 1, 0,
		[
			(100000539, 0, "map/kcontents3/crypt_of_pain_challenge/100000539_start.map"),
			(100000540, 5, "map/kcontents3/crypt_of_pain_challenge/100000540_buff.map"),
			(100000541, 5, "map/kcontents3/crypt_of_pain_challenge/100000541_buff.map"),
			(100000542, 1, "map/kcontents3/crypt_of_pain_challenge/100000542_named_cidre.map"),
			(100000543, 5, "map/kcontents3/crypt_of_pain_challenge/100000543_buff.map"),
			(100000544, 5, "map/kcontents3/crypt_of_pain_challenge/100000544_buff.map"),
			(100000545, 1, "map/kcontents3/crypt_of_pain_challenge/100000545_named_ouzo.map"),
			(100000546, 1, "map/kcontents3/crypt_of_pain_challenge/100000546_boss.map")
		]);

		void Bind(int id, string file, int variants, byte difficulty, (int Map, int Actors, string Script)[] route)
		{
			if (ordinary.Any(p => p.Id == id) || content.Documents.Index("dungeon").ContainsKey(id) || !content.Source.Contains(file)
				|| route.Any(p => content.Documents.Index("map").ContainsKey(p.Map) || !content.Source.Contains(p.Script))) return;
			bool detective = id == 400000096, trace = id == 9650;
			int basis = detective ? 50 : 135, minimum = detective ? 50 : 100;
			var tokens = Read(file);
			var fields = Sections(tokens);
			if (One(fields, "[minimum required level]") is not [int min] || min != minimum ||
				One(fields, "[basis level]") is not [int level] || level != basis ||
				fields.ContainsKey("[no fatigue]") != detective || One(fields, "[limit party count]") is not [1] && !trace) return;
			if (detective)
			{
				var weekly = Sections(Read("etc/weeklydungeon.etc"));
				if (!fields.ContainsKey("[weekly dungeon]") || !fields.ContainsKey("[disable clear reward]") ||
					One(fields, "[designate dungeon difficulty]") is not [1] || One(fields, "[remain dungeon count]") is not [300000215] ||
					One(weekly, "[reset day index]") is not [4] || One(weekly, "[weekly default enter count]") is not [3]) return;
			}
			else
			{
				if (One(fields, "[use fatigue only start dungeon]") is not [8]) return;
				if (trace ? One(fields, "[dungeon type]") is not ["dark dimension"] || One(fields, "[designate dungeon difficulty]") is not [1]
					: One(fields, "[dungeon type]") is not ["crypt of pain dungeon"] || One(fields, "[select dungeon normal disable]") is not [1]
					|| One(fields, "[difficulty level]") is not [1,1,0,0,0] || !fields.ContainsKey("[flexible difficulty table]")) return;
			}
			int[] starts = tokens.Select((t,i) => (t,i)).Where(v => v.t.Kind == 3 && v.t.Text == "[maze info]").Select(v => v.i).ToArray();
			if (starts.Length != variants) return;
			var maze = MazeOf(tokens[starts[0]..(variants > 1 ? starts[1] : tokens.Length)], warps: trace ? Warps(tokens) : null);
			if (maze.Start != (0,0) || maze.Boss != (route.Length-1,0) || maze.Cells.Length != (trace ? 10 : route.Length)) return;
			var rooms = new List<QuestAdventureRoom>();
			int sequence = 1;
			for (int i = 0; i < route.Length; i++)
			{
				var row = route[i];
				var cell = maze.Cells.SingleOrDefault(c => c.Key == (i,0) && c.Map == row.Map);
				int mask = i == 0 ? 1 : i == route.Length-1 ? 4 : 5;
				if (cell == null || cell.Doors != (trace && i is 1 or 3 ? 13 : mask)) return;
				var script = Read(row.Script);
				if (One(Sections(script), "[dungeon]") is not [int owner] || owner != id) return;
				// Clip the Trace side branches, including their return warps. Do not add edges.
				var room = RoomFromScript(cell with { Doors = mask, Warps = [] }, row.Map, basis, ref sequence, false, templates.Ordinary, 0, false, script);
				if (room.Map.Records.Length != row.Actors) return;
				rooms.Add(room);
			}
			var profile = BuildProfile(id, 0, maze, basis, minimum, 0, rooms.ToArray(), templates.Ordinary,
				detective ? "weekly dungeon" : Cn115DungeonKinds.ReadPvfType(tokens)) with
			{
				EntryDifficulties = [difficulty], ClearMap = (uint)route[^1].Map, NoFatigue = detective,
				StartFatigue = detective ? null : 8, MinimumStartFatigue = detective ? null : 8,
				DisableDrop = true, DisableExperience = true, DisableCardReward = true, NoClearGold = true
			};
			ordinary.Add(profile.SelectDifficulty(difficulty));
		}
	}

	// [SERVER_POLICY] The local weekly route uses the first authored maze on two adjacent
	// floors only. Do not enable the other linked floors or generic loot on this no-fatigue route.
	private void BindCourtyardWeekly(List<QuestAdventureProfile> ordinary, List<PvfAdventureExclusion> excluded)
	{
		if (content.Source.Fingerprint != Cn115LocalActivityCalendar.Baseline) return;
		foreach (int id in new[] { 400000900, 400000901 })
		{
			const string outside = "Ordinary variant outside existing selection";
			if (ordinary.Any(p => p.Id == id) || !excluded.Where(e => e.Dungeon == id && e.Quest == 0 && e.Reason == outside)
				.Select(e => e.Maze).Order().SequenceEqual(new[] { 0, 1, 2 })) continue;
			string path = PathFor("dungeon", id);
			int floor = id - 400000896;
			if (!path.Replace('\\', '/').Equals($"dungeon/gcontents/200716_worldboss_evil/world_evil_level_0{floor}.dgn", StringComparison.OrdinalIgnoreCase)) continue;
			var tokens = Read(path);
			var fields = Sections(tokens);
			if (One(fields, "[basis level]") is not [135] || One(fields, "[minimum required level]") is not [100] ||
				One(fields, "[designate dungeon difficulty]") is not [4] || One(fields, "[difficulty]") is not [4] ||
				!fields.ContainsKey("[no fatigue]") || !fields.ContainsKey("[world boss dark dimension dungeon]")) continue;
			int[] starts = tokens.Select((t,i) => (t,i)).Where(v => v.t.Kind == 3 && v.t.Text == "[maze info]").Select(v => v.i).ToArray();
			if (starts.Length != 3) continue;
			var maze = MazeOf(tokens[starts[0]..starts[1]]);
			var cells = maze.Cells.OrderBy(c => c.X).ToArray();
			if (maze.Start != (0,0) || maze.Boss != (3,0) || cells.Any(c => c.Y != 0) ||
				!cells.Select(c => c.Map).SequenceEqual(new[] { 400001632, 400001633, 400001634, 400001648 })) continue;
			int sequence = 1;
			var rooms = new List<QuestAdventureRoom>();
			foreach (var cell in cells) rooms.Add(Room(cell, cell.Map, 135, ref sequence, false, templates.Ordinary));
			if (rooms[^1].Map.Records.Length == 0) continue;
			var route = Profile(id, 0, maze, 135, 100, 0, rooms.ToArray(), templates.Ordinary) with
			{
				EntryDifficulties = [4], NoFatigue = true, DisableDrop = true, DisableExperience = true,
				DisableCardReward = true, NoClearGold = true
			};
			ordinary.Add(route.SelectDifficulty(4));
			excluded.RemoveAll(e => e.Dungeon == id && e.Quest == 0 && e.Maze == 0 && e.Reason == outside);
		}
	}

	private QuestAdventureProfile BindDungeonType(QuestAdventureProfile profile)
	{
		return profile with { DungeonType = Cn115DungeonKinds.ReadPvfType(Read(PathFor("dungeon", checked((int)profile.Id)))) };
	}

	public PvfAdventureCatalog Build()
	{
		Dictionary<int, QuestRule> dictionary = QuestRules();
		var dungeonIndex = content.Documents.Index("dungeon");
		Console.Error.WriteLine($"[adv] dungeonIndex={dungeonIndex.Count} has89={dungeonIndex.ContainsKey(89)} questRules={dictionary.Count} has89Rule={dictionary.ContainsKey(89)}");
		List<QuestAdventureProfile> list = new List<QuestAdventureProfile>();
		Dictionary<int, List<QuestAdventureProfile>> dictionary2 = new Dictionary<int, List<QuestAdventureProfile>>();
		List<PvfAdventureExclusion> list2 = new List<PvfAdventureExclusion>();
		HashSet<int> hashSet = (content.Source.Contains("contents/system/legionsystem/legionsystem.cos") ? (from s in content.GetPvfLegions().Definitions.Values.SelectMany((PvfLegionCatalog.Definition r) => r.Stages)
			select s.Dungeon).ToHashSet() : new HashSet<int>());
		HashSet<int> hashSet2 = new HashSet<int>();
		PvfLegacyHellCatalog pvfLegacyHellCatalog = (content.Source.Contains("etc/hellparty.etc") ? new PvfLegacyHellCatalog(content.Source) : null);
		if (content.Source.Contains("etc/semiraid/mtrangeofexile/mtrangeofexile.cos"))
		{
			hashSet2.UnionWith(content.GetExile().Dungeons);
		}
		if (content.Source.Contains("etc/semiraid/evildomwar/evildomwar.etc"))
		{
			hashSet2.UnionWith(content.GetEvildomWar().Dungeons);
		}
		int key;
		foreach (KeyValuePair<int, string> item2 in content.Documents.Index("dungeon"))
		{
			item2.Deconstruct(out key, out var value);
			int num = key;
			string text = value;
			string text2 = content.Documents.Resolve("dungeon", text);
			bool flag = PvfTrainingRoom.Matches(num, text2);
			PvfToken[] tokens = Read(text2);
			int[] array = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
				where p.t.Kind == 3 && p.t.Text == "[maze info]"
				select p.i).ToArray();
			// Temple of Death (QST 22900 / DGN 100004134) is a single authored
			// object-style maze: it has [size]/[greed]/[start map]/[boss map]
			// and [map specification], but no [maze info] section. Treat the
			// first [size] as the maze boundary so the existing MazeOf/Room,
			// quest-connection synthesis and ordinary clear handler are reused.
			// This is deliberately pinned to the PVF dungeon id; no generic
			// fallback is introduced for other specialised dungeons.
			bool emptyTempleMaze = false;
			if (num == 100004134 && array.Length == 1)
			{
				Dictionary<string, List<object[]>> authoredSections = Sections(tokens);
				emptyTempleMaze = authoredSections.TryGetValue("[maze info]", out List<object[]> mazeRows)
					&& mazeRows.Count == 1 && mazeRows[0].Length == 0;
			}
			if (num == 100004134 && (array.Length == 0 || emptyTempleMaze))
			{
				int authoredStart = Array.FindIndex(tokens, t => t.Kind == 3 && t.Text == "[size]");
				if (authoredStart >= 0)
				{
					array = new int[1] { authoredStart };
				}
			}
			bool flag2 = hashSet2.Contains(num) || text2.StartsWith("dungeon/beast_metrocenter/", StringComparison.Ordinal) || tokens.Select((PvfToken t, int i) => (t: t, i: i)).Any(delegate((PvfToken t, int i) p)
			{
				bool flag10 = p.t.Kind == 3 && p.t.Text == "[dungeon type]" && p.i + 1 < tokens.Length;
				if (flag10)
				{
					bool flag11;
					switch (tokens[p.i + 1].Text)
					{
					case "noblesse code":
					case "noblesse code boss":
					case "code name gaebolg":
						flag11 = true;
						break;
					default:
						flag11 = false;
						break;
					}
					flag10 = flag11;
				}
				return flag10;
			});
			bool flag3 = tokens.Select((PvfToken t, int i) => (t: t, i: i)).Any(((PvfToken t, int i) p) => p.t.Kind == 3 && p.t.Text == "[dungeon type]" && p.i + 1 < tokens.Length && tokens[p.i + 1].Text == "asrahan scriptorium");
			if (array.Length == 0)
			{
				if (flag2)
				{
					list2.Add(new PvfAdventureExclusion(num, 0, 0, "当前版本未开放：遗留专属玩法不能通过普通入口进入"));
				}
				if (flag3)
				{
					list2.Add(new PvfAdventureExclusion(num, 0, 0, "Scriptorium uses COS waves and dedicated paid admission, without ordinary maze info"));
				}
				continue;
			}
			bool flag4 = OnlyQuestMazes(tokens);
			Dictionary<string, List<object[]>> dictionary3 = Sections(tokens[..array[0]]);
			object[] array2 = One(dictionary3, "[basis level]");
			object[] array3 = One(dictionary3, "[minimum required level]");
			int num2 = ((array2 != null && array2.Length == 1 && array2[0] is int num3) ? num3 : 0);
			int num4 = ((array3 != null && array3.Length == 1 && array3[0] is int num5) ? num5 : 0);
			if (flag && num2 == 0)
			{
				num2 = num4;
			}
			PvfToken[] array4 = tokens.Take(array[0]).SkipWhile((PvfToken t) => t.Text != "[experience increasing point]").Skip(1)
				.TakeWhile((PvfToken t) => t.Kind != 3)
				.ToArray();
			decimal obj;
			if (array4.Length != 0)
			{
				if (array4.Length != 1)
				{
					throw Bad("Invalid dungeon experience weight");
				}
				obj = PvfDungeonExperience.Number(array4[0]);
			}
			else
			{
				obj = 1m;
			}
			decimal experienceWeight = obj;
			List<(int, Maze)> list3 = new List<(int, Maze)>();
			Dictionary<int, uint?> dictionary4 = new Dictionary<int, uint?>();
			HashSet<int> hashSet3 = new HashSet<int>();
			// [quest connection] is the PVF's authoritative distinction between a
			// story maze and an ordinary maze. If any maze in this dungeon authors
			// quest routes, do not infer every same-dungeon QuestRule into each
			// unbound maze (dungeon 3 has ordinary maze 0 and quest 3145 in maze 1).
			bool dungeonHasAuthoredQuestConnections = false;
			for (int mazeIndex = 0; mazeIndex < array.Length; mazeIndex++)
			{
				PvfToken[] mazeTokens = tokens[array[mazeIndex]..((mazeIndex + 1 < array.Length) ? array[mazeIndex + 1] : tokens.Length)];
				Dictionary<string, List<object[]>> mazeFields = Sections(mazeTokens);
				if (mazeFields.TryGetValue("[quest connection]", out List<object[]> authoredLinks) && authoredLinks.Count > 0)
				{
					dungeonHasAuthoredQuestConnections = true;
					break;
				}
			}
			for (int num6 = 0; num6 < array.Length; num6++)
			{
				PvfToken[] subArray = tokens[array[num6]..((num6 + 1 < array.Length) ? array[num6 + 1] : tokens.Length)];
				Dictionary<string, List<object[]>> dictionary5 = Sections(subArray);
				bool hadQuestConnection = dictionary5.ContainsKey("[quest connection]");
				if (!dictionary5.ContainsKey("[quest connection]"))
				{
					dictionary5["[quest connection]"] = new List<object[]>();
				}
				List<object[]> scenarioConn = dictionary5["[quest connection]"];
				int appended = 0;
				foreach (int linkedQuest in ScenarioQuestLinksFor(num))
				{
					if (!scenarioConn.Any((object[] r) => r.Length >= 2 && r[1] is int q && q == linkedQuest))
					{
						scenarioConn.Add(new object[2] { 0, linkedQuest });
						appended++;
					}
				}
				// Preserve DGN 7's authored maze links, but append the one exact
				// creature-evolution route only to the maze containing its PVF boss map.
				if (num == 7 && dictionary.TryGetValue(2105, out QuestRule halphasRule) && halphasRule.Dungeon == 7
					&& dictionary5.TryGetValue("[map specification]", out List<object[]> mapRows)
					&& mapRows.Any(row => row.Contains(58582))
					&& !scenarioConn.Any(row => row.Length >= 2 && row[1] is int q && q == 2105))
				{
					scenarioConn.Add(new object[2] { 0, 2105 });
				}
				// For dungeons with no authored quest maze, keep the legacy fallback
				// that synthesizes profiles from QuestRule. Never use it to duplicate
				// a quest which the PVF already binds to a specific maze.
				if (!dungeonHasAuthoredQuestConnections && !hadQuestConnection)
				{
					foreach (KeyValuePair<int, QuestRule> candidate in dictionary)
					{
						if (candidate.Value.Dungeon == num
							&& !(candidate.Key == 23111 && candidate.Value.MazeStartIndex.HasValue && candidate.Value.MazeStartIndex.Value != num6)
							&& !scenarioConn.Any((object[] r) => r.Length >= 2 && r[1] is int q && q == candidate.Key))
						{
							scenarioConn.Add(new object[2] { 0, candidate.Key });
							appended++;
						}
					}
				}
				// Preserve ordinary routing when no original or inferred quest binding exists.
				if (!hadQuestConnection && scenarioConn.Count == 0)
				{
					dictionary5.Remove("[quest connection]");
				}
				if (appended > 0 && num >= 100004400)
				{
					Console.Error.WriteLine("[scen] dungeon=" + num + " appended " + appended + " quest link(s)");
				}
				if (!dictionary5.ContainsKey("[quest connection]"))
				{
					Dictionary<int, List<int>> diagLinks = ScenarioQuestLinks();
					if (num >= 100004400)
					{
						Console.Error.WriteLine("[scen] dungeon=" + num + " section=" + num6 + " links=" + (diagLinks.ContainsKey(num) ? string.Join(",", diagLinks[num]) : "none"));
					}
					if (diagLinks.TryGetValue(num, out List<int> scenarioQuests))
					{
						dictionary5["[quest connection]"] = scenarioQuests.Select((int q) => new object[2] { 0, q }).ToList();
					}
				}
				if (!dictionary5.ContainsKey("[quest connection]"))
				{
					if (flag2)
					{
						list2.Add(new PvfAdventureExclusion(num, num6, 0, "当前版本未开放：遗留专属玩法不能通过普通入口进入"));
						continue;
					}
					if (flag3)
					{
						list2.Add(new PvfAdventureExclusion(num, num6, 0, "Scriptorium requires COS waves, paid solo admission and cumulative rewards"));
						continue;
					}
					object[] array5 = One(dictionary5, "[maze chance rate]");
					dictionary4[num6] = ((array5 != null && array5.Length == 1 && array5[0] is int num7 && num7 >= 0) ? new uint?((uint)num7) : ((uint?)null));
					try
					{
						bool flag5 = false;
						try
						{
							flag5 = (object)pvfLegacyHellCatalog?.FindRoute(num, num6) != null;
						}
						catch (Exception ex) when (((ex is InvalidDataException || ex is FileNotFoundException) ? 1 : 0) != 0)
						{
						}
						if (flag5)
						{
							hashSet3.Add(num6);
						}
						bool flag6 = text.Contains("aradodyssey/", StringComparison.OrdinalIgnoreCase);
						(int, int, int, int)[] warps = (flag6 ? Warps(tokens) : null);
						bool ordinaryCompatibility = flag5;
						Maze maze;
						try
						{
							maze = MazeOf(subArray, flag6, warps, null, ordinaryCompatibility);
						}
						catch (InvalidDataException gate) when (!flag6 && gate.Message == "Disconnected cells need additional movement rules")
						{
							// [warp map condition] is the maze's own authored movement rule set. The
							// aradodyssey mazes already consume it; everywhere else a door-only walk
							// was the only accepted route, so every dungeon that authors a gate,
							// ladder or passage between non-adjacent cells was dropped wholesale.
							// Retry with the authored warps only after the door-only walk fails, so
							// dungeons that already resolve keep their existing route.
							(int, int, int, int)[] authoredWarps = Warps(tokens);
							if (authoredWarps.Length == 0)
							{
								throw;
							}
							maze = MazeOf(subArray, flag6, authoredWarps, null, ordinaryCompatibility);
						}
						if (flag6)
						{
							Cell[] cells = maze.Cells;
							for (key = 0; key < cells.Length; key++)
							{
								Cell cell = cells[key];
								Read(PathFor("map", cell.Map));
							}
						}
						else
						{
							maze = maze with
							{
								Cells = maze.Cells.Select(ResolveOrdinaryMap).ToArray()
							};
						}
						list3.Add((num6, maze));
					}
					catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is FileNotFoundException || ex2 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num6, 0, ex2.Message));
					Console.Error.WriteLine($"[adv] dungeon={num} section={num6} excluded: {ex2.Message}");
					}
					continue;
				}
				foreach (object[] item3 in dictionary5["[quest connection]"])
				{
					if (item3.Length < 2 || !(item3[1] is int num8) || !dictionary.TryGetValue(num8, out var rule) || rule.Dungeon != num)
					{
						continue;
					}
					try
					{
						if (Has(subArray, "[tournament dungeon]"))
						{
							QuestAdventureProfile item = Tournament(num, num6, rule, checked((ushort)num8), num2, tokens);
							if (!dictionary2.TryGetValue(num8, out var value2))
							{
								value2 = (dictionary2[num8] = new List<QuestAdventureProfile>());
							}
							value2.Add(item);
							continue;
						}
						// Scenario dungeons terminate on their [clear condition] map, and 100004482/100004485
						// author a [boss map] outside their own door grid, so build the maze on the cell that
						// owns the rule's target and accept the authored [pathgate object] route instead of a
						// door-only walk. Both relaxations are limited to the 10 scenario dungeons.
						bool scenarioDungeon = (num > 0 && PvfNabelAdventure.IsScenarioDungeon((uint)num));
						(int, int)? scenarioBossCell = (scenarioDungeon ? CellOfMap(subArray, rule.Target) : null);
						Maze maze2 = (num == 100004134)
							? ObjectRaidMazeOf(tokens)
							: MazeOf(subArray, quest: true, Warps(tokens), rule.MazeStartIndex, false, scenarioBossCell, scenarioDungeon);
						if (rule.NpcScenario)
						{
							rule = NpcScenarioRule(rule, maze2);
						}
						if (rule.Cinematic != 0 && rule.AutoExitCinematic && new string[3] { "[disable exp]", "[disable drop item]", "[disable clear reward]" }.Any((string t) => !Has(tokens, t)))
						{
							throw Bad("Cinematic lacks PVF no-reward policy");
						}
						int targetMap = ((rule.HuntMonster > 0) ? HuntMap(maze2, rule.HuntMonster, num2) : (rule.AuthoredBoss ? maze2.Cells.Single(delegate(Cell c)
						{
							(int, int) key3 = c.Key;
							(int, int) boss2 = maze2.Boss;
							return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
						}).Map : rule.Target));
						Cell cell2 = maze2.Cells.SingleOrDefault((Cell c) => c.Map == targetMap || c.Layers.Contains(targetMap)) ?? throw Bad("Quest target is absent from maze");
						maze2 = maze2 with
						{
							Boss = cell2.Key
						};
						int sequence = 1;
						List<QuestAdventureRoom> list5 = new List<QuestAdventureRoom>();
						foreach (Cell item4 in maze2.Cells.OrderBy(delegate(Cell c)
						{
							(int, int) key3 = c.Key;
							(int, int) start = maze2.Start;
							return key3.Item1 != start.Item1 || key3.Item2 != start.Item2;
						}).ThenBy(delegate(Cell c)
						{
							(int, int) key3 = c.Key;
							(int, int) boss2 = maze2.Boss;
							return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
						}))
						{
							int baseMapCinematic = rule.AutoExitCinematic && item4.Map == targetMap ? rule.Cinematic : 0;
							QuestAdventureRoom questAdventureRoom = Room(item4, item4.Map, num2, ref sequence, story: true, templates.Quest, baseMapCinematic);
							List<QuestAdventureRoom> list6 = new List<QuestAdventureRoom>();
							int[] layers = item4.Layers;
							for (key = 0; key < layers.Length; key++)
							{
								int map = layers[key];
								int layerCinematic = rule.AutoExitCinematic && map == targetMap ? rule.Cinematic : 0;
								list6.Add(Room(item4, map, num2, ref sequence, story: true, templates.Quest, layerCinematic));
							}
							if (list6.Count > 0)
							{
								bool exists = StoryEdge(item4.Layers[^1], item4.Map).Exists;
								questAdventureRoom = questAdventureRoom with
								{
									ReturnToBase = exists
								};
								int[] array6 = new int[1] { item4.Map }.Concat(item4.Layers).ToArray();
								int[] array7 = item4.Layers.Append(item4.Map).ToArray();
								for (int num9 = 0; num9 < array6.Length && (num9 != list6.Count || exists); num9++)
								{
									Edge edge = StoryEdge(array6[num9], array7[num9], exists && num9 == 0);
									if (num9 == 0)
									{
										questAdventureRoom = Apply(questAdventureRoom);
									}
									else
									{
										list6[num9 - 1] = Apply(list6[num9 - 1]);
									}
									QuestAdventureRoom Apply(QuestAdventureRoom scene)
									{
										return scene with
										{
											NextPosition = edge.Position,
											TransitionDeaths = edge.Deaths,
											AllowsLiveTransition = edge.Live
										};
									}
								}
								questAdventureRoom = questAdventureRoom with
								{
									Layers = list6.ToArray()
								};
							}
							checked
							{
								if (rule.HuntMonster > 0)
								{
									(int, int) key2 = item4.Key;
									(int, int) boss = maze2.Boss;
									if (key2.Item1 == boss.Item1 && key2.Item2 == boss.Item2)
									{
										questAdventureRoom = WithHuntSignal(questAdventureRoom, (uint)rule.HuntMonster);
										questAdventureRoom = questAdventureRoom with
										{
											Layers = questAdventureRoom.Layers.Select((QuestAdventureRoom r) => WithHuntSignal(r, (uint)rule.HuntMonster)).ToArray()
										};
									}
								}
								PvfQuestObjectives.CheckpointTarget[] checkpoints = rule.Checkpoints;
								if (checkpoints != null)
								{
									questAdventureRoom = BindCheckpointSignals(questAdventureRoom, checkpoints);
									questAdventureRoom = questAdventureRoom with
									{
										Layers = questAdventureRoom.Layers.Select((QuestAdventureRoom r) => BindCheckpointSignals(r, checkpoints)).ToArray()
									};
								}
								if (questAdventureRoom.Layers.Length == 0)
								{
									questAdventureRoom = questAdventureRoom with
									{
										ExternalSceneExit = ExternalSceneExit(item4.Map, questAdventureRoom)
									};
								}
								list5.Add(questAdventureRoom);
							}
						}
						if (num == 100004134)
						{
							// The authored object maze marks start and boss at the same grid cell;
							// keep the boss map as the terminal room rather than relying on the
							// generic start/boss ordering (which otherwise leaves the adjacent map last).
							int terminalIndex = list5.FindIndex(r => r.Scenes.Any(s => s.Map.MapId == targetMap));
							if (terminalIndex >= 0 && terminalIndex != list5.Count - 1)
							{
								QuestAdventureRoom terminal = list5[terminalIndex];
								list5.RemoveAt(terminalIndex);
								list5.Add(terminal);
							}
						}
						if (rule.HuntMonster > 0)
						{
							if (!list5[list5.Count - 1].Scenes.Any((QuestAdventureRoom r) => r.Map.Records.Any(delegate(byte[] a)
							{
								bool flag10 = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == rule.HuntMonster;
								if (flag10)
								{
									byte b = a[13];
									bool flag11 = (uint)(b - 5) <= 4u;
									flag10 = !flag11;
								}
								return flag10 && (!r.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))) || r.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))));
							})))
							{
								throw Bad("Hunt target has no verified actor lifecycle in its terminal quest room");
							}
						}
						PvfQuestObjectives.CheckpointTarget[] checkpoints2 = rule.Checkpoints;
						if (checkpoints2 != null)
						{
							ValidateCheckpointBindings(list5.ToArray(), checkpoints2);
						}
						for (int num10 = 0; num10 < list5.Count; num10++)
						{
							list5[num10] = list5[num10]with
							{
								SceneVisit = SceneVisit(list5[num10], list5)
							};
						}
						QuestAdventureRoom questAdventureRoom2 = list5[list5.Count - 1];
						int clear = targetMap;
						if (questAdventureRoom2.ReturnToBase)
						{
							if (targetMap != cell2.Map)
							{
								throw Bad("Returning objective is not the base map");
							}
						}
						else if (targetMap != cell2.Map && !Combat(questAdventureRoom2))
						{
							clear = cell2.Layers[^1];
						}
						QuestAdventureRoom questAdventureRoom3 = questAdventureRoom2.Scenes.Single((QuestAdventureRoom s) => s.Map.MapId == clear);
						QuestTerminalScene questTerminalScene = null;
						if (!Combat(questAdventureRoom3) && questAdventureRoom2.Layers.Length != 0 && !questAdventureRoom2.ReturnToBase && clear != targetMap)
						{
							((int, PvfToken[])[], PvfToken[]) tuple = Story(clear);
							questTerminalScene = PvfTerminalScene.Read((uint)targetMap, (uint)clear, tuple.Item2, tuple.Item1);
						}
						if (rule.Cinematic == 0 && !Combat(questAdventureRoom3) && questAdventureRoom3.ClearSignalEntities.Length == 0 && (object)questTerminalScene == null)
						{
							throw Bad("No proven final scene completion signal");
						}
						byte[] array8;
						byte initialDifficulty;
						if (rule.Cinematic != 0 && rule.AutoExitCinematic)
						{
							array8 = new byte[1];
							initialDifficulty = 0;
						}
						else
						{
							JsonElement difficultyFields = PvfDocuments.Sections(content.Documents.Tokens(content.Documents.Resolve("dungeon", text)));
							array8 = Cn115DungeonDifficulty.EntrySlots(difficultyFields, ObjectRaidDifficulties);
							byte[] authoredDifficulty = Cn115DungeonDifficulty.StorySlots(difficultyFields, rule.Difficulty);
							initialDifficulty = ((authoredDifficulty.Length != 0) ? authoredDifficulty[0] : array8[0]);
						}
						if (array8.Length == 0)
						{
							throw Bad("Quest difficulty is absent from current dungeon story slots");
						}
						Dictionary<string, List<object[]>> dictionary6 = ((rule.Checkpoints != null || (rule.Cinematic != 0 && rule.AutoExitCinematic)) ? Sections(tokens) : dictionary3);
						(int? Cost, int? Minimum) questStartFatigue = StartOnlyFatigue(subArray, tokens);
						QuestAdventureProfile questAdventureProfile = Profile(num, num6, maze2, num2, rule.Minimum, checked((ushort)num8), list5.ToArray(), templates.Quest)with
						{
							QuestOnlyEntry = (flag4 && rule.Cinematic == 0),
							TerminalScene = questTerminalScene,
							ObjectiveMap = (uint)targetMap,
							ClearMap = (uint)clear,
							HuntMonster = (uint)rule.HuntMonster,
							CheckpointTargets = (rule.Checkpoints ?? Array.Empty<PvfQuestObjectives.CheckpointTarget>()),
							CinematicScene = rule.Cinematic,
							CinematicAutoExit = rule.AutoExitCinematic,
							EntryDifficulties = array8,
							NoFatigue = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[no fatigue]"),
							RoomFatigue = PvfSpecialFields.OptionalInteger(subArray, "room use fatigue"),
							StartFatigue = questStartFatigue.Cost,
							MinimumStartFatigue = questStartFatigue.Minimum,
							ExperienceWeight = experienceWeight,
							DisableDrop = dictionary6.ContainsKey("[disable drop item]"),
							DisableExperience = dictionary6.ContainsKey("[disable exp]"),
							FreeSkillMaterials = (rule.Checkpoints != null && Value(tokens, "[free skill consume item]") is int num11 && num11 == 1),
							DisableCardReward = dictionary6.ContainsKey("[disable clear reward]"),
							NoClearGold = (dictionary6.ContainsKey("[disable clear gold reward]") || dictionary6.ContainsKey("[disable clear reward]"))
						};
						if (rule.NpcScenario)
						{
							questAdventureProfile = questAdventureProfile with
							{
								DisableDrop = true,
								DisableExperience = true,
								DisableCardReward = true,
								NoClearGold = true
							};
						}
						questAdventureProfile = questAdventureProfile.SelectDifficulty(initialDifficulty);
						if (!dictionary2.TryGetValue(num8, out var value3))
						{
							value3 = (dictionary2[num8] = new List<QuestAdventureProfile>());
						}
						value3.Add(questAdventureProfile);
					}
					catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is FileNotFoundException || ex3 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num6, num8, ex3.Message));
					Console.Error.WriteLine($"[adv] dungeon={num} section={num6} quest={num8} excluded: {ex3.Message}");
					}
				}
			}
			bool flag7 = list3.Count > 1 && list3.Count == dictionary4.Count && dictionary4.Values.All((uint? w) => w.HasValue) && dictionary4.Values.Sum((uint? w) => w.Value) > 0;
			if (dictionary4.Count > 1 && dictionary4.Values.Any((uint? w) => w.HasValue) && !flag7)
			{
				list3.Clear();
				list2.Add(new PvfAdventureExclusion(num, -1, 0, "Weighted maze set incomplete or empty; local fallback cannot change source probabilities"));
			}
			int count = list.Count;
			foreach (var item5 in list3)
			{
				var (num12, maze3) = item5;
				if (hashSet.Contains(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Legion requires dedicated admission and settlement"));
					continue;
				}
				if (content.Source.Contains("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc") && ((object)content.GetRubyCurse().FindFloor(num) != null || content.GetRubyCurse().HiddenDungeons.ContainsKey(num)))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Ruby requires account progress, frozen routes and dedicated chest settlement"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value4) && value4.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "tower of dazzlement"))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Dazzlement requires its weekly stash and dedicated result flow"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value5) && value5.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "pre asrahan"))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Asrahan Pre requires its original roster, vote, weekly admission and frozen rewards"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value6) && value6.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "tower of grave"))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Grave requires timed repeating rooms and weekly account rewards"));
					continue;
				}
				if (dictionary3.ContainsKey("[tower of grief]"))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Grief requires saved floor progress and dedicated APC settlement"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/bossrushdungeoninfo.etc") && content.GetSpiritHeaven().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Spirit Heaven requires timed dynamic rooms and dedicated score rewards"));
					continue;
				}
				if (content.Source.Contains("contents/2024/asrahanlibrary/etc/asrahanlibrary.cos") && content.GetAsrahanLibrary().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Library requires prepared per-owner drops, progress reservation and ordered spawn groups"));
					continue;
				}
				if (content.Source.Contains("contents/2023/arbitrator/etc/arbitrator.cos") && content.GetArbitrator().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Arbitrator requires prepared drops, progress reservation and authored hell waves"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/outrageofstormdungeoninfo.cos") && content.GetStorm().Variants.ContainsKey(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Storm requires weekly roster/first fatigue or hell-channel stones and dedicated rewards"));
					continue;
				}
				if (content.Source.Contains("contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc") && content.GetWatcher().Variants.ContainsKey(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Watcher requires gauge, ticket/fatigue admission and dedicated intruder/clear handling"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/assaultmodedungeoninfo.etc") && (content.GetAssault().Missions.ContainsKey(num) || content.GetAssault().DisplayRoots.Contains(num)))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Assault requires native selection, ticket/fatigue admission and daily clear credit"));
					continue;
				}
				object[] array9 = One(dictionary3, "[warriors dungeon]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "Tayberrs")
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, "Tayberrs requires shared admission and durable card claims"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "pre bakal")
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, "Total War requires dedicated admission and settlement"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "black purgatory")
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, "Black Purgatory requires shared admission, APC state and frozen rewards"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "destroyed castle of dead")
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, "Castle requires a frozen exploration board and paid party admission"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 == null || array9.Length != 1)
				{
					goto IL_18cd;
				}
				value = array9[0] as string;
				switch (value)
				{
				case "white cloud valley":
				case "solidaris":
				case "noblesse code semiraid":
					break;
				default:
					goto IL_18cd;
				}
				bool flag8 = true;
				goto IL_18d0;
				IL_18d0:
				if (flag8)
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Seon requires frozen progress and paid party admission"));
					continue;
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "meister laboratory")
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, "Laboratory requires shared paid phases and dedicated settlement"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1 && array9[0] is string type && PvfWeiyangCatalog.IsWeiyang(type))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Weiyang requires dedicated admission and settlement"));
					continue;
				}
				int[] array10 = templates.OrdinaryVariants.GetValueOrDefault(num.ToString()) ?? Array.Empty<int>();
				// [SERVER_POLICY] For these authored circulation automissions, choose the
				// first buildable PVF maze only when neither weights nor an explicit variant
				// nor a quest route chose it. Keep all normal room and admission checks.
				bool circulation = (num is (>= 7146 and <= 7155) or 7322)
					&& text.Replace('\\','/').Contains("cataclysm/ringofcirculation/", StringComparison.OrdinalIgnoreCase)
					&& !flag7 && array10.Length == 0 && hashSet3.Count == 0;
				if (circulation && list.Count > count) continue;
				if (list3.Count > 1 && !flag7 && !array10.Contains(num12) && (array10.Length != 0 || (hashSet3.Count == 0 && !circulation)))
				{
					list2.Add(new PvfAdventureExclusion(num, num12, 0, "Ordinary variant outside existing selection"));
				}
				else
				{
					if (!flag7 && array10.Length == 0 && hashSet3.Count > 0 && list.Count > count)
					{
						continue;
					}
					try
					{
						if (text.Contains("aradodyssey/", StringComparison.OrdinalIgnoreCase))
						{
							Dictionary<string, List<object[]>> fields = Sections(tokens);
							list.Add(OdysseyProfile(num, num12, maze3, num2, num4, fields, tokens, OdysseyDifficulty(fields))with
							{
								MazeWeight = (flag7 ? dictionary4[num12] : ((uint?)null))
							});
							continue;
						}
						bool flag9 = PvfBoostUpTraining.IsTraining(tokens);
						int sequence2 = 1;
						List<QuestAdventureRoom> list8 = new List<QuestAdventureRoom>();
						foreach (Cell item6 in maze3.Cells.OrderBy(delegate(Cell c)
						{
							(int, int) key3 = c.Key;
							(int, int) start = maze3.Start;
							return key3.Item1 != start.Item1 || key3.Item2 != start.Item2;
						}).ThenBy(delegate(Cell c)
						{
							(int, int) key3 = c.Key;
							(int, int) boss2 = maze3.Boss;
							return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
						}))
						{
							list8.Add(Room(item6, item6.Map, num2, ref sequence2, flag9, templates.Ordinary));
						}
						if (!flag)
						{
							if (list8[list8.Count - 1].Map.Records.Length == 0)
							{
								throw Bad("Empty boss needs scripted completion");
							}
						}
						byte[] entrySlots = Cn115DungeonDifficulty.Declared(dictionary3) ?? Cn115DungeonDifficulty.Declared(Sections(tokens)) ?? ObjectRaidDifficulties;
						(int? Cost, int? Minimum) ordinaryStartFatigue = StartOnlyFatigue(tokens);
						QuestAdventureProfile questAdventureProfile2 = Profile(num, num12, maze3, num2, num4, 0, list8.ToArray(), templates.Ordinary)with
						{
							MazeWeight = (flag7 ? dictionary4[num12] : ((uint?)null)),
							EntryDifficulties = ((byte[])entrySlots.Clone()),
							NoFatigue = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[no fatigue]"),
							RoomFatigue = PvfSpecialFields.OptionalInteger(tokens, "room use fatigue"),
							StartFatigue = ordinaryStartFatigue.Cost,
							MinimumStartFatigue = ordinaryStartFatigue.Minimum,
							ExperienceWeight = experienceWeight,
							DisableDrop = dictionary3.ContainsKey("[disable drop item]"),
							DisableExperience = dictionary3.ContainsKey("[disable exp]"),
							DisableCardReward = dictionary3.ContainsKey("[disable clear reward]"),
							NoClearGold = (dictionary3.ContainsKey("[disable clear gold reward]") || dictionary3.ContainsKey("[disable clear reward]"))
						};
						list.Add(flag ? PvfTrainingRoom.Apply(tokens, questAdventureProfile2) : (flag9 ? PvfBoostUpTraining.Apply(tokens, questAdventureProfile2) : questAdventureProfile2));
					}
					catch (Exception ex4) when (((ex4 is InvalidDataException || ex4 is FileNotFoundException || ex4 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num12, 0, ex4.Message));
					}
				}
				continue;
				IL_18cd:
				flag8 = false;
				goto IL_18d0;
			}
			if (flag7 && list.Count - count != list3.Count)
			{
				list.RemoveRange(count, list.Count - count);
				list2.Add(new PvfAdventureExclusion(num, -1, 0, "Weighted maze set incomplete; partial normalization would change source probabilities"));
			}
		}
		foreach (KeyValuePair<int, List<QuestAdventureProfile>> item7 in dictionary2.Where((KeyValuePair<int, List<QuestAdventureProfile>> p) => p.Value.Count != 1))
		{
			item7.Deconstruct(out key, out var value7);
			int quest = key;
			List<QuestAdventureProfile> list9 = value7;
			list2.Add(new PvfAdventureExclusion((int)((list9[0].Id <= int.MaxValue) ? list9[0].Id : 0), -1, quest, "Ambiguous quest maze selection"));
		}
		list2.AddRange(missingStoryScripts.Select((string path) => new PvfAdventureExclusion(0, -1, 0, "Unregistered archive script: " + path)));
				Console.Error.WriteLine($"[adv] built ordinary={list.Count} quests={dictionary2.Count} excluded={list2.Count} has89={list.Any((QuestAdventureProfile p) => p.Id == 89)}");
		return new PvfAdventureCatalog(list.ToArray(), (from p in dictionary2
			where p.Value.Count == 1
			orderby p.Key
			select p.Value[0]).ToArray(), list2.ToArray());
		static bool Combat(QuestAdventureRoom room)
		{
			return room.Map.Records.Length > room.NonBlockingEntities.Length;
		}
	}

	internal static QuestElevator? ElevatorOf(PvfToken[] tokens)
	{
		Dictionary<string, List<object[]>> fields = Sections(tokens);
		object[] array = One(fields, "[passive object]");
		object[] array2 = One(fields, "[special passive object]");
		object[] array3 = One(fields, "[event monster position]");
		if (array.Length % 4 != 0 || !array.Where((object _, int i) => i % 4 == 0).Contains(1111) || !array.Where((object _, int i) => i % 4 == 0).Contains(1113))
		{
			return null;
		}
		int num = default(int);
		int num2 = default(int);
		int num3;
		if (array2 != null && array2.Length == 11)
		{
			object obj = array2[0];
			if (obj is int && (int)obj == 1112 && array2[1] is int && array2[2] is int && array2[3] is int)
			{
				object obj2 = array2[4];
				if (obj2 is int && (int)obj2 == 1 && array2[5] is string text && text == "[monster]")
				{
					object obj3 = array2[6];
					if (obj3 is int)
					{
						num = (int)obj3;
						object obj4 = array2[7];
						if (obj4 is int)
						{
							num2 = (int)obj4;
							if (array2[8] is int && array2[9] is int && array2[10] is int)
							{
								num3 = ((num <= 0) ? 1 : 0);
								goto IL_0182;
							}
						}
					}
				}
			}
		}
		num3 = 1;
		goto IL_0182;
		IL_0182:
		bool flag = (byte)num3 != 0;
		if (!flag)
		{
			bool flag2 = ((num2 < 1 || num2 > 255) ? true : false);
			flag = flag2;
		}
		if (flag || array3.Length != 12 || array3.Any((object n) => !(n is int)))
		{
			throw Bad("Unsupported native elevator actor/phase layout");
		}
		checked
		{
			return new QuestElevator(1112u, (uint)num, unchecked((byte)num2), (byte)unchecked(array3.Length / 3));
		}
	}

	internal static Actors AddElevatorActors(Actors actors, QuestElevator elevator, int first)
	{
		byte[] array = Actor(elevator.ObjectCode, 0, 9, hidden: false, 0);
		byte[] array2 = Actor(elevator.ControlMonster, elevator.Level, 0, hidden: true, 1);
		if (actors.Records.Length > 253)
		{
			throw Bad("Elevator actor budget exceeded");
		}
		Actors actors2 = actors;
		byte[][] records = actors.Records;
		int num = 0;
		byte[][] array3 = new byte[2 + records.Length][];
		ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(records);
		readOnlySpan.CopyTo(new Span<byte[]>(array3).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		array3[num] = array;
		num++;
		array3[num] = array2;
		actors2 = actors2 with { Records = array3 };
		ushort[] nonBlocking = actors.NonBlocking;
		num = 0;
		ushort[] array4 = new ushort[2 + nonBlocking.Length];
		ReadOnlySpan<ushort> readOnlySpan2 = new ReadOnlySpan<ushort>(nonBlocking);
		readOnlySpan2.CopyTo(new Span<ushort>(array4).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		array4[num] = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
		num++;
		array4[num] = BinaryPrimitives.ReadUInt16LittleEndian(array2.AsSpan(6));
		actors2 = actors2 with { NonBlocking = array4 };
		return actors2;
		byte[] Actor(uint code, byte level, byte type, bool hidden, int offset)
		{
			byte[] array5 = new byte[22];
			BinaryPrimitives.WriteUInt16LittleEndian(array5.AsSpan(6), checked((ushort)(first + actors.Records.Length + offset)));
			BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(8), code);
			array5[12] = level;
			array5[13] = type;
			array5[15] = (hidden ? ((byte)1) : ((byte)0));
			BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(17), 100u);
			return array5;
		}
	}

	internal static QuestAutoMove? AutoMoveOf(PvfToken[] tokens)
	{
		PvfToken[][] array = Nested(tokens, "[auto move map]").ToArray();
		if (array.Length == 0)
		{
			return null;
		}
		if (array.Length != 1)
		{
			throw Bad("Multiple automatic map destinations");
		}
		Dictionary<string, List<object[]>> fields = Sections(array[0]);
		object[] array2 = One(fields, "[next map grid xy]");
		int num = default(int);
		int num2 = default(int);
		int num3 = default(int);
		int num4 = default(int);
		int num5;
		if (array2 != null && array2.Length == 2)
		{
			object obj = array2[0];
			if (obj is int)
			{
				num = (int)obj;
				object obj2 = array2[1];
				if (obj2 is int)
				{
					num2 = (int)obj2;
					array2 = One(fields, "[next start pos xyz]");
					if (array2 != null && array2.Length == 3)
					{
						obj2 = array2[0];
						if (obj2 is int)
						{
							num3 = (int)obj2;
							obj = array2[1];
							if (obj is int)
							{
								num4 = (int)obj;
								object obj3 = array2[2];
								if (obj3 is int)
								{
									num5 = (((int)obj3 == 0) ? 1 : 0);
									goto IL_00e4;
								}
							}
						}
					}
					num5 = 0;
					goto IL_00e4;
				}
			}
		}
		int num6 = 1;
		goto IL_00ea;
		IL_00e4:
		num6 = ((num5 == 0) ? 1 : 0);
		goto IL_00ea;
		IL_00ea:
		bool flag = (byte)num6 != 0;
		if (!flag)
		{
			bool flag2 = ((num < 0 || num > 255) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num2 < 0 || num2 > 255) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			bool flag2 = ((num3 < 0 || num3 > 32767) ? true : false);
			flag4 = flag2;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			bool flag2 = ((num4 < 0 || num4 > 32767) ? true : false);
			flag5 = flag2;
		}
		if (flag5)
		{
			throw Bad("Unsupported automatic map destination");
		}
		return new QuestAutoMove((byte)num, (byte)num2, (short)num3, (short)num4);
	}

	private QuestExternalSceneExit? ExternalSceneExit(int map, QuestAdventureRoom room)
	{
		if (!ExternalSceneActorsOf(Read(PathFor("map", map)), room.Map.Records, room.NonBlockingEntities))
		{
			return null;
		}
		((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) tuple = Story(map);
		var (array, _) = tuple;
		return ExternalSceneExitOf(tuple.Action, array);
	}

	internal static bool ExternalSceneActorsOf(PvfToken[] tokens, byte[][] records, ushort[] nonblocking)
	{
		if (records.Length == 0 || records.Any(delegate(byte[] r)
		{
			bool flag;
			switch (r[13])
			{
			case 0:
			case 2:
			case 3:
			case 5:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			return !flag || BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(17)) != 0 || !nonblocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
		}))
		{
			return false;
		}
		Dictionary<string, List<object[]>> fields = Sections(tokens);
		if (One(fields, "[monster]").Count((object v) => v is string text && text == "[cinematic]") == records.Count((byte[] r) => r[13] != 5))
		{
			return One(fields, "[ai character]").Count((object v) => v is string text && text == "[cinematic]") == records.Count((byte[] r) => r[13] == 5);
		}
		return false;
	}

	internal static QuestExternalSceneExit? ExternalSceneExitOf(PvfToken[] action, IReadOnlyList<(int Id, PvfToken[] Tokens)> cinematics)
	{
		HashSet<int> bound = (from p in action.Select((PvfToken t, int i) => (t: t, i: i))
			where p.i > 0 && action[p.i - 1].Text == "[CINEMATIC]" && p.t.Kind == 0
			select p.t.Bits).ToHashSet();
		(int, PvfToken[])[] array = cinematics.Where<(int, PvfToken[])>(((int Id, PvfToken[] Tokens) c) => bound.Contains(c.Id) && Has(c.Tokens, "[CHANGE MAP]")).ToArray();
		if (array.Length != 1)
		{
			return null;
		}
		(int, PvfToken[]) tuple = array[0];
		PvfToken[][] array2 = Nested(tuple.Item2, "[CHANGE MAP]").ToArray();
		if (tuple.Item1 <= 0 || array2.Length != 1 || tuple.Item2.Count((PvfToken t) => t.Text == "[CHANGE MAP]") != 1)
		{
			return null;
		}
		Dictionary<string, List<object[]>> fields = Sections(array2[0]);
		int? num = Number("[X MIN]");
		int? num2 = Number("[X MAX]");
		int? num3 = Number("[Y MIN]");
		int? num4 = Number("[Y MAX]");
		if (!num.HasValue || !num2.HasValue || !num3.HasValue || !num4.HasValue || num < 0 || num > num2 || num2 > 32767 || num3 < 0 || num3 > num4 || num4 > 32767 || Number("[Z MIN]") != 0 || Number("[Z MAX]") != 0)
		{
			return null;
		}
		return new QuestExternalSceneExit(tuple.Item1, (short)((num.Value + num2.Value) / 2), (short)((num3.Value + num4.Value) / 2));
		int? Number(string tag)
		{
			if (fields.TryGetValue(tag, out List<object[]> value) && value != null && value.Count == 1)
			{
				object[] array3 = value[0];
				if (array3 != null && array3.Length == 1)
				{
					object obj = array3[0];
					if (obj is int)
					{
						return (int)obj;
					}
				}
			}
			return null;
		}
	}

	internal QuestAdventureProfile HellRoom(QuestAdventureProfile profile, PvfLegacyHellCatalog.Route route)
	{
		if (!profile.Ordinary || (object)profile.Tournament != null || profile.IsWeiyang)
		{
			throw Bad("Hell requires an ordinary maze");
		}
		int num = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == route.X && r.Map.Prefix[1] == route.Y);
		if (num < 0 || num == 0 || num == profile.Rooms.Length - 1)
		{
			throw Bad("Hell seal cell absent or overlaps entrance/boss");
		}
		QuestAdventureRoom questAdventureRoom = profile.Rooms[num];
		if (questAdventureRoom.Layers.Length != 0 || questAdventureRoom.WarpTargets.Length != 0)
		{
			throw Bad("Hell seal overlaps a scripted route");
		}
		int sequence = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))))
			.DefaultIfEmpty(0)
			.Max() + 1;
		QuestAdventureRoom questAdventureRoom2 = Room(new Cell(route.X, route.Y, route.Map, questAdventureRoom.Doors), route.Map, profile.BasisLevel, ref sequence, story: false, templates.Ordinary);
		QuestAdventureRoom[] array = profile.Rooms.ToArray();
		array[num] = questAdventureRoom2;
		return profile with
		{
			Rooms = array
		};
	}

	private PvfToken[] Read(string path)
	{
		if (!scripts.TryGetValue(path, out PvfToken[] value))
		{
			value = (scripts[path] = content.Source.Read(path).ToArray());
		}
		return value;
	}

	private string PathFor(string kind, int id)
	{
		if (!content.Documents.Index(kind).TryGetValue(id, out string value))
		{
			throw Bad("Missing " + kind + " " + id);
		}
		return content.Documents.Resolve(kind, value);
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException(message);
	}

	private static (int? Cost, int? Minimum) StartOnlyFatigue(IReadOnlyList<PvfToken> scope, IReadOnlyList<PvfToken>? fallback = null)
	{
		int? cost = PvfSpecialFields.OptionalInteger(scope, "use fatigue only start dungeon");
		int? minimum = PvfSpecialFields.OptionalInteger(scope, "minimum enter fatigue");
		int? roomCost = PvfSpecialFields.OptionalInteger(scope, "room use fatigue");
		if (fallback != null)
		{
			cost ??= PvfSpecialFields.OptionalInteger(fallback, "use fatigue only start dungeon");
			minimum ??= PvfSpecialFields.OptionalInteger(fallback, "minimum enter fatigue");
			roomCost ??= PvfSpecialFields.OptionalInteger(fallback, "room use fatigue");
		}
		if (cost.HasValue && roomCost.HasValue)
		{
			throw Bad("Conflicting [room use fatigue] and [use fatigue only start dungeon]");
		}
		if (!cost.HasValue)
		{
			if (minimum.HasValue && (minimum <= 0 || minimum > ushort.MaxValue))
			{
				throw Bad("Invalid [minimum enter fatigue]");
			}
			return (null, minimum);
		}
		if (cost <= 0 || cost > ushort.MaxValue || (minimum.HasValue && (minimum <= 0 || minimum > cost)))
		{
			throw Bad("Invalid start-only fatigue cost/minimum");
		}
		return (cost, minimum);
	}

	private static Dictionary<string, List<object[]>> Sections(IEnumerable<PvfToken> tokens)
	{
		Dictionary<string, List<object[]>> result = new Dictionary<string, List<object[]>>(StringComparer.Ordinal);
		string tag = null;
		List<object> current = new List<object>();
		foreach (PvfToken token in tokens)
		{
			if (token.Kind == 3)
			{
				Flush();
				tag = token.Text;
			}
			else if (tag != null)
			{
				current.Add(PvfDocuments.Value(token));
			}
		}
		Flush();
		return result;
		void Flush()
		{
			if (tag != null)
			{
				if (!result.TryGetValue(tag, out List<object[]> value))
				{
					value = (result[tag] = new List<object[]>());
				}
				value.Add(current.ToArray());
			}
			current.Clear();
		}
	}

	private static bool SingleRow(Dictionary<string, List<object[]>> fields, string key, out object[] row)
{
	if (fields.TryGetValue(key, out List<object[]> rows) && rows.Count == 1)
	{
		row = rows[0];
		return true;
	}
	row = Array.Empty<object>();
	return false;
}
private static object[] One(Dictionary<string, List<object[]>> fields, string key)
	{
		if (!fields.TryGetValue(key, out List<object[]> value))
		{
			return Array.Empty<object>();
		}
		if (value.Count != 1)
		{
			throw Bad("Repeated " + key);
		}
		return value[0];
	}

	private static object? Value(PvfToken[] tokens, string tag)
	{
		int num = Array.FindIndex(tokens, (PvfToken t) => t.Kind == 3 && t.Text == tag);
		if (num < 0 || num + 1 >= tokens.Length || tokens[num + 1].Kind == 3)
		{
			return null;
		}
		return PvfDocuments.Value(tokens[num + 1]);
	}

	private static bool Has(IEnumerable<PvfToken> tokens, string tag)
	{
		return tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == tag);
	}

	private static IEnumerable<PvfToken[]> Nested(PvfToken[] tokens, string tag)
	{
		int depth = 0;
		int begin = -1;
		string end = "[/" + tag.Substring(1);
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i].Kind != 3)
			{
				continue;
			}
			if (tokens[i].Text == tag)
			{
				if (depth++ == 0)
				{
					begin = i + 1;
				}
			}
			else if (tokens[i].Text == end && depth > 0)
			{
				int num = depth - 1;
				depth = num;
				if (num == 0)
				{
					yield return tokens[begin..i];
				}
			}
		}
	}

	private Cell ResolveOrdinaryMap(Cell cell)
	{
		foreach (int item in new int[1] { cell.Map }.Concat(cell.Alternatives))
		{
			if (content.Documents.Index("map").TryGetValue(item, out var value))
			{
				string path = content.Documents.Resolve("map", value);
				if (content.Source.Contains(path))
				{
					Read(path);
					return cell with
					{
						Map = item
					};
				}
			}
		}
		throw Bad("Missing ordinary map candidates at " + cell.X + "," + cell.Y);
	}

	internal static Maze MazeOf(PvfToken[] tokens, bool quest = false, (int, int, int, int)[]? warps = null, int? startIndex = null, bool ordinaryCompatibility = false, (int, int)? bossFallback = null, bool authoredRouteOnly = false)
	{
		Dictionary<string, List<object[]>> dictionary = Sections(tokens);
		if (!quest && dictionary.ContainsKey("[quest connection]"))
		{
			throw Bad("Quest-bound maze");
		}
		object[] array = One(dictionary, "[greed]");
		if (array == null || array.Length != 1 || !(array[0] is string text))
		{
			throw Bad("Missing door grid");
		}
		string[] array2 = (from l in text.Split('\n')
			where !string.IsNullOrWhiteSpace(l)
			select new string(l.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
		if (quest && dictionary.TryGetValue("[size]", out var value) && value.Count > 1)
		{
			int num = 1;
			List<object[]> list = new List<object[]>(num);
			CollectionsMarshal.SetCount(list, num);
			ref object[] reference = ref CollectionsMarshal.AsSpan(list)[0];
			List<object[]> list2 = value;
			reference = list2[list2.Count - 1];
			dictionary["[size]"] = list;
		}
		object[] array3 = One(dictionary, "[size]");
		object[] array4 = One(dictionary, "[start map]");
		object[] array5 = One(dictionary, "[boss map]");
		if (!quest & ordinaryCompatibility)
		{
			object[][] array6 = new object[2][] { array4, array5 };
			foreach (object[] array7 in array6)
			{
				if (array7.Length < 2 || array7.Length % 2 != 0 || array7.Any((object v) => !(v is int num13) || num13 < 0 || num13 > 255))
				{
					throw Bad("Invalid ordinary entrance/boss candidates");
				}
			}
			array4 = array4.Take(2).ToArray();
			array5 = array5.Take(2).ToArray();
		}
		// Ordinary mazes may author several entrance/boss candidates per maze and the client
		// picks one at random; only the first pair was ever accepted (and only for legacy hell
		// routes). Accept the authored candidate list by keeping its first pair.
		if (!quest && !ordinaryCompatibility)
		{
			object[][] array6 = new object[2][] { array4, array5 };
			foreach (object[] array7 in array6)
			{
				if (array7.Length > 2 && (array7.Length % 2 != 0 || array7.Any((object v) => !(v is int num13) || num13 < 0 || num13 > 255)))
				{
					throw Bad("Invalid ordinary entrance/boss candidates");
				}
			}
			if (array4.Length > 2)
			{
				array4 = array4.Take(2).ToArray();
			}
			if (array5.Length > 2)
			{
				array5 = array5.Take(2).ToArray();
			}
		}
		// A 1x1 maze has exactly one cell, so an omitted [start map]/[boss map] can only be
		// 0,0. Older dungeons leave those sections blank; without this the maze is rejected as
		// "unsupported dimensions or start/boss selection".
		if (!quest && array3 is { Length: 2 } && array3[0] is int dw && array3[1] is int dh && dw == 1 && dh == 1)
		{
			if (array4.Length == 0)
			{
				array4 = new object[2] { 0, 0 };
			}
			if (array5.Length == 0)
			{
				array5 = new object[2] { 0, 0 };
			}
		}
		if (startIndex.HasValue)
		{
			int valueOrDefault = startIndex.GetValueOrDefault();
			if (array4.Length == 0 || array4.Length % 2 != 0 || array4.Any((object v) => !(v is int)) || valueOrDefault < 0 || valueOrDefault >= array4.Length / 2)
			{
				throw Bad("Invalid authored floor entrance");
			}
			array4 = array4.Skip(valueOrDefault * 2).Take(2).ToArray();
		}
		int width = default(int);
		int num2 = default(int);
		int item = default(int);
		int item2 = default(int);
		int num3 = default(int);
		int num4 = default(int);
		int num5;
		if (array3 != null && array3.Length == 2)
		{
			object obj = array3[0];
			if (obj is int)
			{
				width = (int)obj;
				object obj2 = array3[1];
				if (obj2 is int)
				{
					num2 = (int)obj2;
					if (array4 != null && array4.Length == 2)
					{
						obj2 = array4[0];
						if (obj2 is int)
						{
							item = (int)obj2;
							obj = array4[1];
							if (obj is int)
							{
								item2 = (int)obj;
								if (array5 != null && array5.Length == 2)
								{
									obj = array5[0];
									if (obj is int)
									{
										num3 = (int)obj;
										obj2 = array5[1];
										if (obj2 is int)
										{
											num4 = (int)obj2;
											num5 = 1;
											goto IL_0302;
										}
									}
								}
								num5 = 0;
								goto IL_0302;
							}
						}
					}
				}
			}
		}
		int num6 = 1;
		goto IL_0308;
		IL_0308:
		bool flag = (byte)num6 != 0;
		if (!flag)
		{
			bool flag2 = ((width < 1 || width > 256) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num2 < 1 || num2 > 256) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw Bad("Unsupported maze dimensions or start/boss selection");
		}
		// PVF editors trim the trailing blank cells of a [greed] row (and the trailing
		// all-blank rows), so authored grids are frequently shorter than width*2 per line or
		// hold fewer lines than [size] declares. The client reads only the authored prefix and
		// treats the missing cells as doorless, so pad the tail with 'A' (no doors) instead of
		// rejecting the maze. Cells without doors and without a [map specification] entry are
		// never added to the maze, so padding cannot invent connectivity.
		if (array2.Length < num2 && !quest)
		{
			array2 = array2.Concat(Enumerable.Repeat(new string('A', width * 2), num2 - array2.Length)).ToArray();
		}
		if (array2.Any((string l) => l.Length < width * 2))
		{
			array2 = array2.Select((string l) => (l.Length >= width * 2) ? l : l.PadRight(width * 2, 'A')).ToArray();
		}
		if ((!quest && array2.Length != num2) || (quest && array2.Length > num2) || array2.Any((string l) => l.Length != width * 2) || array2.Any((string l) => Enumerable.Range(0, width).Any(delegate(int x)
		{
			bool flag6 = l[2 * x] != l[2 * x + 1];
			if (!flag6)
			{
				char c = l[2 * x];
				bool flag7 = ((c < 'A' || c > 'P') ? true : false);
				flag6 = flag7;
			}
			return flag6;
		})))
		{
			throw Bad("Door grid size/encoding mismatch");
		}
		if (quest && dictionary.TryGetValue("[map specification]", out var value2))
		{
			dictionary["[map specification]"] = value2.Where((object[] a) => a.Length != 0).ToList();
		}
		object[] array8 = One(dictionary, "[map specification]");
		if (array8.Length == 0)
		{
			throw Bad("Missing map specification");
		}
		Dictionary<(int, int), Cell> cells = new Dictionary<(int, int), Cell>();
		Dictionary<(int, int), int[]> dictionary2 = new Dictionary<(int, int), int[]>();
		int num7 = 0;
		while (num7 < array8.Length)
		{
			string text2 = (array8[num7++] as string) ?? throw Bad("Invalid map kind");
			List<int> list3 = new List<int>();
			for (; num7 < array8.Length && array8[num7] is int item3; num7++)
			{
				list3.Add(item3);
			}
			if ((text2 == "layered") & quest)
			{
				if (list3.Count < 3 || list3.Skip(2).Any((int n) => n <= 0) || !dictionary2.TryAdd((list3[0], list3[1]), list3.Skip(2).ToArray()))
				{
					throw Bad("Invalid layered sequence");
				}
				continue;
			}
			bool flag4 = text2 == "boss_selection_probability" && !quest;
			flag3 = ((text2 == "map" || text2 == "boss") ? true : false);
			// Ordinary mazes author alternative map ids per cell (the client rolls one) and boss
			// weight tables. Both were previously accepted only for legacy hell routes, which
			// dropped every ordinary dungeon that authored more than one candidate id per cell.
			if ((!flag3 && !flag4) || list3.Count < 3 || (quest && list3.Count != 3))
			{
				throw Bad("Unsupported map specification");
			}
			int[] array9;
			if (flag4)
			{
				if ((list3.Count - 2) % 2 != 0 || list3.Skip(2).Chunk(2).Any((int[] pair) => pair[0] <= 0 || pair[1] < 0))
				{
					throw Bad("Invalid boss map weights");
				}
				array9 = (from pair in list3.Skip(2).Chunk(2)
					where pair[1] > 0
					select pair[0]).ToArray();
			}
			else
			{
				array9 = list3.Skip(2).ToArray();
			}
			if (array9.Length == 0 || array9.Any((int id) => id <= 0))
			{
				throw Bad("Invalid map candidates");
			}
			int num8 = list3[0];
			int num9 = list3[1];
			int num10 = array9[0];
			if (num8 < 0 || num9 < 0 || num8 >= width || num9 >= num2 || num9 >= array2.Length || num10 <= 0)
			{
				throw Bad("Map cell is outside authored door grid");
			}
			Cell cell = new Cell(num8, num9, num10, array2[num9][2 * num8] - 65)
			{
				Alternatives = array9.Skip(1).ToArray(),
				BossTemplate = (text2 != "map")
			};
			if (cells.TryGetValue((num8, num9), out Cell value3))
			{
				if (!quest)
				{
					// The same cell can be authored twice when a maze offers alternative map
					// variants; keep both ids as alternatives (the earlier code rejected this as
					// "Ambiguous map cell" unless the dungeon was a legacy hell route).
					int num = num9;
					int num11 = num3;
					int num12 = num4;
					bool flag5 = num8 == num11 && num == num12;
					if (cell.BossTemplate == flag5 && value3.BossTemplate != flag5)
					{
						cells[(num8, num9)] = cell;
					}
					else if (cell.BossTemplate == value3.BossTemplate)
					{
						cells[(num8, num9)] = value3 with
						{
							Alternatives = value3.Alternatives.Concat(array9).Distinct().ToArray()
						};
					}
				}
			}
			else
			{
				cells.Add((num8, num9), cell);
			}
		}
		foreach (var (key, array11) in dictionary2)
		{
			if (!cells.TryGetValue(key, out Cell value4) || array11.Distinct().Count() != array11.Length || array11.Contains(value4.Map))
			{
				throw Bad("Layer identity is not unique");
			}
			value4.Layers = array11;
		}
		// Scenario (contents/*_scenario) dungeons author [boss map] for a cell that their own door grid
		// never places: 100004482 says 3 3 with [size] 4 3 and 100004485 says 7 1 with [size] 6 2. The
		// authored terminal of such a dungeon is its [clear condition], so the caller may hand in the
		// cell of that map and the maze is built with that cell as the boss cell instead of failing.
		if (!cells.ContainsKey((item, item2)))
		{
			throw Bad("Missing start/boss cell");
		}
		if (!cells.ContainsKey((num3, num4)))
		{
			if (!bossFallback.HasValue || !cells.ContainsKey(bossFallback.Value))
			{
				throw Bad("Missing start/boss cell");
			}
			num3 = bossFallback.Value.Item1;
			num4 = bossFallback.Value.Item2;
		}
		(int, int, int, int)[] array12 = (warps ?? Array.Empty<(int, int, int, int)>()).Where(delegate((int, int, int, int) w)
		{
			if (cells.ContainsKey((w.Item1, w.Item2)) && cells.ContainsKey((w.Item3, w.Item4)))
			{
				var (num13, num14, num15, num16) = w;
				if (num13 == num15)
				{
					return num14 != num16;
				}
				return true;
			}
			return false;
		}).Distinct().Order()
			.ToArray();
		foreach (IGrouping<(int, int), (int, int, int, int)> item4 in from w in array12
			group w by (w.Item1, w.Item2))
		{
			cells[item4.Key].Warps = item4.Select(((int, int, int, int) w) => new int[2] { w.Item3, w.Item4 }).ToArray();
		}
		Stack<Cell> stack = new Stack<Cell>();
		stack.Push(cells[(item, item2)]);
		HashSet<(int, int)> hashSet = new HashSet<(int, int)> { (item, item2) };
		Cell result;
		while (stack.TryPop(out result))
		{
			foreach (Cell value5 in cells.Values)
			{
				if (!hashSet.Contains(value5.Key) && (Connected(result, value5) || array12.Contains((result.X, result.Y, value5.X, value5.Y))))
				{
					hashSet.Add(value5.Key);
					stack.Push(value5);
				}
			}
		}
		// authoredRouteOnly: a scenario dungeon routes the player through [pathgate object] pathgates
		// (every 1000044xx dgn carries one, and its maps carry `pathgate pos`), so a door-only walk of
		// the grid can leave authored cells unreachable (100004489 drops the 2,0 bridge cell). The
		// caller only sets this for the 10 scenario dungeons, whose terminal is [clear condition].
		if (hashSet.Count != cells.Count && (!quest || !hashSet.Contains((num3, num4))) && !authoredRouteOnly)
		{
			throw Bad("Disconnected cells need additional movement rules");
		}
		return new Maze((item, item2), (num3, num4), cells.Values.ToArray());
		IL_0302:
		num6 = ((num5 == 0) ? 1 : 0);
		goto IL_0308;
		static bool Connected(Cell a, Cell b)
		{
			int num13 = b.X - a.X;
			int num14 = b.Y - a.Y;
			switch (num13)
			{
			case 1:
				if (num14 == 0)
				{
					return (a.Doors & 1) != 0 && (b.Doors & 4) != 0;
				}
				break;
			case -1:
				if (num14 == 0)
				{
					return (a.Doors & 4) != 0 && (b.Doors & 1) != 0;
				}
				break;
			case 0:
				switch (num14)
				{
				case -1:
					return (a.Doors & 2) != 0 && (b.Doors & 8) != 0;
				case 1:
					return (a.Doors & 8) != 0 && (b.Doors & 2) != 0;
				}
				break;
			}
			return false;
		}
	}

	internal static (int, int, int, int)[] Warps(PvfToken[] tokens)
	{
		List<(int, int, int, int)> list = new List<(int, int, int, int)>();
		foreach (PvfToken[] item in Nested(tokens, "[warp map condition]"))
		{
			if (item.Length % 6 != 0)
			{
				throw Bad("Conditional/incomplete warp route");
			}
			foreach (PvfToken[] item2 in item.Chunk(6))
			{
				if (item2[0].Text != "[source grid pos]" || item2[3].Text != "[dest grid pos]" || new PvfToken[4]
				{
					item2[1],
					item2[2],
					item2[4],
					item2[5]
				}.Any(delegate(PvfToken t)
				{
					bool flag = t.Kind != 0;
					if (!flag)
					{
						int bits = t.Bits;
						bool flag2 = ((bits < 0 || bits > 255) ? true : false);
						flag = flag2;
					}
					return flag;
				}))
				{
					throw Bad("Conditional/incomplete warp route");
				}
				list.Add((item2[1].Bits, item2[2].Bits, item2[4].Bits, item2[5].Bits));
			}
		}
		return list.ToArray();
	}

	internal static Actors ActorsOf(PvfToken[] tokens, int level, int first, bool story, bool odyssey = false, int mapId = 0)
	{
		Dictionary<string, List<object[]>> dictionary = Sections(tokens);
		if (dictionary.ContainsKey("[monster condition]") || dictionary.ContainsKey("[monster replace]"))
		{
			throw Bad("Special actor collection unsupported");
		}
		object[] array = One(dictionary, "[monster]");
		object[] array2 = One(dictionary, "[monster team]");
		List<byte[]> list = new List<byte[]>();
		List<ushort> list2 = new List<ushort>();
		List<ushort> list3 = new List<ushort>();
		int num = 0;
		int num2 = 0;
		while (num2 < array.Length)
		{
			object[] array3 = array.Skip(num2).Take(8).ToArray();
			if (array3.Length != 8 || array3.Any((object v) => !(v is int)))
			{
				// Pinned story-cinematic maps have a seven-integer fixed actor row
				// whose next token is its flag list; do not synthesize an eighth value.
				array3 = array.Skip(num2).Take(7).ToArray();
				if (!story || array3.Length != 7 || array3.Any((object v) => !(v is int)) || num2 + 7 >= array.Length || array[num2 + 7] is not string)
				{
					throw Bad("Unsupported monster numeric fields");
				}
			}
			num2 += array3.Length;
			List<string> list4 = new List<string>();
			while (num2 < array.Length && array[num2] is string text)
			{
				string text2 = text.ToLowerInvariant();
				list4.Add(text2);
				num2++;
				if (text2 == "[npc]" && (num2 >= array.Length || !(array[num2++] is int)))
				{
					throw Bad("Missing NPC actor id");
				}
			}
			if (array3.Length == 7 && (!list4.Contains("[fixed]") || !list4.Contains("[cinematic]") || !list4.Contains("[normal]")))
			{
				throw Bad("Unsupported short cinematic story actor fields");
			}
			if (list4.Any(delegate(string f)
			{
				bool flag8;
				switch (f)
				{
				case "[dummy]":
				case "[fixed]":
				case "[normal]":
				case "[boss]":
				case "[cinematic]":
				case "[displayhuntdummy]":
				case "[npc]":
					flag8 = true;
					break;
				default:
					flag8 = false;
					break;
				}
				return !flag8 && (!story || !(f == "[named]"));
			}))
			{
				throw Bad("Unknown monster flag");
			}
			int num3 = (int)array3[0];
			int num4 = (int)array3[1];
			int num5 = (int)array3[2] + ((num4 != 0) ? level : 0);
			if (odyssey && num4 == 0 && num5 == 0)
			{
				num5 = level;
			}
			bool flag = !story && list4.Contains("[fixed]") && (int)array3[6] == 0 && (int)array3[7] == 0;
			bool flag2 = !story && !flag;
			if (flag2)
			{
				int num6 = (int)array3[6];
				bool flag3 = (uint)(num6 - 1) <= 1u;
				// [SERVER_POLICY] Leshphon has one fixed boss row ending in 2,2.
				// Use that single actor, never relax the conditional-row check on other maps.
				bool fixedLeshphon = mapId == 100001728 && num3 == 109011765 && num6 == 2 && (int)array3[7] == 2
					&& num4 == 1 && (int)array3[2] == 0 && list4.SequenceEqual(new[] { "[fixed]", "[boss]" })
					&& One(dictionary, "[dungeon]") is [100000422];
				// The pinned Detective final room has exactly one fixed boss with tail 0,1.
				// Do not treat 0,1 as a generally supported actor condition.
				bool fixedDetective = mapId == 400000470 && !odyssey && num == 0 && array.Length == 10
					&& array3 is [407000476, 1, 0, 915, 1107, 0, 0, 1]
					&& list4.SequenceEqual(new[] { "[fixed]", "[boss]" })
					&& One(dictionary, "[dungeon]") is [400000096] && One(dictionary, "[type]") is ["[boss]"];
				flag2 = !fixedDetective && (!flag3 || ((int)array3[7] != 1 && !fixedLeshphon));
			}
			bool flag4 = flag2;
			if (!flag4)
			{
				bool flag3 = (uint)num4 <= 1u;
				flag4 = !flag3;
			}
			bool flag5 = flag4;
			if (!flag5)
			{
				bool flag3 = ((num5 < 1 || num5 > 255) ? true : false);
				flag5 = flag3;
			}
			if (flag5)
			{
				throw Bad("Conditional monster level/fields");
			}
			if (num3 > 0)
			{
				int num7 = ((array2.Length > num) ? ((int)array2[num]) : 100);
				if (num7 < 0)
				{
					throw Bad("Invalid monster team");
				}
				ushort num8 = checked((ushort)(first + list.Count));
				byte[] array4 = new byte[22];
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(2), (uint)num);
				BinaryPrimitives.WriteUInt16LittleEndian(array4.AsSpan(6), num8);
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(8), (uint)num3);
				array4[12] = (byte)num5;
				bool flag6 = num7 != 0 && !list4.Any(delegate(string f)
				{
					switch (f)
					{
					case "[cinematic]":
					case "[dummy]":
					case "[displayhuntdummy]":
					case "[npc]":
						return true;
					default:
						return false;
					}
				});
				array4[13] = (byte)((list4.Contains("[boss]") && (story | flag6)) ? 3u : ((list4.Contains("[named]") & flag6) ? 2u : 0u));
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(17), (uint)num7);
				list.Add(array4);
				if (!flag6)
				{
					list2.Add(num8);
				}
				if (story && num7 != 0 && list4.Contains("[boss]") && list4.Any((string f) => (f == "[dummy]" || f == "[displayhuntdummy]") ? true : false))
				{
					list3.Add(num8);
				}
			}
			num++;
		}
		if (dictionary.ContainsKey("[monster team]") && array2.Length != num)
		{
			throw Bad("Monster team slot mismatch");
		}
		if (dictionary.ContainsKey("[ai character]"))
		{
			object[] array5 = One(dictionary, "[ai character]");
			int num9 = 0;
			int num10 = 0;
			while (num10 < array5.Length)
			{
				object[] array6 = array5.Skip(num10).Take(4).ToArray();
				if (array6.Length != 4 || array6.Any((object v) => !(v is int)) || (int)array6[0] <= 0)
				{
					throw Bad("Invalid APC fields");
				}
				num10 += 4;
				List<string> list5 = new List<string>();
				for (; num10 < array5.Length && array5[num10] is string text3; num10++)
				{
					list5.Add(text3.ToLowerInvariant());
				}
				if (num10 + 2 > array5.Length || !(array5[num10] is int) || !(array5[num10 + 1] is int))
				{
					throw Bad("Invalid APC tail");
				}
				num10 += 2;
				bool flag5 = list5.Count == 0;
				if (!flag5)
				{
					string text4 = list5[0];
					bool flag4 = ((text4 == "[character]" || text4 == "[monster]") ? true : false);
					flag5 = !flag4;
				}
				if (flag5 || list5.Any(delegate(string f)
				{
					bool flag8;
					switch (f)
					{
					case "[character]":
					case "[monster]":
					case "[normal]":
					case "[boss]":
					case "[cinematic]":
						flag8 = true;
						break;
					default:
						flag8 = false;
						break;
					}
					return !flag8;
				}))
				{
					throw Bad("Unsupported APC flags");
				}
				bool ordinaryCharacter = list5.SequenceEqual(new string[2] { "[character]", "[normal]" });
				bool ordinaryMonster = list5.SequenceEqual(new string[2] { "[monster]", "[normal]" });
				// An ordinary room may place a boss APC (map 21314 of 根特防御战 authors
				// [monster][boss]); the actor record already encodes that role in its type byte,
				// so the boss flag is not a reason to drop the dungeon.
				bool ordinaryBoss = list5.SequenceEqual(new string[2] { "[monster]", "[boss]" });
				if (!story && !ordinaryCharacter && !ordinaryMonster && !ordinaryBoss)
				{
					throw Bad("Unsupported ordinary APC role");
				}
				ushort num11 = checked((ushort)(first + list.Count));
				byte[] array7 = new byte[22];
				BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(2), (uint)num9);
				BinaryPrimitives.WriteUInt16LittleEndian(array7.AsSpan(6), num11);
				BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(8), (uint)(int)array6[0]);
				bool flag7 = list5[0] == "[monster]" && !list5.Contains("[cinematic]");
				array7[12] = checked((byte)level);
				array7[13] = (byte)((!flag7) ? 5u : (list5.Contains("[boss]") ? 8u : 7u));
				list.Add(array7);
				if (!flag7)
				{
					list2.Add(num11);
				}
				num9++;
			}
		}
		if (list.Count > 255 || first + list.Count > 65535)
		{
			throw Bad("Dungeon actor budget exceeded");
		}
		return new Actors(list.ToArray(), list2.ToArray(), list3.ToArray());
	}

	private QuestRule NpcScenarioRule(QuestRule rule, Maze maze)
	{
		if (maze.Cells.Length != 1 || maze.Cells[0].Layers.Length != 0)
		{
			throw Bad("NPC scenario requires a single authored scene map");
		}
		int map = maze.Cells[0].Map;
		((int, PvfToken[])[], PvfToken[]) tuple = Story(map);
		int cinematic = NpcScenarioScene(map, tuple.Item2, tuple.Item1);
		return rule with
		{
			Target = map,
			Cinematic = cinematic
		};
	}

	internal static int NpcScenarioScene(int map, PvfToken[] action, (int Id, PvfToken[] Tokens)[] candidates)
	{
		PvfToken[][] array = Nested(action, "[BEHAVIOR]").ToArray();
		PvfToken[][] source = Nested(action, "[TRIGGER]").ToArray();
		int[] array2 = (from t in source.Where(delegate(PvfToken[] t)
			{
				if (t != null && t.Length == 4)
				{
					PvfToken pvfToken = t[0];
					if ((object)pvfToken != null && pvfToken.Text == "[ON START MAP]")
					{
						PvfToken pvfToken2 = t[1];
						if ((object)pvfToken2 != null && pvfToken2.Text == "[DO BEHAVIOR]")
						{
							PvfToken pvfToken3 = t[2];
							if ((object)pvfToken3 != null && pvfToken3.Text == "ME")
							{
								PvfToken pvfToken4 = t[3];
								if ((object)pvfToken4 != null)
								{
									return pvfToken4.Kind == 0;
								}
							}
						}
					}
				}
				return false;
			})
			select t[3].Bits).Distinct().ToArray();
		if (array2.Length == 1 && array2[0] >= 0 && array2[0] < array.Length)
		{
			object obj = Value(array[array2[0]], "[CINEMATIC]");
			if (obj is int)
			{
				int scene = (int)obj;
				if (scene > 0 && candidates.Count(((int Id, PvfToken[] Tokens) c) => c.Id == scene && Value(c.Tokens, "[MAP]") is int num && num == map) == 1 && source.Any((PvfToken[] t) => Value(t, "[ON END CINEMATIC]") is int num && num == scene) && Has(action, "[OUT DUNGEON]"))
				{
					return scene;
				}
			}
		}
		throw Bad("NPC scenario has no unique bound automatic cinematic and town return");
	}

	internal QuestAdventureProfile BuildObjectRaid(int dungeon, PvfAdventureEnvelope envelope)
	{
		PvfToken[] array = Read(PathFor("dungeon", dungeon));
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array2.Length != 1)
		{
			throw Bad("object raid dungeon requires one authored maze");
		}
		PvfToken[] subArray = array[..array2[0]];
		PvfToken[] subArray2 = array[array2[0]..];
		int basis = PvfSpecialFields.OptionalInteger(subArray2, "basis level") ?? PvfSpecialFields.Integer(subArray, "basis level");
		int minimum = Math.Max(PvfSpecialFields.OptionalInteger(subArray, "minimum required level") ?? 1, PvfSpecialFields.OptionalInteger(subArray2, "minimum required level") ?? 1);
		Maze maze = ObjectRaidMazeOf(subArray2);
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) => c.Y).ThenBy((Cell c) => c.X))
		{
			list.Add(Room(item, item.Map, basis, ref sequence, story: true, envelope)with
			{
				BakalStartArea = PvfSpecialFields.Integers(Read(PathFor("map", item.Map)), "dungeon start area")
			});
		}
		return Profile(dungeon, 0, maze, basis, minimum, 0, list.ToArray(), envelope)with
		{
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			EntryDifficulties = ObjectRaidDifficulties
		};
	}

	internal static Maze ObjectRaidMazeOf(PvfToken[] block)
	{
		Dictionary<string, List<object[]>> fields = Sections(block);
		object[] array = One(fields, "[size]");
		int width = default(int);
		int num = default(int);
		int num2;
		if (array != null && array.Length == 2)
		{
			object obj = array[0];
			if (obj is int)
			{
				width = (int)obj;
				object obj2 = array[1];
				if (obj2 is int)
				{
					num = (int)obj2;
					num2 = 1;
					goto IL_005c;
				}
			}
		}
		num2 = 0;
		goto IL_005c;
		IL_005c:
		bool flag = num2 == 0;
		if (!flag)
		{
			bool flag2 = ((width < 1 || width > 16) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num < 1 || num > 16) ? true : false);
			flag3 = flag2;
		}
		if (!flag3)
		{
			array = One(fields, "[boss map]");
			if (array != null && array.Length == 2 && array[0] is int num3 && array[1] is int num4)
			{
				array = One(fields, "[greed]");
				if (array != null && array.Length == 1 && array[0] is string text)
				{
					string[] array2 = (from s in text.Split('\n')
						where !string.IsNullOrWhiteSpace(s)
						select new string(s.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
					if (array2.Length != num || array2.Any((string s) => s.Length != width * 2 || Enumerable.Range(0, width).Any(delegate(int i)
					{
						bool flag5 = s[2 * i] != s[2 * i + 1];
						if (!flag5)
						{
							char c = s[2 * i];
							bool flag6 = ((c < 'A' || c > 'P') ? true : false);
							flag5 = flag6;
						}
						return flag5;
					})))
					{
						throw Bad("Invalid object raid door grid");
					}
					IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(block, "map specification");
					Dictionary<(int, int), Cell> cells = new Dictionary<(int, int), Cell>();
					int num5 = 0;
					while (num5 < readOnlyList.Count)
					{
						string text2 = readOnlyList[num5++].Text ?? throw Bad("Invalid object raid map type");
						List<int> list = new List<int>();
						while (num5 < readOnlyList.Count && readOnlyList[num5].IsInteger)
						{
							list.Add(readOnlyList[num5++].Bits);
						}
						flag3 = ((text2 == "map" || text2 == "boss") ? true : false);
						if (!flag3 || list.Count != 3 || list[2] <= 0)
						{
							throw Bad("Unsupported object raid map specification");
						}
						int num6 = list[0];
						int num7 = list[1];
						if (num6 < 0 || num7 < 0 || num6 >= width || num7 >= num || !cells.TryAdd((num6, num7), new Cell(num6, num7, list[2], array2[num7][num6 * 2] - 65)))
						{
							throw Bad("Ambiguous object raid map cell");
						}
					}
					int[] array3 = PvfSpecialFields.Integers(block, "start map");
					if (array3.Length < 2 || array3.Length % 2 != 0 || array3.Chunk(2).Any((int[] p) => !cells.ContainsKey((p[0], p[1]))))
					{
						throw Bad("Invalid object raid entry list");
					}
					int num8 = num4;
					bool flag4 = num3 != -1 || num8 != -1;
					if (flag4 && !cells.ContainsKey((num3, num4)))
					{
						throw Bad("object raid boss cell is outside its maze");
					}
					foreach (IGrouping<(int, int), (int, int, int, int)> item in from w in (from w in Warps(block)
							where cells.ContainsKey((w.Item1, w.Item2)) && cells.ContainsKey((w.Item3, w.Item4))
							select w).ToArray()
						group w by (w.Item1, w.Item2))
					{
						cells[item.Key].Warps = item.Select(((int, int, int, int) w) => new int[2] { w.Item3, w.Item4 }).Distinct().ToArray();
					}
					return new Maze((array3[0], array3[1]), flag4 ? (num3, num4) : (255, 255), cells.Values.ToArray());
				}
			}
		}
		throw Bad("Invalid object raid maze dimensions");
	}

	internal static byte OdysseyDifficulty(Dictionary<string, List<object[]>> fields)
	{
		object[] array = One(fields, "[designate dungeon difficulty]");
		int num = default(int);
		int num2;
		if (array != null && array.Length == 1)
		{
			object obj = array[0];
			if (obj is int)
			{
				num = (int)obj;
				num2 = 1;
				goto IL_002c;
			}
		}
		num2 = 0;
		goto IL_002c;
		IL_002c:
		bool flag = num2 == 0;
		if (!flag)
		{
			bool flag2 = ((num < 0 || num > 255) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("Missing or invalid Odyssey designated difficulty");
		}
		return (byte)num;
	}

	private QuestAdventureProfile OdysseyProfile(int dungeon, int index, Maze maze, int basis, int minimum, Dictionary<string, List<object[]>> fields, IReadOnlyList<PvfToken> tokens, byte difficulty)
	{
		(int? Cost, int? Minimum) startFatigue = StartOnlyFatigue(tokens);
		object[] array = One(fields, "[hunt boss]");
		if (array.Length != 0)
		{
			if (array != null && array.Length == 2 && array[0] is int)
			{
				object obj = array[1];
				if (obj is int && (int)obj == 1)
				{
					goto IL_0054;
				}
			}
			throw Bad("Unsupported Odyssey clear condition");
		}
		goto IL_0054;
		IL_0054:
		int target = ((array.Length != 0) ? ((int)array[0]) : 0);
		int clearMap = ((target == 0) ? maze.Cells.Single(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}).Map : HuntMap(maze, target, basis, odyssey: true));
		Cell cell = maze.Cells.Single((Cell c) => c.Map == clearMap || c.Layers.Contains(clearMap));
		maze = maze with
		{
			Boss = cell.Key
		};
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item, item.Map, basis, ref sequence, story: true, templates.Ordinary, 0, odyssey: true);
			List<QuestAdventureRoom> list2 = new List<QuestAdventureRoom>();
			int[] layers = item.Layers;
			foreach (int map in layers)
			{
				list2.Add(Room(item, map, basis, ref sequence, story: true, templates.Ordinary, 0, odyssey: true));
			}
			if (list2.Count > 0)
			{
				bool exists = StoryEdge(item.Layers[^1], item.Map).Exists;
				questAdventureRoom = questAdventureRoom with
				{
					ReturnToBase = exists
				};
				int[] array2 = new int[1] { item.Map }.Concat(item.Layers).ToArray();
				int[] array3 = item.Layers.Append(item.Map).ToArray();
				int i;
				for (i = 0; i < array2.Length && (i != list2.Count || exists); i++)
				{
					Edge edge = StoryEdge(array2[i], array3[i], exists && i == 0);
					if (!edge.Exists && !exists && i < list2.Count)
					{
						edge = OdysseyDeathLayer((i == 0) ? questAdventureRoom : list2[i - 1]);
					}
					if (i == 0)
					{
						questAdventureRoom = Apply(questAdventureRoom);
					}
					else
					{
						list2[i - 1] = Apply(list2[i - 1]);
					}
					QuestAdventureRoom Apply(QuestAdventureRoom scene)
					{
						return scene with
						{
							NextPosition = edge.Position,
							TransitionDeaths = edge.Deaths,
							AllowsLiveTransition = edge.Live,
							ConditionalLayerEntry = (i == 0 && edge.Conditional)
						};
					}
				}
				questAdventureRoom = questAdventureRoom with
				{
					Layers = list2.ToArray()
				};
			}
			if (target > 0)
			{
				questAdventureRoom = WithHuntSignal(questAdventureRoom, (uint)target);
				questAdventureRoom = questAdventureRoom with
				{
					Layers = questAdventureRoom.Layers.Select((QuestAdventureRoom r) => WithHuntSignal(r, (uint)target)).ToArray()
				};
			}
			list.Add(questAdventureRoom);
		}
		for (int num2 = 0; num2 < list.Count; num2++)
		{
			list[num2] = list[num2]with
			{
				SceneVisit = (SceneVisit(list[num2], list) ?? ((target > 0 && list[num2].Map.MapId == clearMap) ? OdysseyVariableVisit(list[num2], list, (uint)target) : null))
			};
		}
		QuestAdventureRoom ending = list[list.Count - 1].Scenes.Single((QuestAdventureRoom s) => s.Map.MapId == clearMap);
		if (!ending.Map.Records.Any((byte[] r) => !ending.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || ending.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
		{
			throw Bad("Odyssey terminal scene has no verified death signal");
		}
		return (Profile(dungeon, index, maze, basis, minimum, 0, list.ToArray(), templates.Ordinary)with
		{
			IsOdyssey = true,
			Graph = true,
			ClearMap = (uint)clearMap,
			HuntMonster = (uint)target,
			BossEntrance = BossEntranceOf(fields, list.ToArray()),
			EntryDifficulties = new byte[1] { difficulty },
			NoFatigue = fields.ContainsKey("[no fatigue]"),
			RoomFatigue = PvfSpecialFields.OptionalInteger(tokens, "room use fatigue"),
			StartFatigue = startFatigue.Cost,
			MinimumStartFatigue = startFatigue.Minimum,
			DisableDrop = fields.ContainsKey("[disable drop item]"),
			DisableExperience = fields.ContainsKey("[disable exp]"),
			ExcludeGoldDrop = fields.ContainsKey("[exclude gold drop]"),
			DisableCardReward = fields.ContainsKey("[disable clear reward]"),
			NoClearGold = (fields.ContainsKey("[disable clear gold reward]") || fields.ContainsKey("[disable clear reward]"))
		}).SelectDifficulty(difficulty);
	}

	internal static QuestBossEntrance? BossEntranceOf(Dictionary<string, List<object[]>> fields, QuestAdventureRoom[] rooms)
	{
		if (!fields.ContainsKey("[boss room entrance condition]"))
		{
			return null;
		}
		object[] array = One(fields, "[boss room entrance condition]");
		int monster = default(int);
		int x = default(int);
		int y = default(int);
		int num;
		if (array != null && array.Length == 5 && array[0] is string text && text == "[hunt monster]")
		{
			object obj = array[1];
			if (obj is int && (int)obj == 1)
			{
				object obj2 = array[2];
				if (obj2 is int)
				{
					monster = (int)obj2;
					object obj3 = array[3];
					if (obj3 is int && (int)obj3 == 0)
					{
						object obj4 = array[4];
						if (obj4 is int && (int)obj4 == 1 && monster > 0)
						{
							array = One(fields, "[boss map]");
							if (array != null && array.Length == 2)
							{
								obj4 = array[0];
								if (obj4 is int)
								{
									x = (int)obj4;
									obj3 = array[1];
									if (obj3 is int)
									{
										y = (int)obj3;
										num = 1;
										goto IL_0115;
									}
								}
							}
							num = 0;
							goto IL_0115;
						}
					}
				}
			}
		}
		int num2 = 1;
		goto IL_011b;
		IL_0115:
		num2 = ((num == 0) ? 1 : 0);
		goto IL_011b;
		IL_011b:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			bool flag2 = ((x < 0 || x > 255) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((y < 0 || y > 255) ? true : false);
			flag3 = flag2;
		}
		if (flag3 || !rooms.Any((QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y) || !rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom scene) => scene.Map.Records.Any(delegate(byte[] row)
		{
			byte b = row[13];
			bool flag4 = (uint)(b - 5) <= 4u;
			return !flag4 && !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == (uint)monster;
		})))
		{
			throw Bad("Unsupported Odyssey boss entrance condition");
		}
		return new QuestBossEntrance((byte)x, (byte)y, (uint)monster);
	}

	private Edge OdysseyDeathLayer(QuestAdventureRoom source)
	{
		(uint, short[])? tuple = DeathLayerOf(source, (uint code) => (!content.Documents.Index("monster").TryGetValue((int)code, out var value)) ? Array.Empty<PvfToken>() : Read(content.Documents.Resolve("monster", value)), (int id) => (!content.Documents.Index("cinematic").ContainsKey(id)) ? Array.Empty<PvfToken>() : Read(PathFor("cinematic", id)));
		if (tuple.HasValue)
		{
			(uint, short[]) valueOrDefault = tuple.GetValueOrDefault();
			return new Edge(Exists: true, valueOrDefault.Item2, new uint[1] { valueOrDefault.Item1 }, Live: true);
		}
		return new Edge(Exists: false, Array.Empty<short>(), Array.Empty<uint>(), Live: false);
	}

	internal static (uint Monster, short[] Position)? DeathLayerOf(QuestAdventureRoom source, Func<uint, PvfToken[]> monsterScript, Func<int, PvfToken[]> cinematic)
	{
		List<(uint, short[])> list = new List<(uint, short[])>();
		foreach (byte[] item in source.Map.Records.Where((byte[] r) => r[13] == 3))
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(8));
			object[] array = One(Sections(monsterScript(num)), "[die cinematic]");
			if (array == null || array.Length != 2 || !(array[0] is int num2) || !(array[1] is string text) || !(text == "stay") || num2 <= 0)
			{
				continue;
			}
			PvfToken[] array2 = cinematic(num2);
			if (!Protected(array2, source.Map.MapId))
			{
				continue;
			}
			PvfToken[][] array3 = Nested(array2, "[CHANGE MAP]").ToArray();
			if (array3 != null && array3.Length == 1)
			{
				PvfToken[] change = array3[0];
				int?[] array4 = new string[6] { "X MIN", "X MAX", "Y MIN", "Y MAX", "Z MIN", "Z MAX" }.Select((string tag) => Value(change, "[" + tag + "]") as int?).ToArray();
				if (!array4.Any((int? v) => !v.HasValue) && !(array4[0] < 0) && !(array4[0] > array4[1]) && !(array4[1] > 32767) && !(array4[2] < 0) && !(array4[2] > array4[3]) && !(array4[3] > 32767) && array4[4] == 0 && array4[5] == 0)
				{
					list.Add((num, new short[2]
					{
						(short)((array4[0].Value + array4[1].Value) / 2),
						(short)((array4[2].Value + array4[3].Value) / 2)
					}));
				}
			}
		}
		if (list == null || list.Count != 1)
		{
			return null;
		}
		return list[0];
	}

	private QuestSceneVisit? OdysseyVariableVisit(QuestAdventureRoom room, IReadOnlyList<QuestAdventureRoom> rooms, uint hunt)
	{
		return VariableTerminalVisit(room, rooms, hunt, (uint map) => Story((int)map).Action, (int id) => (!content.Documents.Index("cinematic").ContainsKey(id)) ? Array.Empty<PvfToken>() : Read(PathFor("cinematic", id)), delegate(int obj, int custom)
		{
			if (!content.Documents.Index("passiveobject").ContainsKey(obj))
			{
				return Array.Empty<PvfToken>();
			}
			string text = PathFor("passiveobject", obj);
			object[] array = One(Sections(Read(text)), "[etc action]");
			return (custom < 0 || custom >= array.Length || !(array[custom] is string relative)) ? Array.Empty<PvfToken>() : Relative(text, relative);
		});
	}

	internal static QuestSceneVisit? VariableTerminalVisit(QuestAdventureRoom source, IReadOnlyList<QuestAdventureRoom> rooms, uint hunt, Func<uint, PvfToken[]> mapAction, Func<int, PvfToken[]> cinematic, Func<int, int, PvfToken[]> customAction)
	{
		byte[][] live = source.Map.Records.Where((byte[] r) => !source.NonBlockingEntities.Contains(Id(r))).ToArray();
		if (hunt == 0 || source.Layers.Length != 0 || live.Length == 0 || live.Any((byte[] r) => r[13] != 3 || Code(r) != hunt))
		{
			return null;
		}
		PvfToken[] tokens = mapAction(source.Map.MapId);
		PvfToken[][] behaviors = Nested(tokens, "[BEHAVIOR]").ToArray();
		List<QuestSceneVisit> list = new List<QuestSceneVisit>();
		foreach (PvfToken[] item in Nested(tokens, "[TRIGGER]"))
		{
			Dictionary<string, List<object[]>> fields = Sections(item);
			if (!Has(item, "[WHICH PASSIVE]"))
			{
				continue;
			}
			object[] array = One(fields, "[COMPARE VAR]");
			if (array == null || array.Length != 1)
			{
				continue;
			}
			object obj = array[0];
			string variable = obj as string;
			if (variable == null)
			{
				continue;
			}
			array = One(fields, "[==]");
			if (array == null || array.Length != 1 || !(array[0] is string text) || !(text == "0"))
			{
				continue;
			}
			array = One(fields, "[IS INDEX]");
			if (array == null || array.Length != 1 || !(array[0] is int num))
			{
				continue;
			}
			array = One(fields, "[DO BEHAVIOR]");
			if (array == null || array.Length != 2 || !(array[0] is string text2) || !(text2 == "CHECKUP OBJECT") || !(array[1] is int num2) || num2 < 0 || num2 >= behaviors.Length)
			{
				continue;
			}
			array = One(Sections(behaviors[num2]), "[SET CUSTOM ACTION]");
			if (array == null || array.Length != 1 || !(array[0] is int arg))
			{
				continue;
			}
			PvfToken[] array2 = customAction(num, arg);
			QuestAutoMove outbound = ForcedMove(array2);
			if ((object)outbound == null || !Nested(array2, "[TRIGGER]").Any(delegate(PvfToken[] t)
			{
				if (Has(t, "[WHICH PLAYER]"))
				{
					object[] array8 = One(Sections(t), "[COMPARE VAR]");
					if (array8 != null && array8.Length == 1 && array8[0] is string text4 && text4 == variable)
					{
						array8 = One(Sections(t), "[==]");
						if (array8 != null && array8.Length == 1 && array8[0] is string text5)
						{
							return text5 == "0";
						}
						return false;
					}
				}
				return false;
			}))
			{
				continue;
			}
			QuestAdventureRoom destination = rooms.SingleOrDefault((QuestAdventureRoom r) => r.Map.Prefix[0] == outbound.X && r.Map.Prefix[1] == outbound.Y);
			if ((object)destination == null || destination.Layers.Length != 0 || destination.Map.Records.Length == 0 || destination.Map.Records.Any((byte[] r) => !destination.NonBlockingEntities.Contains(Id(r))) || !source.WarpTargets.Any((int[] w) => w[0] == outbound.X && w[1] == outbound.Y) || !destination.WarpTargets.Any((int[] w) => w[0] == source.Map.Prefix[0] && w[1] == source.Map.Prefix[1]) || !Nested(tokens, "[TRIGGER]").Any(delegate(PvfToken[] t)
			{
				Dictionary<string, List<object[]>> fields2 = Sections(t);
				object[] array8 = One(fields2, "[COMPARE VAR]");
				if (array8 != null && array8.Length == 1 && array8[0] is string text4 && !(text4 != variable))
				{
					array8 = One(fields2, "[==]");
					if (array8 != null && array8.Length == 1 && array8[0] is string text5 && text5 == "1")
					{
						array8 = One(fields2, "[DO BEHAVIOR]");
						if (array8 != null && array8.Length == 2 && array8[0] is string text6 && text6 == "ME" && array8[1] is int num5 && num5 >= 0 && num5 < behaviors.Length && Value(behaviors[num5], "[CINEMATIC]") is int arg4)
						{
							PvfToken[] array9 = cinematic(arg4);
							if (Protected(array9, source.Map.MapId))
							{
								return Nested(array9, "[SCENE]").SelectMany((PvfToken[] s) => Nested(s, "[BEHAVIOR]")).Any(delegate(PvfToken[] body)
								{
									PvfToken[] array10 = Nested(body, "[ACTOR]").FirstOrDefault();
									if (array10 != null && Has(array10, "[MONSTER]"))
									{
										object obj2 = Value(array10, "[INDEX]");
										if (obj2 is int)
										{
											int index = (int)obj2;
											if (live.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(2)) == index))
											{
												return Nested(body, "[DESTROY]").Any(delegate(PvfToken[] d)
												{
													object obj3 = Value(d, "[IS SHOW DIE]");
													if (obj3 is int && (int)obj3 == 1)
													{
														obj3 = Value(d, "[IS REWARD]");
														if (obj3 is int)
														{
															return (int)obj3 == 1;
														}
														return false;
													}
													return false;
												});
											}
										}
									}
									return false;
								});
							}
							return false;
						}
					}
				}
				return false;
			}))
			{
				continue;
			}
			PvfToken[] tokens2 = mapAction(destination.Map.MapId);
			PvfToken[][] array3 = Nested(tokens2, "[BEHAVIOR]").ToArray();
			foreach (PvfToken[] item2 in from t in Nested(tokens2, "[TRIGGER]")
				where Has(t, "[ON START MAP]")
				select t)
			{
				array = One(Sections(item2), "[DO BEHAVIOR]");
				if (array == null || array.Length != 2 || !(array[0] is string text3) || !(text3 == "ME") || !(array[1] is int num3) || num3 < 0 || num3 >= array3.Length || !(Value(array3[num3], "[CINEMATIC]") is int arg2))
				{
					continue;
				}
				PvfToken[] array4 = cinematic(arg2);
				if (!Protected(array4, destination.Map.MapId))
				{
					continue;
				}
				foreach (PvfToken[] item3 in Nested(array4, "[SCENE]").SelectMany((PvfToken[] s) => Nested(s, "[BEHAVIOR]")))
				{
					PvfToken[] array5 = Nested(item3, "[ACTOR]").FirstOrDefault();
					PvfToken[] array6 = Nested(item3, "[SET ACTION]").FirstOrDefault();
					if (array5 != null && array6 != null && Has(array5, "[PASSIVE OBJECT INDEX]") && Value(array5, "[INDEX]") is int num4 && num4 == num && Value(array6, "[CUSTOM]") is int arg3)
					{
						PvfToken[] inboundAction = customAction(num4, arg3);
						QuestAutoMove questAutoMove = ForcedMove(inboundAction);
						Dictionary<string, List<object[]>> dictionary = Sections(inboundAction);
						if ((object)questAutoMove != null && questAutoMove.X == source.Map.Prefix[0] && questAutoMove.Y == source.Map.Prefix[1] && dictionary.GetValueOrDefault("[UPDATE VAR]", new List<object[]>()).Any(delegate(object[] row)
						{
							if (row != null && row.Length == 3)
							{
								object obj2 = row[0];
								string update = obj2 as string;
								if (update != null && row[1] is string text4 && row[2] is string text5 && text5 == "1" && text4 == variable)
								{
									return Nested(inboundAction, "[TRIGGER]").Any(delegate(PvfToken[] t)
									{
										if (Has(t, "[ON SET ACTION]"))
										{
											object[] array8 = One(Sections(t), "[UPDATE VAR]");
											if (array8 != null && array8.Length == 1 && array8[0] is string text6)
											{
												return text6 == update;
											}
										}
										return false;
									});
								}
							}
							return false;
						}))
						{
							list.Add(new QuestSceneVisit(destination.Map.MapId, outbound.X, outbound.Y, new short[2] { outbound.PositionX, outbound.PositionY }, new short[2] { questAutoMove.PositionX, questAutoMove.PositionY }, Array.Empty<uint>(), new uint[1] { hunt })
							{
								LiveReturnSignal = true
							});
						}
					}
				}
			}
		}
		QuestSceneVisit[] array7 = list.Distinct().ToArray();
		if (array7 != null && array7.Length == 1)
		{
			return array7[0];
		}
		return null;
		static uint Code(byte[] row)
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
		}
		static ushort Id(byte[] row)
		{
			return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
		}
	}

	private static bool Protected(PvfToken[] movie, uint map)
	{
		if (Value(movie, "[MAP]") is int num && num == map)
		{
			object obj = Value(movie, "[MY CHARACTER INVINCIBLE]");
			if (obj is int && (int)obj == 1)
			{
				PvfToken[][] array = Nested(movie, "[SCENE]").ToArray();
				if (array != null && array.Length > 0)
				{
					return array.All(delegate(PvfToken[] s)
					{
						object obj2 = Value(s, "[ALLOW DAMAGE]");
						return obj2 is int && (int)obj2 == 0;
					});
				}
			}
		}
		return false;
	}

	private static QuestAutoMove? ForcedMove(PvfToken[] action)
	{
		PvfToken[][] array = Nested(action, "[TRIGGER]").ToArray();
		PvfToken[][] array2 = Nested(action, "[BEHAVIOR]").ToArray();
		int num = default(int);
		int num2 = default(int);
		int num3 = default(int);
		int num4 = default(int);
		int num5 = default(int);
		int num6;
		int num7;
		if (array != null && array.Length == 1)
		{
			PvfToken[] tokens = array[0];
			object[] array3 = One(Sections(tokens), "[DO BEHAVIOR]");
			if (array3 != null && array3.Length == 2 && array3[0] is string text && text == "ME")
			{
				object obj = array3[1];
				if (obj is int && (int)obj == 0 && array2.Length == 1)
				{
					PvfToken[][] array4 = Nested(array2[0], "[MOVE MAP]").ToArray();
					if (array4 != null && array4.Length == 1)
					{
						PvfToken[] tokens2 = array4[0];
						if (Has(tokens2, "[IS FORCE]") && Has(tokens2, "[IS IGNORE STATE CHECK]"))
						{
							array3 = One(Sections(tokens2), "[POS]");
							if (array3 != null && array3.Length == 5)
							{
								obj = array3[0];
								if (obj is int)
								{
									num = (int)obj;
									object obj2 = array3[1];
									if (obj2 is int)
									{
										num2 = (int)obj2;
										object obj3 = array3[2];
										if (obj3 is int)
										{
											num3 = (int)obj3;
											object obj4 = array3[3];
											if (obj4 is int)
											{
												num4 = (int)obj4;
												object obj5 = array3[4];
												if (obj5 is int)
												{
													num5 = (int)obj5;
													num6 = 1;
													goto IL_016f;
												}
											}
										}
									}
								}
							}
							num6 = 0;
							goto IL_016f;
						}
					}
					num7 = 1;
					goto IL_0175;
				}
			}
		}
		return null;
		IL_0175:
		bool flag = (byte)num7 != 0;
		if (!flag)
		{
			bool flag2 = ((num < 0 || num > 255) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num2 < 0 || num2 > 255) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			bool flag2 = ((num3 < 0 || num3 > 32767) ? true : false);
			flag4 = flag2;
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			bool flag2 = ((num4 < 0 || num4 > 32767) ? true : false);
			flag5 = flag2;
		}
		bool flag6 = flag5;
		if (!flag6)
		{
			bool flag2 = (uint)(num5 - -1) <= 1u;
			flag6 = !flag2;
		}
		if (flag6)
		{
			return null;
		}
		return new QuestAutoMove((byte)num, (byte)num2, (short)num3, (short)num4);
		IL_016f:
		num7 = ((num6 == 0) ? 1 : 0);
		goto IL_0175;
	}

	private QuestAutoMove? ScriptedMove(Cell cell, Actors actors)
	{
		if (cell.Warps.Length == 0)
		{
			return null;
		}
		List<PvfToken[]> list = new List<PvfToken[]>();
		foreach (byte[] item in actors.Records.Where(delegate(byte[] r)
		{
			byte b = r[13];
			return ((b == 0 || (uint)(b - 2) <= 1u) ? true : false) && actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
		}))
		{
			int num = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(8)));
			if (!content.Documents.Index("monster").ContainsKey(num))
			{
				continue;
			}
			string text = PathFor("monster", num);
			if (!Sections(Read(text)).TryGetValue("[etc action]", out List<object[]> value))
			{
				continue;
			}
			foreach (object item2 in value.SelectMany((object[] row) => row))
			{
				if (!(item2 is string relative))
				{
					return null;
				}
				try
				{
					list.Add(Relative(text, relative));
				}
				catch (FileNotFoundException)
				{
					return null;
				}
			}
		}
		return ScriptedMoveOf(list, cell.Warps);
	}

	internal static QuestAutoMove? ScriptedMoveOf(IEnumerable<PvfToken[]> actions, int[][] warps)
	{
		HashSet<QuestAutoMove> hashSet = new HashSet<QuestAutoMove>();
		int num = default(int);
		int num2 = default(int);
		foreach (PvfToken[] action in actions)
		{
			foreach (PvfToken[] item in Nested(action, "[KICK OUT MAP CHARACTER]"))
			{
				Dictionary<string, List<object[]>> dictionary = Sections(item);
				if (!dictionary.TryGetValue("[MOVE MAP GRID]", out var value) || value == null || value.Count != 1)
				{
					continue;
				}
				object[] array = value[0];
				if (array == null || array.Length != 2)
				{
					continue;
				}
				object obj = array[0];
				if (!(obj is int))
				{
					continue;
				}
				int x = (int)obj;
				object obj2 = array[1];
				if (!(obj2 is int))
				{
					continue;
				}
				int y = (int)obj2;
				if (!warps.Any(delegate(int[] w)
				{
					if (w != null && w.Length == 2)
					{
						int num5 = w[0];
						int num6 = w[1];
						if (num5 == x)
						{
							return num6 == y;
						}
					}
					return false;
				}))
				{
					continue;
				}
				bool flag = ((x < 0 || x > 255) ? true : false);
				bool flag2 = flag;
				if (!flag2)
				{
					bool flag3 = ((y < 0 || y > 255) ? true : false);
					flag2 = flag3;
				}
				int num3;
				if (!flag2 && dictionary.TryGetValue("[MOVE MAP START POS]", out var value2) && value2 != null && value2.Count == 1)
				{
					object[] array2 = value2[0];
					if (array2 != null && array2.Length == 3)
					{
						obj2 = array2[0];
						if (obj2 is int)
						{
							num = (int)obj2;
							obj = array2[1];
							if (obj is int)
							{
								num2 = (int)obj;
								object obj3 = array2[2];
								if (obj3 is int)
								{
									num3 = (((int)obj3 == 0) ? 1 : 0);
									goto IL_01a5;
								}
							}
						}
					}
					num3 = 0;
					goto IL_01a5;
				}
				int num4 = 1;
				goto IL_01ab;
				IL_01a5:
				num4 = ((num3 == 0) ? 1 : 0);
				goto IL_01ab;
				IL_01ab:
				bool flag4 = (byte)num4 != 0;
				if (!flag4)
				{
					bool flag3 = ((num < 0 || num > 32767) ? true : false);
					flag4 = flag3;
				}
				bool flag5 = flag4;
				if (!flag5)
				{
					bool flag3 = ((num2 < 0 || num2 > 32767) ? true : false);
					flag5 = flag3;
				}
				if (flag5)
				{
					return null;
				}
				hashSet.Add(new QuestAutoMove((byte)x, (byte)y, (short)num, (short)num2));
			}
		}
		if (hashSet.Count != 1)
		{
			return null;
		}
		return hashSet.Single();
	}

	private int HuntMap(Maze maze, int monster, int basis, bool odyssey = false)
	{
		int[] array = (from map in maze.Cells.SelectMany((Cell c) => new int[1] { c.Map }.Concat(c.Layers)).Distinct()
			where ActorsOf(Read(PathFor("map", map)), basis, 1, story: true, odyssey).Records.Any(delegate(byte[] actor)
			{
				byte b = actor[13];
				return (uint)(b - 5) > 4u && BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8)) == monster;
			})
			select map).ToArray();
		if (array.Length != 1)
		{
			throw Bad("Hunt objective has no unique authored target map");
		}
		return array[0];
	}

	internal static QuestAdventureRoom WithHuntSignal(QuestAdventureRoom room, uint monster)
	{
		IEnumerable<ushort> second = from r in room.Map.Records
			where r[13] == 3 && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == monster && room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))
			select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
		return room with
		{
			ClearSignalEntities = room.ClearSignalEntities.Concat(second).Distinct().ToArray()
		};
	}

	private PvfToken[] Relative(string owner, string? relative)
	{
		if (relative == null)
		{
			return Array.Empty<PvfToken>();
		}
		List<string> list = new List<string>();
		string[] array = (owner.Substring(0, owner.LastIndexOf('/') + 1) + relative.Replace('\\', '/')).ToLowerInvariant().Split('/');
		foreach (string text in array)
		{
			bool flag;
			switch (text)
			{
			case "..":
				if (list.Count == 0)
				{
					throw Bad("PVF path escapes archive");
				}
				list.RemoveAt(list.Count - 1);
				continue;
			default:
				if (text.Length == 0)
				{
					goto case ".";
				}
				goto case null;
			case ".":
				flag = true;
				break;
			case null:
				flag = false;
				break;
			}
			if (!flag)
			{
				list.Add(text);
			}
		}
		try
		{
			return Read(string.Join('/', list));
		}
		catch (FileNotFoundException)
		{
			return Array.Empty<PvfToken>();
		}
	}

	private ((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) Story(int map)
	{
		string text = PathFor("map", map);
		PvfToken[] tokens = Read(text);
		PvfToken[] action = Relative(text, Value(tokens, "[basic action]") as string);
		HashSet<int> bound = (from p in action.Select((PvfToken row, int i) => (row: row, i: i))
			where p.i > 0 && action[p.i - 1].Text == "[CINEMATIC]" && p.row.Kind == 0
			select p.row.Bits).ToHashSet();
		List<(int, PvfToken[])> list = Cinematics.GetValueOrDefault(map) ?? new List<(int, PvfToken[])>();
		(int, PvfToken[])[] array = list.Where<(int, PvfToken[])>(((int Id, PvfToken[] Tokens) c) => bound.Contains(c.Id)).ToArray();
		return (Candidates: (array.Length != 0) ? array : list.ToArray(), Action: action);
	}

	internal static PvfToken[][] StoryExitChain(int root, int map, IReadOnlyDictionary<int, PvfToken[]> movies)
	{
		Dictionary<int, PvfToken[]> complete = new Dictionary<int, PvfToken[]>();
		HashSet<int> visiting = new HashSet<int>();
		if (!Visit(root))
		{
			return Array.Empty<PvfToken[]>();
		}
		return (from p in complete
			orderby p.Key
			select p.Value).ToArray();
		bool Visit(int id)
		{
			if (complete.ContainsKey(id))
			{
				return true;
			}
			if (!movies.TryGetValue(id, out PvfToken[] value) || !(Value(value, "[MAP]") is int num) || num != map || !visiting.Add(id))
			{
				return false;
			}
			if (!Nested(value, "[CHANGE MAP]").Any())
			{
				PvfToken[][] array = Nested(value, "[NEXT CINEMATIC SELECT]").ToArray();
				if (array == null || array.Length != 1)
				{
					return false;
				}
				PvfToken[] tokens = array[0];
				Dictionary<string, List<object[]>> dictionary = Sections(tokens);
				if (!dictionary.Keys.Any(delegate(string k)
				{
					bool flag = ((k == "[CINEMATIC INDEX]" || k == "[GROW CINEMATIC INDEX]") ? true : false);
					return !flag;
				}) && dictionary.TryGetValue("[CINEMATIC INDEX]", out var value2) && value2.Count == 1)
				{
					object[] array2 = value2[0];
					if (array2 != null && array2.Length == 1 && array2[0] is int item)
					{
						List<int> list = new List<int> { item };
						foreach (object[] item2 in dictionary.GetValueOrDefault("[GROW CINEMATIC INDEX]", new List<object[]>()))
						{
							if (item2.Length == 0 || item2.Length % 3 != 0 || item2.Any((object v) => !(v is int)))
							{
								return false;
							}
							for (int num2 = 2; num2 < item2.Length; num2 += 3)
							{
								list.Add((int)item2[num2]);
							}
						}
						if (list.Distinct().Any((int nextId) => !Visit(nextId)))
						{
							return false;
						}
						goto IL_01cf;
					}
				}
				return false;
			}
			goto IL_01cf;
			IL_01cf:
			visiting.Remove(id);
			complete[id] = value;
			return true;
		}
	}

	private Edge StoryEdge(int map, int target, bool visiting = false)
	{
		((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) tuple = Story(map);
		(int Id, PvfToken[] Tokens)[] item = tuple.Candidates;
		PvfToken[] item2 = tuple.Action;
		Dictionary<int, PvfToken[]> movies = (Cinematics.GetValueOrDefault(map) ?? new List<(int, PvfToken[])>()).ToDictionary<(int, PvfToken[]), int, PvfToken[]>(((int Id, PvfToken[] Tokens) c) => c.Id, ((int Id, PvfToken[] Tokens) c) => c.Tokens);
		(int, PvfToken[][])[] array = (from c in item
			select (Id: c.Id, Chain: StoryExitChain(c.Id, map, movies)) into c
			where c.Chain.Length != 0
			select c).ToArray();
		if (array.Length == 0)
		{
			if (!visiting)
			{
				return new Edge(Exists: false, Array.Empty<short>(), Array.Empty<uint>(), Live: false);
			}
			return MonsterTriggeredVisit(map);
		}
		PvfToken[][] source = array.SelectMany(((int Id, PvfToken[][] Chain) c) => c.Chain).Distinct().ToArray();
		short[] array2 = StoryPosition((from b in source.SelectMany((PvfToken[] c) => Nested(c, "[CHANGE MAP]"))
			select new string[6] { "X MIN", "X MAX", "Y MIN", "Y MAX", "Z MIN", "Z MAX" }.Select((string k) => Value(b, "[" + k + "]") as int?).ToArray()).ToArray());
		if (array2.Length == 0)
		{
			object[] array3 = One(Sections(Read(PathFor("map", target))), "[dungeon start area]");
			if (array3 != null && array3.Length == 4 && array3[0] is int num && array3[1] is int num2 && array3[2] is int num3 && array3[3] is int num4 && num >= 0 && num2 >= 0 && num3 >= 0 && num4 >= 0 && num + num3 <= 32767 && num2 + num4 <= 32767)
			{
				array2 = new short[2]
				{
					(short)(num + num3 / 2),
					(short)(num2 + num4 / 2)
				};
			}
		}
		HashSet<int> selectedIds = array.Select(((int Id, PvfToken[][] Chain) c) => c.Id).ToHashSet();
		HashSet<int> behaviors = (from p in Nested(item2, "[BEHAVIOR]").Select((PvfToken[] b, int i) => (b: b, i: i))
			where Value(p.b, "[CINEMATIC]") is int item3 && selectedIds.Contains(item3)
			select p.i).ToHashSet();
		List<uint[]> deaths = new List<uint[]>();
		bool flag = false;
		foreach (PvfToken[] trigger in Nested(item2, "[TRIGGER]"))
		{
			if (!Enumerable.Range(0, Math.Max(0, trigger.Length - 2)).Any((int i) => trigger[i].Text == "[DO BEHAVIOR]" && trigger[i + 1].Text == "ME" && trigger[i + 2].Kind == 0 && behaviors.Contains(trigger[i + 2].Bits)))
			{
				continue;
			}
			flag |= Has(trigger, "[ON START MAP]");
			Dictionary<string, List<object[]>> fields = Sections(trigger);
			if (fields.ContainsKey("[WHICH MONSTER]") && (Check("[<]", 1) || Check("[<=]", 0) || Check("[==]", 0)))
			{
				uint[] array4 = (from t in Nested(trigger, "[IS INDEX]").SelectMany((PvfToken[] rows) => rows)
					where t.Kind == 0
					select checked((uint)t.Bits)).Distinct().Order().ToArray();
				if (array4.Length != 0)
				{
					deaths.Add(array4);
				}
			}
			bool Check(string tag, int n)
			{
				if (fields.TryGetValue(tag, out List<object[]> value) && value.Count == 1)
				{
					return value[0].SequenceEqual(new object[1] { n }, null);
				}
				return false;
			}
		}
		if (deaths.Count > 1 && deaths.Any((uint[] d) => !d.SequenceEqual(deaths[0])))
		{
			throw Bad("Conflicting scene death triggers");
		}
		bool flag2 = source.All((PvfToken[] c) => !Enumerable.Range(0, Math.Max(0, c.Length - 1)).Any((int i) => c[i].Text == "[ALLOW DAMAGE]" && c[i + 1].Bits != 0));
		return new Edge(Exists: true, array2, deaths.FirstOrDefault() ?? Array.Empty<uint>(), visiting || (flag2 && (flag || deaths.Count > 0)), ConditionalLayerEntryOf(item2, selectedIds));
	}

	internal static short[] StoryPosition(int?[][] coordinates)
	{
		if (coordinates.Length != 0 && !coordinates.Any((int?[] c) => !c.SequenceEqual(coordinates[0], null)))
		{
			int?[] array = coordinates[0];
			if (array != null && array.Length == 6)
			{
				int? num = array[0];
				if (num.HasValue)
				{
					int valueOrDefault = num.GetValueOrDefault();
					int? num2 = array[1];
					if (num2.HasValue)
					{
						int valueOrDefault2 = num2.GetValueOrDefault();
						int? num3 = array[2];
						if (num3.HasValue)
						{
							int valueOrDefault3 = num3.GetValueOrDefault();
							int? num4 = array[3];
							if (num4.HasValue)
							{
								int valueOrDefault4 = num4.GetValueOrDefault();
								int? num5 = array[4];
								if (num5.HasValue && num5.GetValueOrDefault() == 0)
								{
									int? num6 = array[5];
									if (num6.HasValue && num6.GetValueOrDefault() == 0)
									{
										if ((long)valueOrDefault2 - (long)valueOrDefault < int.MinValue || (long)valueOrDefault4 - (long)valueOrDefault3 < int.MinValue)
										{
											return Array.Empty<short>();
										}
										valueOrDefault2 = Math.Max(valueOrDefault, valueOrDefault2);
										valueOrDefault4 = Math.Max(valueOrDefault3, valueOrDefault4);
										if (valueOrDefault < 0 || valueOrDefault3 < 0 || valueOrDefault2 > 32767 || valueOrDefault4 > 32767)
										{
											return Array.Empty<short>();
										}
										return new short[2]
										{
											(short)((valueOrDefault + valueOrDefault2) / 2),
											(short)((valueOrDefault3 + valueOrDefault4) / 2)
										};
									}
								}
							}
						}
					}
				}
			}
		}
		return Array.Empty<short>();
	}

	internal static bool ConditionalLayerEntryOf(PvfToken[] action, IReadOnlySet<int> cinematicIds)
{
	PvfToken[][] behaviors = Nested(action, "[BEHAVIOR]").ToArray();
	HashSet<int> indices = (from p in behaviors.Select((PvfToken[] body, int index) => (body, index))
		where Value(p.body, "[CINEMATIC]") is int cinematic && cinematicIds.Contains(cinematic)
		select p.index).ToHashSet();
	PvfToken[][] triggers = (from trigger in Nested(action, "[TRIGGER]")
		where Sections(trigger).GetValueOrDefault("[DO BEHAVIOR]", new List<object[]>()).Any((object[] call) => call != null && call.Length == 2 && call[0] is string owner && owner == "ME" && call[1] is int behavior && indices.Contains(behavior))
		select trigger).ToArray();
	if (triggers.Length == 0)
	{
		return false;
	}
	// This heuristic recognizes a single-variable `== 1` gate. Some PVF actions encode multiple
	// branches with repeated COMPARE VAR / == rows; those are not this simple gate and must not
	// invalidate the whole maze.
	return triggers.All(delegate(PvfToken[] trigger)
	{
		if (Has(trigger, "[ON START MAP]"))
		{
			return false;
		}
		Dictionary<string, List<object[]>> fields = Sections(trigger);
		if (!SingleRow(fields, "[COMPARE VAR]", out object[] compare) || compare.Length != 1 || compare[0] is not string { Length: > 0 })
		{
			return false;
		}
		return SingleRow(fields, "[==]", out object[] equals) && equals.Length == 1 && equals[0] is string value && value == "1";
	});
}
private Edge MonsterTriggeredVisit(int map)
	{
		(int, PvfToken[])[] array = (Cinematics.GetValueOrDefault(map) ?? new List<(int, PvfToken[])>()).Where<(int, PvfToken[])>(((int Id, PvfToken[] Tokens) c) => Nested(c.Tokens, "[CHANGE MAP]").Any()).ToArray();
		if (array.Length == 0)
		{
			return new Edge(Exists: false, Array.Empty<short>(), Array.Empty<uint>(), Live: false);
		}
		Actors actors;
		try
		{
			actors = ActorsOf(Read(PathFor("map", map)), 1, 1, story: true);
		}
		catch (InvalidDataException ex)
		{
			throw Bad($"Cinematic change-map actor data map={map}: {ex.Message}");
		}
		byte[][] monsters = actors.Records.Where(delegate(byte[] r)
		{
			byte b = r[13];
			bool flag = ((b == 5 || (uint)(b - 7) <= 1u) ? true : false);
			return !flag;
		}).ToArray();
		HashSet<uint> passive = (from r in monsters
			where actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).ToHashSet();
		HashSet<uint> deaths = new HashSet<uint>();
		foreach (PvfToken[] item in from b in array.SelectMany(((int Id, PvfToken[] Tokens) c) => Nested(c.Tokens, "[BEHAVIOR]"))
			where Has(b, "[DESTROY]")
			select b)
		{
			foreach (PvfToken[] item2 in Nested(item, "[ACTOR]"))
			{
				Collect(item2);
			}
		}
		return new Edge(Exists: false, Array.Empty<short>(), deaths.Where((uint code) => !passive.Contains(code)).Order().ToArray(), Live: true);
		void Collect(PvfToken[] actor)
		{
			PvfToken[][] array2 = Nested(actor, "[GROUP INFO]").ToArray();
			if (array2.Length != 0)
			{
				PvfToken[][] array3 = array2;
				for (int i = 0; i < array3.Length; i++)
				{
					foreach (PvfToken[] item3 in Nested(array3[i], "[ACTOR]"))
					{
						Collect(item3);
					}
				}
			}
			else
			{
				object obj = Value(actor, "[INDEX]");
				if (obj is int)
				{
					int id = (int)obj;
					foreach (byte[] item4 in monsters.Where((byte[] r) => (Has(actor, "[MONSTER INDEX]") && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == id) || (Has(actor, "[MONSTER]") && BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(2)) == id)))
					{
						deaths.Add(BinaryPrimitives.ReadUInt32LittleEndian(item4.AsSpan(8)));
					}
				}
			}
		}
	}

	private ushort[] TerminalSignals(int map, Actors actors)
	{
		(int Id, PvfToken[] Tokens)[] item = Story(map).Candidates;
		List<ushort[]> groups = new List<ushort[]>();
		(int, PvfToken[])[] array = item;
		HashSet<ushort> destroyed;
		for (int i = 0; i < array.Length; i++)
		{
			PvfToken[] item2 = array[i].Item2;
			if (Nested(item2, "[CHANGE MAP]").Any())
			{
				continue;
			}
			PvfToken[][] array2 = Nested(item2, "[SCENE]").ToArray();
			int num = Array.FindLastIndex(array2, (PvfToken[] s) => Has(s, "[DESTROY]"));
			if (num < 0 || array2.Skip(num).Any((PvfToken[] s) => !(Value(s, "[ALLOW DAMAGE]") is int num2) || num2 != 0))
			{
				continue;
			}
			destroyed = new HashSet<ushort>();
			foreach (PvfToken[] item3 in Nested(array2[num], "[BEHAVIOR]"))
			{
				if (!Has(item3, "[DESTROY]"))
				{
					continue;
				}
				foreach (PvfToken[] item4 in Nested(item3, "[ACTOR]"))
				{
					Collect(item4);
				}
			}
			if (destroyed.Count > 0)
			{
				groups.Add(destroyed.Order().ToArray());
			}
		}
		if (groups.Count > 0 && groups.All((ushort[] g) => g.SequenceEqual(groups[0])))
		{
			return groups[0];
		}
		return (from r in actors.Records.Where(delegate(byte[] r)
			{
				bool flag = actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
				if (flag)
				{
					byte b = r[13];
					bool flag2 = ((b == 5 || b == 8) ? true : false);
					flag = !flag2;
				}
				return flag && TimedActor(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)));
			})
			select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToArray();
		void Collect(PvfToken[] actor)
		{
			PvfToken[][] array3 = Nested(actor, "[GROUP INFO]").ToArray();
			if (array3.Length != 0)
			{
				PvfToken[][] array4 = array3;
				for (int j = 0; j < array4.Length; j++)
				{
					foreach (PvfToken[] item5 in Nested(array4[j], "[ACTOR]"))
					{
						Collect(item5);
					}
				}
			}
			else if (Value(actor, "[INDEX]") is int num2)
			{
				byte[][] records = actors.Records;
				foreach (byte[] array5 in records)
				{
					ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(array5.AsSpan(6));
					bool flag = (Has(actor, "[MONSTER INDEX]") && BinaryPrimitives.ReadUInt32LittleEndian(array5.AsSpan(8)) == num2) || (Has(actor, "[MONSTER]") && BinaryPrimitives.ReadUInt32LittleEndian(array5.AsSpan(2)) == num2);
					if (flag)
					{
						byte b = array5[13];
						bool flag2 = ((b == 5 || b == 8) ? true : false);
						flag = !flag2;
					}
					if (flag && actors.NonBlocking.Contains(num3))
					{
						destroyed.Add(num3);
					}
				}
			}
		}
	}

	private bool TimedActor(uint code)
	{
		if (timedActors.TryGetValue(code, out var value))
		{
			return value;
		}
		timedActors[code] = false;
		if (!content.Documents.Index("monster").TryGetValue(checked((int)code), out string value2))
		{
			return false;
		}
		string text = content.Documents.Resolve("monster", value2);
		PvfToken[] tokens = Read(text);
		string[] array = new string[2] { "[waiting action]", "[proc action]" };
		int num = 0;
		bool flag;
		while (true)
		{
			PvfToken[][] behaviors;
			if (num < array.Length)
			{
				string tag = array[num];
				PvfToken[] tokens2 = Relative(text, Value(tokens, tag) as string);
				behaviors = Nested(tokens2, "[BEHAVIOR]").ToArray();
				foreach (PvfToken[] item in Nested(tokens2, "[TRIGGER]"))
				{
					Dictionary<string, List<object[]>> fields = Sections(item);
					if (fields.TryGetValue("[DELAY DO BEHAVIOR]", out List<object[]> value3) && value3.Any((object[] c) => c != null && c.Length == 3 && c[0] is string text3 && text3 == "ME" && c[1] is int index && c[2] is int num4 && num4 > 0 && destroys(index)))
					{
						flag = (timedActors[code] = true);
						flag = flag;
						goto end_IL_036b;
					}
					object[] array2;
					if (Cn115CheckpointQuests.CapturedActor(code) || templates.ExperimentalCheckpointQuests)
					{
						array2 = Singular("[CHECK TIME EX]");
						if (array2 != null && array2.Length == 1 && array2[0] is int num2 && num2 > 0 && fields.TryGetValue("[DO BEHAVIOR NAME]", out List<object[]> value4) && value4.Any(delegate(object[] c)
						{
							if (c != null && c.Length == 2 && c[0] is string text3 && text3 == "ME")
							{
								object obj = c[1];
								string name = obj as string;
								if (name != null)
								{
									return behaviors.Any((PvfToken[] b) => b.Length == 2 && b[0].Kind == 6 && b[0].Text == name && b[1].Kind == 3 && b[1].Text == "[DESTROY]");
								}
							}
							return false;
						}))
						{
							bool flag3 = (timedActors[code] = true);
							flag = flag3;
							goto end_IL_036b;
						}
					}
					if (!fields.TryGetValue("[DO BEHAVIOR]", out List<object[]> value5) || !value5.Any((object[] c) => c != null && c.Length == 2 && c[0] is string text3 && text3 == "ME" && c[1] is int index && destroys(index)))
					{
						continue;
					}
					array2 = Singular("[CHECK TIME]");
					if (array2 != null && array2.Length == 1 && array2[0] is int num3 && num3 > 0)
					{
						bool flag3 = (timedActors[code] = true);
						flag = flag3;
						goto end_IL_036b;
					}
					array2 = Singular("[COMPARE VAR]");
					if (array2 == null || array2.Length != 1 || !(array2[0] is string input))
					{
						continue;
					}
					array2 = Singular("[<=]");
					if (array2 != null && array2.Length == 1 && array2[0] is string text2 && !(text2.Trim() != "o:objectTime()"))
					{
						Match match = Regex.Match(input, "^\\s*dimValue\\(`([^`]+)`\\)\\s*\\+\\s*([1-9][0-9]*)\\s*$");
						if (match.Success && behaviors.Any((PvfToken[] b) => Sections(b).TryGetValue("[DIM]", out List<object[]> value6) && value6.Any((object[] d) => d != null && d.Length == 2 && d[0] is string text3 && d[1] is string text4 && text3 == match.Groups[1].Value && text4.Trim() == "o:objectTime()")))
						{
							bool flag3 = (timedActors[code] = true);
							flag = flag3;
							goto end_IL_036b;
						}
					}
					object[] Singular(string key)
					{
						if (!fields.TryGetValue(key, out List<object[]> value6) || value6.Count != 1)
						{
							return Array.Empty<object>();
						}
						return value6[0];
					}
				}
				num++;
				continue;
			}
			return false;
			continue;
			end_IL_036b:
			break;
			PvfToken[] array3;
			PvfToken pvfToken;
			bool destroys(int index)
			{
				if (index >= 0 && index < behaviors.Length)
				{
					array3 = behaviors[index];
					if (array3 != null && array3.Length == 1)
					{
						pvfToken = array3[0];
						if (pvfToken.Kind == 3)
						{
							return pvfToken.Text == "[DESTROY]";
						}
					}
				}
				return false;
			}
		}
		return flag;
	}

	private QuestAdventureProfile Tournament(int dungeon, int maze, QuestRule rule, ushort quest, int basis, PvfToken[] dungeonTokens)
	{
		Dictionary<string, List<object[]>> dictionary = Sections(dungeonTokens);
		Dictionary<string, List<object[]>> dictionary2 = Sections(Read(PathFor("map", rule.Target)));
		object[] array = One(dictionary, "[tournament dungeon]");
		if (array != null && array.Length == 1)
		{
			object obj = array[0];
			if (obj is int && (int)obj == 1)
			{
				array = One(dictionary, "[limit party count]");
				if (array != null && array.Length == 1)
				{
					obj = array[0];
					if (obj is int && (int)obj == 1)
					{
						array = One(dictionary2, "[dungeon]");
						if (array != null && array.Length == 1 && array[0] is int num && num == dungeon && !dictionary.ContainsKey("[tournament clear reward exp]"))
						{
							object[] array2 = One(dictionary2, "[tournament enemies]");
							if (array2.Length == 47)
							{
								obj = array2[0];
								if (obj is int && (int)obj == 1 && array2[1] is string text && text == "[monster]")
								{
									List<TournamentParticipant> list = new List<TournamentParticipant>();
									for (int i = 2; i < array2.Length; i += 3)
									{
										if (!(array2[i] is int num2) || num2 <= 0 || !(array2[i + 1] is int num3) || num3 <= 0 || !content.Documents.Index("monster").ContainsKey(num2))
										{
											throw Bad("Invalid tournament enemy");
										}
										list.Add(new TournamentParticipant((uint)num2, checked((ushort)num3)));
									}
									if (list.Select((TournamentParticipant c) => c.Code).Distinct().Count() != 15)
									{
										throw Bad("Duplicate tournament enemy");
									}
									object[] array3 = One(dictionary, "[reward item rate]");
									List<TournamentItem> list2 = new List<TournamentItem>();
									if (array3.Length == 0 || array3.Length % 3 != 0)
									{
										throw Bad("Invalid tournament rewards");
									}
									for (int num4 = 0; num4 < array3.Length; num4 += 3)
									{
										if (!(array3[num4] is int num5) || num5 <= 0 || !(array3[num4 + 1] is int num6) || num6 <= 0 || !(array3[num4 + 2] is int num7) || num7 <= 0 || !content.Documents.Index("stackable").ContainsKey(num5))
										{
											throw Bad("Invalid tournament material");
										}
										list2.Add(new TournamentItem((uint)num5, num6, (uint)num7));
									}
									array = One(dictionary, "[tournament clear reward gold rate]");
									if (array == null || array.Length != 1 || !(array[0] is int num8) || num8 < 0 || !dictionary2.TryGetValue("[tournament start area]", out var value) || value.Count != 2 || value.Any(delegate(object[] s)
									{
										if (s.Length == 4)
										{
											object obj2 = s[0];
											return !(obj2 is int) || (int)obj2 != 1;
										}
										return true;
									}))
									{
										throw Bad("Invalid tournament spawn/reward policy");
									}
									object[] array4 = value.Single(delegate(object[] s)
									{
										object obj2 = s[3];
										return obj2 is int && (int)obj2 == 1;
									});
									QuestTournament questTournament = new QuestTournament(list.ToArray(), list2.ToArray(), (uint)num8, checked((short)(int)array4[1]), checked((short)(int)array4[2]));
									Cell cell = new Cell(0, 0, rule.Target, 0);
									int sequence = 1;
									QuestAdventureRoom questAdventureRoom = Room(cell, rule.Target, basis, ref sequence, story: true, templates.Quest);
									Maze maze2 = new Maze((0, 0), (0, 0), new Cell[1] { cell });
									int minimum = rule.Minimum;
									QuestAdventureRoom[] rooms = new QuestAdventureRoom[1] { questAdventureRoom };
									JsonElement tournamentDifficulties = PvfDocuments.Sections(content.Documents.Tokens(PathFor("dungeon", dungeon)));
									byte[] tournamentSlots = Cn115DungeonDifficulty.EntrySlots(tournamentDifficulties, ObjectRaidDifficulties);
									byte[] tournamentAuthored = Cn115DungeonDifficulty.StorySlots(tournamentDifficulties, rule.Difficulty);
									byte tournamentDifficulty = ((tournamentAuthored.Length != 0) ? tournamentAuthored[0] : tournamentSlots[0]);
									QuestAdventureProfile questAdventureProfile = Profile(dungeon, maze, maze2, basis, minimum, quest, rooms, templates.Quest)with
									{
										Tournament = questTournament,
										ObjectiveMap = (uint)rule.Target,
										ClearMap = (uint)rule.Target,
										DisableCardReward = true,
										NoClearGold = true,
										NoFatigue = dictionary.ContainsKey("[no fatigue]"),
										DisableDrop = dictionary.ContainsKey("[disable drop item]"),
										DisableExperience = dictionary.ContainsKey("[disable exp]"),
										EntryDifficulties = tournamentSlots
									};
									return new QuestTournamentRun(questTournament, basis, new Random(0)).Populate(questAdventureProfile).SelectDifficulty(tournamentDifficulty);
								}
							}
							throw Bad("Unsupported tournament roster");
						}
					}
				}
			}
		}
		throw Bad("Unsupported tournament policy");
	}

	private QuestSceneVisit? SceneVisit(QuestAdventureRoom battle, IReadOnlyList<QuestAdventureRoom> rooms)
	{
		if (battle.Layers.Length != 0 || battle.WarpTargets.Length == 0)
		{
			return null;
		}
		uint[] sentinels = battle.Map.Records.Where((byte[] r) => r[13] == 3 && battle.NonBlockingEntities.Contains(Id(r)) && battle.ClearSignalEntities.Contains(Id(r))).Select(Code).ToArray();
		if (sentinels.Length == 0)
		{
			return null;
		}
		int map = checked((int)battle.Map.MapId);
		PvfToken[] item = Story(map).Action;
		PvfToken[][] behaviors = Nested(item, "[BEHAVIOR]").ToArray();
		List<QuestSceneVisit> list = new List<QuestSceneVisit>();
		foreach (QuestAdventureRoom destination in rooms.Where((QuestAdventureRoom r) => battle.WarpTargets.Any((int[] w) => w[0] == r.Map.Prefix[0] && w[1] == r.Map.Prefix[1])))
		{
			if (destination.Layers.Length != 0 || !destination.WarpTargets.Any((int[] w) => w[0] == battle.Map.Prefix[0] && w[1] == battle.Map.Prefix[1]) || destination.Map.Records.Length == 0 || destination.Map.Records.Any((byte[] r) => !destination.NonBlockingEntities.Contains(Id(r)) || BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(17)) != 0))
			{
				continue;
			}
			PvfToken[] targetAction;
			checked
			{
				targetAction = Story((int)destination.Map.MapId).Action;
				if (!Nested(item, "[TRIGGER]").Any(delegate(PvfToken[] t)
				{
					Dictionary<string, List<object[]>> fields2 = Sections(t);
					object[] array3 = One(fields2, "[DO BEHAVIOR]");
					if (array3 != null && array3.Length == 2 && array3[0] is string text2 && text2 == "CHECKUP OBJECT" && array3[1] is int num2 && num2 >= 0 && num2 < behaviors.Length)
					{
						PvfToken[] array4 = behaviors[num2];
						if (array4 != null && array4.Length == 1)
						{
							PvfToken pvfToken = array4[0];
							if (!(pvfToken.Text != "[DESTROY]"))
							{
								array3 = One(fields2, "[COMPARE VAR]");
								if (array3 != null && array3.Length == 1)
								{
									object obj2 = array3[0];
									string variable = obj2 as string;
									if (variable != null)
									{
										array3 = One(fields2, "[==]");
										if (array3 != null && array3.Length == 1 && array3[0] is string text3 && text3 == "1" && !sentinels.Any((uint num3) => !One(fields2, "[IS INDEX]").Contains((int)num3, null)))
										{
											return Sections(targetAction).GetValueOrDefault("[UPDATE VAR]", new List<object[]>()).Any(delegate(object[] row)
											{
												if (row != null && row.Length == 3)
												{
													object obj3 = row[0];
													string name = obj3 as string;
													if (name != null && row[1] is string text4 && row[2] is string text5 && text4 == variable && text5 == variable + " + 1")
													{
														return Nested(targetAction, "[TRIGGER]").Any(delegate(PvfToken[] start)
														{
															if (Has(start, "[ON START MAP]"))
															{
																object[] array5 = One(Sections(start), "[UPDATE VAR]");
																if (array5 != null && array5.Length == 1 && array5[0] is string text6)
																{
																	return text6 == name;
																}
															}
															return false;
														});
													}
												}
												return false;
											});
										}
									}
								}
							}
						}
					}
					return false;
				}))
				{
					continue;
				}
			}
			foreach (PvfToken[] item2 in Nested(item, "[TRIGGER]"))
			{
				Dictionary<string, List<object[]>> fields = Sections(item2);
				if (!Has(item2, "[WHICH MONSTER]"))
				{
					continue;
				}
				object[] array = One(fields, "[<]");
				if (array == null || array.Length != 1)
				{
					continue;
				}
				object obj = array[0];
				if (!(obj is int) || (int)obj != 1)
				{
					continue;
				}
				array = One(fields, "[IS INDEX]");
				if (array == null || array.Length != 1)
				{
					continue;
				}
				obj = array[0];
				if (!(obj is int))
				{
					continue;
				}
				int code = (int)obj;
				array = One(fields, "[DO BEHAVIOR]");
				if (array == null || array.Length != 2 || !(array[0] is string text) || !(text == "ME") || !(array[1] is int num) || num < 0 || num >= behaviors.Length || !battle.Map.Records.Any((byte[] r) => r[13] == 3 && Code(r) == code && !battle.NonBlockingEntities.Contains(Id(r))))
				{
					continue;
				}
				QuestAutoMove questAutoMove = ForcedSceneMove(map, behaviors[num]);
				PvfToken[][] targetBehaviors = Nested(targetAction, "[BEHAVIOR]").ToArray();
				QuestAutoMove[] array2 = (from t in Nested(targetAction, "[TRIGGER]")
					where Has(t, "[ON START MAP]")
					select One(Sections(t), "[DO BEHAVIOR]") into c
					where c != null && c.Length == 2 && c[0] is string text2 && text2 == "ME" && c[1] is int num2 && num2 >= 0 && num2 < targetBehaviors.Length
					select ForcedSceneMove((int)destination.Map.MapId, targetBehaviors[(int)c[1]]) into m
					where (object)m != null
					select m).ToArray();
				if ((object)questAutoMove != null && questAutoMove.X == destination.Map.Prefix[0] && questAutoMove.Y == destination.Map.Prefix[1] && array2 != null && array2.Length == 1)
				{
					QuestAutoMove questAutoMove2 = array2[0];
					if (questAutoMove2.X == battle.Map.Prefix[0] && questAutoMove2.Y == battle.Map.Prefix[1])
					{
						list.Add(new QuestSceneVisit(destination.Map.MapId, questAutoMove.X, questAutoMove.Y, new short[2] { questAutoMove.PositionX, questAutoMove.PositionY }, new short[2] { questAutoMove2.PositionX, questAutoMove2.PositionY }, new uint[1] { (uint)code }, sentinels));
					}
				}
			}
		}
		if (list.Count != 1)
		{
			return null;
		}
		return list[0];
		static uint Code(byte[] row)
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
		}
		static ushort Id(byte[] row)
		{
			return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
		}
	}

	private QuestAutoMove? ForcedSceneMove(int map, PvfToken[] behavior)
	{
		if (!(Value(behavior, "[CINEMATIC]") is int num) || !content.Documents.Index("cinematic").ContainsKey(num))
		{
			return null;
		}
		PvfToken[] tokens = Read(PathFor("cinematic", num));
		PvfToken[][] array = Nested(tokens, "[SCENE]").ToArray();
		if (Value(tokens, "[MAP]") is int num2 && num2 == map)
		{
			object obj = Value(tokens, "[MY CHARACTER INVINCIBLE]");
			if (obj is int && (int)obj == 1 && array.Length != 0 && !array.Any(delegate(PvfToken[] s)
			{
				object obj3 = Value(s, "[ALLOW DAMAGE]");
				return !(obj3 is int) || (int)obj3 != 0;
			}))
			{
				List<QuestAutoMove> list = new List<QuestAutoMove>();
				object[] array2 = One(Sections(Read(PathFor("map", map))), "[passive object]");
				foreach (PvfToken[] item in array.SelectMany((PvfToken[] s) => Nested(s, "[BEHAVIOR]")))
				{
					PvfToken[] array3 = Nested(item, "[ACTOR]").FirstOrDefault();
					PvfToken[] array4 = Nested(item, "[SET ACTION]").FirstOrDefault();
					if (array3 == null || array4 == null || !Has(array3, "[PASSIVE OBJECT]") || !(Value(array3, "[INDEX]") is int num3) || num3 < 0 || num3 >= array2.Length / 4 || !(array2[num3 * 4] is int num4) || !(Value(array4, "[CUSTOM]") is int num5) || num5 < 0 || !content.Documents.Index("passiveobject").ContainsKey(num4))
					{
						continue;
					}
					string text = PathFor("passiveobject", num4);
					object[] array5 = One(Sections(Read(text)), "[etc action]");
					if (num5 >= array5.Length || !(array5[num5] is string relative))
					{
						continue;
					}
					PvfToken[] tokens2 = Relative(text, relative);
					PvfToken[][] array6 = Nested(tokens2, "[TRIGGER]").ToArray();
					PvfToken[][] array7 = Nested(tokens2, "[BEHAVIOR]").ToArray();
					if (array6 == null || array6.Length != 1)
					{
						continue;
					}
					PvfToken[] tokens3 = array6[0];
					if (!Has(tokens3, "[ON SET ACTION]") || !Has(tokens3, "[PLAYER]"))
					{
						continue;
					}
					object[] array8 = One(Sections(tokens3), "[DO BEHAVIOR]");
					if (array8 == null || array8.Length != 2 || !(array8[0] is string text2) || !(text2 == "CHECKUP OBJECT"))
					{
						continue;
					}
					obj = array8[1];
					if (!(obj is int) || (int)obj != 0 || array7.Length != 1)
					{
						continue;
					}
					foreach (PvfToken[] item2 in Nested(array7[0], "[MOVE MAP]"))
					{
						if (!Has(item2, "[IS FORCE]") || !Has(item2, "[IS IGNORE STATE CHECK]"))
						{
							continue;
						}
						array8 = One(Sections(item2), "[POS]");
						if (array8 != null && array8.Length == 5 && array8[0] is int num6 && array8[1] is int num7 && array8[2] is int num8 && array8[3] is int num9)
						{
							object obj2 = array8[4];
							if (obj2 is int && (int)obj2 == 0 && num6 >= 0 && num6 <= 255 && num7 >= 0 && num7 <= 255 && num8 >= 0 && num8 <= 32767 && num9 >= 0 && num9 <= 32767)
							{
								list.Add(new QuestAutoMove((byte)num6, (byte)num7, (short)num8, (short)num9));
							}
						}
					}
				}
				QuestAutoMove[] array9 = list.Distinct().ToArray();
				if (array9 != null && array9.Length == 1)
				{
					return array9[0];
				}
				return null;
			}
		}
		return null;
	}

	internal QuestAdventureProfile BuildWeiyang(PvfWeiyangCatalog catalog, PvfWeiyangCompassCatalog effects, int dungeonId, int mazeIndex, int characterLevel, byte[] compass, Random random, PvfAdventureEnvelope envelope)
	{
		PvfWeiyangCatalog.Dungeon dungeon = catalog.Dungeons[dungeonId];
		PvfToken[] array = Read(dungeon.Path);
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Text == "[maze info]"
			select p.i).ToArray();
		if (mazeIndex < 0 || mazeIndex >= array2.Length)
		{
			throw Bad("Invalid Weiyang maze selection");
		}
		Maze maze = MazeOf(array[array2[mazeIndex]..((mazeIndex + 1 < array2.Length) ? array2[mazeIndex + 1] : array.Length)]);
		PvfWeiyangPopulation pvfWeiyangPopulation = PvfWeiyangPopulation.Read(catalog.Scripts.GetProperty(dungeon.Path).GetProperty("tokens"));
		int num = pvfWeiyangPopulation.MonsterLevel(characterLevel, dungeon.BasisLevel);
		HashSet<(int X, int Y)> altars = pvfWeiyangPopulation.Altars.ToHashSet();
		if (altars.Any(((int X, int Y) p) => !maze.Cells.Any(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) tuple = p;
			return key.Item1 == tuple.Item1 && key.Item2 == tuple.Item2;
		})))
		{
			throw Bad("Altar cell missing from selected maze");
		}
		Cell[] ordinary = maze.Cells.Where(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			if (key.Item1 != start.Item1 || key.Item2 != start.Item2)
			{
				start = c.Key;
				key = maze.Boss;
				if (start.Item1 != key.Item1 || start.Item2 != key.Item2)
				{
					return !altars.Contains(c.Key);
				}
			}
			return false;
		}).ToArray();
		Dictionary<(int, int), List<(int Code, byte Type, byte Additional)>> pending = maze.Cells.ToDictionary((Cell c) => c.Key, (Cell _) => new List<(int, byte, byte)>());
		Distribute(pvfWeiyangPopulation.CommonCountFor(compass), pvfWeiyangPopulation.Common, 0);
		Distribute(pvfWeiyangPopulation.FollowerCount, pvfWeiyangPopulation.Followers, 2);
		(int, int)[] array3 = pvfWeiyangPopulation.Altars.ToArray();
		random.Shuffle(array3);
		int num2 = 0;
		PvfWeiyangCompassCatalog.Effect[] array4 = effects.Effects(compass);
		foreach (PvfWeiyangCompassCatalog.Effect effect in array4)
		{
			string suffix = PvfWeiyangCompassCatalog.VillainPath(effect.Kind);
			if (suffix != null && (!(dungeon.Type == "miang devil palace special") || array3.Length != 0))
			{
				KeyValuePair<int, string>[] array5 = (from p in content.Documents.Index("monster")
					where p.Value.Contains("200618_miangdevilpalace/", StringComparison.OrdinalIgnoreCase) && p.Value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
					select p).ToArray();
				if (array5.Length != 1 || effect.Value < 0 || num2 + effect.Value > array3.Length)
				{
					throw Bad("Unresolved compass extra-monster placement");
				}
				for (int num4 = 0; num4 < effect.Value; num4++)
				{
					pending[array3[num2++]].Add((array5[0].Key, 2, 1));
				}
			}
		}
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item, item.Map, num, ref sequence, story: false, envelope);
			StartMapCn115.Body map = questAdventureRoom.Map;
			List<byte[]> list2 = map.Records.ToList();
			List<(int, byte, byte)> list3 = pending[item.Key];
			if (list3.Count > 0)
			{
				object[] array6 = One(Sections(Read(PathFor("map", item.Map))), "[event monster position]");
				if (array6.Length % 3 != 0 || array6.Length / 3 < list3.Count)
				{
					throw Bad("Dynamic population exceeds authored event positions");
				}
			}
			checked
			{
				foreach (var item2 in list3)
				{
					PathFor("monster", item2.Item1);
					byte[] array7 = new byte[22];
					BinaryPrimitives.WriteUInt16LittleEndian(array7.AsSpan(6), (ushort)sequence++);
					BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(8), (uint)item2.Item1);
					array7[12] = (byte)num;
					array7[13] = item2.Item2;
					array7[15] = item2.Item3;
					BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(17), 100u);
					list2.Add(array7);
				}
				bool compressed = list2.Count > 0;
				list.Add(questAdventureRoom with
				{
					Compressed = compressed,
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
					{
						Records = list2.ToArray()
					}, compressed))
				});
			}
		}
		if (list[list.Count - 1].Map.Records.Length == 0)
		{
			throw Bad("Weiyang final room requires an authored completion actor");
		}
		QuestAdventureProfile questAdventureProfile = Profile(dungeonId, mazeIndex, maze, dungeon.BasisLevel, dungeon.MinimumLevel, 0, list.ToArray(), envelope);
		byte[] array8 = Convert.FromHexString(questAdventureProfile.InfoHex);
		object[] array9 = One(Sections(array), "[difficulty]");
		int num5 = default(int);
		int num6;
		if (array9 != null && array9.Length == 1)
		{
			object obj = array9[0];
			if (obj is int)
			{
				num5 = (int)obj;
				num6 = 1;
				goto IL_05f8;
			}
		}
		num6 = 0;
		goto IL_05f8;
		IL_05f8:
		bool flag = num6 == 0;
		if (!flag)
		{
			bool flag2 = ((num5 < 0 || num5 > 255) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw Bad("Invalid current dungeon difficulty");
		}
		array8[4] = checked((byte)num5);
		return questAdventureProfile with
		{
			InfoHex = Convert.ToHexString(array8),
			Graph = true,
			IsWeiyang = true,
			NoClearGold = true,
			DisableCardReward = dungeon.DisableClearReward
		};
		void Distribute(int count, int[] candidates, byte type)
		{
			if (count != 0)
			{
				if (ordinary.Length == 0 || candidates.Length == 0)
				{
					throw Bad("Population has no eligible room/candidate");
				}
				Cell[] array10 = ordinary.ToArray();
				random.Shuffle(array10);
				for (int i = 0; i < count; i++)
				{
					pending[array10[i % array10.Length].Key].Add((candidates[random.Next(candidates.Length)], type, 0));
				}
			}
		}
	}

	internal PvfLegacyRaidScene BuildAsrahanPre(PvfAsrahanPreCatalog rules, AsrahanPrePlan plan, PvfAdventureEnvelope envelope)
	{
		if (plan.RulesHash != rules.Fingerprint)
		{
			throw Bad("Pre-Asrahan plan source differs");
		}
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		checked
		{
			foreach (PvfAsrahanPreCatalog.Cell item in from c in rules.Cells
				orderby c.Position != rules.Start, c.Boss
				select c)
			{
				int map = plan.Maps[item.Position];
				PvfAsrahanPreCatalog.Position p = item.Position;
				QuestAdventureRoom questAdventureRoom = Room(new Cell(p.X, p.Y, map, item.Doors), map, rules.BasisLevel, ref sequence, story: false, envelope);
				if (questAdventureRoom.Layers.Length != 0 || questAdventureRoom.WarpTargets.Length != 0)
				{
					throw Bad("Pre-Asrahan layered/warp map changed");
				}
				AsrahanPrePlan.Encounter encounter = plan.Encounters.SingleOrDefault((AsrahanPrePlan.Encounter e) => e.Position == p);
				if ((object)encounter != null)
				{
					PvfAsrahanPreCatalog.Boss boss = rules.Bosses[encounter.Boss];
					byte[][] records = questAdventureRoom.Map.Records;
					if (records.Length != 2 || questAdventureRoom.NonBlockingEntities.Length != 0 || !records.Select((byte[] a) => (int)BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8))).ToHashSet().SetEquals(boss.Monsters))
					{
						throw Bad("Pre-Asrahan encounter role templates changed");
					}
					byte[] array = records.Single((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == encounter.Monster);
					if (array[13] != (encounter.Final ? 3 : 0))
					{
						throw Bad("Pre-Asrahan role rank changed");
					}
					questAdventureRoom = questAdventureRoom with
					{
						BodyHex = Convert.ToHexString(StartMapCn115.Build(questAdventureRoom.Map with
						{
							Records = new byte[1][] { array }
						}, questAdventureRoom.Compressed))
					};
				}
				list.Add(questAdventureRoom);
			}
			Maze maze = new Maze((rules.Start.X, rules.Start.Y), (rules.Final.X, rules.Final.Y), rules.Cells.Select((PvfAsrahanPreCatalog.Cell c) => new Cell(c.Position.X, c.Position.Y, plan.Maps[c.Position], c.Doors)).ToArray());
			AsrahanPrePlan.Encounter encounter2 = plan.Encounters.Single((AsrahanPrePlan.Encounter e) => e.Final);
			return new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope)with
			{
				Graph = true,
				ClearMap = (uint)encounter2.Map,
				HuntMonster = (uint)encounter2.Monster,
				EntryDifficulties = rules.Modes.Select((PvfAsrahanPreCatalog.Mode m) => (byte)m.Id).ToArray(),
				DisableExperience = true,
				DisableCardReward = true,
				NoClearGold = true
			}).SelectDifficulty((byte)plan.Mode), IndividualMovement: false, MoveWithEnemies: false);
		}
	}

	internal QuestAdventureProfile BuildAzureMain(PvfAzureMainCatalog rule, int index, PvfAdventureEnvelope envelope)
	{
		PvfAzureMainCatalog.Maze selected = rule.Mazes.SingleOrDefault((PvfAzureMainCatalog.Maze m) => m.Index == index) ?? throw Bad("Unknown Azure Main maze");
		PvfToken[] array = Read("contents/2025/azuremain/dungeon/azuremain.dgn");
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		PvfToken[] subArray = array[array2[index]..((index + 1 < array2.Length) ? array2[index + 1] : array.Length)];
		int num = Array.FindIndex(PvfSpecialFields.Integers(subArray, "start map").Chunk(2).ToArray(), (int[] pair) => pair.Length == 2 && pair[0] == selected.Start.X && pair[1] == selected.Start.Y);
		if (num < 0)
		{
			throw Bad("Azure Main default entrance absent from start list");
		}
		Maze maze = MazeOf(subArray, quest: false, Warps(array), num);
		int sequence = 1;
		QuestAdventureRoom[] array3 = (from c in maze.Cells.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, rule.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom[] array4 = array3.Where((QuestAdventureRoom r) => r.Map.Records.Any((byte[] record) => BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8)) == rule.Boss && record[13] == 3)).ToArray();
		if (array4.Length != 1 || array4[0].Map.Prefix[0] != selected.Boss.X || array4[0].Map.Prefix[1] != selected.Boss.Y)
		{
			throw Bad("Azure Main last boss placement");
		}
		return Profile(rule.Dungeon, index, maze, rule.BasisLevel, rule.MinimumLevel, 0, array3, envelope)with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			HuntMonster = checked((uint)rule.Boss),
			ClearMap = array4[0].Map.MapId
		};
	}

	internal QuestAdventureProfile BuildBakal(PvfBakalNavigation.Destination destination, PvfAdventureEnvelope envelope)
	{
		PvfToken[] array = Read(PathFor("dungeon", destination.Dungeon));
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array2.Length != 1)
		{
			throw Bad("Bakal dungeon requires an authored maze selector");
		}
		int num = ((destination.Maze + 1 < array2.Length) ? array2[destination.Maze + 1] : array.Length);
		PvfToken[] subArray = array[array2[destination.Maze]..num];
		PvfToken[] subArray2 = array[..array2[0]];
		int basis = PvfSpecialFields.OptionalInteger(subArray, "basis level") ?? PvfSpecialFields.Integer(subArray2, "basis level");
		int minimum = Math.Max(PvfSpecialFields.OptionalInteger(subArray2, "minimum required level") ?? 1, PvfSpecialFields.OptionalInteger(subArray, "minimum required level") ?? 1);
		BakalGraph bakalGraph = BakalMazeOf(subArray, destination.X, destination.Y, (int id) => Read(PathFor("map", id)));
		Maze maze = bakalGraph.Maze;
		PvfBakalEncounters.PalaceSettings palace = content.GetPvfModernRaids()[8].BakalEncounters.Palace;
		object[] array3 = ((destination.Dungeon == palace.FinaleDungeon) ? One(Sections(subArray), "[hunt boss]") : Array.Empty<object>());
		if (destination.Dungeon == palace.FinaleDungeon)
		{
			if (array3 != null && array3.Length == 2 && array3[0] is int)
			{
				object obj = array3[1];
				if (obj is int && (int)obj == 1 && (int)array3[0] > 0)
				{
					goto IL_0225;
				}
			}
			throw Bad("Bakal finale requires its authored single boss clear condition");
		}
		goto IL_0225;
		IL_0225:
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item, item.Map, basis, ref sequence, story: true, envelope)with
			{
				BakalStartArea = PvfSpecialFields.Integers(Read(PathFor("map", item.Map)), "dungeon start area")
			};
			List<QuestAdventureRoom> list2 = new List<QuestAdventureRoom>();
			int[] layers = item.Layers;
			foreach (int map in layers)
			{
				list2.Add(Room(item, map, basis, ref sequence, story: true, envelope));
			}
			if (destination.Dungeon == palace.Dungeon && item.Map == palace.HumanMap)
			{
				list2.Add(Room(item, palace.IntroMap, basis, ref sequence, story: true, envelope)with
				{
					BakalStartArea = PvfSpecialFields.Integers(Read(PathFor("map", palace.IntroMap)), "dungeon start area")
				});
			}
			list.Add(questAdventureRoom with
			{
				Layers = list2.ToArray()
			});
		}
		QuestAdventureProfile obj2 = Profile(destination.Dungeon, destination.Maze, maze, basis, minimum, 0, list.ToArray(), envelope)with
		{
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			ClearMap = ((destination.Dungeon == palace.FinaleDungeon) ? checked((uint)maze.Cells.Single(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			}).Map) : 0u)
		};
		int huntMonster;
		if (array3 != null && array3.Length == 2 && array3[0] is int num3)
		{
			object obj3 = array3[1];
			if (obj3 is int && (int)obj3 == 1)
			{
				huntMonster = (int)checked((uint)num3);
				goto IL_048c;
			}
		}
		huntMonster = 0;
		goto IL_048c;
		IL_048c:
		obj2 = obj2 with { HuntMonster = (uint)huntMonster };
		obj2 = obj2 with { BakalLayout = new PvfBakalLayout(bakalGraph.Arenas, bakalGraph.MechanicRoutes, bakalGraph.MapPhases) };
		return obj2;
	}

	internal static BakalGraph BakalMazeOf(PvfToken[] block, int startX, int startY, Func<int, IReadOnlyList<PvfToken>> readMap)
	{
		Dictionary<string, List<object[]>> fields = Sections(block);
		object[] array = One(fields, "[size]");
		int width = default(int);
		int num = default(int);
		int num2;
		if (array != null && array.Length == 2)
		{
			object obj = array[0];
			if (obj is int)
			{
				width = (int)obj;
				object obj2 = array[1];
				if (obj2 is int)
				{
					num = (int)obj2;
					num2 = 1;
					goto IL_005c;
				}
			}
		}
		num2 = 0;
		goto IL_005c;
		IL_005c:
		bool flag = num2 == 0;
		if (!flag)
		{
			bool flag2 = ((width < 1 || width > 256) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num < 1 || num > 256) ? true : false);
			flag3 = flag2;
		}
		if (!flag3)
		{
			array = One(fields, "[boss map]");
			if (array != null && array.Length == 2 && array[0] is int item && array[1] is int item2)
			{
				array = One(fields, "[greed]");
				if (array != null && array.Length == 1 && array[0] is string text)
				{
					string[] array2 = (from s in text.Split('\n')
						where !string.IsNullOrWhiteSpace(s)
						select new string(s.Where((char c) => !char.IsWhiteSpace(c)).ToArray())).ToArray();
					if (array2.Length > num || array2.Any((string s) => s.Length % 2 != 0 || s.Length > width * 2 || Enumerable.Range(0, s.Length / 2).Any(delegate(int i)
					{
						bool flag4 = s[2 * i] != s[2 * i + 1];
						if (!flag4)
						{
							char c = s[2 * i];
							bool flag5 = ((c < 'A' || c > 'P') ? true : false);
							flag4 = flag5;
						}
						return flag4;
					})))
					{
						throw Bad("Invalid Bakal door grid");
					}
					IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(block, "map specification");
					Dictionary<(int, int), Cell> cells = new Dictionary<(int, int), Cell>();
					Dictionary<(int, int), int[]> dictionary = new Dictionary<(int, int), int[]>();
					int num3 = 0;
					while (num3 < readOnlyList.Count)
					{
						string text2 = readOnlyList[num3++].Text ?? throw Bad("Invalid Bakal map type");
						List<int> list = new List<int>();
						while (num3 < readOnlyList.Count && readOnlyList[num3].IsInteger)
						{
							list.Add(readOnlyList[num3++].Bits);
						}
						if (list.Count < 3 || list.Skip(2).Any((int v) => v <= 0))
						{
							throw Bad("Invalid Bakal map identity");
						}
						int num4 = list[0];
						int num5 = list[1];
						if (num4 < 0 || num5 < 0 || num4 >= width || num5 >= num || num5 >= array2.Length || num4 * 2 + 1 >= array2[num5].Length)
						{
							throw Bad("Bakal map cell has no authored door pair");
						}
						switch (text2)
						{
						case "layered":
							if (dictionary.TryAdd((num4, num5), list.Skip(2).ToArray()))
							{
								continue;
							}
							throw Bad("Repeated Bakal layers");
						case "map":
						case "boss":
							flag3 = true;
							break;
						default:
							flag3 = false;
							break;
						}
						if (!flag3 || list.Count != 3 || !cells.TryAdd((num4, num5), new Cell(num4, num5, list[2], array2[num5][num4 * 2] - 65)))
						{
							throw Bad("Ambiguous Bakal map cell");
						}
					}
					foreach (var (key, array4) in dictionary)
					{
						if (!cells.TryGetValue(key, out Cell value) || array4.Contains(value.Map) || array4.Distinct().Count() != array4.Length)
						{
							throw Bad("Invalid Bakal layered cell");
						}
						value.Layers = array4;
					}
					if (!cells.ContainsKey((startX, startY)) || !cells.ContainsKey((item, item2)))
					{
						throw Bad("Missing Bakal selected entry/boss cell");
					}
					int[] array5 = PvfSpecialFields.Integers(block, "start map");
					if (array5.Length < 2 || array5.Length % 2 != 0)
					{
						throw Bad("Invalid Bakal entry list");
					}
					HashSet<(int, int)> hashSet = (from r in array5.Chunk(2)
						select (r[0], r[1])).ToHashSet();
					if (hashSet.Any(((int, int) a) => !cells.ContainsKey(a)))
					{
						throw Bad("Bakal entry is outside its maze");
					}
					List<PvfBakalMapPhase> list2 = new List<PvfBakalMapPhase>();
					foreach (Cell value2 in cells.Values)
					{
						foreach (IReadOnlyList<PvfToken> item5 in PvfSpecialFields.Blocks(readMap(value2.Map), "phase shift map"))
						{
							int num6 = 0;
							foreach (IReadOnlyList<PvfToken> item6 in PvfSpecialFields.Blocks(item5, "phase"))
							{
								int num7 = PvfSpecialFields.Integer(item6, "map index");
								if (num7 < -1 || num7 == 0)
								{
									throw Bad("Invalid Bakal map phase target");
								}
								if (num7 > 0)
								{
									readMap(num7);
								}
								list2.Add(new PvfBakalMapPhase(value2.Map, num6++, num7, PvfSpecialFields.Text(item6, "effect"), PvfSpecialFields.Integer(item6, "time"), PvfSpecialFields.OptionalInteger(item6, "hide pathgate").GetValueOrDefault()));
							}
						}
					}
					HashSet<int> appearanceMaps = (from p in list2
						where p.TargetMap > 0
						select p.TargetMap).ToHashSet();
					List<int[]> list3 = new List<int[]>();
					foreach (IReadOnlyList<PvfToken> item7 in PvfSpecialFields.Blocks(block, "warp map condition"))
					{
						PvfSection[] array6 = PvfTokens.Sections(item7, quotedLabels: false).ToArray();
						if (array6.Length % 2 != 0)
						{
							throw Bad("Incomplete Bakal mechanism route");
						}
						foreach (PvfSection[] item8 in array6.Chunk(2))
						{
							if (!(item8[0].Name != "source grid pos"))
							{
								int[] integers = item8[0].Integers;
								if (integers != null && integers.Length == 2)
								{
									int num8 = integers[0];
									int num9 = integers[1];
									if (!(item8[1].Name != "dest grid pos"))
									{
										integers = item8[1].Integers;
										if (integers != null && integers.Length == 2)
										{
											int num10 = integers[0];
											int num11 = integers[1];
											if (((num8 == -1 && num9 == -1) || cells.ContainsKey((num8, num9))) && cells.ContainsKey((num10, num11)))
											{
												list3.Add(new int[4] { num8, num9, num10, num11 });
												hashSet.Add((num10, num11));
												continue;
											}
										}
									}
								}
							}
							throw Bad("Invalid Bakal mechanism route");
						}
					}
					HashSet<(int, int)> hashSet2 = cells.Keys.ToHashSet();
					List<int[]> list4 = new List<int[]>();
					while (hashSet2.Count != 0)
					{
						(int, int) item3 = hashSet2.First();
						HashSet<(int, int)> hashSet3 = new HashSet<(int, int)> { item3 };
						Queue<(int, int)> queue = new Queue<(int, int)>();
						hashSet2.Remove(item3);
						queue.Enqueue(item3);
						while (true)
						{
							if (!queue.TryDequeue(out var point))
							{
								break;
							}
							(int, int)[] array7 = hashSet2.Where(((int, int) p) => Connected(cells[point], cells[p])).ToArray();
							foreach ((int, int) item4 in array7)
							{
								hashSet2.Remove(item4);
								hashSet3.Add(item4);
								queue.Enqueue(item4);
							}
						}
						if (!hashSet3.Overlaps(hashSet) && !hashSet3.Any(((int, int) p) => appearanceMaps.Contains(cells[p].Map)))
						{
							throw Bad("Bakal disconnected arena has no authored entry, mechanism destination or appearance phase");
						}
						list4.Add(hashSet3.Order().SelectMany(((int, int) p) => new int[2] { p.Item1, p.Item2 }).ToArray());
					}
					return new BakalGraph(new Maze((startX, startY), (item, item2), cells.Values.ToArray()), list4.ToArray(), list3.ToArray(), list2.ToArray());
				}
			}
		}
		throw Bad("Invalid Bakal maze dimensions");
		static bool Connected(Cell a, Cell b)
		{
			int num13 = b.X - a.X;
			int num14 = b.Y - a.Y;
			switch (num13)
			{
			case 1:
				if (num14 == 0)
				{
					return (a.Doors & 1) != 0 && (b.Doors & 4) != 0;
				}
				break;
			case -1:
				if (num14 == 0)
				{
					return (a.Doors & 4) != 0 && (b.Doors & 1) != 0;
				}
				break;
			case 0:
				switch (num14)
				{
				case -1:
					return (a.Doors & 2) != 0 && (b.Doors & 8) != 0;
				case 1:
					return (a.Doors & 8) != 0 && (b.Doors & 2) != 0;
				}
				break;
			}
			return false;
		}
	}

	internal PvfCastleProfile BuildCastle(PvfCastleCatalog rules, byte difficulty, Random random, PvfAdventureEnvelope envelope)
	{
		if (!rules.Difficulties.Contains(difficulty))
		{
			throw Bad("Unregistered castle difficulty");
		}
		Cell[] array = rules.Maps.Select((PvfCastleCatalog.MapCell m) => new Cell(m.Cell.X, m.Cell.Y, m.Choices[random.Next(m.Choices.Length)], m.Doors)).ToArray();
		Maze maze = new Maze((rules.Start.X, rules.Start.Y), (rules.Boss.X, rules.Boss.Y), array);
		int sequence = 1;
		QuestAdventureRoom[] array2 = (from c in array.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, rules.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		for (int num = 0; num < array2.Length; num++)
		{
			if (rules.RewardCells.Contains(new PvfCastleCatalog.Cell(array2[num].Map.Prefix[0], array2[num].Map.Prefix[1])))
			{
				StartMapCn115.Body map = array2[num].Map;
				if (map.Records.Length == 0)
				{
					throw Bad("Castle treasure room has no authored placement");
				}
				byte[] array3 = map.Records[0].ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(8), checked((uint)rules.RewardMonster));
				array3[13] = 0;
				array2[num] = array2[num]with
				{
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
					{
						Records = new byte[1][] { array3 }
					}, array2[num].Compressed)),
					NonBlockingEntities = Array.Empty<ushort>(),
					ClearSignalEntities = Array.Empty<ushort>()
				};
			}
		}
		QuestAdventureRoom questAdventureRoom = array2.Single(delegate(QuestAdventureRoom r)
		{
			byte num2 = r.Map.Prefix[0];
			byte b = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return num2 == boss.Item1 && b == boss.Item2;
		});
		uint[] array4 = (from r in questAdventureRoom.Map.Records
			where r[13] == 3
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Distinct().ToArray();
		if (array4.Length == 0 || !array4.Contains((uint)rules.NamedMonsters.Single((PvfCastleCatalog.Named n) => n.Name == "boss").Monster))
		{
			throw Bad("Castle boss actor");
		}
		foreach (PvfCastleCatalog.Named named in rules.NamedMonsters.Where((PvfCastleCatalog.Named n) => n.Name != "boss"))
		{
			if (!array2.Single((QuestAdventureRoom r) => r.Map.Prefix[0] == named.Cell.X && r.Map.Prefix[1] == named.Cell.Y).Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == named.Monster))
			{
				throw Bad("Castle arena actor");
			}
		}
		Dictionary<string, List<object[]>> dictionary = Sections(Read(rules.DungeonPath));
		return new PvfCastleProfile((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, array2, envelope)with
		{
			Graph = true,
			EntryDifficulties = rules.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			DisableCardReward = dictionary.ContainsKey("[disable clear reward]"),
			NoClearGold = (dictionary.ContainsKey("[disable clear gold reward]") || dictionary.ContainsKey("[disable clear reward]")),
			ClearMap = questAdventureRoom.Map.MapId
		}).SelectDifficulty(difficulty), rules.Start, rules.Boss, array4);
	}

	internal PvfLegacyRaidScene BuildDazzlement(PvfDazzlementCatalog.Variant rule, PvfAdventureEnvelope envelope)
	{
		int sequence = 1;
		Cell[] array = rule.Maps.Select((int m, int x) => new Cell(x, 0, m, (x == 0) ? 1 : 4)).ToArray();
		QuestAdventureRoom[] array2 = array.Select((Cell c) => Room(c, c.Map, rule.BasisLevel, ref sequence, story: true, envelope)).ToArray();
		if (array2.Any((QuestAdventureRoom r) => r.Layers.Length != 0 || r.WarpTargets.Length != 0) || !array2[^1].Map.Records.Any(delegate(byte[] r)
		{
			byte b = r[13];
			return (b == 3 || b == 8) ? true : false;
		}))
		{
			throw Bad("Dazzlement authored hostile boss/rooms");
		}
		return new PvfLegacyRaidScene(Profile(rule.Dungeon, 0, new Maze((0, 0), (rule.Maps.Length - 1, 0), array), rule.BasisLevel, rule.Level, 0, array2, envelope)with
		{
			Graph = true,
			ClearMap = checked((uint)rule.Maps[^1]),
			EntryDifficulties = new byte[1],
			DisableCardReward = true,
			DisableDrop = true,
			DisableExperience = true,
			NoClearGold = true
		}, IndividualMovement: false, MoveWithEnemies: false);
	}

	internal PvfLegacyRaidScene BuildGrave(PvfGraveCatalog rules, int stage, bool bonus, PvfAdventureEnvelope envelope)
	{
		PvfGraveCatalog.Cell current = rules.StageCell(stage);
		if ((stage == 0) & bonus)
		{
			throw Bad("Grave entrance cannot be bonus");
		}
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		checked
		{
			foreach (PvfGraveCatalog.Cell item in from c in rules.Cells
				orderby c.Y != current.Y, c.Y
				select c)
			{
				QuestAdventureRoom questAdventureRoom = Room(new Cell(item.X, item.Y, item.Map, item.Doors), item.Map, rules.BasisLevel, ref sequence, story: true, envelope);
				byte[][] records = questAdventureRoom.Map.Records;
				if (questAdventureRoom.Layers.Length == 0 && questAdventureRoom.WarpTargets.Length == 0 && questAdventureRoom.NonBlockingEntities.Length == 0)
				{
					bool num;
					if (item.Y != 11)
					{
						if (records.Length != 1)
						{
							goto IL_0135;
						}
						num = BinaryPrimitives.ReadUInt32LittleEndian(records[0].AsSpan(8)) != 1;
					}
					else
					{
						num = records.Length != 0;
					}
					if (!num)
					{
						if (item.Y != 11)
						{
							int num2 = Math.Max(1, stage);
							byte[] array = records[0].ToArray();
							BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), (uint)(bonus ? rules.BonusMonster : rules.Monsters[unchecked(checked(num2 - 1) % rules.Monsters.Length)]));
							array[12] = (byte)rules.BasisLevel;
							array[13] = unchecked((byte)((!bonus) ? rules.Ranks[(num2 - 1) % rules.Ranks.Length] : 0));
							questAdventureRoom = questAdventureRoom with
							{
								BodyHex = Convert.ToHexString(StartMapCn115.Build(questAdventureRoom.Map with
								{
									Records = new byte[1][] { array }
								}, questAdventureRoom.Compressed))
							};
						}
						list.Add(questAdventureRoom with
						{
							CanRebirth = false
						});
						continue;
					}
				}
				goto IL_0135;
				IL_0135:
				throw Bad("Grave dynamic room template changed");
			}
			Maze maze = new Maze((current.X, current.Y), (0, 0), rules.Cells.Select((PvfGraveCatalog.Cell c) => new Cell(c.X, c.Y, c.Map, c.Doors)).ToArray());
			return new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope)with
			{
				Graph = true,
				ClearMap = (uint)current.Map,
				EntryDifficulties = new byte[1] { (byte)rules.Difficulty },
				DisableDrop = true,
				DisableExperience = true,
				DisableCardReward = true,
				NoClearGold = true
			}).SelectDifficulty((byte)rules.Difficulty), IndividualMovement: false, MoveWithEnemies: false);
		}
	}

	internal PvfLegacyRaidScene BuildGrief(PvfGriefCatalog.Floor rule, PvfAdventureEnvelope envelope)
	{
		int sequence = 1;
		QuestAdventureRoom questAdventureRoom = Room(new Cell(0, 0, rule.Map, 1), rule.Map, rule.BasisLevel, ref sequence, story: true, envelope);
		if (!questAdventureRoom.Map.Records.Any((byte[] r) => r[13] == 8) || questAdventureRoom.Layers.Length != 0 || questAdventureRoom.WarpTargets.Length != 0)
		{
			throw Bad($"Grief floor {rule.Number}/map {rule.Map} needs its authored hostile boss APC; ranks={string.Join(',', questAdventureRoom.Map.Records.Select((byte[] r) => r[13]))}; nonblocking={string.Join(',', questAdventureRoom.NonBlockingEntities)}");
		}
		int dungeon = rule.Dungeon;
		Maze maze = new Maze((0, 0), (0, 0), new Cell[1]
		{
			new Cell(0, 0, rule.Map, 1)
		});
		int basisLevel = rule.BasisLevel;
		int level = rule.Level;
		QuestAdventureRoom[] rooms = new QuestAdventureRoom[1] { questAdventureRoom };
		return new PvfLegacyRaidScene(Profile(dungeon, 0, maze, basisLevel, level, 0, rooms, envelope)with
		{
			Graph = true,
			ClearMap = checked((uint)rule.Map),
			EntryDifficulties = new byte[1],
			DisableCardReward = true,
			DisableDrop = true,
			DisableExperience = true,
			NoClearGold = true
		}, IndividualMovement: false, MoveWithEnemies: false);
	}

	internal static (PvfToken[] Header, PvfToken[] Block) LegacyBlock(PvfToken[] source, int index)
	{
		int[] array = (from p in source.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array.Length == 0)
		{
			array = new int[1];
		}
		if (index < 0 || index >= array.Length)
		{
			throw Bad("Unregistered legacy raid maze");
		}
		PvfToken[] subArray = source[array[index]..((index + 1 < array.Length) ? array[index + 1] : source.Length)];
		return (Header: (array[0] == 0) ? subArray : source[..array[0]], Block: subArray);
	}

	internal static int LegacyChoices(PvfToken[] block)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(block, "random boss map").SingleOrDefault();
		if (readOnlyList == null)
		{
			return 1;
		}
		int[] array = PvfSpecialFields.Integers(readOnlyList, "coordinates");
		int[] array2 = PvfSpecialFields.Integers(readOnlyList, "boss index");
		if (array.Length == 0 || array.Length % 4 != 0 || array2.Length == 0 || array2.Any((int b) => b <= 0))
		{
			throw Bad("Invalid legacy random start/boss candidates");
		}
		checked
		{
			return unchecked(array.Length / 4) * array2.Length;
		}
	}

	internal PvfLegacyRaidScene BuildLegacyRaid(int dungeon, int index, int choice, PvfAdventureEnvelope envelope, int? floorEntrance = null, ushort? questConnection = null)
	{
		PvfToken[] header;
		PvfToken[] block;
		(header, block) = LegacyBlock(Read(PathFor("dungeon", dungeon)), index);
		if (Has(block, "[quest connection]"))
		{
			int[] array = PvfSpecialFields.Integers(block, "quest connection");
			bool flag = ((!questConnection.HasValue || questConnection.GetValueOrDefault() == 0) ? true : false);
			if (flag || array.Length < 2 || array[1] != questConnection)
			{
				throw Bad("Legacy raid cannot enter a quest-only maze");
			}
		}
		else if (questConnection.HasValue)
		{
			throw Bad("Requested quest has no authored scene binding");
		}
		if (choice < 0 || choice >= LegacyChoices(block))
		{
			throw Bad("Unregistered legacy random layout");
		}
		int num = 0;
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(block, "random boss map").SingleOrDefault();
		if (readOnlyList != null)
		{
			int[] array2 = PvfSpecialFields.Integers(readOnlyList, "coordinates");
			int[] array3 = PvfSpecialFields.Integers(readOnlyList, "boss index");
			int num2 = choice / array3.Length * 4;
			num = array3[choice % array3.Length];
			PvfToken[] array4 = block.ToArray();
			(string, int)[] array5 = new(string, int)[2]
			{
				("start map", 0),
				("boss map", 2)
			};
			for (int i = 0; i < array5.Length; i++)
			{
				(string, int) tuple2 = array5[i];
				string tag = tuple2.Item1;
				int item = tuple2.Item2;
				int num3 = Array.FindIndex(array4, (PvfToken t) => t.Kind == 3 && t.Label == tag);
				if (num3 < 0 || array4[num3 + 1].Kind != 0 || array4[num3 + 2].Kind != 0)
				{
					throw Bad("Missing legacy map selector");
				}
				array4[num3 + 1] = new PvfToken(0, array2[num2 + item]);
				array4[num3 + 2] = new PvfToken(0, array2[num2 + item + 1]);
			}
			block = array4;
		}
		int num4 = PvfSpecialFields.OptionalInteger(block, "basis level") ?? PvfSpecialFields.Integer(header, "basis level");
		int minimum = Math.Max(PvfSpecialFields.OptionalInteger(block, "minimum required level") ?? 1, PvfSpecialFields.OptionalInteger(header, "minimum required level") ?? 1);
		int num5 = PvfSpecialFields.OptionalInteger(block, "designate dungeon difficulty") ?? PvfSpecialFields.OptionalInteger(header, "designate dungeon difficulty").GetValueOrDefault();
		Maze maze = MazeOf(block, quest: true, Warps(block), floorEntrance);
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item2 in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key2 = c.Key;
			(int, int) start = maze.Start;
			return key2.Item1 != start.Item1 || key2.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key2 = c.Key;
			(int, int) boss2 = maze.Boss;
			return key2.Item1 == boss2.Item1 && key2.Item2 == boss2.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item2, item2.Map, num4, ref sequence, story: true, envelope);
			if (num != 0)
			{
				(int, int) key = item2.Key;
				(int, int) boss = maze.Boss;
				if (key.Item1 == boss.Item1 && key.Item2 == boss.Item2)
				{
					int[] array6 = PvfSpecialFields.Integers(Read(PathFor("map", item2.Map)), "event monster position");
					if (array6.Length < 3 || array6.Length % 3 != 0)
					{
						throw Bad("Legacy random boss has no event placement");
					}
					byte[] array7 = new byte[22];
					BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(2), 10000u);
					QuestAdventureRoom questAdventureRoom2;
					StartMapCn115.Body body;
					byte[][] records;
					int i;
					checked
					{
						BinaryPrimitives.WriteUInt16LittleEndian(array7.AsSpan(6), (ushort)sequence++);
						BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(8), (uint)num);
						array7[12] = (byte)num4;
						array7[13] = 3;
						BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(17), 100u);
						questAdventureRoom2 = questAdventureRoom;
						body = questAdventureRoom.Map;
						records = questAdventureRoom.Map.Records;
						i = 0;
					}
					byte[][] array8 = new byte[1 + records.Length][];
					ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(records);
					readOnlySpan.CopyTo(new Span<byte[]>(array8).Slice(i, readOnlySpan.Length));
					i += readOnlySpan.Length;
					array8[i] = array7;
					body = body with { Records = array8 };
					questAdventureRoom2 = questAdventureRoom2 with { BodyHex = Convert.ToHexString(StartMapCn115.Build(body, questAdventureRoom.Compressed)) };
					questAdventureRoom = questAdventureRoom2;
				}
			}
			List<QuestAdventureRoom> list2 = new List<QuestAdventureRoom>();
			int[] layers = item2.Layers;
			foreach (int map in layers)
			{
				list2.Add(Room(item2, map, num4, ref sequence, story: true, envelope));
			}
			list.Add(questAdventureRoom with
			{
				Layers = list2.ToArray()
			});
		}
		IReadOnlyList<PvfToken> readOnlyList2 = PvfSpecialFields.Field(header, "experience increasing point");
		decimal obj;
		if (readOnlyList2.Count != 0)
		{
			if (readOnlyList2.Count != 1)
			{
				throw Bad("Invalid special dungeon experience weight");
			}
			obj = PvfDungeonExperience.Number(readOnlyList2[0]);
		}
		else
		{
			obj = 1m;
		}
		decimal experienceWeight = obj;
		return new PvfLegacyRaidScene(checked((Profile(dungeon, index, maze, num4, minimum, questConnection.GetValueOrDefault(), list.ToArray(), envelope)with
		{
			Graph = true,
			EntryDifficulties = new byte[1] { (byte)num5 },
			QuestOnlyEntry = questConnection.HasValue,
			DisableDrop = Flag("[disable drop item]"),
			DisableExperience = Flag("[disable exp]"),
			ExperienceWeight = experienceWeight,
			DisableCardReward = Flag("[disable clear reward]"),
			NoClearGold = (Flag("[disable clear gold reward]") || Flag("[disable clear reward]")),
			ClearMap = list.Single(delegate(QuestAdventureRoom r)
			{
				byte num6 = r.Map.Prefix[0];
				byte b = r.Map.Prefix[1];
				(int, int) boss2 = maze.Boss;
				return num6 == boss2.Item1 && b == boss2.Item2;
			}).Map.MapId,
			HuntMonster = (uint)num
		}).SelectDifficulty((byte)num5)), Number("individual map movement") != 0, Number("move map even enemy") != 0);
		bool Flag(string tag2)
		{
			if (!Has(header, tag2))
			{
				return Has(block, tag2);
			}
			return true;
		}
		int Number(string name)
		{
			return PvfSpecialFields.OptionalInteger(block, name) ?? PvfSpecialFields.OptionalInteger(header, name).GetValueOrDefault();
		}
	}

	internal static byte AuthoredContinuationMask(IReadOnlyList<PvfToken> source)
	{
		if (!source.Any((PvfToken t) => t.Kind == 3 && t.Label == "direct move keep state"))
		{
			return 0;
		}
		byte b = 1;
		(string, int)[] array = new(string, int)[5]
		{
			("keep character death", 2),
			("keep hp mp", 8),
			("keep skill cooltime", 16),
			("keep skill use count", 32),
			("reset item escape use count", 64)
		};
		int num;
		for (num = 0; num < array.Length; num++)
		{
			var (name, num2) = array[num];
			if (PvfSpecialFields.OptionalInteger(source, name) == 1)
			{
				b = (byte)(b | checked((byte)num2));
			}
		}
		num = b;
		return (byte)(num | (PvfSpecialFields.OptionalInteger(source, "keep buff and summons") switch
		{
			1 => 4, 
			2 => 128, 
			_ => 0, 
		}));
	}

	internal PvfLegionStageProfile BuildLegion(PvfLegionCatalog.Stage stage, PvfAdventureEnvelope envelope)
	{
		PvfToken[] array = Read(PathFor("dungeon", stage.Dungeon));
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Text == "[maze info]"
			select p.i).ToArray();
		if (array2.Length != 1)
		{
			throw Bad("Legion needs an explicitly selected maze");
		}
		Dictionary<string, List<object[]>> fields = Sections(array[..array2[0]]);
		Dictionary<string, List<object[]>> fields2 = Sections(array[array2[0]..]);
		PvfLegionCatalog.Definition definition = content.GetPvfLegions().Definitions.Values.Single((PvfLegionCatalog.Definition d) => d.Stages.Contains(stage));
		bool flag = definition.Name == "Apocalypse";
		int phase = Array.IndexOf(definition.Stages, stage);
		int minimum = 0;
		int num3 = 0;
		int num;
		object[] array4;
		if (flag)
		{
			int[] array3 = (definition.LateRules ?? throw Bad("Missing Apocalypse CTP")).ApocalypseOperations.Values.Select((PvfLateLegionCatalog.Operation o) => o.PhaseSeconds[phase]).Distinct().ToArray();
			if (array3.Length != 1)
			{
				throw Bad("Apocalypse clock requires selected operation");
			}
			num = array3[0];
		}
		else
		{
			array4 = One(fields2, "[dungeon timeout]");
			if (array4 == null || array4.Length != 2 || !(array4[0] is int num2))
			{
				throw Bad("Missing authored legion clock");
			}
			num = num2;
		}
		array4 = One(fields, "[basis level]");
		int basis;
		int boss;
		int num4;
		if (array4 != null && array4.Length == 1)
		{
			object obj = array4[0];
			if (obj is int)
			{
				basis = (int)obj;
				array4 = One(fields, "[minimum required level]");
				if (array4 != null && array4.Length == 1 && array4[0] is int minimumValue && (minimum = minimumValue) == minimumValue)
				{
					array4 = One(fields2, "[hunt boss]");
					if (array4 != null && array4.Length == 2)
					{
						obj = array4[0];
						if (obj is int)
						{
							boss = (int)obj;
							object obj2 = array4[1];
							if (obj2 is int && (int)obj2 == 1 && boss > 0 && (boss == stage.Boss || (flag && phase == 0 && stage.Boss == 0)))
							{
								array4 = One(fields2, "[coin limit]");
								if (array4 != null && array4.Length == 1 && array4[0] is int coinLimitValue && (num3 = coinLimitValue) >= 0 && num > 0)
								{
									if (stage.Dungeon == 100003879)
									{
										array4 = One(fields, "[dungeon type]");
										if (array4 != null && array4.Length == 1 && array4[0] is string text && text == "forest of awakening normal")
										{
											num4 = (One(fields2, "[start map]").SequenceEqual(One(fields2, "[boss map]"), null) ? 1 : 0);
											goto IL_0394;
										}
									}
									num4 = 0;
									goto IL_0394;
								}
							}
						}
					}
				}
			}
		}
		throw Bad("Legion battle rules differ from the current COS/DGN");
		IL_0820:
		object profile;
		int boss2;
		int mapId;
		int individualMovement;
		int moveWithEnemies;
		PvfLegionStageProfile.DynamicMonster[] dynamicMonsters;
		PvfLegionStageProfile.PhaseRecoveryRule phaseRecovery;
		PvfLegionStageProfile pvfLegionStageProfile = new PvfLegionStageProfile((QuestAdventureProfile)profile, (uint)boss2, (uint)mapId, (byte)individualMovement != 0, (byte)moveWithEnemies != 0, num3, num)
		{
			DynamicMonsters = dynamicMonsters,
			PhaseRecovery = phaseRecovery
		};
		PvfLegionStageProfile pvfLegionStageProfile2 = pvfLegionStageProfile;
		byte continuationPreservationMask;
		switch (definition.Name)
		{
		case "Venus Legion":
		case "Apocalypse":
			continuationPreservationMask = AuthoredContinuationMask(array);
			break;
		case "ForestOfAwakeningNormal":
		case "ForestOfAwakeningHard":
			continuationPreservationMask = 5;
			break;
		default:
			continuationPreservationMask = 0;
			break;
		}
		pvfLegionStageProfile = pvfLegionStageProfile with { ContinuationPreservationMask = continuationPreservationMask };
		return pvfLegionStageProfile;
		IL_0394:
		bool flag2 = (byte)num4 != 0;
		Maze maze = MazeOf(array[array2[0]..], flag2 | flag, (definition.Name == "Dimension Cloister") ? Warps(array) : null);
		int sequence = 1;
		QuestAdventureRoom[] array5 = (from cell in maze.Cells.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss3 = maze.Boss;
				return key.Item1 == boss3.Item1 && key.Item2 == boss3.Item2;
			})
			select Room(cell, cell.Map, basis, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom[] array6 = (from r in array5.SelectMany((QuestAdventureRoom r) => r.Scenes)
			where r.Map.Records.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == boss && a[13] == 3)
			select r).ToArray();
		phaseRecovery = PvfLegionPhaseRecovery.Read(content, definition, stage, array);
		if (definition.Name == "Venus Legion")
		{
			array4 = One(fields, "[player revive when phase change tag max count]");
			if (array4 != null && array4.Length == 1)
			{
				object obj2 = array4[0];
				if (obj2 is int && (int)obj2 == 1)
				{
					string text2 = PathFor("monster", boss);
					string relativeUri = ((phase == 0) ? "action/etc/incomming.act" : "action/etc/phase_shift.act");
					string path = new Uri(new Uri("https://pvf.invalid/" + text2), relativeUri).AbsolutePath.TrimStart('/').ToLowerInvariant();
					PvfToken[] array7 = Read(path);
					int[] array8 = (from p in array7.Select((PvfToken t, int i) => (t: t, i: i))
						where p.t.Kind == 3 && p.t.Text == "[PLAYER REVIVE WHEN PHASE CHANGE]"
						select p.i).ToArray();
					if (array8.Length != 1 || array8[0] + 2 >= array7.Length)
					{
						throw Bad("Unresolved Venus authored recovery tag");
					}
					phaseRecovery = new PvfLegionStageProfile.PhaseRecoveryRule(Rate(array7[array8[0] + 1]), Rate(array7[array8[0] + 2]), 1, content.Source.ScriptSha256(path));
					goto IL_05f9;
				}
			}
			throw Bad("Venus phase recovery requires its authored single tag");
		}
		goto IL_05f9;
		IL_05f9:
		dynamicMonsters = Array.Empty<PvfLegionStageProfile.DynamicMonster>();
		checked
		{
			if (stage.Dungeon == 100003921 && boss == 109016982 && array6.Length == 0)
			{
				PvfLateLegionCatalog late = content.GetPvfLateLegions();
				uint[] source = new uint[3] { 109016980u, 109016981u, 109016982u };
				if (array5[0].Map.MapId != 100011986 || array5.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom s) => s.Map.Records.Length != 0) || source.Any((uint id) => !content.Documents.Index("monster").ContainsKey((int)id) || !late.Relics.Values.Any((PvfLateLegionCatalog.Relic v) => v.Monster == id)))
				{
					throw Bad("Venus captured dynamic roster differs from current PVF");
				}
				dynamicMonsters = source.Select((uint id) => new PvfLegionStageProfile.DynamicMonster(0, id, 1, 3)).ToArray();
				array6 = new QuestAdventureRoom[1] { array5[0] };
			}
			if (array6.Length != 1)
			{
				throw Bad("Legion boss does not have one authored battle map");
			}
			profile = Profile(stage.Dungeon, 0, maze, basis, minimum, 0, array5, envelope)with
			{
				NoClearGold = true,
				DisableDrop = true,
				DisableExperience = true,
				DisableCardReward = true,
				Graph = true,
				HuntMonster = (uint)boss,
				ClearMap = array6[0].Map.MapId
			};
			boss2 = boss;
		}
		mapId = (int)array6[0].Map.MapId;
		array4 = One(fields2, "[individual map movement]");
		if (array4 != null && array4.Length == 1)
		{
			object obj2 = array4[0];
			if (obj2 is int)
			{
				individualMovement = (((int)obj2 == 1) ? 1 : 0);
				goto IL_07eb;
			}
		}
		individualMovement = 0;
		goto IL_07eb;
		IL_07eb:
		array4 = One(fields2, "[move map even enemy]");
		if (array4 != null && array4.Length == 1)
		{
			object obj2 = array4[0];
			if (obj2 is int)
			{
				moveWithEnemies = (((int)obj2 == 1) ? 1 : 0);
				goto IL_0820;
			}
		}
		moveWithEnemies = 0;
		goto IL_0820;
		static ushort Rate(PvfToken t)
		{
			double num5 = ((t.Kind == 2) ? ((double)t.Single) : (t.IsInteger ? ((double)t.Bits) : double.NaN));
			if (!double.IsFinite(num5) || num5 <= 0.0 || num5 > 100.0 || Math.Abs(num5 * 10.0 - Math.Round(num5 * 10.0)) > 1E-05)
			{
				throw Bad("Invalid authored Venus recovery rate");
			}
			return checked((ushort)Math.Round(num5 * 10.0));
		}
	}

	internal PvfMeisterPhaseProfile BuildMeister(PvfMeisterCatalog rules, int phase, byte difficulty, PvfAdventureEnvelope envelope)
	{
		if (phase < 0 || phase >= rules.Phases.Count || !rules.Phases[phase].Difficulties.Contains(difficulty))
		{
			throw Bad("Unregistered laboratory phase/difficulty");
		}
		PvfMeisterCatalog.Phase definition = rules.Phases[phase];
		PvfToken[] array = Read(definition.Path);
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array2.Length != 1)
		{
			throw Bad("Laboratory requires one explicitly authored maze");
		}
		Dictionary<string, List<object[]>> dictionary = Sections(array);
		Maze maze = MazeOf(array[array2[0]..], quest: false, Warps(array));
		int sequence = 1;
		QuestAdventureRoom[] array3 = (from c in maze.Cells.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, definition.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom final = array3.Single(delegate(QuestAdventureRoom r)
		{
			byte num2 = r.Map.Prefix[0];
			byte b = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return num2 == boss.Item1 && b == boss.Item2;
		});
		uint[] array5;
		if (phase == 0)
		{
			object[] array4 = One(dictionary, "[hunt boss]");
			if (array4.Length == rules.Parts.Count + 3 && array4[0] is string text && text == "list" && array4[1] is int num && num == rules.Parts.Count)
			{
				object obj = array4[^1];
				if (obj is int && (int)obj == 1 && array4.Skip(2).Take(num).OfType<int>()
					.ToHashSet()
					.SetEquals(rules.Parts))
				{
					array5 = rules.Parts.Select((int p) => checked((uint)p)).ToArray();
					goto IL_02e6;
				}
			}
			throw Bad("Laboratory vehicle clear condition differs from its parts catalog");
		}
		array5 = (from r in final.Map.Records
			where r[13] == 3
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Distinct().ToArray();
		goto IL_02e6;
		IL_02e6:
		if (array5.Length == 0 || array5.Any((uint t) => !final.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == t)))
		{
			throw Bad("Laboratory clear actor missing from authored boss room");
		}
		QuestAdventureProfile questAdventureProfile = Profile(definition.Dungeon, 0, maze, definition.BasisLevel, definition.MinimumLevel, 0, array3, envelope)with
		{
			Graph = true,
			EntryDifficulties = definition.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			DisableCardReward = dictionary.ContainsKey("[disable clear reward]"),
			NoClearGold = (dictionary.ContainsKey("[disable clear gold reward]") || dictionary.ContainsKey("[disable clear reward]")),
			ClearMap = final.Map.MapId
		};
		return new PvfMeisterPhaseProfile(phase, questAdventureProfile.SelectDifficulty(difficulty), new PvfMeisterCatalog.Cell(maze.Start.Item1, maze.Start.Item2), new PvfMeisterCatalog.Cell(maze.Boss.Item1, maze.Boss.Item2), array5);
	}

	internal static Maze MistMazeOf(PvfToken[] block)
	{
		Dictionary<string, List<object[]>> fields = Sections(block);
		PvfToken[] array = block.ToArray();
		object[] array2 = One(fields, "[size]");
		if (array2 != null && array2.Length == 2)
		{
			object obj = array2[0];
			if (obj is int)
			{
				int width = (int)obj;
				if (array2[1] is int num && num > 1)
				{
					array2 = One(fields, "[greed]");
					if (array2 != null && array2.Length == 1)
					{
						object obj2 = array2[0];
						string grid = obj2 as string;
						if (grid != null && !grid.Contains('\n') && grid.Length == width * num * 2)
						{
							int num2 = Array.FindIndex(array, (PvfToken t) => t.Kind == 3 && t.Label == "greed");
							array[num2 + 1] = new PvfToken(array[num2 + 1].Kind, 0, string.Join("\n", from y in Enumerable.Range(0, num)
								select grid.Substring(y * width * 2, width * 2)));
						}
					}
				}
			}
		}
		return MazeOf(array, quest: true, Warps(array));
	}

	internal QuestAdventureProfile BuildMistRaid(int dungeon, PvfAdventureEnvelope envelope, int mazeIndex = 0)
	{
		var (tokens, block) = LegacyBlock(Read(PathFor("dungeon", dungeon)), mazeIndex);
		if (PvfSpecialFields.Text(tokens, "dungeon type") != "asrahan" || PvfSpecialFields.Integer(tokens, "raid dungeon") != 1)
		{
			throw Bad("Mist scene is not the current full raid DGN");
		}
		int basis = PvfSpecialFields.Integer(tokens, "basis level");
		int minimum = PvfSpecialFields.Integer(tokens, "minimum required level");
		int num = PvfSpecialFields.Integer(tokens, "designate dungeon difficulty");
		Maze maze = MistMazeOf(block);
		int sequence = 1;
		QuestAdventureRoom[] rooms = (from cell in maze.Cells.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(cell, cell.Map, basis, ref sequence, story: true, envelope)).ToArray();
		return Profile(dungeon, 0, maze, basis, minimum, 0, rooms, envelope)with
		{
			Graph = true,
			EntryDifficulties = new byte[1] { checked((byte)num) },
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			NoClearGold = true,
			NoFatigue = true,
			ClearMap = 0u
		};
	}

	internal PvfLegacyRaidScene BuildOrigin(PvfOriginCatalog rules, int greed, PvfAdventureEnvelope envelope)
	{
		if (!rules.Cells.TryGetValue(greed, out PvfOriginCatalog.Cell value))
		{
			throw Bad("Unknown Tower of Origin cell " + greed);
		}
		PvfOriginCatalog.Cell cell = value;
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (PvfOriginCatalog.Cell item in from c in rules.Cells.Values
			orderby c.Greed != greed, c.Greed
			select c)
		{
			QuestAdventureRoom questAdventureRoom = Room(new Cell(item.X, item.Y, item.Map, item.Doors), item.Map, rules.BasisLevel, ref sequence, story: true, envelope);
			IEnumerable<ushort> second = from r in questAdventureRoom.Map.Records
				where rules.Controllers.Contains(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)))
				select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6));
			if (questAdventureRoom.Layers.Length != 0 || questAdventureRoom.WarpTargets.Length != 0)
			{
				throw Bad($"Tower of Origin cell {item.Greed} has layers or warps");
			}
			list.Add(questAdventureRoom with
			{
				NonBlockingEntities = questAdventureRoom.NonBlockingEntities.Union(second).Order().ToArray()
			});
		}
		PvfOriginCatalog.Cell cell2 = rules.Cells[rules.ResultGreed];
		Maze maze = new Maze((cell.X, cell.Y), (cell2.X, cell2.Y), rules.Cells.Values.Select((PvfOriginCatalog.Cell c) => new Cell(c.X, c.Y, c.Map, c.Doors)).ToArray());
		return new PvfLegacyRaidScene(Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope)with
		{
			Graph = true,
			ClearMap = checked((uint)cell2.Map),
			EntryDifficulties = new byte[1],
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			NoClearGold = true
		}, IndividualMovement: false, MoveWithEnemies: false);
	}

	internal QuestAdventureProfile BuildRubyCurse(PvfRubyCurseCatalog catalog, PvfRubyCurseCatalog.FloorRule floor, int index, int bossCell, Func<int, int> choose, PvfAdventureEnvelope envelope)
	{
		PvfToken[] array = Read(PathFor("dungeon", floor.Dungeon));
		(PvfToken[] Header, PvfToken[] Block) tuple = LegacyBlock(array, index);
		PvfToken[] item = tuple.Header;
		PvfToken[] item2 = tuple.Block;
		PvfRubyCurseCatalog.MazeRule mazeRule = floor.Mazes[index];
		int[] array2 = mazeRule.BossCells[bossCell];
		int[] array3 = (mazeRule.MultipleBosses ? mazeRule.Bosses : new int[1] { mazeRule.Bosses[Choose(mazeRule.Bosses.Length)] });
		List<PvfToken> list = new List<PvfToken>();
		int num = 0;
		while (num < item2.Length)
		{
			PvfToken pvfToken = item2[num++];
			list.Add(pvfToken);
			if (pvfToken.Kind != 3)
			{
				continue;
			}
			if (pvfToken.Label == "boss map")
			{
				if (num + 1 >= item2.Length || !item2[num].IsInteger || !item2[num + 1].IsInteger)
				{
					throw Bad("Missing Ruby boss selector");
				}
				list.Add(new PvfToken(0, array2[0]));
				list.Add(new PvfToken(0, array2[1]));
				num += 2;
			}
			else
			{
				if (!(pvfToken.Label == "map specification"))
				{
					continue;
				}
				while (num < item2.Length && item2[num].Kind != 3)
				{
					PvfToken pvfToken2 = item2[num++];
					List<PvfToken> list2 = new List<PvfToken>();
					while (num < item2.Length && item2[num].IsInteger)
					{
						list2.Add(item2[num++]);
					}
					if (pvfToken2.Text != "map" || list2.Count < 3 || list2.Skip(2).Any((PvfToken t) => t.Bits <= 0))
					{
						throw Bad("Unsupported Ruby room alternatives");
					}
					list.Add(pvfToken2);
					list.AddRange(list2.Take(2));
					list.Add(list2[2 + Choose(list2.Count - 2)]);
				}
			}
		}
		Maze maze = MazeOf(list.ToArray(), quest: true);
		int sequence = 1;
		List<QuestAdventureRoom> list3 = new List<QuestAdventureRoom>();
		foreach (Cell item3 in maze.Cells.OrderBy(delegate(Cell c)
		{
			(int, int) key2 = c.Key;
			(int, int) start = maze.Start;
			return key2.Item1 != start.Item1 || key2.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key2 = c.Key;
			(int, int) boss2 = maze.Boss;
			return key2.Item1 == boss2.Item1 && key2.Item2 == boss2.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item3, item3.Map, floor.Level, ref sequence, story: true, envelope);
			(int, int) key = item3.Key;
			(int, int) boss = maze.Boss;
			if (key.Item1 == boss.Item1 && key.Item2 == boss.Item2)
			{
				int[] array4 = PvfSpecialFields.Integers(Read(PathFor("map", item3.Map)), "event monster position");
				if (array4.Length % 3 != 0 || array4.Length / 3 < array3.Length)
				{
					throw Bad("Missing Ruby event boss positions");
				}
				List<byte[]> list4 = questAdventureRoom.Map.Records.ToList();
				for (int num2 = 0; num2 < array3.Length; num2++)
				{
					Read(PathFor("monster", array3[num2]));
					byte[] array5 = new byte[22];
					checked
					{
						BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(2), (uint)(10000 + num2));
						BinaryPrimitives.WriteUInt16LittleEndian(array5.AsSpan(6), (ushort)sequence++);
						BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(8), (uint)array3[num2]);
						array5[12] = (byte)floor.Level;
						array5[13] = 3;
						BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(17), 100u);
						list4.Add(array5);
					}
				}
				questAdventureRoom = questAdventureRoom with
				{
					BodyHex = Convert.ToHexString(StartMapCn115.Build(questAdventureRoom.Map with
					{
						Records = list4.ToArray()
					}, questAdventureRoom.Compressed))
				};
			}
			list3.Add(questAdventureRoom);
		}
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(array, "dungeon clear result").Single();
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(item, "experience increasing point");
		checked
		{
			QuestAdventureProfile questAdventureProfile = Profile(floor.Dungeon, index, maze, floor.Level, catalog.MinimumLevel, 0, list3.ToArray(), envelope)with
			{
				Graph = true,
				EntryDifficulties = new byte[1] { (byte)floor.Difficulty },
				DisableDrop = Has(array, "[disable drop item]"),
				DisableExperience = Has(array, "[disable exp]")
			};
			decimal experienceWeight;
			if (readOnlyList.Count != 0)
			{
				if (readOnlyList.Count != 1)
				{
					throw Bad("Invalid Ruby experience weight");
				}
				experienceWeight = PvfDungeonExperience.Number(readOnlyList[0]);
			}
			else
			{
				experienceWeight = 1m;
			}
			questAdventureProfile = questAdventureProfile with { ExperienceWeight = experienceWeight };
			questAdventureProfile = questAdventureProfile with { DisableCardReward = PvfSpecialFields.Integer(tokens, "reward card") == 0 };
			questAdventureProfile = questAdventureProfile with { NoClearGold = PvfSpecialFields.Integer(tokens, "reward card") == 0 };
			questAdventureProfile = questAdventureProfile with { ClearMap = list3.Single(delegate(QuestAdventureRoom r)
			{
				byte num3 = r.Map.Prefix[0];
				byte b = r.Map.Prefix[1];
				(int, int) boss2 = maze.Boss;
				return num3 == boss2.Item1 && b == boss2.Item2;
			}).Map.MapId };
			return questAdventureProfile.SelectDifficulty((byte)floor.Difficulty);
		}
		int Choose(int count)
		{
			int num3 = choose(count);
			if (num3 < 0 || num3 >= count)
			{
				throw Bad("Invalid Ruby random selection");
			}
			return num3;
		}
	}

	internal PvfSeonProfile BuildSeon(PvfSeonDungeon rules, byte difficulty, Random random, PvfAdventureEnvelope envelope)
	{
		if (!rules.Difficulties.Contains(difficulty))
		{
			throw Bad("Unregistered Seon difficulty");
		}
		Cell[] array = rules.Maps.Select((PvfSeonDungeon.Map m) => new Cell(m.Cell.X, m.Cell.Y, m.Choices[random.Next(m.Choices.Length)], m.Doors)).ToArray();
		Maze maze = new Maze((rules.Start.X, rules.Start.Y), (rules.Boss.X, rules.Boss.Y), array);
		int sequence = 1;
		QuestAdventureRoom[] array2 = (from c in array.OrderBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy(delegate(Cell c)
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, rules.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom questAdventureRoom = array2.Single(delegate(QuestAdventureRoom r)
		{
			byte num = r.Map.Prefix[0];
			byte b = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return num == boss.Item1 && b == boss.Item2;
		});
		uint[] array3 = (from r in questAdventureRoom.Map.Records
			where r[13] == 3
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Distinct().ToArray();
		if (array3.Length == 0)
		{
			throw Bad("Seon final boss actor missing");
		}
		Dictionary<string, List<object[]>> dictionary = Sections(Read(rules.DungeonPath));
		return new PvfSeonProfile((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, array2, envelope)with
		{
			Graph = true,
			EntryDifficulties = rules.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			DisableCardReward = dictionary.ContainsKey("[disable clear reward]"),
			NoClearGold = (dictionary.ContainsKey("[disable clear gold reward]") || dictionary.ContainsKey("[disable clear reward]")),
			ClearMap = questAdventureRoom.Map.MapId
		}).SelectDifficulty(difficulty), rules.Start, rules.Boss, array3);
	}

	internal SpiritHeavenScene BuildSpiritHeaven(PvfSpiritHeavenCatalog rules, uint seed, byte difficulty, PvfAdventureEnvelope envelope)
	{
		if (!rules.Difficulties.Contains(difficulty))
		{
			throw Bad("Unregistered Spirit Heaven difficulty");
		}
		Random random = new Random((int)seed);
		int[] array = rules.Monsters.ToArray();
		byte[] array2 = (from i in Enumerable.Range(0, array.Length)
			select (byte)((i < rules.BossCount) ? 2u : ((i < rules.BossCount + rules.NamedCount) ? 1u : 0u))).ToArray();
		for (int num = array.Length - 1; num > 0; num--)
		{
			int num2 = random.Next(num + 1);
			ref int reference = ref array[num];
			ref int reference2 = ref array[num2];
			int num3 = array[num2];
			int num4 = array[num];
			reference = num3;
			reference2 = num4;
			num2 = random.Next(num + 1);
			ref byte reference3 = ref array2[num];
			ref byte reference4 = ref array2[num2];
			byte b = array2[num2];
			byte b2 = array2[num];
			reference3 = b;
			reference4 = b2;
		}
		int[] array3 = ((difficulty == 1) ? rules.PassiveHard : rules.PassiveNormal);
		SpiritHeavenCn115.Cell[] array4 = new SpiritHeavenCn115.Cell[25];
		int num5 = 0;
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (PvfSpiritHeavenCatalog.Cell item in rules.Cells.OrderBy(delegate(PvfSpiritHeavenCatalog.Cell c)
		{
			int x = c.X;
			int y = c.Y;
			int num8 = rules.Start[0];
			int num9 = rules.Start[1];
			return x != num8 || y != num9;
		}).ThenBy((PvfSpiritHeavenCatalog.Cell c) => c.Y).ThenBy((PvfSpiritHeavenCatalog.Cell c) => c.X))
		{
			bool flag = item.X == rules.Start[0] && item.Y == rules.Start[1];
			int num6 = item.Y * 5 + item.X;
			array4[num6] = (flag ? new SpiritHeavenCn115.Cell(0u, 0, 0u, 0u) : checked(new SpiritHeavenCn115.Cell((uint)array[num5], array2[num5], (uint)array3[(array2[num5] != 0) ? 1u : 0u], 0u)));
			QuestAdventureRoom questAdventureRoom = Room(new Cell(item.X, item.Y, item.Map, item.Doors), item.Map, rules.BasisLevel, ref sequence, story: true, envelope);
			byte[][] records = questAdventureRoom.Map.Records;
			bool num7;
			if (!flag)
			{
				if (records.Length != 1 || BinaryPrimitives.ReadUInt32LittleEndian(records[0].AsSpan(8)) != 1)
				{
					goto IL_029e;
				}
				num7 = questAdventureRoom.NonBlockingEntities.Length != 0;
			}
			else
			{
				num7 = records.Length != 0;
			}
			if (!num7)
			{
				if (!flag)
				{
					byte[] array5 = records[0].ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(8), array4[num6].Monster);
					array5[12] = checked((byte)rules.BasisLevel);
					byte[] array6 = array5;
					array6[13] = array4[num6].Kind switch
					{
						2 => 3, 
						1 => 2, 
						_ => 0, 
					};
					questAdventureRoom = questAdventureRoom with
					{
						BodyHex = Convert.ToHexString(StartMapCn115.Build(questAdventureRoom.Map with
						{
							Records = new byte[1][] { array5 }
						}, questAdventureRoom.Compressed))
					};
					num5++;
				}
				list.Add(questAdventureRoom);
				continue;
			}
			goto IL_029e;
			IL_029e:
			throw Bad("Spirit Heaven dynamic template changed");
		}
		Maze maze = new Maze((rules.Start[0], rules.Start[1]), (rules.Boss[0], rules.Boss[1]), rules.Cells.Select((PvfSpiritHeavenCatalog.Cell c) => new Cell(c.X, c.Y, c.Map, c.Doors)).ToArray());
		return new SpiritHeavenScene(new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope)with
		{
			Graph = true,
			EntryDifficulties = rules.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableExperience = true,
			DisableDrop = true,
			DisableCardReward = true,
			NoClearGold = true,
			ClearMap = list[0].Map.MapId
		}).SelectDifficulty(difficulty), IndividualMovement: false, MoveWithEnemies: false), array4, seed, difficulty);
	}

	internal QuestAdventureProfile BuildTotalWar(PvfTotalWarCatalog rules, TotalWarBattlefield field, PvfAdventureEnvelope envelope)
	{
		Cell[] array = (from p in rules.Maps
			where rules.Layout[p.Key.Y * 7 + p.Key.X] != "." || p.Key == rules.Result
			select new Cell(p.Key.X, p.Key.Y, field.Map(p.Key), rules.Doors[p.Key])).ToArray();
		Maze maze = new Maze((rules.Start.X, rules.Start.Y), (rules.Result.X, rules.Result.Y), array);
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in array.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item, item.Map, rules.BasisLevel, ref sequence, story: false, envelope);
			TotalWarCn115.Cell cell = field.Cells[item.Y * 7 + item.X];
			StartMapCn115.Body map = questAdventureRoom.Map;
			byte[][] array2 = map.Records.Select((byte[] a) => a.ToArray()).ToArray();
			int num = ((cell.Brute != 0) ? rules.Brutes[cell.Brute].Monster : ((cell.Hidden != 0) ? rules.HiddenObjects[cell.Hidden].Monster : 0));
			if (num != 0)
			{
				if (array2.Length == 0 || array2[0].Length < 14)
				{
					throw Bad("Total War actor has no authored placement template");
				}
				BinaryPrimitives.WriteUInt32LittleEndian(array2[0].AsSpan(8), checked((uint)num));
			}
			if (cell.Cleared != 0)
			{
				array2 = ((num == 0) ? Array.Empty<byte[]>() : array2.Take(1).ToArray());
			}
			HashSet<ushort> hashSet = array2.Select((byte[] a) => BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))).ToHashSet();
			questAdventureRoom = questAdventureRoom with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
				{
					Records = array2
				}, questAdventureRoom.Compressed)),
				NonBlockingEntities = questAdventureRoom.NonBlockingEntities.Where(hashSet.Contains).ToArray(),
				ClearSignalEntities = questAdventureRoom.ClearSignalEntities.Where(hashSet.Contains).ToArray()
			};
			int[] array3 = field.Actors(new PvfTotalWarCatalog.Cell(item.X, item.Y));
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				int expected = array3[num2];
				if (!array2.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == expected))
				{
					throw Bad("Total War scene lost a frozen actor: " + expected);
				}
			}
			list.Add(questAdventureRoom);
		}
		return Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, list.ToArray(), envelope)with
		{
			NoClearGold = true,
			DisableDrop = rules.DisableDrop,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true
		};
	}

	internal QuestAdventureProfile WisdomScene(PvfWisdomCatalog rules, int map)
	{
		if (!rules.Maps.Contains(map))
		{
			throw Bad("Unregistered Wisdom map");
		}
		PvfToken[] array = Read("dungeon/kcontents3/hell/hell.dgn");
		PvfToken[] item = LegacyBlock(array, 0).Block;
		Maze maze = MazeOf(item, quest: false, null, null, ordinaryCompatibility: true);
		int sequence = 1;
		Cell[] array2 = maze.Cells.Select(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss2 = maze.Boss;
			return (key.Item1 != boss2.Item1 || key.Item2 != boss2.Item2) ? c : c with
			{
				Map = map,
				Alternatives = Array.Empty<int>()
			};
		}).ToArray();
		maze = maze with
		{
			Cells = array2
		};
		(int, int) boss = maze.Boss;
		byte x = rules.X;
		byte y = rules.Y;
		if (boss.Item1 != x || boss.Item2 != y)
		{
			throw Bad("Missing Wisdom seal cell");
		}
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item2 in array2.OrderBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy(delegate(Cell c)
		{
			(int, int) key = c.Key;
			(int, int) boss2 = maze.Boss;
			return key.Item1 == boss2.Item1 && key.Item2 == boss2.Item2;
		}))
		{
			list.Add(Room(item2, item2.Map, rules.BasisLevel, ref sequence, story: true, templates.Ordinary));
		}
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(array, "experience increasing point");
		QuestAdventureProfile questAdventureProfile = Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), templates.Ordinary);
		QuestAdventureProfile obj = questAdventureProfile with
		{
			Graph = true,
			ClearMap = (uint)map,
			HuntMonster = (uint)rules.ClearActor
		};
		if (readOnlyList.Count != 1)
		{
			throw Bad("Wisdom experience weight");
		}
		obj = obj with { ExperienceWeight = PvfDungeonExperience.Number(readOnlyList[0]) };
		obj = obj with { EntryDifficulties = rules.Difficulties };
		obj = obj with { NoFatigue = true };
		obj = obj with { NoClearGold = true };
		obj = obj with { DisableCardReward = true };
		obj = obj with { InfoHex = Convert.ToHexString(ArbitratorCn115.EntryInfo(Convert.FromHexString(questAdventureProfile.InfoHex), rules.X, rules.Y)) };
		return obj;
	}
}

