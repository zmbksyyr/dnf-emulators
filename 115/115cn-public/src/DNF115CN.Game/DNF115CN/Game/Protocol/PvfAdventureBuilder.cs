using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal sealed partial class PvfAdventureBuilder(PvfGameContent content, PvfAdventureTemplates templates)
{

	private sealed record QuestRule(int Dungeon, int Target, int Minimum, int Cinematic, int Difficulty, int HuntMonster = 0, bool AuthoredBoss = false, bool AutoExitCinematic = true, bool NpcScenario = false, PvfQuestObjectives.CheckpointTarget[]? Checkpoints = null, bool ClearCondition = false);

	internal sealed record Cell(int X, int Y, int Map, int Doors)
	{
		public (int, int) Key => (X, Y);

		public int[] Alternatives { get; set; } = Array.Empty<int>();

		public bool BossTemplate { get; set; }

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

	private static readonly System.Collections.Concurrent.ConcurrentDictionary<(uint Dungeon, uint Boss), (ushort HpPerMille, ushort MpPerMille)[]> AllowedLegionPhaseRecoveryRates = new();

	internal static bool TryGetAllowedLegionPhaseRecoveryRates(uint dungeon, uint boss, out (ushort HpPerMille, ushort MpPerMille)[] rates)
		=> AllowedLegionPhaseRecoveryRates.TryGetValue((dungeon, boss), out rates!);

	private void RegisterLegionPhaseRecoveryRates(uint dungeon, int boss, PvfLegionStageProfile.PhaseRecoveryRule primary)
	{
		HashSet<(ushort HpPerMille, ushort MpPerMille)> rates = new HashSet<(ushort HpPerMille, ushort MpPerMille)>
		{
			(primary.HpPerMille, primary.MpPerMille)
		};
		if (boss > 0 && content.Documents.Index("monster").ContainsKey(boss))
		{
			string mobPath = PathFor("monster", boss);
			PvfToken[] mobTokens = Read(mobPath);
			Uri baseUri = new Uri("https://pvf.invalid/" + mobPath);
			HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
			foreach (PvfToken token in mobTokens)
			{
				if (token.Text is not { Length: > 4 } text || !text.EndsWith(".act", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (!Uri.TryCreate(baseUri, text.Replace('\\', '/'), out Uri? resolved))
				{
					continue;
				}
				string actPath = resolved.AbsolutePath.TrimStart('/').ToLowerInvariant();
				if (!visited.Add(actPath) || !content.Source.Contains(actPath))
				{
					continue;
				}
				PvfToken[] actTokens;
				try
				{
					actTokens = Read(actPath);
				}
				catch (FileNotFoundException)
				{
					continue;
				}
				for (int i = 0; i + 2 < actTokens.Length; i++)
				{
					if (actTokens[i].Kind == 3 && actTokens[i].Text == "[PLAYER REVIVE WHEN PHASE CHANGE]" &&
						TryReadPhaseRecoveryRate(actTokens[i + 1], out ushort hp) &&
						TryReadPhaseRecoveryRate(actTokens[i + 2], out ushort mp))
					{
						rates.Add((hp, mp));
					}
				}
			}
		}
		AllowedLegionPhaseRecoveryRates[(dungeon, checked((uint)boss))] = rates.ToArray();
	}

	private static bool TryReadPhaseRecoveryRate(PvfToken token, out ushort rate)
	{
		double value = (token.Kind == 2) ? token.Single : (token.IsInteger ? (double)token.Bits : double.NaN);
		if (!double.IsFinite(value) || value < 0.0 || value > 100.0 || Math.Abs(value * 10.0 - Math.Round(value * 10.0)) > 1E-05)
		{
			rate = 0;
			return false;
		}
		rate = checked((ushort)Math.Round(value * 10.0));
		return true;
	}

	private static readonly ConditionalWeakTable<PvfGameContent, Lazy<(Dictionary<int, List<(int Id, PvfToken[] Tokens)>> Map, string[] Missing)>> SharedCinematics = new ConditionalWeakTable<PvfGameContent, Lazy<(Dictionary<int, List<(int, PvfToken[])>>, string[])>>();

	private Dictionary<int, List<(int Id, PvfToken[] Tokens)>> Cinematics
	{
		get
		{
			if (cinematics != null)
			{
				return cinematics;
			}
			var (dictionary, array) = SharedCinematics.GetValue(content, (PvfGameContent live) => new Lazy<(Dictionary<int, List<(int, PvfToken[])>>, string[])>(() =>
			{
				Dictionary<int, List<(int, PvfToken[])>> dictionary2 = new Dictionary<int, List<(int, PvfToken[])>>();
				List<string> list = new List<string>();
				foreach (var (item, text2) in live.Documents.Index("cinematic"))
				{
					PvfToken[] array2;
					try
					{
						array2 = live.Source.Read(live.Documents.Resolve("cinematic", text2)).ToArray();
					}
					catch (FileNotFoundException)
					{
						list.Add(text2);
						continue;
					}
					if (Value(array2, "[MAP]") is int key)
					{
						if (!dictionary2.TryGetValue(key, out var value))
						{
							List<(int, PvfToken[])> list2 = (dictionary2[key] = new List<(int, PvfToken[])>());
							value = list2;
						}
						value.Add((item, array2));
					}
				}
				return ((Dictionary<int, List<(int Id, PvfToken[] Tokens)>>, string[]))(dictionary2, list.ToArray());
			})).Value;
			if (array.Length != 0)
			{
				missingStoryScripts.AddRange(array);
			}
			return cinematics = dictionary;
		}
	}

	private QuestAdventureRoom BindCheckpointSignals(QuestAdventureRoom room, PvfQuestObjectives.CheckpointTarget[] targets)
	{
		StartMapCn115.Body map = room.Map;
		ushort[] second = (from r in map.Records
			where (uint)(r[13] - 5) > 4u && targets.Any((PvfQuestObjectives.CheckpointTarget t) => t.Monster == BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) && (t.X == -1 || (t.X == map.Prefix[0] && t.Y == map.Prefix[1]))) && CheckpointDummy(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)))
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
		return checkpointDummies[code] = TimedActor(code) && Nested(tokens2, "[BEHAVIOR]").Any((PvfToken[] b) =>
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
			return starts.Select((int start, int index) => Sections(tokens[start..((index + 1 < starts.Length) ? starts[index + 1] : tokens.Length)])).All((Dictionary<string, List<object[]>> fields) => fields.TryGetValue("[quest connection]", out List<object[]> value) && value.Count > 0 && value.All((object[] row) => row.Length >= 2 && row[1] is int num && num > 0 && num <= 65535));
		}
		return false;
	}

	private Dictionary<int, QuestRule> QuestRules()
	{
		Dictionary<int, QuestRule> dictionary = new Dictionary<int, QuestRule>();
		foreach (int key in content.Documents.Index("quest").Keys)
		{
			Dictionary<string, List<object[]>> fields = Sections(Read(PathFor("quest", key)));
			if (!Exactly("[grade]", new object[1] { "[epic]" }) && PvfQuestChain.VisibilityReason(JsonSerializer.SerializeToElement(fields)) != null)
			{
				continue;
			}
			object[] array;
			if (fields.TryGetValue("[type]", out List<object[]> value) && value.Count == 2 && value[0].SequenceEqual(new object[1] { "[look cinematic]" }, null) && value[1].SequenceEqual(new object[1] { "arrive in town" }, null))
			{
				if (!Exactly("[move to dungeon]", Array.Empty<object>()) || fields.ContainsKey("[dungeon info]"))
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
						dictionary[key] = new QuestRule(dungeon, num2, minimum, num, 0);
					}
				}
				continue;
			}
			PvfQuestObjectives.Objective rule = PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule;
			bool flag = (object)rule != null;
			if (flag)
			{
				bool flag2 = ((rule is PvfQuestObjectives.NpcRange || rule is PvfQuestObjectives.TownRange) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				PvfQuestObjectives.DungeonEntrance dungeonEntrance = PvfQuestObjectives.Arrival(rule);
				if ((object)dungeonEntrance != null)
				{
					array = One(fields, "[level]");
					if (array != null && array.Length == 2 && array[0] is int minimum2)
					{
						dictionary[key] = new QuestRule(dungeonEntrance.Dungeon, 0, minimum2, 0, 0, 0, AuthoredBoss: false, AutoExitCinematic: true, NpcScenario: true);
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
			if (TryQuestClearRule(fields, out QuestRule rule2))
			{
				dictionary[key] = rule2;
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
				PvfQuestObjectives.Objective rule3 = PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule;
				if ((object)rule3 != null && (rule3 is PvfQuestObjectives.ClearRooms || (rule3 is PvfQuestObjectives.Collect { Dungeon: > 0 } && (rule3 is PvfQuestObjectives.Collect { Npc: not null } || PvfQuestMaterialDrops.Read(JsonSerializer.SerializeToElement(fields)).Length != 0))))
				{
					(int, int) tuple;
					if (!(rule3 is PvfQuestObjectives.ClearRooms clearRooms))
					{
						if (!(rule3 is PvfQuestObjectives.Collect { Dungeon: var dungeon4 } collect3))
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
			if (array != null && array.Length == 2 && array[0] is int minimum6 && PvfQuestObjectives.Read(JsonSerializer.SerializeToElement(fields)).Rule is PvfQuestObjectives.Checkpoints checkpoints && (Cn115CheckpointQuests.Verified(checked((ushort)key), checkpoints) || templates.ExperimentalCheckpointQuests))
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
					goto IL_0902;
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
			goto IL_0902;
			IL_0902:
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
		return dictionary;
	}

	internal static Dictionary<int, List<(int Difficulty, QuestSpecialPassiveDropEntry[] Entries)>> SpecialPassiveObjectItemTable(PvfToken[] tokens)
	{
		Dictionary<int, List<(int, QuestSpecialPassiveDropEntry[])>> dictionary = new Dictionary<int, List<(int, QuestSpecialPassiveDropEntry[])>>();
		if (!Sections(tokens).TryGetValue("[special passive object item]", out List<object[]> value))
		{
			return dictionary;
		}
		foreach (object[] item2 in value)
		{
			int num = 0;
			while (num + 2 < item2.Length && item2[num] is int key && item2[num + 1] is int item && item2[num + 2] is int num2)
			{
				num += 3;
				if (num2 < 0 || num + num2 * 2 > item2.Length)
				{
					break;
				}
				List<QuestSpecialPassiveDropEntry> list = new List<QuestSpecialPassiveDropEntry>(num2);
				bool flag = true;
				for (int i = 0; i < num2; i++)
				{
					if (item2[num] is int num3 && item2[num + 1] is int num4)
					{
						if (num3 > 0 && num4 > 0)
						{
							list.Add(new QuestSpecialPassiveDropEntry((uint)num3, num4));
						}
						num += 2;
						continue;
					}
					flag = false;
					break;
				}
				if (!flag)
				{
					break;
				}
				if (list.Count > 0)
				{
					if (!dictionary.TryGetValue(key, out var value2))
					{
						List<(int, QuestSpecialPassiveDropEntry[])> list2 = (dictionary[key] = new List<(int, QuestSpecialPassiveDropEntry[])>());
						value2 = list2;
					}
					value2.Add((item, list.ToArray()));
				}
			}
		}
		return dictionary;
	}

	internal static QuestSpecialPassiveDrop[] SpecialPassiveDropsOf(PvfToken[] mapTokens, IReadOnlyDictionary<int, List<(int Difficulty, QuestSpecialPassiveDropEntry[] Entries)>>? dungeonTable)
	{
		if (dungeonTable == null || dungeonTable.Count == 0 || !Sections(mapTokens).TryGetValue("[special passive object]", out List<object[]> value))
		{
			return Array.Empty<QuestSpecialPassiveDrop>();
		}
		List<QuestSpecialPassiveDrop> list = new List<QuestSpecialPassiveDrop>();
		int num = 0;
		foreach (object[] item2 in value)
		{
			int i = 0;
			while (i + 4 < item2.Length && item2[i] is int && item2[i + 1] is int && item2[i + 2] is int && item2[i + 3] is int && item2[i + 4] is int num2)
			{
				i += 5;
				if (num2 < 0)
				{
					break;
				}
				bool flag = false;
				bool flag2 = true;
				List<(int, int)> list2 = null;
				for (int j = 0; j < num2; i += 5, j++)
				{
					if (i >= item2.Length || !(item2[i] is string text))
					{
						flag2 = false;
						break;
					}
					i++;
					switch (text)
					{
					case "[monster]":
					case "[apc]":
					case "[item]":
					case "[buff]":
						if (i + 5 > item2.Length || !(item2[i] is int item) || !(item2[i + 1] is int num3) || !(item2[i + 2] is int) || !(item2[i + 3] is int) || !(item2[i + 4] is int))
						{
							flag2 = false;
							break;
						}
						if (text == "[item]")
						{
							flag = true;
							if (num3 > 0)
							{
								(list2 ?? (list2 = new List<(int, int)>())).Add((item, num3));
							}
						}
						continue;
					default:
						flag2 = false;
						break;
					}
					break;
				}
				if (flag)
				{
					if (num <= 255 && list2 != null)
					{
						byte scriptLineNum = (byte)num;
						foreach (var (key, count) in list2)
						{
							if (!dungeonTable.TryGetValue(key, out List<(int, QuestSpecialPassiveDropEntry[])> value2))
							{
								continue;
							}
							foreach (var (difficulty, entries) in value2)
							{
								list.Add(new QuestSpecialPassiveDrop(scriptLineNum, difficulty, count, entries));
							}
						}
					}
					num++;
				}
				if (!flag2)
				{
					break;
				}
			}
		}
		return list.ToArray();
	}

	private QuestAdventureRoom Room(Cell cell, int map, int basis, ref int sequence, bool story, PvfAdventureEnvelope envelope, int cinematic = 0, bool odyssey = false, IReadOnlyDictionary<int, List<(int Difficulty, QuestSpecialPassiveDropEntry[] Entries)>>? specialPassiveItems = null)
	{
		PvfToken[] array = Read(PathFor("map", map));
		QuestElevator questElevator = ElevatorOf(array);
		Actors actors = ActorsOf(array, basis, sequence, story, odyssey, map == 100017336);
		if ((object)questElevator != null)
		{
			actors = AddElevatorActors(actors, questElevator, sequence);
		}
		sequence += actors.Records.Length;
		if (cinematic != 0)
		{
			((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) tuple = Story(map);
			(int, PvfToken[])[] item = tuple.Candidates;
			PvfToken[] item2 = tuple.Action;
			List<(int, PvfToken[])> valueOrDefault = Cinematics.GetValueOrDefault(map);
			bool flag = valueOrDefault != null && valueOrDefault.Any(((int Id, PvfToken[] Tokens) c) => c.Id == cinematic) && Nested(item2, "[TRIGGER]").Any((PvfToken[] t) => Value(t, "[ON END CINEMATIC]") is int num && num == cinematic);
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
		byte[] array2 = Convert.FromHexString(envelope.RoomPrefixHex);
		byte[] array3 = Convert.FromHexString(envelope.RoomTailHex);
		if (array2.Length != 32 || array3.Length != 9 || array3.Take(3).Any((byte b) => b != 0))
		{
			throw Bad("Invalid CN115 adventure envelope");
		}
		checked
		{
			array2[0] = (byte)cell.X;
			array2[1] = (byte)cell.Y;
			return new QuestAdventureRoom(Convert.ToHexString(StartMapCn115.Build(new StartMapCn115.Body(array2, (uint)map, actors.Records, array3[3], array3[4..]), compressed: true)), Compressed: true, actors.NonBlocking, envelope.RoomStatusHex)
			{
				Doors = cell.Doors,
				WarpTargets = cell.Warps,
				ClearSignalEntities = actors.Signals,
				Elevator = questElevator,
				AutoMove = (AutoMoveOf(array) ?? (story ? ScriptedMove(cell, actors) : null)),
				CanRebirth = !Has(array, "[disable rebirth]"),
				SpecialPassiveDrops = SpecialPassiveDropsOf(array, specialPassiveItems)
			};
		}
	}

	private static QuestAdventureProfile Profile(int dungeon, int index, Maze maze, int basis, int minimum, ushort quest, QuestAdventureRoom[] rooms, PvfAdventureEnvelope envelope)
	{
		bool flag = index > 255;
		if (!flag)
		{
			flag = ((basis < 1 || basis > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((minimum < 1 || minimum > 255) ? true : false);
		}
		if (flag2)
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
			Graph = (quest != 0)
		};
	}

	public PvfAdventureCatalog Build()
	{
		Dictionary<int, QuestRule> dictionary = QuestRules();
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
		foreach (KeyValuePair<int, string> item7 in content.Documents.Index("dungeon"))
		{
			item7.Deconstruct(out key, out var value);
			int num = key;
			string text = value;
			string text2 = content.Documents.Resolve("dungeon", text);
			bool flag = PvfTrainingRoom.Matches(num, text2);
			PvfToken[] tokens = Read(text2);
			int[] array = (from p in tokens.Select((PvfToken t, int i) => (t: t, i: i))
				where p.t.Kind == 3 && p.t.Text == "[maze info]"
				select p.i).ToArray();
			bool flag2 = hashSet2.Contains(num) || text2.StartsWith("dungeon/beast_metrocenter/", StringComparison.Ordinal) || tokens.Select((PvfToken t, int i) => (t: t, i: i)).Any(((PvfToken t, int i) p) =>
			{
				bool flag15 = p.t.Kind == 3 && p.t.Text == "[dungeon type]" && p.i + 1 < tokens.Length;
				if (flag15)
				{
					bool flag16;
					switch (tokens[p.i + 1].Text)
					{
					case "noblesse code":
					case "noblesse code boss":
					case "code name gaebolg":
						flag16 = true;
						break;
					default:
						flag16 = false;
						break;
					}
					flag15 = flag16;
				}
				return flag15;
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
			bool weddingCoupleDungeon = num == 3541;
			Dictionary<int, List<(int, QuestSpecialPassiveDropEntry[])>> specialPassiveItems = SpecialPassiveObjectItemTable(tokens);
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
			decimal num6;
			if (array4.Length != 0)
			{
				if (array4.Length != 1)
				{
					throw Bad("Invalid dungeon experience weight");
				}
				num6 = PvfDungeonExperience.Number(array4[0]);
			}
			else
			{
				num6 = 1m;
			}
			decimal experienceWeight = num6;
			List<(int, Maze)> list3 = new List<(int, Maze)>();
			Dictionary<int, uint?> dictionary4 = new Dictionary<int, uint?>();
			HashSet<int> hashSet3 = new HashSet<int>();
			bool allowAuxiliaryRoom;
			for (int num7 = 0; num7 < array.Length; num7++)
			{
				PvfToken[] subArray = tokens[array[num7]..((num7 + 1 < array.Length) ? array[num7 + 1] : tokens.Length)];
				Dictionary<string, List<object[]>> dictionary5 = Sections(subArray);
				if (!dictionary5.ContainsKey("[quest connection]"))
				{
					if (weddingCoupleDungeon)
					{
						// 夫妻副本 3541：单房 BB 地图没有 [map specification]，按资源唯一地图建立零出口单房迷宫。
						if (num == 3541 && num7 == 0 && content.Documents.Index("map").FirstOrDefault(map => string.Equals(map.Value, "map/chn_wedding_couple_dungeon/chn_wedding_couple_01.map", StringComparison.OrdinalIgnoreCase)).Key is int weddingMap && weddingMap > 0)
							list3.Add((num7, new Maze((0, 0), (0, 0), new Cell[] { new Cell(0, 0, weddingMap, 0) })));
						else
							list2.Add(new PvfAdventureExclusion(num, num7, 0, "Wedding couple dungeon requires its dedicated single-room map"));
						continue;
					}
					if (flag2)
					{
						list2.Add(new PvfAdventureExclusion(num, num7, 0, "当前版本未开放：遗留专属玩法不能通过普通入口进入"));
						continue;
					}
					if (flag3)
					{
						list2.Add(new PvfAdventureExclusion(num, num7, 0, "Scriptorium requires COS waves, paid solo admission and cumulative rewards"));
						continue;
					}
					object[] array5 = One(dictionary5, "[maze chance rate]");
					dictionary4[num7] = ((array5 != null && array5.Length == 1 && array5[0] is int num8 && num8 >= 0) ? new uint?((uint)num8) : ((uint?)null));
					try
					{
						if (Has(subArray, "[tournament dungeon]"))
						{
							list.Add(OrdinaryTournament(num, num7, num4, num2, tokens));
							continue;
						}
						bool flag5 = false;
						try
						{
							flag5 = (object)pvfLegacyHellCatalog?.FindRoute(num, num7) != null;
						}
						catch (Exception ex) when (((ex is InvalidDataException || ex is FileNotFoundException) ? 1 : 0) != 0)
						{
						}
						if (flag5)
						{
							hashSet3.Add(num7);
						}
						bool flag7;
						bool flag6 = (flag7 = text.Contains("aradodyssey/", StringComparison.OrdinalIgnoreCase));
						(int, int, int, int)[] warps = (flag6 ? Warps(tokens) : null);
						bool flag8 = Cn110NormalDungeonCatalog.IsModernOrdinary(text2);
						bool flag9 = flag5 | flag8;
						bool quest = flag7;
						bool ordinaryCompatibility = flag9;
						allowAuxiliaryRoom = Cn110NormalDungeonCatalog.IsLevel110(text2);
						Maze maze = MazeOf(subArray, quest, warps, null, ordinaryCompatibility, null, allowAuxiliaryRoom);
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
						list3.Add((num7, maze));
					}
					catch (Exception ex2) when (((ex2 is InvalidDataException || ex2 is FileNotFoundException || ex2 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num7, 0, ex2.Message));
					}
					continue;
				}
				foreach (object[] item8 in dictionary5["[quest connection]"])
				{
					if (item8.Length < 2 || !(item8[1] is int num9) || !dictionary.TryGetValue(num9, out var rule) || rule.Dungeon != num)
					{
						continue;
					}
					try
					{
						if (Has(subArray, "[tournament dungeon]"))
						{
							QuestAdventureProfile item = Tournament(num, num7, rule, checked((ushort)num9), num2, tokens);
							if (!dictionary2.TryGetValue(num9, out var value2))
							{
								List<QuestAdventureProfile> list4 = (dictionary2[num9] = new List<QuestAdventureProfile>());
								value2 = list4;
							}
							value2.Add(item);
							continue;
						}
						QuestClearCondition questClearCondition = (rule.ClearCondition ? ReadQuestClearCondition(subArray) : null);
						(int, int, int, int)[] warps2 = ((questClearCondition == null) ? Warps(tokens) : Warps(tokens).Concat(questClearCondition.Warps).ToArray());
						(int, int)? bossOverride = questClearCondition?.Boss;
						Maze maze2 = MazeOf(subArray, quest: true, warps2, null, ordinaryCompatibility: false, bossOverride);
						if (rule.NpcScenario)
						{
							rule = NpcScenarioRule(rule, maze2);
						}
						if (rule.Cinematic != 0 && rule.AutoExitCinematic && new string[3] { "[disable exp]", "[disable drop item]", "[disable clear reward]" }.Any((string t) => !Has(tokens, t)))
						{
							throw Bad("Cinematic lacks PVF no-reward policy");
						}
						int targetMap;
						if (questClearCondition != null)
						{
							targetMap = questClearCondition.Map;
						}
						else if (rule.HuntMonster > 0)
						{
							targetMap = HuntMap(maze2, rule.HuntMonster, num2);
						}
						else
						{
							targetMap = (rule.AuthoredBoss ? maze2.Cells.Single((Cell c) =>
							{
								(int, int) key3 = c.Key;
								(int, int) boss2 = maze2.Boss;
								return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
							}).Map : rule.Target);
						}
						Cell cell2 = maze2.Cells.SingleOrDefault((Cell c) => c.Map == targetMap || c.Layers.Contains(targetMap)) ?? throw Bad("Quest target is absent from maze");
						maze2 = maze2 with
						{
							Boss = cell2.Key
						};
						int sequence = 1;
						List<QuestAdventureRoom> list6 = new List<QuestAdventureRoom>();
						foreach (Cell item9 in maze2.Cells.OrderBy((Cell c) =>
						{
							(int, int) key3 = c.Key;
							(int, int) start = maze2.Start;
							return key3.Item1 != start.Item1 || key3.Item2 != start.Item2;
						}).ThenBy((Cell c) =>
						{
							(int, int) key3 = c.Key;
							(int, int) boss2 = maze2.Boss;
							return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
						}))
						{
							Cell item5 = item9;
							QuestAdventureRoom questAdventureRoom = Room(item5, item5.Map, num2, ref sequence, story: true, templates.Quest, rule.AutoExitCinematic ? rule.Cinematic : 0, odyssey: false, specialPassiveItems);
							List<QuestAdventureRoom> list7 = new List<QuestAdventureRoom>();
							int[] layers = item5.Layers;
							for (key = 0; key < layers.Length; key++)
							{
								int map = layers[key];
								list7.Add(Room(item5, map, num2, ref sequence, story: true, templates.Quest, rule.AutoExitCinematic ? rule.Cinematic : 0, odyssey: false, specialPassiveItems));
							}
							if (list7.Count > 0)
							{
								Edge edge = StoryEdge(item5.Layers[^1], item5.Map);
								Edge edge2 = StoryEdge(item5.Map, item5.Layers[0], visiting: true);
								bool exists = edge.Exists && !edge.Conditional && (edge2.Exists || edge2.Live);
								questAdventureRoom = questAdventureRoom with
								{
									ReturnToBase = exists
								};
								int[] array6 = new int[1] { item5.Map }.Concat(item5.Layers).ToArray();
								int[] array7 = item5.Layers.Append(item5.Map).ToArray();
								int num10;
								for (num10 = 0; num10 < array6.Length && ((num10 != list7.Count) | exists); num10++)
								{
									Edge edge3 = StoryEdge(array6[num10], array7[num10], exists && num10 == 0);
									if (num10 == 0)
									{
										questAdventureRoom = Apply(questAdventureRoom);
									}
									else
									{
										list7[num10 - 1] = Apply(list7[num10 - 1]);
									}
									QuestAdventureRoom Apply(QuestAdventureRoom scene)
									{
										bool flag15 = num10 == 0 && !exists && !edge3.Exists && !edge3.Live && !Combat(scene) && scene.ClearSignalEntities.Length == 0 && !item5.Layers.Contains(targetMap);
										return scene with
										{
											NextPosition = edge3.Position,
											TransitionDeaths = edge3.Deaths,
											AllowsLiveTransition = edge3.Live,
											ConditionalLayerEntry = (num10 == 0 && (edge3.Conditional | flag15))
										};
									}
								}
								questAdventureRoom = questAdventureRoom with
								{
									Layers = list7.ToArray()
								};
							}
							checked
							{
								if (rule.HuntMonster > 0)
								{
									(int, int) key2 = item5.Key;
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
										ExternalSceneExit = ExternalSceneExit(item5.Map, questAdventureRoom)
									};
								}
								list6.Add(questAdventureRoom);
							}
						}
						if (rule.HuntMonster > 0 && !list6[list6.Count - 1].Scenes.Any((QuestAdventureRoom r) => r.Map.Records.Any((byte[] a) =>
						{
							bool flag15 = BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == rule.HuntMonster;
							if (flag15)
							{
								flag15 = (uint)(a[13] - 5) > 4u;
							}
							return flag15 && (!r.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))) || r.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))));
						})))
						{
							throw Bad("Hunt target has no verified actor lifecycle in its terminal quest room");
						}
						PvfQuestObjectives.CheckpointTarget[] checkpoints2 = rule.Checkpoints;
						if (checkpoints2 != null)
						{
							ValidateCheckpointBindings(list6.ToArray(), checkpoints2);
						}
						for (int num11 = 0; num11 < list6.Count; num11++)
						{
							list6[num11] = list6[num11] with
							{
								SceneVisit = SceneVisit(list6[num11], list6)
							};
						}
						if (questClearCondition != null)
						{
							ushort stageQuest = checked((ushort)num9);
							for (int num12 = 0; num12 < list6.Count; num12++)
							{
								QuestAdventureRoom questAdventureRoom2 = BindStageSignals(stageQuest, list6[num12]);
								list6[num12] = questAdventureRoom2 with
								{
									Layers = questAdventureRoom2.Layers.Select((QuestAdventureRoom r) => BindStageSignals(stageQuest, r)).ToArray()
								};
							}
						}
						bool allowAutoMovieEnd = questClearCondition != null;
						for (int num13 = 0; num13 < list6.Count; num13++)
						{
							QuestAdventureRoom questAdventureRoom3 = BindMovieWarps(list6[num13], list6, allowAutoMovieEnd);
							list6[num13] = questAdventureRoom3 with
							{
								Layers = questAdventureRoom3.Layers.Select((QuestAdventureRoom r) => BindMovieWarps(r, list6, allowAutoMovieEnd)).ToArray()
							};
						}
						QuestAdventureRoom questAdventureRoom4 = list6[list6.Count - 1];
						int clear = targetMap;
						if (questAdventureRoom4.ReturnToBase)
						{
							if (targetMap != cell2.Map)
							{
								throw Bad("Returning objective is not the base map");
							}
						}
						else if (targetMap != cell2.Map && !Combat(questAdventureRoom4))
						{
							clear = cell2.Layers[^1];
						}
						QuestAdventureRoom questAdventureRoom5 = questAdventureRoom4.Scenes.Single((QuestAdventureRoom s) => s.Map.MapId == clear);
						QuestTerminalScene questTerminalScene = null;
						if (!Combat(questAdventureRoom5) && questAdventureRoom4.Layers.Length != 0 && !questAdventureRoom4.ReturnToBase && clear != targetMap)
						{
							((int, PvfToken[])[], PvfToken[]) tuple = Story(clear);
							questTerminalScene = PvfTerminalScene.Read((uint)targetMap, (uint)clear, tuple.Item2, tuple.Item1);
						}
						if (rule.Cinematic == 0 && !Combat(questAdventureRoom5) && questAdventureRoom5.ClearSignalEntities.Length == 0 && (object)questTerminalScene == null)
						{
							throw Bad("No proven final scene completion signal");
						}
						ValidateQuestAlternativeClearMaps(list6, questClearCondition);
						byte[] array8 = ((rule.Cinematic != 0 && rule.AutoExitCinematic) ? new byte[1] : Cn115DungeonDifficulty.StorySlots(PvfDocuments.Sections(content.Documents.Tokens(content.Documents.Resolve("dungeon", text))), rule.Difficulty));
						if (array8.Length == 0)
						{
							throw Bad("Quest difficulty is absent from current dungeon story slots");
						}
						Dictionary<string, List<object[]>> dictionary6 = ((rule.Checkpoints == null) ? dictionary3 : Sections(tokens));
						QuestAdventureProfile questAdventureProfile = Profile(num, num7, maze2, num2, rule.Minimum, checked((ushort)num9), list6.ToArray(), templates.Quest) with
						{
							QuestOnlyEntry = (flag4 && rule.Cinematic == 0),
							TerminalScene = questTerminalScene,
							ObjectiveMap = (uint)targetMap,
							ClearMap = (uint)clear,
							AlternativeClearMaps = (questClearCondition?.Alternatives.Select((int m) => checked((uint)m)).ToArray() ?? Array.Empty<uint>()),
							HuntMonster = (uint)rule.HuntMonster,
							CheckpointTargets = (rule.Checkpoints ?? Array.Empty<PvfQuestObjectives.CheckpointTarget>()),
							CinematicScene = rule.Cinematic,
							CinematicAutoExit = rule.AutoExitCinematic,
							EntryDifficulties = array8,
							NoFatigue = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[no fatigue]"),
							AutoRevivalDungeon = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[auto revival dungeon]"),
							ExperienceWeight = experienceWeight,
							DisableDrop = dictionary6.ContainsKey("[disable drop item]"),
							DisableExperience = dictionary6.ContainsKey("[disable exp]"),
							ExcludeGoldDrop = dictionary6.ContainsKey("[exclude gold drop]"),
							FreeSkillMaterials = (rule.Checkpoints != null && Value(tokens, "[free skill consume item]") is int num14 && num14 == 1),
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
						questAdventureProfile = questAdventureProfile.SelectDifficulty(array8[0]);
						if (!dictionary2.TryGetValue(num9, out var value3))
						{
							List<QuestAdventureProfile> list4 = (dictionary2[num9] = new List<QuestAdventureProfile>());
							value3 = list4;
						}
						value3.Add(questAdventureProfile);
					}
					catch (Exception ex3) when (((ex3 is InvalidDataException || ex3 is FileNotFoundException || ex3 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num7, num9, ex3.Message));
					}
				}
			}
			bool flag10 = list3.Count > 1 && list3.Count == dictionary4.Count && dictionary4.Values.All((uint? w) => w.HasValue) && dictionary4.Values.Sum((uint? w) => w.Value) > 0;
			if (dictionary4.Count > 1 && dictionary4.Values.Any((uint? w) => w.HasValue) && !flag10)
			{
				list3.Clear();
				list2.Add(new PvfAdventureExclusion(num, -1, 0, "Weighted maze set incomplete or empty; local fallback cannot change source probabilities"));
			}
			allowAuxiliaryRoom = ((num == 100005062 || num == 100005064) ? true : false);
			bool flag11 = allowAuxiliaryRoom && array.Length == 12 && list3.Count == array.Length && dictionary4.Values.All((uint? weight) => !weight.HasValue) && !templates.OrdinaryVariants.ContainsKey(num.ToString()) && text2.StartsWith("contents/2026/normaldungeon/dungeon/", StringComparison.OrdinalIgnoreCase);
			int count = list.Count;
			foreach (var item10 in list3)
			{
				var (num15, maze3) = item10;
				if (hashSet.Contains(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Legion requires dedicated admission and settlement"));
					continue;
				}
				if (content.Source.Contains("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc") && ((object)content.GetRubyCurse().FindFloor(num) != null || content.GetRubyCurse().HiddenDungeons.ContainsKey(num)))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Ruby requires account progress, frozen routes and dedicated chest settlement"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value4) && value4.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "tower of dazzlement"))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Dazzlement requires its weekly stash and dedicated result flow"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value5) && value5.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "pre asrahan"))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Asrahan Pre requires its original roster, vote, weekly admission and frozen rewards"));
					continue;
				}
				if (dictionary3.TryGetValue("[dungeon type]", out var value6) && value6.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text3 && text3 == "tower of grave"))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Grave requires timed repeating rooms and weekly account rewards"));
					continue;
				}
				if (dictionary3.ContainsKey("[tower of grief]"))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Grief requires saved floor progress and dedicated APC settlement"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/bossrushdungeoninfo.etc") && content.GetSpiritHeaven().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Spirit Heaven requires timed dynamic rooms and dedicated score rewards"));
					continue;
				}
				if (content.Source.Contains("contents/2024/asrahanlibrary/etc/asrahanlibrary.cos") && content.GetAsrahanLibrary().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Library requires prepared per-owner drops, progress reservation and ordered spawn groups"));
					continue;
				}
				if (content.Source.Contains("contents/2023/arbitrator/etc/arbitrator.cos") && content.GetArbitrator().Dungeon == num)
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Arbitrator requires prepared drops, progress reservation and authored hell waves"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/outrageofstormdungeoninfo.cos") && content.GetStorm().Variants.ContainsKey(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Storm requires weekly roster/first fatigue or hell-channel stones and dedicated rewards"));
					continue;
				}
				if (content.Source.Contains("contents/2021/thewatcherofcrack/etc/thewatcherofcrack.etc") && content.GetWatcher().Variants.ContainsKey(num))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Watcher requires gauge, ticket/fatigue admission and dedicated intruder/clear handling"));
					continue;
				}
				if (content.Source.Contains("etc/dungeonetc/assaultmodedungeoninfo.etc") && (content.GetAssault().Missions.ContainsKey(num) || content.GetAssault().DisplayRoots.Contains(num)))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Assault requires native selection, ticket/fatigue admission and daily clear credit"));
					continue;
				}
				object[] array9 = One(dictionary3, "[warriors dungeon]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "Tayberrs")
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, "Tayberrs requires shared admission and durable card claims"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "pre bakal")
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, "Total War requires dedicated admission and settlement"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "black purgatory")
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, "Black Purgatory requires shared admission, APC state and frozen rewards"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "destroyed castle of dead")
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, "Castle requires a frozen exploration board and paid party admission"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				bool flag12;
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					switch (value)
					{
					case "white cloud valley":
					case "solidaris":
					case "noblesse code semiraid":
						break;
					default:
						goto IL_221a;
					}
					flag12 = true;
					goto IL_1d7f;
				}
				goto IL_221a;
				IL_1d7f:
				if (flag12)
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Seon requires frozen progress and paid party admission"));
					continue;
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1)
				{
					value = array9[0] as string;
					if (value != null && value == "meister laboratory")
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, "Laboratory requires shared paid phases and dedicated settlement"));
						continue;
					}
				}
				array9 = One(dictionary3, "[dungeon type]");
				if (array9 != null && array9.Length == 1 && array9[0] is string type && PvfWeiyangCatalog.IsWeiyang(type))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Weiyang requires dedicated admission and settlement"));
					continue;
				}
				int[] array10 = templates.OrdinaryVariants.GetValueOrDefault(num.ToString()) ?? Array.Empty<int>();
				bool flag13 = num15 == 0 && array10.Length == 0 && (Cn110NormalDungeonCatalog.IsModernOrdinary(text2) || num == 100004136);
				if (list3.Count > 1 && !flag10 && !flag13 && !flag11 && !array10.Contains(num15) && (array10.Length != 0 || hashSet3.Count == 0))
				{
					list2.Add(new PvfAdventureExclusion(num, num15, 0, "Ordinary variant outside existing selection"));
				}
				else
				{
					if (!flag10 && array10.Length == 0 && hashSet3.Count > 0 && list.Count > count)
					{
						continue;
					}
					try
					{
						if (text.Contains("aradodyssey/", StringComparison.OrdinalIgnoreCase))
						{
							Dictionary<string, List<object[]>> fields = Sections(tokens);
							list.Add(OdysseyProfile(num, num15, maze3, num2, num4, fields, OdysseyDifficulty(fields)) with
							{
								MazeWeight = (flag10 ? dictionary4[num15] : ((uint?)null))
							});
							continue;
						}
						bool flag14 = PvfBoostUpTraining.IsTraining(tokens);
						int sequence2 = 1;
						List<QuestAdventureRoom> list9 = new List<QuestAdventureRoom>();
						foreach (Cell item11 in maze3.Cells.OrderBy((Cell c) =>
						{
							(int, int) key3 = c.Key;
							(int, int) start = maze3.Start;
							return key3.Item1 != start.Item1 || key3.Item2 != start.Item2;
						}).ThenBy((Cell c) =>
						{
							(int, int) key3 = c.Key;
							(int, int) boss2 = maze3.Boss;
							return key3.Item1 == boss2.Item1 && key3.Item2 == boss2.Item2;
						}))
						{
							list9.Add(Room(item11, item11.Map, num2, ref sequence2, flag14, templates.Ordinary, 0, odyssey: false, specialPassiveItems));
						}
						if (!flag && list9[list9.Count - 1].Map.Records.Length == 0)
						{
							throw Bad("Empty boss needs scripted completion");
						}
						QuestAdventureProfile profile = Profile(num, num15, maze3, num2, num4, 0, list9.ToArray(), templates.Ordinary) with
						{
							MazeWeight = (flag10 ? dictionary4[num15] : ((uint?)null)),
							AllowsPractice = (!flag && !flag14 && Cn110OrdinaryPractice.Allows(tokens)),
							NoFatigue = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[no fatigue]"),
							AutoRevivalDungeon = tokens.Any((PvfToken t) => t.Kind == 3 && t.Text == "[auto revival dungeon]"),
							ExperienceWeight = experienceWeight,
							DisableDrop = dictionary3.ContainsKey("[disable drop item]"),
							DisableExperience = dictionary3.ContainsKey("[disable exp]"),
							ExcludeGoldDrop = dictionary3.ContainsKey("[exclude gold drop]"),
							DisableCardReward = dictionary3.ContainsKey("[disable clear reward]"),
							NoClearGold = (dictionary3.ContainsKey("[disable clear gold reward]") || dictionary3.ContainsKey("[disable clear reward]"))
						};
						QuestAdventureProfile item6;
						if (flag)
						{
							item6 = PvfTrainingRoom.Apply(tokens, profile);
						}
						else
						{
							item6 = (flag14 ? PvfBoostUpTraining.Apply(tokens, profile) : Cn110NormalDungeonCatalog.ForMaze(profile, dictionary3, num15, array.Length, content.Source.Fingerprint));
							if (weddingCoupleDungeon)
							{
								// 3541 的 [designate dungeon difficulty]/[disable exp]/[disable clear reward] 写在 [maze info] 内层，ForMaze 只读顶层字典，这里显式按 95 规则覆盖。
								item6 = item6 with
								{
									AllowsPractice = false,
									NoFatigue = true,
									DisableExperience = true,
									DisableCardReward = true,
									NoClearGold = true,
									DisableDrop = false,
									EntryDifficulties = new byte[] { 2 }
								};
								// 启动校验要求请求、难度和准入列表一致；不能留下普通迷宫的默认难度。
								item6 = item6.SelectDifficulty(2);
							}
						}
						list.Add(item6);
					}
					catch (Exception ex4) when (((ex4 is InvalidDataException || ex4 is FileNotFoundException || ex4 is OverflowException) ? 1 : 0) != 0)
					{
						list2.Add(new PvfAdventureExclusion(num, num15, 0, ex4.Message));
					}
				}
				continue;
				IL_221a:
				flag12 = false;
				goto IL_1d7f;
			}
			if ((flag10 | flag11) && list.Count - count != list3.Count)
			{
				list.RemoveRange(count, list.Count - count);
				list2.Add(new PvfAdventureExclusion(num, -1, 0, "Verified maze set incomplete; partial selection would change probabilities"));
			}
		}
		foreach (KeyValuePair<int, List<QuestAdventureProfile>> item12 in dictionary2.Where((KeyValuePair<int, List<QuestAdventureProfile>> p) => p.Value.Count != 1))
		{
			item12.Deconstruct(out key, out var value7);
			int quest2 = key;
			List<QuestAdventureProfile> list10 = value7;
			list2.Add(new PvfAdventureExclusion((int)((list10[0].Id <= int.MaxValue) ? list10[0].Id : 0), -1, quest2, "Ambiguous quest maze selection"));
		}
		list2.AddRange(missingStoryScripts.Select((string path) => new PvfAdventureExclusion(0, -1, 0, "Unregistered archive script: " + path)));
		return new PvfAdventureCatalog(list.ToArray(), dictionary2.Where((KeyValuePair<int, List<QuestAdventureProfile>> p) =>
		{
			KeyValuePair<int, List<QuestAdventureProfile>> keyValuePair = p;
			return keyValuePair.Value.Count == 1;
		}).OrderBy((KeyValuePair<int, List<QuestAdventureProfile>> p) =>
		{
			KeyValuePair<int, List<QuestAdventureProfile>> keyValuePair = p;
			return keyValuePair.Key;
		}).Select((KeyValuePair<int, List<QuestAdventureProfile>> p) =>
		{
			KeyValuePair<int, List<QuestAdventureProfile>> keyValuePair = p;
			return keyValuePair.Value[0];
		})
			.ToArray(), list2.ToArray());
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
		int num = 0;
		int num2 = 0;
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
								goto IL_018b;
							}
						}
					}
				}
			}
		}
		num3 = 1;
		goto IL_018b;
		IL_018b:
		bool flag = (byte)num3 != 0;
		if (!flag)
		{
			flag = ((num2 < 1 || num2 > 255) ? true : false);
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
		Actors actors2 = actors with { };
		byte[][] records = actors.Records;
		int num = 0;
		byte[][] array3 = new byte[2 + records.Length][];
		ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(records);
		readOnlySpan.CopyTo(new Span<byte[]>(array3).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		array3[num] = array;
		num++;
		array3[num] = array2;
		Actors actors3 = actors2 with
		{
			Records = array3
		};
		ushort[] nonBlocking = actors.NonBlocking;
		num = 0;
		ushort[] array4 = new ushort[2 + nonBlocking.Length];
		ReadOnlySpan<ushort> readOnlySpan2 = new ReadOnlySpan<ushort>(nonBlocking);
		readOnlySpan2.CopyTo(new Span<ushort>(array4).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		array4[num] = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6));
		num++;
		array4[num] = BinaryPrimitives.ReadUInt16LittleEndian(array2.AsSpan(6));
		return actors3 with
		{
			NonBlocking = array4
		};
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
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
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
									goto IL_00f0;
								}
							}
						}
					}
					num5 = 0;
					goto IL_00f0;
				}
			}
		}
		int num6 = 1;
		goto IL_00f7;
		IL_00f0:
		num6 = ((num5 == 0) ? 1 : 0);
		goto IL_00f7;
		IL_00f7:
		bool flag = (byte)num6 != 0;
		if (!flag)
		{
			flag = ((num < 0 || num > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((num2 < 0 || num2 > 255) ? true : false);
		}
		bool flag3 = flag2;
		if (!flag3)
		{
			flag3 = ((num3 < 0 || num3 > 32767) ? true : false);
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			flag4 = ((num4 < 0 || num4 > 32767) ? true : false);
		}
		if (flag4)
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
		if (records.Length == 0 || records.Any((byte[] r) =>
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
		(int, PvfToken[])[] array = cinematics.Where(((int Id, PvfToken[] Tokens) c) => bound.Contains(c.Id) && Has(c.Tokens, "[CHANGE MAP]")).ToArray();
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
			return scripts[path] = content.Source.Read(path).ToArray();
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
					List<object[]> list = (result[tag] = new List<object[]>());
					value = list;
				}
				value.Add(current.ToArray());
			}
			current.Clear();
		}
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
			if (content.Documents.Index("map").TryGetValue(item, out string value))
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

	internal static Maze MazeOf(PvfToken[] tokens, bool quest = false, (int, int, int, int)[]? warps = null, int? startIndex = null, bool ordinaryCompatibility = false, (int, int)? bossOverride = null, bool allowAuxiliaryRoom = false, int? externalStartMap = null)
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
		if (bossOverride.HasValue)
		{
			(int, int) valueOrDefault = bossOverride.GetValueOrDefault();
			array5 = new object[2] { valueOrDefault.Item1, valueOrDefault.Item2 };
		}
		if (!quest & ordinaryCompatibility)
		{
			object[][] array6 = new object[2][] { array4, array5 };
			foreach (object[] array7 in array6)
			{
				if (array7.Length < 2 || array7.Length % 2 != 0 || array7.Any((object v) => !(v is int num17) || num17 < 0 || num17 > 255))
				{
					throw Bad("Invalid ordinary entrance/boss candidates");
				}
			}
			array4 = array4.Take(2).ToArray();
			array5 = array5.Take(2).ToArray();
		}
		if (startIndex.HasValue)
		{
			int valueOrDefault2 = startIndex.GetValueOrDefault();
			if (array4.Length == 0 || array4.Length % 2 != 0 || array4.Any((object v) => !(v is int)) || valueOrDefault2 < 0 || valueOrDefault2 >= array4.Length / 2)
			{
				throw Bad("Invalid authored floor entrance");
			}
			array4 = array4.Skip(valueOrDefault2 * 2).Take(2).ToArray();
		}
		int width = 0;
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		int num6 = 0;
		int num7 = 0;
		int num8;
		if (array3 != null && array3.Length == 2)
		{
			object obj = array3[0];
			if (obj is int)
			{
				width = (int)obj;
				object obj2 = array3[1];
				if (obj2 is int)
				{
					num3 = (int)obj2;
					if (array4 != null && array4.Length == 2)
					{
						obj2 = array4[0];
						if (obj2 is int)
						{
							num4 = (int)obj2;
							obj = array4[1];
							if (obj is int)
							{
								num5 = (int)obj;
								if (array5 != null && array5.Length == 2)
								{
									obj = array5[0];
									if (obj is int)
									{
										num6 = (int)obj;
										obj2 = array5[1];
										if (obj2 is int)
										{
											num7 = (int)obj2;
											num8 = 1;
											goto IL_0bf3;
										}
									}
								}
								num8 = 0;
								goto IL_0bf3;
							}
						}
					}
				}
			}
		}
		int num9 = 1;
		goto IL_036d;
		IL_036d:
		bool flag = (byte)num9 != 0;
		if (!flag)
		{
			flag = ((width < 1 || width > 256) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((num3 < 1 || num3 > 256) ? true : false);
		}
		if (flag2)
		{
			throw Bad("Unsupported maze dimensions or start/boss selection");
		}
		if (!quest && width == 1 && num3 == 6 && array2.Length == 5 && num6 == 0 && num7 == 5 && array2[4] == "CC")
		{
			array2 = array2.Take(4).Append("KK").Append("CC")
				.ToArray();
		}
		if ((!quest && array2.Length != num3) || (quest && array2.Length > num3) || array2.Any((string l) => l.Length != width * 2) || array2.Any((string l) => Enumerable.Range(0, width).Any((int x) =>
		{
			bool flag5 = l[2 * x] != l[2 * x + 1];
			if (!flag5)
			{
				char c = l[2 * x];
				flag5 = ((c < 'A' || c > 'P') ? true : false);
			}
			return flag5;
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
		int num10 = 0;
		while (num10 < array8.Length)
		{
			string text2 = (array8[num10++] as string) ?? throw Bad("Invalid map kind");
			List<int> list3 = new List<int>();
			for (; num10 < array8.Length && array8[num10] is int item; num10++)
			{
				list3.Add(item);
			}
			if ((text2 == "layered") & quest)
			{
				if (list3.Count < 3 || list3.Skip(2).Any((int n) => n <= 0) || !dictionary2.TryAdd((list3[0], list3[1]), list3.Skip(2).ToArray()))
				{
					throw Bad("Invalid layered sequence");
				}
				continue;
			}
			bool flag3 = (text2 == "boss_selection_probability" && !quest) & ordinaryCompatibility;
			if ((!(text2 == "map") && !(text2 == "boss") && 0 == 0 && !flag3) || list3.Count < 3 || ((!ordinaryCompatibility | quest) && list3.Count != 3))
			{
				throw Bad("Unsupported map specification");
			}
			int[] array9;
			if (flag3)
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
			int num11 = list3[0];
			int num12 = list3[1];
			int num13 = array9[0];
			if (num11 < 0 || num12 < 0 || num11 >= width || num12 >= num3 || num12 >= array2.Length || num13 <= 0)
			{
				throw Bad("Map cell is outside authored door grid");
			}
			Cell cell = new Cell(num11, num12, num13, array2[num12][2 * num11] - 65)
			{
				Alternatives = array9.Skip(1).ToArray(),
				BossTemplate = (text2 != "map")
			};
			if (cells.TryGetValue((num11, num12), out Cell value3))
			{
				if (!quest)
				{
					if (!ordinaryCompatibility)
					{
						throw Bad("Ambiguous map cell");
					}
					int num14 = num12;
					int num15 = num6;
					int num16 = num7;
					bool flag4 = num11 == num15 && num14 == num16;
					if (cell.BossTemplate == flag4 && value3.BossTemplate != flag4)
					{
						cells[(num11, num12)] = cell;
					}
					else if (cell.BossTemplate == value3.BossTemplate)
					{
						cells[(num11, num12)] = value3 with
						{
							Alternatives = value3.Alternatives.Concat(array9).Distinct().ToArray()
						};
					}
				}
			}
			else
			{
				cells.Add((num11, num12), cell);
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
		if (!cells.ContainsKey((num4, num5)) && externalStartMap.HasValue)
		{
			int valueOrDefault3 = externalStartMap.GetValueOrDefault();
			if (valueOrDefault3 > 0 && num4 >= 0 && num4 < width && num5 >= 0 && num5 < num3 && num5 < array2.Length)
			{
				cells.Add((num4, num5), new Cell(num4, num5, valueOrDefault3, array2[num5][2 * num4] - 65));
			}
		}
		if (!cells.ContainsKey((num4, num5)) || !cells.ContainsKey((num6, num7)))
		{
			throw Bad("Missing start/boss cell");
		}
		(int, int, int, int)[] array12 = (warps ?? Array.Empty<(int, int, int, int)>()).Where(((int, int, int, int) w) =>
		{
			if (cells.ContainsKey((w.Item1, w.Item2)) && cells.ContainsKey((w.Item3, w.Item4)))
			{
				var (num17, num18, num19, num20) = w;
				if (num17 == num19)
				{
					return num18 != num20;
				}
				return true;
			}
			return false;
		}).Distinct().Order()
			.ToArray();
		foreach (IGrouping<(int, int), (int, int, int, int)> item2 in from w in array12
			group w by (w.Item1, w.Item2))
		{
			cells[item2.Key].Warps = item2.Select(((int, int, int, int) w) => new int[2] { w.Item3, w.Item4 }).ToArray();
		}
		Stack<Cell> stack = new Stack<Cell>();
		stack.Push(cells[(num4, num5)]);
		HashSet<(int, int)> hashSet = new HashSet<(int, int)> { (num4, num5) };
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
		if (hashSet.Count != cells.Count && (!quest || !hashSet.Contains((num6, num7))) && (!allowAuxiliaryRoom || !Cn110NormalDungeonCatalog.OnlyAuxiliaryRoom(cells.Values, hashSet, (num6, num7))))
		{
			throw Bad("Disconnected cells need additional movement rules");
		}
		return new Maze((num4, num5), (num6, num7), cells.Values.ToArray());
		IL_0bf3:
		num9 = ((num8 == 0) ? 1 : 0);
		goto IL_036d;
		static bool Connected(Cell a, Cell b)
		{
			int num17 = b.X - a.X;
			int num18 = b.Y - a.Y;
			switch (num17)
			{
			case 1:
				if (num18 == 0)
				{
					if ((a.Doors & 1) != 0)
					{
						return (b.Doors & 4) != 0;
					}
					return false;
				}
				break;
			case -1:
				if (num18 == 0)
				{
					if ((a.Doors & 4) != 0)
					{
						return (b.Doors & 1) != 0;
					}
					return false;
				}
				break;
			case 0:
				switch (num18)
				{
				case -1:
					if ((a.Doors & 2) != 0)
					{
						return (b.Doors & 8) != 0;
					}
					return false;
				case 1:
					if ((a.Doors & 8) != 0)
					{
						return (b.Doors & 2) != 0;
					}
					return false;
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
				}.Any((PvfToken t) =>
				{
					bool flag = t.Kind != 0;
					if (!flag)
					{
						int bits = t.Bits;
						flag = ((bits < 0 || bits > 255) ? true : false);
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

	internal static Actors ActorsOf(PvfToken[] tokens, int level, int first, bool story, bool odyssey = false, bool repeatedMonsters = false)
	{
		Dictionary<string, List<object[]>> dictionary = Sections(tokens);
		if (dictionary.ContainsKey("[monster condition]") || dictionary.ContainsKey("[monster replace]"))
		{
			throw Bad("Special actor collection unsupported");
		}
		object[] array = ((repeatedMonsters && dictionary.TryGetValue("[monster]", out var value)) ? value.SelectMany((object[] block) => block).ToArray() : One(dictionary, "[monster]"));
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
				throw Bad("Unsupported monster numeric fields");
			}
			num2 += 8;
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
			if (list4.Any((string f) =>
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
			bool flag = list4.Contains("[fixed]") && (int)array3[6] == 0 && (int)array3[7] == 0;
			bool flag2 = !story && !flag;
			if (flag2)
			{
				flag2 = (uint)((int)array3[6] - 1) > 1u || (int)array3[7] != 1;
			}
			bool flag3 = flag2;
			if (!flag3)
			{
				flag3 = (uint)num4 > 1u;
			}
			bool flag4 = flag3;
			if (!flag4)
			{
				flag4 = ((num5 < 1 || num5 > 255) ? true : false);
			}
			if (flag4)
			{
				throw Bad("Conditional monster level/fields");
			}
			if (num3 > 0)
			{
				int num6 = ((array2.Length > num) ? ((int)array2[num]) : 100);
				if (num6 < 0)
				{
					throw Bad("Invalid monster team");
				}
				ushort num7 = checked((ushort)(first + list.Count));
				byte[] array4 = new byte[22];
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(2), (uint)num);
				BinaryPrimitives.WriteUInt16LittleEndian(array4.AsSpan(6), num7);
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(8), (uint)num3);
				array4[12] = (byte)num5;
				bool flag5 = num6 != 0 && !list4.Any((string f) =>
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
				array4[13] = (byte)((list4.Contains("[boss]") && (story | flag5)) ? 3u : ((list4.Contains("[named]") & flag5) ? 2u : 0u));
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(17), (uint)num6);
				list.Add(array4);
				if (!flag5)
				{
					list2.Add(num7);
				}
				if (story && num6 != 0 && list4.Contains("[boss]") && list4.Any((string f) => (f == "[dummy]" || f == "[displayhuntdummy]") ? true : false))
				{
					list3.Add(num7);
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
			int num8 = 0;
			int num9 = 0;
			while (num9 < array5.Length)
			{
				object[] array6 = array5.Skip(num9).Take(4).ToArray();
				if (array6.Length != 4 || array6.Any((object v) => !(v is int)) || (int)array6[0] <= 0)
				{
					throw Bad("Invalid APC fields");
				}
				num9 += 4;
				List<string> list5 = new List<string>();
				for (; num9 < array5.Length && array5[num9] is string text3; num9++)
				{
					list5.Add(text3.ToLowerInvariant());
				}
				if (num9 + 2 > array5.Length || !(array5[num9] is int) || !(array5[num9 + 1] is int))
				{
					throw Bad("Invalid APC tail");
				}
				num9 += 2;
				bool flag6 = list5.Count == 0;
				if (!flag6)
				{
					string text4 = list5[0];
					flag6 = (!(text4 == "[character]") && !(text4 == "[monster]")) || 1 == 0;
				}
				if (flag6 || list5.Any((string f) =>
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
				if (!story && !list5.SequenceEqual(new string[2] { "[character]", "[normal]" }))
				{
					throw Bad("Unsupported ordinary APC role");
				}
				ushort num10 = checked((ushort)(first + list.Count));
				byte[] array7 = new byte[22];
				BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(2), (uint)num8);
				BinaryPrimitives.WriteUInt16LittleEndian(array7.AsSpan(6), num10);
				BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(8), (uint)(int)array6[0]);
				bool flag7 = list5[0] == "[monster]" && !list5.Contains("[cinematic]");
				array7[12] = checked((byte)level);
				array7[13] = (byte)((!flag7) ? 5u : (list5.Contains("[boss]") ? 8u : 7u));
				list.Add(array7);
				if (!flag7)
				{
					list2.Add(num10);
				}
				num8++;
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
		int[] array2 = (from t in source.Where((PvfToken[] t) =>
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
		foreach (Cell item in maze.Cells.OrderBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) => c.Y).ThenBy((Cell c) => c.X))
		{
			list.Add(Room(item, item.Map, basis, ref sequence, story: true, envelope) with
			{
				BakalStartArea = PvfSpecialFields.Integers(Read(PathFor("map", item.Map)), "dungeon start area")
			});
		}
		return Profile(dungeon, 0, maze, basis, minimum, 0, list.ToArray(), envelope) with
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
		int width = 0;
		int num = 0;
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
					goto IL_0064;
				}
			}
		}
		num2 = 0;
		goto IL_0064;
		IL_0064:
		bool flag = num2 == 0;
		if (!flag)
		{
			flag = ((width < 1 || width > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((num < 1 || num > 255 || (long)width * (long)num > 256) ? true : false);
		}
		if (!flag2)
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
					if (array2.Length != num || array2.Any((string s) => s.Length != width * 2 || Enumerable.Range(0, width).Any((int i) =>
					{
						bool flag4 = s[2 * i] != s[2 * i + 1];
						if (!flag4)
						{
							char c = s[2 * i];
							flag4 = ((c < 'A' || c > 'P') ? true : false);
						}
						return flag4;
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
						if ((!(text2 == "map") && !(text2 == "boss")) || list.Count != 3 || list[2] <= 0)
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
					bool flag3 = num3 != -1 || num8 != -1;
					if (flag3 && !cells.ContainsKey((num3, num4)))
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
					return new Maze((array3[0], array3[1]), flag3 ? (num3, num4) : (255, 255), cells.Values.ToArray());
				}
			}
		}
		throw Bad("Invalid object raid maze dimensions");
	}

	internal static byte OdysseyDifficulty(Dictionary<string, List<object[]>> fields)
	{
		object[] array = One(fields, "[designate dungeon difficulty]");
		int num = 0;
		int num2;
		if (array != null && array.Length == 1)
		{
			object obj = array[0];
			if (obj is int)
			{
				num = (int)obj;
				num2 = 1;
				goto IL_0033;
			}
		}
		num2 = 0;
		goto IL_0033;
		IL_0033:
		bool flag = num2 == 0;
		if (!flag)
		{
			flag = ((num < 0 || num > 255) ? true : false);
		}
		if (flag)
		{
			throw Bad("Missing or invalid Odyssey designated difficulty");
		}
		return (byte)num;
	}

	private QuestAdventureProfile OdysseyProfile(int dungeon, int index, Maze maze, int basis, int minimum, Dictionary<string, List<object[]>> fields, byte difficulty)
	{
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
		int clearMap = ((target == 0) ? maze.Cells.Single((Cell c) =>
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
		foreach (Cell item in maze.Cells.OrderBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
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
				Edge edge = StoryEdge(item.Layers[^1], item.Map);
				Edge edge2 = StoryEdge(item.Map, item.Layers[0], visiting: true);
				bool flag = edge.Exists && !edge.Conditional && (edge2.Exists || edge2.Live);
				questAdventureRoom = questAdventureRoom with
				{
					ReturnToBase = flag
				};
				int[] array2 = new int[1] { item.Map }.Concat(item.Layers).ToArray();
				int[] array3 = item.Layers.Append(item.Map).ToArray();
				int i;
				for (i = 0; i < array2.Length && ((i != list2.Count) | flag); i++)
				{
					Edge edge3 = StoryEdge(array2[i], array3[i], flag && i == 0);
					if (!edge3.Exists && !flag && i < list2.Count)
					{
						Edge edge4 = OdysseyDeathLayer((i == 0) ? questAdventureRoom : list2[i - 1]);
						if (edge4.Exists)
						{
							edge3 = edge4;
						}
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
							NextPosition = edge3.Position,
							TransitionDeaths = edge3.Deaths,
							AllowsLiveTransition = edge3.Live,
							ConditionalLayerEntry = (i == 0 && edge3.Conditional)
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
			list[num2] = list[num2] with
			{
				SceneVisit = (SceneVisit(list[num2], list) ?? ((target > 0 && list[num2].Map.MapId == clearMap) ? OdysseyVariableVisit(list[num2], list, (uint)target) : null))
			};
		}
		QuestAdventureRoom ending = list[list.Count - 1].Scenes.Single((QuestAdventureRoom s) => s.Map.MapId == clearMap);
		if (!ending.Map.Records.Any((byte[] r) => !ending.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))) || ending.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))
		{
			throw Bad("Odyssey terminal scene has no verified death signal");
		}
		return (Profile(dungeon, index, maze, basis, minimum, 0, list.ToArray(), templates.Ordinary) with
		{
			IsOdyssey = true,
			Graph = true,
			ClearMap = (uint)clearMap,
			HuntMonster = (uint)target,
			BossEntrance = BossEntranceOf(fields, list.ToArray()),
			EntryDifficulties = new byte[1] { difficulty },
			NoFatigue = fields.ContainsKey("[no fatigue]"),
			AutoRevivalDungeon = fields.ContainsKey("[auto revival dungeon]"),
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
		int monster = 0;
		int x = 0;
		int y = 0;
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
										goto IL_0130;
									}
								}
							}
							num = 0;
							goto IL_0130;
						}
					}
				}
			}
		}
		int num2 = 1;
		goto IL_0136;
		IL_0130:
		num2 = ((num == 0) ? 1 : 0);
		goto IL_0136;
		IL_0136:
		bool flag = (byte)num2 != 0;
		if (!flag)
		{
			flag = ((x < 0 || x > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((y < 0 || y > 255) ? true : false);
		}
		if (flag2 || !rooms.Any((QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y) || !rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom scene) => scene.Map.Records.Any((byte[] row) => (uint)(row[13] - 5) > 4u && !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))) && BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)) == (uint)monster)))
		{
			throw Bad("Unsupported Odyssey boss entrance condition");
		}
		return new QuestBossEntrance((byte)x, (byte)y, (uint)monster);
	}

	private Edge OdysseyDeathLayer(QuestAdventureRoom source)
	{
		(uint, short[])? tuple = DeathLayerOf(source, (uint code) => content.Documents.Index("monster").TryGetValue((int)code, out string value) ? Read(content.Documents.Resolve("monster", value)) : Array.Empty<PvfToken>(), (int id) => content.Documents.Index("cinematic").ContainsKey(id) ? Read(PathFor("cinematic", id)) : Array.Empty<PvfToken>());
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
		return VariableTerminalVisit(room, rooms, hunt, (uint map) => Story((int)map).Action, (int id) => content.Documents.Index("cinematic").ContainsKey(id) ? Read(PathFor("cinematic", id)) : Array.Empty<PvfToken>(), (int obj, int custom) =>
		{
			if (!content.Documents.Index("passiveobject").ContainsKey(obj))
			{
				return Array.Empty<PvfToken>();
			}
			string text = PathFor("passiveobject", obj);
			object[] array = One(Sections(Read(text)), "[etc action]");
			return (custom >= 0 && custom < array.Length && array[custom] is string relative) ? Relative(text, relative) : Array.Empty<PvfToken>();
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
			if ((object)outbound == null || !Nested(array2, "[TRIGGER]").Any((PvfToken[] t) =>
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
			if ((object)destination == null || destination.Layers.Length != 0 || destination.Map.Records.Length == 0 || destination.Map.Records.Any((byte[] r) => !destination.NonBlockingEntities.Contains(Id(r))) || !source.WarpTargets.Any((int[] w) => w[0] == outbound.X && w[1] == outbound.Y) || !destination.WarpTargets.Any((int[] w) => w[0] == source.Map.Prefix[0] && w[1] == source.Map.Prefix[1]) || !Nested(tokens, "[TRIGGER]").Any((PvfToken[] t) =>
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
								return Nested(array9, "[SCENE]").SelectMany((PvfToken[] s) => Nested(s, "[BEHAVIOR]")).Any((PvfToken[] body) =>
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
												return Nested(body, "[DESTROY]").Any((PvfToken[] d) =>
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
						if ((object)questAutoMove != null && questAutoMove.X == source.Map.Prefix[0] && questAutoMove.Y == source.Map.Prefix[1] && dictionary.GetValueOrDefault("[UPDATE VAR]", new List<object[]>()).Any((object[] row) =>
						{
							if (row != null && row.Length == 3)
							{
								object obj2 = row[0];
								string update = obj2 as string;
								if (update != null && row[1] is string text4 && row[2] is string text5 && text5 == "1" && text4 == variable)
								{
									return Nested(inboundAction, "[TRIGGER]").Any((PvfToken[] t) =>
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
				if (array != null && array.Length != 0)
				{
					return array.All((PvfToken[] s) =>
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
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		int num6;
		int num7;
		if (array != null && array.Length == 1)
		{
			object[] array3 = One(Sections(array[0]), "[DO BEHAVIOR]");
			if (array3 != null && array3.Length == 2 && array3[0] is string text && text == "ME")
			{
				object obj = array3[1];
				if (obj is int && (int)obj == 0 && array2.Length == 1)
				{
					PvfToken[][] array4 = Nested(array2[0], "[MOVE MAP]").ToArray();
					if (array4 != null && array4.Length == 1)
					{
						PvfToken[] tokens = array4[0];
						if (Has(tokens, "[IS FORCE]") && Has(tokens, "[IS IGNORE STATE CHECK]"))
						{
							array3 = One(Sections(tokens), "[POS]");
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
													goto IL_0245;
												}
											}
										}
									}
								}
							}
							num6 = 0;
							goto IL_0245;
						}
					}
					num7 = 1;
					goto IL_01a8;
				}
			}
		}
		return null;
		IL_01a8:
		bool flag = (byte)num7 != 0;
		if (!flag)
		{
			flag = ((num < 0 || num > 255) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((num2 < 0 || num2 > 255) ? true : false);
		}
		bool flag3 = flag2;
		if (!flag3)
		{
			flag3 = ((num3 < 0 || num3 > 32767) ? true : false);
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			flag4 = ((num4 < 0 || num4 > 32767) ? true : false);
		}
		bool flag5 = flag4;
		if (!flag5)
		{
			flag5 = (uint)(num5 - -1) > 1u;
		}
		if (flag5)
		{
			return null;
		}
		return new QuestAutoMove((byte)num, (byte)num2, (short)num3, (short)num4);
		IL_0245:
		num7 = ((num6 == 0) ? 1 : 0);
		goto IL_01a8;
	}

	private QuestAutoMove? ScriptedMove(Cell cell, Actors actors)
	{
		if (cell.Warps.Length == 0)
		{
			return null;
		}
		List<PvfToken[]> list = new List<PvfToken[]>();
		foreach (byte[] item in actors.Records.Where((byte[] r) =>
		{
			byte b = r[13];
			return (b == 0 || (uint)(b - 2) <= 1u) && actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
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
		int num = 0;
		int num2 = 0;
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
				if (!warps.Any((int[] w) =>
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
				if (!flag)
				{
					flag = ((y < 0 || y > 255) ? true : false);
				}
				int num3;
				if (!flag && dictionary.TryGetValue("[MOVE MAP START POS]", out var value2) && value2 != null && value2.Count == 1)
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
									goto IL_01b0;
								}
							}
						}
					}
					num3 = 0;
					goto IL_01b0;
				}
				int num4 = 1;
				goto IL_01b7;
				IL_01b0:
				num4 = ((num3 == 0) ? 1 : 0);
				goto IL_01b7;
				IL_01b7:
				bool flag2 = (byte)num4 != 0;
				if (!flag2)
				{
					flag2 = ((num < 0 || num > 32767) ? true : false);
				}
				bool flag3 = flag2;
				if (!flag3)
				{
					flag3 = ((num2 < 0 || num2 > 32767) ? true : false);
				}
				if (flag3)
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
			where ActorsOf(Read(PathFor("map", map)), basis, 1, story: true, odyssey).Records.Any((byte[] actor) => (uint)(actor[13] - 5) > 4u && BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8)) == monster)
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

	private static IEnumerable<int> BoundPassiveCinematics(PvfToken[] tokens)
	{
		foreach (PvfToken[] item in Nested(tokens, "[CREATE PASSIVEOBJECT]"))
		{
			if (!(Value(item, "[INDEX]") is int num) || num != 109135063 || !Sections(item).TryGetValue("[ARG VAR]", out List<object[]> value))
			{
				continue;
			}
			foreach (object[] item2 in value)
			{
				if (item2.Length >= 3)
				{
					object obj = item2[2];
					int result;
					if (obj is int)
					{
						result = (int)obj;
					}
					else if (!(item2[2] is string s) || !int.TryParse(s, out result))
					{
						continue;
					}
					if (result > 0)
					{
						yield return result;
					}
				}
			}
		}
	}

	private static IEnumerable<int> BoundCinematics(PvfToken[] tokens)
	{
		for (int i = 1; i < tokens.Length; i++)
		{
			if (tokens[i - 1].Text == "[CINEMATIC]" && tokens[i].Kind == 0)
			{
				yield return tokens[i].Bits;
			}
		}
		foreach (int item in BoundPassiveCinematics(tokens))
		{
			yield return item;
		}
	}

	private static bool TriggerInvokesBehavior(PvfToken[] trigger, IReadOnlySet<int> indices, IReadOnlySet<string> names, bool allowCheckup = false)
	{
		Dictionary<string, List<object[]>> dictionary = Sections(trigger);
		if (dictionary.TryGetValue("[DO BEHAVIOR]", out var value))
		{
			foreach (object[] item2 in value)
			{
				if (item2 != null && item2.Length >= 2 && item2[0] is string text && (text == "ME" || (allowCheckup && text.StartsWith("CHECKUP", StringComparison.Ordinal))) && item2[^1] is int item && indices.Contains(item))
				{
					return true;
				}
			}
		}
		if (names.Count > 0 && dictionary.TryGetValue("[DO BEHAVIOR NAME]", out var value2))
		{
			foreach (object[] item3 in value2)
			{
				if (item3 != null && item3.Length >= 2 && item3[0] is string text2 && (text2 == "ME" || (allowCheckup && text2.StartsWith("CHECKUP", StringComparison.Ordinal))))
				{
					string text3 = item3[^1]?.ToString();
					if (text3 != null && names.Contains(text3))
					{
						return true;
					}
				}
			}
		}
		return false;
	}

	private static (HashSet<int> Indices, HashSet<string> Names) SelectBehaviors(PvfToken[] action, Func<PvfToken[], bool> predicate)
	{
		HashSet<int> hashSet = new HashSet<int>();
		HashSet<string> hashSet2 = new HashSet<string>(StringComparer.Ordinal);
		int num = 0;
		foreach (PvfToken[] item in Nested(action, "[BEHAVIOR]"))
		{
			if (predicate(item))
			{
				hashSet.Add(num);
				if (item.Length != 0 && item[0].Kind != 3)
				{
					string text = PvfDocuments.Value(item[0])?.ToString();
					if (text != null && text.Length > 0)
					{
						hashSet2.Add(text);
					}
				}
			}
			num++;
		}
		return (Indices: hashSet, Names: hashSet2);
	}

	private static bool NoAllowDamage(PvfToken[] cinematic)
	{
		return !Enumerable.Range(0, Math.Max(0, cinematic.Length - 1)).Any((int i) => cinematic[i].Text == "[ALLOW DAMAGE]" && cinematic[i + 1].Bits != 0);
	}

	private static uint[]? TriggerDeathFilter(PvfToken[] trigger)
	{
		Dictionary<string, List<object[]>> fields = Sections(trigger);
		if (fields.ContainsKey("[WHICH MONSTER]") && (Check("[<]", 1) || Check("[<=]", 0) || Check("[==]", 0)))
		{
			uint[] array = (from t in Nested(trigger, "[IS INDEX]").SelectMany((PvfToken[] rows) => rows)
				where t.Kind == 0
				select checked((uint)t.Bits)).Distinct().Order().ToArray();
			if (array.Length != 0)
			{
				return array;
			}
		}
		return null;
		bool Check(string tag, int n)
		{
			if (fields.TryGetValue(tag, out List<object[]> value) && value.Count == 1)
			{
				return value[0].SequenceEqual(new object[1] { n }, null);
			}
			return false;
		}
	}

	private static Edge? ActionLayerEdge(PvfToken[] action, IReadOnlyDictionary<int, PvfToken[]> movies)
	{
		if (action.Length == 0)
		{
			return null;
		}
		PvfToken[][] array = Nested(action, "[BEHAVIOR]").ToArray();
		HashSet<int> indices = new HashSet<int>();
		HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
		List<PvfToken[]> list = new List<PvfToken[]>();
		for (int i = 0; i < array.Length; i++)
		{
			PvfToken[][] array2 = Nested(array[i], "[CHANGE LAYERED MAP]").ToArray();
			if (array2.Length == 0)
			{
				continue;
			}
			indices.Add(i);
			if (array[i].Length != 0 && array[i][0].Kind != 3)
			{
				string text = PvfDocuments.Value(array[i][0])?.ToString();
				if (text != null && text.Length > 0)
				{
					names.Add(text);
				}
			}
			list.AddRange(array2);
		}
		if (indices.Count == 0)
		{
			return null;
		}
		PvfToken[][] array3 = (from t in Nested(action, "[TRIGGER]")
			where TriggerInvokesBehavior(t, indices, names, allowCheckup: true)
			select t).ToArray();
		if (array3.Length == 0)
		{
			return null;
		}
		List<int?[]> list2 = new List<int?[]>();
		foreach (PvfToken[] item in list)
		{
			if (!Sections(item).TryGetValue("[AREA]", out List<object[]> value))
			{
				continue;
			}
			foreach (object[] item2 in value)
			{
				if (item2.Length == 6)
				{
					list2.Add(item2.Select((object v) => v as int?).ToArray());
				}
			}
		}
		short[] position = StoryPosition(list2.ToArray());
		List<uint[]> deaths = new List<uint[]>();
		bool flag = false;
		PvfToken[][] array4 = array3;
		foreach (PvfToken[] array5 in array4)
		{
			uint[] array6 = TriggerDeathFilter(array5);
			if (array6 != null)
			{
				deaths.Add(array6);
			}
			if (!Has(array5, "[WHICH MONSTER]") && (Has(array5, "[ON START MAP]") || (Value(array5, "[ON END CINEMATIC]") is int key && (!movies.TryGetValue(key, out PvfToken[] value2) || NoAllowDamage(value2)))))
			{
				flag = true;
			}
		}
		if (deaths.Count > 1 && deaths.Any((uint[] d) => !d.SequenceEqual(deaths[0])))
		{
			throw Bad("Conflicting action layered-map death triggers");
		}
		bool conditional = array3.All((PvfToken[] t) => Has(t, "[COMPARE VAR]"));
		return new Edge(Exists: true, position, deaths.FirstOrDefault() ?? Array.Empty<uint>(), flag || deaths.Count > 0, conditional);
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
		(int, PvfToken[])[] array = list.Where(((int Id, PvfToken[] Tokens) c) => bound.Contains(c.Id)).ToArray();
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
		return complete.OrderBy((KeyValuePair<int, PvfToken[]> p) =>
		{
			KeyValuePair<int, PvfToken[]> keyValuePair = p;
			return keyValuePair.Key;
		}).Select((KeyValuePair<int, PvfToken[]> p) =>
		{
			KeyValuePair<int, PvfToken[]> keyValuePair = p;
			return keyValuePair.Value;
		}).ToArray();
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
				Dictionary<string, List<object[]>> dictionary = Sections(array[0]);
				if (!dictionary.Keys.Any((string k) => (!(k == "[CINEMATIC INDEX]") && !(k == "[GROW CINEMATIC INDEX]")) || 1 == 0) && dictionary.TryGetValue("[CINEMATIC INDEX]", out var value2) && value2.Count == 1)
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
						goto IL_01d9;
					}
				}
				return false;
			}
			goto IL_01d9;
			IL_01d9:
			visiting.Remove(id);
			complete[id] = value;
			return true;
		}
	}

	private Edge StoryEdge(int map, int target, bool visiting = false)
	{
		((int Id, PvfToken[] Tokens)[] Candidates, PvfToken[] Action) tuple = Story(map);
		(int, PvfToken[])[] item = tuple.Candidates;
		PvfToken[] item2 = tuple.Action;
		Dictionary<int, PvfToken[]> movies = (Cinematics.GetValueOrDefault(map) ?? new List<(int, PvfToken[])>()).ToDictionary(((int Id, PvfToken[] Tokens) c) => c.Id, ((int Id, PvfToken[] Tokens) c) => c.Tokens);
		(int, PvfToken[][])[] array = (from c in item.Select(((int Id, PvfToken[] Tokens) c) => (Id: c.Id, Chain: StoryExitChain(c.Id, map, movies)))
			where c.Chain.Length != 0
			select c).ToArray();
		if (array.Length == 0)
		{
			HashSet<int> hashSet = BoundPassiveCinematics(item2).ToHashSet();
			if (hashSet.Count != 0)
			{
				array = (from cid in hashSet
					where movies.ContainsKey(cid)
					select (Id: cid, Chain: StoryExitChain(cid, map, movies)) into c
					where c.Chain.Length != 0
					select c).ToArray();
			}
		}
		if (array.Length == 0)
		{
			Edge edge = ActionLayerEdge(item2, movies);
			if (edge != null)
			{
				return edge;
			}
			Edge edge2 = MonsterTriggeredVisit(map);
			if (visiting || edge2.Live)
			{
				return edge2;
			}
			return new Edge(Exists: false, Array.Empty<short>(), Array.Empty<uint>(), Live: false);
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
		(HashSet<int> Indices, HashSet<string> Names) tuple2 = SelectBehaviors(item2, (PvfToken[] b) => BoundCinematics(b).Any(selectedIds.Contains));
		HashSet<int> item3 = tuple2.Indices;
		HashSet<string> item4 = tuple2.Names;
		List<uint[]> deaths = new List<uint[]>();
		bool flag = false;
		bool flag2 = false;
		foreach (PvfToken[] item5 in Nested(item2, "[TRIGGER]"))
		{
			bool flag3 = TriggerInvokesBehavior(item5, item3, item4);
			if (!flag3 && !TriggerInvokesBehavior(item5, item3, item4, allowCheckup: true))
			{
				continue;
			}
			if (flag3)
			{
				flag |= Has(item5, "[ON START MAP]") || Has(item5, "[ON END CINEMATIC]");
				uint[] array4 = TriggerDeathFilter(item5);
				if (array4 != null)
				{
					deaths.Add(array4);
				}
			}
			if (!Has(item5, "[WHICH MONSTER]") && (Has(item5, "[CHARACTER]") || Has(item5, "[WHICH PLAYER]") || Has(item5, "[FRAME]")))
			{
				flag2 = true;
			}
		}
		if (deaths.Count > 1 && deaths.Any((uint[] d) => !d.SequenceEqual(deaths[0])))
		{
			throw Bad("Conflicting scene death triggers");
		}
		bool flag4 = source.All(NoAllowDamage);
		bool flag5 = ((flag4 && !flag && deaths.Count == 0) & flag2) && CinematicsDestroyAllBlockingMonsters(map, array);
		return new Edge(Exists: true, array2, deaths.FirstOrDefault() ?? Array.Empty<uint>(), visiting || (flag4 && ((flag || deaths.Count > 0) | flag5)), ConditionalLayerEntryOf(item2, selectedIds));
	}

	private QuestAdventureRoom BindMovieWarps(QuestAdventureRoom room, IReadOnlyList<QuestAdventureRoom> rooms, bool allowAutoMovieEnd)
	{
		StartMapCn115.Body map = room.Map;
		PvfToken[] item = Story(checked((int)map.MapId)).Action;
		if (item.Length == 0)
		{
			return room;
		}
		PvfToken[][] array = Nested(item, "[BEHAVIOR]").ToArray();
		if (array.Length == 0)
		{
			return room;
		}
		Dictionary<string, List<int>> dictionary = new Dictionary<string, List<int>>(StringComparer.Ordinal);
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i].Length == 0 || array[i][0].Kind == 3)
			{
				continue;
			}
			string text = PvfDocuments.Value(array[i][0])?.ToString();
			if (!string.IsNullOrEmpty(text))
			{
				if (!dictionary.TryGetValue(text, out var value))
				{
					List<int> list = (dictionary[text] = new List<int>());
					value = list;
				}
				value.Add(i);
			}
		}
		HashSet<int> hashSet = new HashSet<int>();
		HashSet<int> hashSet2 = new HashSet<int>();
		for (int j = 0; j < array.Length; j++)
		{
			int[] array2 = BoundCinematics(array[j]).ToArray();
			if (array2.Length == 0)
			{
				continue;
			}
			HashSet<int> indices = new HashSet<int> { j };
			HashSet<string> hashSet3 = new HashSet<string>(StringComparer.Ordinal);
			if (array[j].Length != 0 && array[j][0].Kind != 3)
			{
				string text2 = PvfDocuments.Value(array[j][0])?.ToString();
				if (!string.IsNullOrEmpty(text2))
				{
					hashSet3.Add(text2);
				}
			}
			foreach (PvfToken[] item5 in Nested(item, "[TRIGGER]"))
			{
				if (!TriggerInvokesBehavior(item5, indices, hashSet3, allowCheckup: true))
				{
					continue;
				}
				bool flag = Has(item5, "[WHICH MONSTER]");
				int[] array3 = array2;
				foreach (int item2 in array3)
				{
					if (flag)
					{
						hashSet.Add(item2);
					}
					else
					{
						hashSet2.Add(item2);
					}
				}
			}
		}
		hashSet.ExceptWith(hashSet2);
		Dictionary<(int, byte, byte, short, short), QuestMovieWarp> dictionary2 = new Dictionary<(int, byte, byte, short, short), QuestMovieWarp>();
		foreach (PvfToken[] item6 in Nested(item, "[TRIGGER]"))
		{
			if (!(Value(item6, "[ON END CINEMATIC]") is int num) || num <= 0)
			{
				continue;
			}
			bool flag2 = Has(item6, "[WHICH MONSTER]");
			Dictionary<string, List<object[]>> dictionary3 = Sections(item6);
			List<(int, bool)> list3 = new List<(int, bool)>();
			if (dictionary3.TryGetValue("[DO BEHAVIOR]", out var value2))
			{
				foreach (object[] item7 in value2)
				{
					if (item7 != null && item7.Length >= 2 && item7[0] is string text3 && (text3 == "ME" || text3.StartsWith("CHECKUP", StringComparison.Ordinal)) && item7[1] is int num2 && num2 >= 0 && num2 < array.Length)
					{
						list3.Add((num2, text3 == "CHECKUP OBJECT" && item7.Length == 2));
					}
				}
			}
			if (dictionary3.TryGetValue("[DO BEHAVIOR NAME]", out var value3))
			{
				foreach (object[] item8 in value3)
				{
					if (item8 == null || item8.Length < 2 || !(item8[0] is string text4) || (text4 != "ME" && !text4.StartsWith("CHECKUP", StringComparison.Ordinal)) || !(item8[1] is string key) || !dictionary.TryGetValue(key, out var value4))
					{
						continue;
					}
					foreach (int item9 in value4)
					{
						list3.Add((item9, false));
					}
				}
			}
			if (dictionary3.TryGetValue("[DELAY DO BEHAVIOR]", out var value5))
			{
				foreach (object[] item10 in value5)
				{
					if (item10 != null && item10.Length >= 2 && item10[0] is string text5 && (text5 == "ME" || text5.StartsWith("CHECKUP", StringComparison.Ordinal)) && item10[1] is int num3 && num3 >= 0 && num3 < array.Length)
					{
						list3.Add((num3, false));
					}
				}
			}
			if (dictionary3.TryGetValue("[DELAY DO BEHAVIOR NAME]", out var value6))
			{
				foreach (object[] item11 in value6)
				{
					if (item11 == null || item11.Length < 2 || !(item11[0] is string text6) || (text6 != "ME" && !text6.StartsWith("CHECKUP", StringComparison.Ordinal)) || !(item11[1] is string key2) || !dictionary.TryGetValue(key2, out var value7))
					{
						continue;
					}
					foreach (int item12 in value7)
					{
						list3.Add((item12, false));
					}
				}
			}
			foreach (var (num4, flag3) in list3)
			{
				foreach (PvfToken[] item13 in Nested(array[num4], "[MOVE MAP]"))
				{
					object[] array4 = One(Sections(item13), "[POS]");
					if (array4 == null || array4.Length != 5)
					{
						continue;
					}
					object obj = array4[0];
					if (!(obj is int))
					{
						continue;
					}
					int x = (int)obj;
					obj = array4[1];
					if (!(obj is int))
					{
						continue;
					}
					int y = (int)obj;
					if (!(array4[4] is int num5) || (num5 != 0 && num5 != -1) || x < 0 || x > 255 || y < 0 || y > 255 || (x == map.Prefix[0] && y == map.Prefix[1]))
					{
						continue;
					}
					QuestAdventureRoom questAdventureRoom = null;
					for (int l = 0; l < rooms.Count; l++)
					{
						if (rooms[l].Map.Prefix[0] == x && rooms[l].Map.Prefix[1] == y)
						{
							questAdventureRoom = rooms[l];
							break;
						}
					}
					if (questAdventureRoom == null)
					{
						continue;
					}
					bool flag4 = room.WarpTargets.Any((int[] w) => w.Length == 2 && w[0] == x && w[1] == y);
					int k = x - map.Prefix[0];
					int num6 = y - map.Prefix[1];
					(int, int) tuple2;
					switch (k)
					{
					case -1:
						if (num6 != 0)
						{
							goto default;
						}
						tuple2 = (4, 1);
						break;
					case 1:
						if (num6 != 0)
						{
							goto default;
						}
						tuple2 = (1, 4);
						break;
					case 0:
						if (num6 != -1)
						{
							if (num6 != 1)
							{
								goto default;
							}
							tuple2 = (8, 2);
							break;
						}
						tuple2 = (2, 8);
						break;
					default:
						tuple2 = (0, 0);
						break;
					}
					(int, int) tuple3 = tuple2;
					int item3 = tuple3.Item1;
					int item4 = tuple3.Item2;
					bool flag5 = item3 != 0 && (room.Doors & item3) != 0 && (questAdventureRoom.Doors & item4) != 0;
					if (!flag4 && !flag5)
					{
						continue;
					}
					short num9;
					short num10;
					bool flag6;
					if (array4[2] is int num7 && array4[3] is int num8 && num7 >= 0 && num7 <= 32767 && num8 >= 0 && num8 <= 32767)
					{
						num9 = (short)num7;
						num10 = (short)num8;
						flag6 = false;
					}
					else
					{
						if ((!(array4[2] is string) && !(array4[2] is int) && !(array4[2] is float)) || (!(array4[3] is string) && !(array4[3] is int) && !(array4[3] is float)))
						{
							continue;
						}
						num9 = 0;
						num10 = 0;
						flag6 = true;
					}
					bool flag7 = (allowAutoMovieEnd & flag4 & flag3) && !flag6 && num5 == 0 && Has(item13, "[IS FORCE]") && Has(item13, "[IS IGNORE STATE CHECK]");
					bool flag8 = !flag2 && !hashSet.Contains(num) && room.ClearSignalEntities.Length == 0;
					(int, byte, byte, short, short) key3 = checked((num, (byte)x, (byte)y, num9, num10));
					if (dictionary2.TryGetValue(key3, out var value8))
					{
						dictionary2[key3] = value8 with
						{
							AutoWarpOnMovieEnd = (value8.AutoWarpOnMovieEnd | flag7),
							AllowsLiveEnemy = (value8.AllowsLiveEnemy | flag8),
							UseClientPlacement = (value8.UseClientPlacement | flag6)
						};
					}
					else
					{
						dictionary2[key3] = new QuestMovieWarp(num, new QuestAutoMove(key3.Item2, key3.Item3, num9, num10), flag7, flag8, flag6);
					}
				}
			}
		}
		if (dictionary2.Count == 0)
		{
			return room;
		}
		return room with
		{
			MovieWarps = (from w in dictionary2.Values
				orderby w.Scene, w.Target.X, w.Target.Y, w.Target.PositionX, w.Target.PositionY
				select w).ToArray()
		};
	}

	private bool CinematicsDestroyAllBlockingMonsters(int map, (int Id, PvfToken[][] Chain)[] exitChains)
	{
		if (exitChains.Length == 0)
		{
			return false;
		}
		Actors actors = ActorsOf(Read(PathFor("map", map)), 1, 1, story: true);
		byte[][] blocking = actors.Records.Where((byte[] r) => !actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))).ToArray();
		if (blocking.Length == 0)
		{
			return false;
		}
		for (int num = 0; num < exitChains.Length; num++)
		{
			PvfToken[][] item = exitChains[num].Chain;
			HashSet<ushort> destroyed = new HashSet<ushort>();
			foreach (PvfToken[] item2 in from b in item.SelectMany((PvfToken[] c) => Nested(c, "[BEHAVIOR]"))
				where Has(b, "[DESTROY]")
				select b)
			{
				foreach (PvfToken[] item3 in Nested(item2, "[ACTOR]"))
				{
					Collect(item3);
				}
			}
			if (destroyed.Count < blocking.Length)
			{
				return false;
			}
			void Collect(PvfToken[] actor)
			{
				PvfToken[][] array = Nested(actor, "[GROUP INFO]").ToArray();
				if (array.Length != 0)
				{
					for (int i = 0; i < array.Length; i++)
					{
						foreach (PvfToken[] item4 in Nested(array[i], "[ACTOR]"))
						{
							Collect(item4);
						}
					}
				}
				else if (Value(actor, "[INDEX]") is int num2)
				{
					byte[][] array2 = blocking;
					foreach (byte[] array3 in array2)
					{
						if ((Has(actor, "[MONSTER INDEX]") && BinaryPrimitives.ReadUInt32LittleEndian(array3.AsSpan(8)) == num2) || (Has(actor, "[MONSTER]") && BinaryPrimitives.ReadUInt32LittleEndian(array3.AsSpan(2)) == num2))
						{
							destroyed.Add(BinaryPrimitives.ReadUInt16LittleEndian(array3.AsSpan(6)));
						}
					}
				}
			}
		}
		return true;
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
		(HashSet<int>, HashSet<string>) tuple = SelectBehaviors(action, (PvfToken[] b) => BoundCinematics(b).Any(cinematicIds.Contains));
		HashSet<int> indices = tuple.Item1;
		HashSet<string> names = tuple.Item2;
		PvfToken[][] array = (from t in Nested(action, "[TRIGGER]")
			where TriggerInvokesBehavior(t, indices, names)
			select t).ToArray();
		if (array.Length != 0)
		{
			return array.All((PvfToken[] t) =>
			{
				Dictionary<string, List<object[]>> dictionary = Sections(t);
				List<object[]> value;
				List<object[]> value2;
				return (dictionary.TryGetValue("[COMPARE VAR]", out value) && value.Any((object[] r) => r != null && r.Length == 1 && r[0] is string text && text.Length > 0) && dictionary.TryGetValue("[==]", out value2) && value2.Any((object[] r) =>
				{
					if (r != null && r.Length == 1)
					{
						switch (r[0] as string)
						{
						default:
							if (r[0] is int num)
							{
								if (num != 0)
								{
									return num == 1;
								}
								return true;
							}
							return false;
						case "0":
						case "1":
							return true;
						}
					}
					return false;
				})) ? true : false;
			});
		}
		return false;
	}

	private Edge MonsterTriggeredVisit(int map)
	{
		(int, PvfToken[])[] array = (Cinematics.GetValueOrDefault(map) ?? new List<(int, PvfToken[])>()).Where(((int Id, PvfToken[] Tokens) c) => Nested(c.Tokens, "[CHANGE MAP]").Any()).ToArray();
		if (array.Length == 0)
		{
			return new Edge(Exists: false, Array.Empty<short>(), Array.Empty<uint>(), Live: false);
		}
		Actors actors = ActorsOf(Read(PathFor("map", map)), 1, 1, story: true);
		byte[][] monsters = actors.Records.Where((byte[] r) =>
		{
			byte b = r[13];
			return (b != 5 && (uint)(b - 7) > 1u) || 1 == 0;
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
			HashSet<ushort> destroyed = new HashSet<ushort>();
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
							flag = (b != 5 && b != 8) || 1 == 0;
						}
						if (flag && actors.NonBlocking.Contains(num3))
						{
							destroyed.Add(num3);
						}
					}
				}
			}
		}
		if (groups.Count > 0 && groups.All((ushort[] g) => g.SequenceEqual(groups[0])))
		{
			return groups[0];
		}
		return (from r in actors.Records.Where((byte[] r) =>
			{
				bool flag = actors.NonBlocking.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)));
				if (flag)
				{
					byte b = r[13];
					flag = (b != 5 && b != 8) || 1 == 0;
				}
				return flag && TimedActor(BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)));
			})
			select BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToArray();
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
		bool flag3;
		while (true)
		{
			PvfToken[][] behaviors;
			PvfToken[] array3;
			PvfToken pvfToken;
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
						bool flag = (timedActors[code] = true);
						flag3 = flag;
						flag3 = flag3;
						goto end_IL_007b;
					}
					object[] array2;
					if (Cn115CheckpointQuests.CapturedActor(code) || templates.ExperimentalCheckpointQuests)
					{
						array2 = Singular("[CHECK TIME EX]");
						if (array2 != null && array2.Length == 1 && array2[0] is int num2 && num2 > 0 && fields.TryGetValue("[DO BEHAVIOR NAME]", out List<object[]> value4) && value4.Any((object[] c) =>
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
							bool flag = (timedActors[code] = true);
							flag3 = flag;
							goto end_IL_007b;
						}
					}
					if (!fields.TryGetValue("[DO BEHAVIOR]", out List<object[]> value5) || !value5.Any((object[] c) => c != null && c.Length == 2 && c[0] is string text3 && text3 == "ME" && c[1] is int index && destroys(index)))
					{
						continue;
					}
					array2 = Singular("[CHECK TIME]");
					if (array2 != null && array2.Length == 1 && array2[0] is int num3 && num3 > 0)
					{
						bool flag = (timedActors[code] = true);
						flag3 = flag;
						goto end_IL_007b;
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
							bool flag = (timedActors[code] = true);
							flag3 = flag;
							goto end_IL_007b;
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
			end_IL_007b:
			break;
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
		return flag3;
	}

	private QuestAdventureProfile Tournament(int dungeon, int maze, QuestRule rule, ushort quest, int basis, PvfToken[] dungeonTokens, Cn110TournamentAdmission? admission = null)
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
						if (array != null && array.Length == 1 && array[0] is int num && num == dungeon && (admission != null || !dictionary.ContainsKey("[tournament clear reward exp]")))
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
									if (array == null || array.Length != 1 || !(array[0] is int num8) || num8 < 0 || !dictionary2.TryGetValue("[tournament start area]", out var value) || value.Count != 2 || value.Any((object[] s) =>
									{
										if (s.Length == 4)
										{
											object obj2 = s[0];
											if (obj2 is int)
											{
												return (int)obj2 != 1;
											}
											return true;
										}
										return true;
									}))
									{
										throw Bad("Invalid tournament spawn/reward policy");
									}
									object[] array4 = value.Single((object[] s) =>
									{
										object obj2 = s[3];
										return obj2 is int && (int)obj2 == 1;
									});
									QuestTournament questTournament = new QuestTournament(list.ToArray(), list2.ToArray(), (uint)num8, checked((short)(int)array4[1]), checked((short)(int)array4[2]), admission);
									Cell cell = new Cell(0, 0, rule.Target, 0);
									int sequence = 1;
									PvfAdventureEnvelope envelope = ((quest == 0) ? templates.Ordinary : templates.Quest);
									QuestAdventureRoom questAdventureRoom = Room(cell, rule.Target, basis, ref sequence, story: true, envelope);
									Maze maze2 = new Maze((0, 0), (0, 0), new Cell[1] { cell });
									int minimum = rule.Minimum;
									ushort quest2 = quest;
									QuestAdventureRoom[] rooms = new QuestAdventureRoom[1] { questAdventureRoom };
									QuestAdventureProfile questAdventureProfile = Profile(dungeon, maze, maze2, basis, minimum, quest2, rooms, envelope) with
									{
										Tournament = questTournament,
										ObjectiveMap = (uint)rule.Target,
										ClearMap = (uint)rule.Target,
										DisableCardReward = true,
										NoClearGold = true,
										NoFatigue = dictionary.ContainsKey("[no fatigue]"),
										AutoRevivalDungeon = dictionary.ContainsKey("[auto revival dungeon]"),
										DisableDrop = dictionary.ContainsKey("[disable drop item]"),
										DisableExperience = dictionary.ContainsKey("[disable exp]"),
										EntryDifficulties = ((!(admission != null)) ? Cn115DungeonDifficulty.StorySlots(PvfDocuments.Sections(content.Documents.Tokens(PathFor("dungeon", dungeon))), rule.Difficulty) : new byte[1] { checked((byte)rule.Difficulty) })
									};
									return new QuestTournamentRun(questTournament, basis, new Random(0)).Populate(questAdventureProfile).SelectDifficulty(questAdventureProfile.EntryDifficulties[0]);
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
				if (!Nested(item, "[TRIGGER]").Any((PvfToken[] t) =>
				{
					Dictionary<string, List<object[]>> fields2 = Sections(t);
					object[] array3 = One(fields2, "[DO BEHAVIOR]");
					if (array3 != null && array3.Length == 2 && array3[0] is string text2 && text2 == "CHECKUP OBJECT" && array3[1] is int num2 && num2 >= 0 && num2 < behaviors.Length)
					{
						PvfToken[] array4 = behaviors[num2];
						if (array4 != null && array4.Length == 1 && !(array4[0].Text != "[DESTROY]"))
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
										return Sections(targetAction).GetValueOrDefault("[UPDATE VAR]", new List<object[]>()).Any((object[] row) =>
										{
											if (row != null && row.Length == 3)
											{
												object obj3 = row[0];
												string name = obj3 as string;
												if (name != null && row[1] is string text4 && row[2] is string text5 && text4 == variable && text5 == variable + " + 1")
												{
													return Nested(targetAction, "[TRIGGER]").Any((PvfToken[] start) =>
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
			if (obj is int && (int)obj == 1 && array.Length != 0 && !array.Any((PvfToken[] s) =>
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
			return new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope) with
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
		QuestAdventureRoom[] array3 = (from c in maze.Cells.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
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
		return Profile(rule.Dungeon, index, maze, rule.BasisLevel, rule.MinimumLevel, 0, array3, envelope) with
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
		foreach (Cell item in maze.Cells.OrderBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) boss = maze.Boss;
			return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
		}))
		{
			QuestAdventureRoom questAdventureRoom = Room(item, item.Map, basis, ref sequence, story: true, envelope) with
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
				list2.Add(Room(item, palace.IntroMap, basis, ref sequence, story: true, envelope) with
				{
					BakalStartArea = PvfSpecialFields.Integers(Read(PathFor("map", palace.IntroMap)), "dungeon start area")
				});
			}
			list.Add(questAdventureRoom with
			{
				Layers = list2.ToArray()
			});
		}
		QuestAdventureProfile questAdventureProfile = Profile(destination.Dungeon, destination.Maze, maze, basis, minimum, 0, list.ToArray(), envelope) with
		{
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			ClearMap = ((destination.Dungeon == palace.FinaleDungeon) ? checked((uint)maze.Cells.Single((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			}).Map) : 0u)
		};
		int huntMonster;
		if (array3 != null && array3.Length == 2 && array3[0] is int num3)
		{
			object obj2 = array3[1];
			if (obj2 is int && (int)obj2 == 1)
			{
				huntMonster = (int)checked((uint)num3);
				goto IL_0492;
			}
		}
		huntMonster = 0;
		goto IL_0492;
		IL_0492:
		questAdventureProfile.HuntMonster = (uint)huntMonster;
		questAdventureProfile.BakalLayout = new PvfBakalLayout(bakalGraph.Arenas, bakalGraph.MechanicRoutes, bakalGraph.MapPhases);
		return questAdventureProfile;
	}

	internal static BakalGraph BakalMazeOf(PvfToken[] block, int startX, int startY, Func<int, IReadOnlyList<PvfToken>> readMap)
	{
		Dictionary<string, List<object[]>> fields = Sections(block);
		object[] array = One(fields, "[size]");
		int width = 0;
		int num = 0;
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
					goto IL_0064;
				}
			}
		}
		num2 = 0;
		goto IL_0064;
		IL_0064:
		bool flag = num2 == 0;
		if (!flag)
		{
			flag = ((width < 1 || width > 256) ? true : false);
		}
		bool flag2 = flag;
		if (!flag2)
		{
			flag2 = ((num < 1 || num > 256) ? true : false);
		}
		if (!flag2)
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
					if (array2.Length > num || array2.Any((string s) => s.Length % 2 != 0 || s.Length > width * 2 || Enumerable.Range(0, s.Length / 2).Any((int i) =>
					{
						bool flag3 = s[2 * i] != s[2 * i + 1];
						if (!flag3)
						{
							char c = s[2 * i];
							flag3 = ((c < 'A' || c > 'P') ? true : false);
						}
						return flag3;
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
							flag2 = true;
							break;
						default:
							flag2 = false;
							break;
						}
						if (!flag2 || list.Count != 3 || !cells.TryAdd((num4, num5), new Cell(num4, num5, list[2], array2[num5][num4 * 2] - 65)))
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
					if ((a.Doors & 1) != 0)
					{
						return (b.Doors & 4) != 0;
					}
					return false;
				}
				break;
			case -1:
				if (num14 == 0)
				{
					if ((a.Doors & 4) != 0)
					{
						return (b.Doors & 1) != 0;
					}
					return false;
				}
				break;
			case 0:
				switch (num14)
				{
				case -1:
					if ((a.Doors & 2) != 0)
					{
						return (b.Doors & 8) != 0;
					}
					return false;
				case 1:
					if ((a.Doors & 8) != 0)
					{
						return (b.Doors & 2) != 0;
					}
					return false;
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
		QuestAdventureRoom[] array2 = (from c in array.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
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
				array2[num] = array2[num] with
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
		QuestAdventureRoom questAdventureRoom = array2.Single((QuestAdventureRoom r) =>
		{
			byte b = r.Map.Prefix[0];
			byte b2 = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return b == boss.Item1 && b2 == boss.Item2;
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
		return new PvfCastleProfile((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, array2, envelope) with
		{
			Graph = true,
			EntryDifficulties = rules.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			ExcludeGoldDrop = dictionary.ContainsKey("[exclude gold drop]"),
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
		if (array2.Any((QuestAdventureRoom r) => r.Layers.Length != 0 || r.WarpTargets.Length != 0) || !array2[^1].Map.Records.Any((byte[] r) =>
		{
			byte b = r[13];
			return (b == 3 || b == 8) ? true : false;
		}))
		{
			throw Bad("Dazzlement authored hostile boss/rooms");
		}
		return new PvfLegacyRaidScene(Profile(rule.Dungeon, 0, new Maze((0, 0), (rule.Maps.Length - 1, 0), array), rule.BasisLevel, rule.Level, 0, array2, envelope) with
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
					bool flag;
					if (item.Y != 11)
					{
						if (records.Length != 1)
						{
							goto IL_0225;
						}
						flag = BinaryPrimitives.ReadUInt32LittleEndian(records[0].AsSpan(8)) != 1;
					}
					else
					{
						flag = records.Length != 0;
					}
					if (!flag)
					{
						if (item.Y != 11)
						{
							int num = Math.Max(1, stage);
							byte[] array = records[0].ToArray();
							BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), (uint)(bonus ? rules.BonusMonster : rules.Monsters[unchecked(checked(num - 1) % rules.Monsters.Length)]));
							array[12] = (byte)rules.BasisLevel;
							array[13] = unchecked((byte)((!bonus) ? rules.Ranks[(num - 1) % rules.Ranks.Length] : 0));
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
				goto IL_0225;
				IL_0225:
				throw Bad("Grave dynamic room template changed");
			}
			Maze maze = new Maze((current.X, current.Y), (0, 0), rules.Cells.Select((PvfGraveCatalog.Cell c) => new Cell(c.X, c.Y, c.Map, c.Doors)).ToArray());
			return new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope) with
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
		return new PvfLegacyRaidScene(Profile(dungeon, 0, maze, basisLevel, level, 0, rooms, envelope) with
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
			if (!questConnection.HasValue || questConnection.GetValueOrDefault() == 0 || false || array.Length < 2 || array[1] != questConnection)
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
			(string, int)[] array5 = new (string, int)[2]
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
		foreach (Cell item2 in maze.Cells.OrderBy((Cell c) =>
		{
			(int, int) key2 = c.Key;
			(int, int) start = maze.Start;
			return key2.Item1 != start.Item1 || key2.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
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
					byte[][] records;
					int num6;
					StartMapCn115.Body body;
					checked
					{
						BinaryPrimitives.WriteUInt16LittleEndian(array7.AsSpan(6), (ushort)sequence++);
						BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(8), (uint)num);
						array7[12] = (byte)num4;
						array7[13] = 3;
						BinaryPrimitives.WriteUInt32LittleEndian(array7.AsSpan(17), 100u);
						questAdventureRoom2 = questAdventureRoom with { };
						body = questAdventureRoom.Map with { };
						records = questAdventureRoom.Map.Records;
						num6 = 0;
					}
					byte[][] array8 = new byte[1 + records.Length][];
					ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(records);
					readOnlySpan.CopyTo(new Span<byte[]>(array8).Slice(num6, readOnlySpan.Length));
					num6 += readOnlySpan.Length;
					array8[num6] = array7;
					body = body with
					{
						Records = array8
					};
					questAdventureRoom = questAdventureRoom2 with
					{
						BodyHex = Convert.ToHexString(StartMapCn115.Build(body, questAdventureRoom.Compressed))
					};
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
		decimal num8;
		if (readOnlyList2.Count != 0)
		{
			if (readOnlyList2.Count != 1)
			{
				throw Bad("Invalid special dungeon experience weight");
			}
			num8 = PvfDungeonExperience.Number(readOnlyList2[0]);
		}
		else
		{
			num8 = 1m;
		}
		decimal experienceWeight = num8;
		return new PvfLegacyRaidScene(checked((Profile(dungeon, index, maze, num4, minimum, questConnection.GetValueOrDefault(), list.ToArray(), envelope) with
		{
			Graph = true,
			EntryDifficulties = new byte[1] { (byte)num5 },
			QuestOnlyEntry = questConnection.HasValue,
			DisableDrop = Flag("[disable drop item]"),
			DisableExperience = Flag("[disable exp]"),
			ExcludeGoldDrop = Flag("[exclude gold drop]"),
			ExperienceWeight = experienceWeight,
			DisableCardReward = Flag("[disable clear reward]"),
			NoClearGold = (Flag("[disable clear gold reward]") || Flag("[disable clear reward]")),
			ClearMap = list.Single((QuestAdventureRoom r) =>
			{
				byte b = r.Map.Prefix[0];
				byte b2 = r.Map.Prefix[1];
				(int, int) boss2 = maze.Boss;
				return b == boss2.Item1 && b2 == boss2.Item2;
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
		(string, int)[] array = new (string, int)[5]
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
		int num3 = num;
		return (byte)(num3 | (PvfSpecialFields.OptionalInteger(source, "keep buff and summons") switch
		{
			1 => (byte)4, 
			2 => (byte)128, 
			_ => (byte)0, 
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
		int num3 = 0;
		int num4 = 0;
		int basis;
		int boss;
		int num7;
		if (array4 != null && array4.Length == 1)
		{
			object obj = array4[0];
			if (obj is int)
			{
				basis = (int)obj;
				array4 = One(fields, "[minimum required level]");
				if (array4 != null && array4.Length == 1 && array4[0] is int num5)
				{
					num3 = num5;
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
								if (array4 != null && array4.Length == 1 && array4[0] is int num6 && num6 >= 0 && num > 0)
								{
									num4 = num6;
									if (stage.Dungeon == 100003879)
									{
										array4 = One(fields, "[dungeon type]");
										if (array4 != null && array4.Length == 1 && array4[0] is string text && text == "forest of awakening normal")
										{
											num7 = (One(fields2, "[start map]").SequenceEqual(One(fields2, "[boss map]"), null) ? 1 : 0);
											goto IL_0464;
										}
									}
									num7 = 0;
									goto IL_0464;
								}
							}
						}
					}
				}
			}
		}
		throw Bad("Legion battle rules differ from the current COS/DGN");
		IL_0464:
		bool flag2 = (byte)num7 != 0;
		Maze maze = MazeOf(array[array2[0]..], flag2 | flag, (definition.Name == "Dimension Cloister") ? Warps(array) : null);
		int sequence = 1;
		QuestAdventureRoom[] array5 = (from cell in maze.Cells.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) boss3 = maze.Boss;
				return key.Item1 == boss3.Item1 && key.Item2 == boss3.Item2;
			})
			select Room(cell, cell.Map, basis, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom[] array6 = (from r in array5.SelectMany((QuestAdventureRoom r) => r.Scenes)
			where r.Map.Records.Any((byte[] a) => BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8)) == boss && a[13] == 3)
			select r).ToArray();
		PvfLegionStageProfile.PhaseRecoveryRule phaseRecovery = PvfLegionPhaseRecovery.Read(content, definition, stage, array);
		if (definition.Name == "Venus Legion")
		{
			array4 = One(fields, "[player revive when phase change tag max count]");
			if (array4 != null && array4.Length == 1)
			{
				object obj3 = array4[0];
				if (obj3 is int && (int)obj3 == 1)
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
					goto IL_06f2;
				}
			}
			throw Bad("Venus phase recovery requires its authored single tag");
		}
		goto IL_06f2;
		IL_03d2:
		QuestAdventureProfile profile;
		int boss2;
		uint mapId;
		int num8;
		int num9;
		PvfLegionStageProfile.DynamicMonster[] dynamicMonsters;
		Dictionary<uint, long> baseMonsterHp = CollectLegionBaseMonsterHp(profile, dynamicMonsters, (uint)boss2);
		PvfLegionStageProfile pvfLegionStageProfile = new PvfLegionStageProfile(profile, (uint)boss2, mapId, (byte)num8 != 0, (byte)num9 != 0, num4, num)
		{
			DynamicMonsters = dynamicMonsters,
			PhaseRecovery = phaseRecovery,
			BaseMonsterHp = baseMonsterHp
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
		pvfLegionStageProfile2.ContinuationPreservationMask = continuationPreservationMask;
		return pvfLegionStageProfile;
		IL_08fb:
		array4 = One(fields2, "[move map even enemy]");
		if (array4 != null && array4.Length == 1)
		{
			object obj4 = array4[0];
			if (obj4 is int)
			{
				num9 = (((int)obj4 == 1) ? 1 : 0);
				goto IL_03d2;
			}
		}
		num9 = 0;
		goto IL_03d2;
		IL_06f2:
		if ((object)phaseRecovery != null)
		{
			RegisterLegionPhaseRecoveryRates(checked((uint)stage.Dungeon), boss, phaseRecovery);
		}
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
			profile = Profile(stage.Dungeon, 0, maze, basis, num3, 0, array5, envelope) with
			{
				EntryDifficulties = Cn110ApocalypseScene.EntryDifficulties(definition),
				NoClearGold = true,
				DisableDrop = true,
				DisableExperience = true,
				DisableCardReward = true,
				Graph = true,
				HuntMonster = (uint)boss,
				ClearMap = array6[0].Map.MapId
			};
			boss2 = boss;
			mapId = array6[0].Map.MapId;
			array4 = One(fields2, "[individual map movement]");
			if (array4 != null && array4.Length == 1)
			{
				object obj5 = array4[0];
				if (obj5 is int)
				{
					num8 = (((int)obj5 == 1) ? 1 : 0);
					goto IL_08fb;
				}
			}
			num8 = 0;
			goto IL_08fb;
		}
		static ushort Rate(PvfToken t)
		{
			double num10;
			if (t.Kind != 2)
			{
				num10 = (t.IsInteger ? ((double)t.Bits) : double.NaN);
			}
			else
			{
				num10 = t.Single;
			}
			if (!double.IsFinite(num10) || num10 <= 0.0 || num10 > 100.0 || Math.Abs(num10 * 10.0 - Math.Round(num10 * 10.0)) > 1E-05)
			{
				throw Bad("Invalid authored Venus recovery rate");
			}
			return checked((ushort)Math.Round(num10 * 10.0));
		}
	}

	private Dictionary<uint, long> CollectLegionBaseMonsterHp(QuestAdventureProfile profile, PvfLegionStageProfile.DynamicMonster[] dynamicMonsters, uint bossCode)
	{
		HashSet<uint> codes = new HashSet<uint>();
		if (bossCode != 0)
		{
			codes.Add(bossCode);
		}
		foreach (QuestAdventureRoom room in profile.Rooms)
		{
			foreach (QuestAdventureRoom scene in room.Scenes)
			{
				foreach (byte[] rec in scene.Map.Records)
				{
					if (rec.Length >= 21 && BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(17)) != 0)
					{
						uint code = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8));
						if (code != 0)
						{
							codes.Add(code);
						}
					}
				}
			}
		}
		foreach (PvfLegionStageProfile.DynamicMonster dyn in dynamicMonsters)
		{
			if (dyn.Code != 0)
			{
				codes.Add(dyn.Code);
			}
		}
		Dictionary<uint, long> map = new Dictionary<uint, long>();
		IReadOnlyDictionary<int, string> monsterIndex = content.Documents.Index("monster");
		foreach (uint code in codes)
		{
			if (code > int.MaxValue || !monsterIndex.TryGetValue((int)code, out string? rel))
			{
				continue;
			}
			try
			{
				string path = content.Documents.Resolve("monster", rel);
				PvfToken[] tokens = Read(path);
				long hp = ParseMonsterBaseHpMax(tokens);
				if (hp > 0)
				{
					map[code] = hp;
				}
			}
			catch (Exception)
			{
			}
		}
		return map;
	}

	private static long ParseMonsterBaseHpMax(PvfToken[] tokens)
	{
		bool inAbilityCategory = false;
		for (int i = 0; i < tokens.Length; i++)
		{
			PvfToken tok = tokens[i];
			if (tok.Kind == 3)
			{
				if (string.Equals(tok.Text, "[ability category]", StringComparison.OrdinalIgnoreCase))
				{
					inAbilityCategory = true;
					continue;
				}
				if (string.Equals(tok.Text, "[/ability category]", StringComparison.OrdinalIgnoreCase))
				{
					inAbilityCategory = false;
					continue;
				}
				if (inAbilityCategory && string.Equals(tok.Text, "[HP MAX]", StringComparison.OrdinalIgnoreCase))
				{
					for (int j = i + 1; j < Math.Min(tokens.Length, i + 4); j++)
					{
						if (tokens[j].IsInteger && tokens[j].Bits > 0)
						{
							return tokens[j].Bits;
						}
						if (tokens[j].Kind == 2 && double.IsFinite(tokens[j].Single) && tokens[j].Single > 0.0)
						{
							return Math.Max(1L, (long)Math.Round(tokens[j].Single));
						}
					}
				}
			}
		}
		return 0L;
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
		QuestAdventureRoom[] array3 = (from c in maze.Cells.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, definition.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom final = array3.Single((QuestAdventureRoom r) =>
		{
			byte b = r.Map.Prefix[0];
			byte b2 = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return b == boss.Item1 && b2 == boss.Item2;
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
					goto IL_0304;
				}
			}
			throw Bad("Laboratory vehicle clear condition differs from its parts catalog");
		}
		array5 = (from r in final.Map.Records
			where r[13] == 3
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Distinct().ToArray();
		goto IL_0304;
		IL_0304:
		if (array5.Length == 0 || array5.Any((uint t) => !final.Map.Records.Any((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == t)))
		{
			throw Bad("Laboratory clear actor missing from authored boss room");
		}
		QuestAdventureProfile questAdventureProfile = Profile(definition.Dungeon, 0, maze, definition.BasisLevel, definition.MinimumLevel, 0, array3, envelope) with
		{
			Graph = true,
			EntryDifficulties = definition.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			ExcludeGoldDrop = dictionary.ContainsKey("[exclude gold drop]"),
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
		QuestAdventureRoom[] rooms = (from cell in maze.Cells.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(cell, cell.Map, basis, ref sequence, story: true, envelope)).ToArray();
		return Profile(dungeon, 0, maze, basis, minimum, 0, rooms, envelope) with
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
		return new PvfLegacyRaidScene(Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope) with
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
		foreach (Cell item3 in maze.Cells.OrderBy((Cell c) =>
		{
			(int, int) key2 = c.Key;
			(int, int) start = maze.Start;
			return key2.Item1 != start.Item1 || key2.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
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
			QuestAdventureProfile questAdventureProfile = Profile(floor.Dungeon, index, maze, floor.Level, catalog.MinimumLevel, 0, list3.ToArray(), envelope) with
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
			questAdventureProfile.ExperienceWeight = experienceWeight;
			questAdventureProfile.DisableCardReward = PvfSpecialFields.Integer(tokens, "reward card") == 0;
			questAdventureProfile.NoClearGold = PvfSpecialFields.Integer(tokens, "reward card") == 0;
			questAdventureProfile.ClearMap = list3.Single((QuestAdventureRoom r) =>
			{
				byte b = r.Map.Prefix[0];
				byte b2 = r.Map.Prefix[1];
				(int, int) boss2 = maze.Boss;
				return b == boss2.Item1 && b2 == boss2.Item2;
			}).Map.MapId;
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
		QuestAdventureRoom[] array2 = (from c in array.OrderBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) start = maze.Start;
				return key.Item1 != start.Item1 || key.Item2 != start.Item2;
			}).ThenBy((Cell c) =>
			{
				(int, int) key = c.Key;
				(int, int) boss = maze.Boss;
				return key.Item1 == boss.Item1 && key.Item2 == boss.Item2;
			})
			select Room(c, c.Map, rules.BasisLevel, ref sequence, story: false, envelope)).ToArray();
		QuestAdventureRoom questAdventureRoom = array2.Single((QuestAdventureRoom r) =>
		{
			byte b = r.Map.Prefix[0];
			byte b2 = r.Map.Prefix[1];
			(int, int) boss = maze.Boss;
			return b == boss.Item1 && b2 == boss.Item2;
		});
		uint[] array3 = (from r in questAdventureRoom.Map.Records
			where r[13] == 3
			select BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8))).Distinct().ToArray();
		if (array3.Length == 0)
		{
			throw Bad("Seon final boss actor missing");
		}
		Dictionary<string, List<object[]>> dictionary = Sections(Read(rules.DungeonPath));
		return new PvfSeonProfile((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, array2, envelope) with
		{
			Graph = true,
			EntryDifficulties = rules.Difficulties.Select((int d) => checked((byte)d)).ToArray(),
			DisableDrop = dictionary.ContainsKey("[disable drop item]"),
			DisableExperience = dictionary.ContainsKey("[disable exp]"),
			ExcludeGoldDrop = dictionary.ContainsKey("[exclude gold drop]"),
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
		foreach (PvfSpiritHeavenCatalog.Cell item in rules.Cells.OrderBy((PvfSpiritHeavenCatalog.Cell c) =>
		{
			int x = c.X;
			int y = c.Y;
			int num7 = rules.Start[0];
			int num8 = rules.Start[1];
			return x != num7 || y != num8;
		}).ThenBy((PvfSpiritHeavenCatalog.Cell c) => c.Y).ThenBy((PvfSpiritHeavenCatalog.Cell c) => c.X))
		{
			bool flag = item.X == rules.Start[0] && item.Y == rules.Start[1];
			int num6 = item.Y * 5 + item.X;
			array4[num6] = (flag ? new SpiritHeavenCn115.Cell(0u, 0, 0u, 0u) : checked(new SpiritHeavenCn115.Cell((uint)array[num5], array2[num5], (uint)array3[(array2[num5] != 0) ? 1u : 0u], 0u)));
			QuestAdventureRoom questAdventureRoom = Room(new Cell(item.X, item.Y, item.Map, item.Doors), item.Map, rules.BasisLevel, ref sequence, story: true, envelope);
			byte[][] records = questAdventureRoom.Map.Records;
			bool flag2;
			if (!flag)
			{
				if (records.Length != 1 || BinaryPrimitives.ReadUInt32LittleEndian(records[0].AsSpan(8)) != 1)
				{
					goto IL_036b;
				}
				flag2 = questAdventureRoom.NonBlockingEntities.Length != 0;
			}
			else
			{
				flag2 = records.Length != 0;
			}
			if (!flag2)
			{
				if (!flag)
				{
					byte[] array5 = records[0].ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(8), array4[num6].Monster);
					array5[12] = checked((byte)rules.BasisLevel);
					byte[] array6 = array5;
					array6[13] = array4[num6].Kind switch
					{
						2 => (byte)3, 
						1 => (byte)2, 
						_ => (byte)0, 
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
			goto IL_036b;
			IL_036b:
			throw Bad("Spirit Heaven dynamic template changed");
		}
		Maze maze = new Maze((rules.Start[0], rules.Start[1]), (rules.Boss[0], rules.Boss[1]), rules.Cells.Select((PvfSpiritHeavenCatalog.Cell c) => new Cell(c.X, c.Y, c.Map, c.Doors)).ToArray());
		return new SpiritHeavenScene(new PvfLegacyRaidScene((Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.Level, 0, list.ToArray(), envelope) with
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
		Cell[] array = rules.Maps.Where((KeyValuePair<PvfTotalWarCatalog.Cell, int> p) =>
		{
			IReadOnlyList<string> layout = rules.Layout;
			KeyValuePair<PvfTotalWarCatalog.Cell, int> keyValuePair = p;
			int num3 = keyValuePair.Key.Y * 7;
			keyValuePair = p;
			if (!(layout[num3 + keyValuePair.Key.X] != "."))
			{
				keyValuePair = p;
				return keyValuePair.Key == rules.Result;
			}
			return true;
		}).Select((KeyValuePair<PvfTotalWarCatalog.Cell, int> p) =>
		{
			KeyValuePair<PvfTotalWarCatalog.Cell, int> keyValuePair = p;
			int x = keyValuePair.Key.X;
			keyValuePair = p;
			int y = keyValuePair.Key.Y;
			TotalWarBattlefield totalWarBattlefield = field;
			keyValuePair = p;
			int map2 = totalWarBattlefield.Map(keyValuePair.Key);
			IReadOnlyDictionary<PvfTotalWarCatalog.Cell, int> doors = rules.Doors;
			keyValuePair = p;
			return new Cell(x, y, map2, doors[keyValuePair.Key]);
		}).ToArray();
		Maze maze = new Maze((rules.Start.X, rules.Start.Y), (rules.Result.X, rules.Result.Y), array);
		int sequence = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		foreach (Cell item in array.OrderBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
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
		return Profile(rules.Dungeon, 0, maze, rules.BasisLevel, rules.MinimumLevel, 0, list.ToArray(), envelope) with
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
		Cell[] array2 = maze.Cells.Select((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) boss2 = maze.Boss;
			return (key.Item1 == boss2.Item1 && key.Item2 == boss2.Item2) ? c with
			{
				Map = map,
				Alternatives = Array.Empty<int>()
			} : c;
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
		foreach (Cell item2 in array2.OrderBy((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) start = maze.Start;
			return key.Item1 != start.Item1 || key.Item2 != start.Item2;
		}).ThenBy((Cell c) =>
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
		QuestAdventureProfile questAdventureProfile2 = questAdventureProfile with
		{
			Graph = true,
			ClearMap = (uint)map,
			HuntMonster = (uint)rules.ClearActor
		};
		if (readOnlyList.Count != 1)
		{
			throw Bad("Wisdom experience weight");
		}
		questAdventureProfile2.ExperienceWeight = PvfDungeonExperience.Number(readOnlyList[0]);
		questAdventureProfile2.EntryDifficulties = rules.Difficulties;
		questAdventureProfile2.NoFatigue = true;
		questAdventureProfile2.NoClearGold = true;
		questAdventureProfile2.DisableCardReward = true;
		return questAdventureProfile2 with
		{
			InfoHex = Convert.ToHexString(ArbitratorCn115.EntryInfo(Convert.FromHexString(questAdventureProfile.InfoHex), rules.X, rules.Y))
		};
	}
}
