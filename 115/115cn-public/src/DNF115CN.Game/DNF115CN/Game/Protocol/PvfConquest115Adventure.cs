using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

internal sealed partial class PvfAdventureBuilder
{
	internal QuestAdventureProfile BuildApostateCastle(PvfApostateCastleCatalog rule, int mazeIndex, PvfAdventureEnvelope envelope)
	{
		PvfApostateCastleCatalog.Maze selected = rule.Mazes.SingleOrDefault(m => m.Index == mazeIndex)
			?? throw Bad("Unknown Castle of the Apostate maze");
		PvfToken[] tokens = Read(PvfApostateCastleCatalog.DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeIndex < 0 || mazeIndex >= mazeStarts.Length)
		{
			throw Bad("Invalid Castle of the Apostate maze index");
		}
		PvfToken[] slice = tokens[mazeStarts[mazeIndex]..(mazeIndex + 1 < mazeStarts.Length ? mazeStarts[mazeIndex + 1] : tokens.Length)];
		int startIdx = Array.FindIndex(
			PvfSpecialFields.Integers(slice, "start map").Chunk(2).ToArray(),
			pair => pair.Length == 2 && pair[0] == selected.Start.X && pair[1] == selected.Start.Y);
		if (startIdx < 0)
		{
			throw Bad("Castle of the Apostate default entrance absent from start list");
		}
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), startIdx);
		int sequence = 1;
		QuestAdventureRoom[] rooms = maze.Cells
			.OrderBy(c => c.Key != maze.Start)
			.ThenBy(c => c.Key == maze.Boss)
			.Select(c => Room(c, c.Map, rule.BasisLevel, ref sequence, story: false, envelope))
			.ToArray();
		QuestAdventureRoom[] bossRooms = rooms
			.Where(r => r.Map.Records.Any(rec =>
				BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == (uint)rule.BossMonster && rec[13] == 3))
			.ToArray();
		if (bossRooms.Length != 1 || bossRooms[0].Map.Prefix[0] != selected.Boss.X || bossRooms[0].Map.Prefix[1] != selected.Boss.Y)
		{
			throw Bad("Castle of the Apostate boss placement mismatch");
		}
		return Profile(rule.Dungeon, mazeIndex, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms, envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = false,
			Graph = true,
			HuntMonster = checked((uint)rule.BossMonster),
			ClearMap = bossRooms[0].Map.MapId
		};
	}

	internal QuestAdventureProfile BuildFinalTrialFloor(
		PvfFinalTrialCatalog rule,
		int floorIndex,
		uint? bossMonsterId,
		PvfAdventureEnvelope envelope)
	{
		if (floorIndex < 0 || floorIndex >= rule.FloorDungeons.Length)
		{
			throw Bad("Invalid Final Trial floor index");
		}
		int dungeonId = rule.FloorDungeons[floorIndex];
		PvfToken[] tokens = Read(rule.FloorDungeonPaths[floorIndex]);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Final Trial floor missing maze info");
		}
		PvfToken[] slice = tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)];
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			QuestAdventureRoom room = Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope);
			if (floorIndex > 0 && bossMonsterId.HasValue && cell.Key == maze.Boss)
			{
				StartMapCn115.Body map = room.Map;
				List<byte[]> records = map.Records.ToList();
				bool alreadyPresent = records.Any(r => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == bossMonsterId.Value);
				if (!alreadyPresent)
				{
					// Event positions use 10000 + index, not static monster slot 0.
					int[] positions = PvfSpecialFields.Integers(Read(PathFor("map", cell.Map)), "event monster position");
					if (positions.Length < 3 || positions.Length % 3 != 0)
					{
						throw Bad($"Final Trial map {cell.Map} missing event boss position");
					}
					byte[] bossRecord = new byte[StartMapCn115.RecordSize];
					BinaryPrimitives.WriteUInt32LittleEndian(bossRecord.AsSpan(2), 10000u);
					BinaryPrimitives.WriteUInt16LittleEndian(bossRecord.AsSpan(6), checked((ushort)sequence++));
					BinaryPrimitives.WriteUInt32LittleEndian(bossRecord.AsSpan(8), bossMonsterId.Value);
					bossRecord[12] = checked((byte)rule.BasisLevel);
					bossRecord[13] = 3; // boss grade
					bossRecord[15] = 0; // visible
					BinaryPrimitives.WriteUInt32LittleEndian(bossRecord.AsSpan(17), 100u); // enemy team
					records.Add(bossRecord);
				}
				room = room with
				{
					Compressed = true,
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with { Records = records.ToArray() }, compressed: true))
				};
			}
			rooms.Add(room);
		}
		QuestAdventureRoom clearRoom = rooms[^1];
		return Profile(dungeonId, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = floorIndex < 4,
			AutoRevivalDungeon = true,
			Graph = true,
			ContinuationPreservationMask = AuthoredContinuationMask(tokens),
			HuntMonster = floorIndex > 0 ? (bossMonsterId ?? 0u) : 0u,
			ClearMap = clearRoom.Map.MapId
		};
	}

	internal QuestAdventureProfile BuildZodiacLibrary(
		PvfZodiacLibraryCatalog rule,
		IReadOnlyList<uint> namedMonsters,
		PvfAdventureEnvelope envelope)
	{
		if (namedMonsters.Count != rule.NamedPositions.Length)
		{
			throw Bad("Zodiac Library requires 3 named monsters");
		}
		PvfToken[] tokens = Read(PvfZodiacLibraryCatalog.DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Zodiac Library missing maze info");
		}
		PvfToken[] slice = tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)];
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			QuestAdventureRoom room = Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope);
			int namedIdx = Array.FindIndex(rule.NamedPositions, p => p.X == cell.Key.Item1 && p.Y == cell.Key.Item2);
			if (namedIdx >= 0)
			{
				uint eliteId = namedMonsters[namedIdx];
				StartMapCn115.Body map = room.Map;
				List<byte[]> records = map.Records.ToList();
				if (!records.Any(r => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == eliteId))
				{
					int[] positions = PvfSpecialFields.Integers(Read(PathFor("map", cell.Map)), "event monster position");
					if (positions.Length < 3 || positions.Length % 3 != 0)
					{
						throw Bad($"Zodiac Library map {cell.Map} missing event monster position");
					}
					byte[] eliteRecord = new byte[StartMapCn115.RecordSize];
					BinaryPrimitives.WriteUInt32LittleEndian(eliteRecord.AsSpan(2), 10000u);
					BinaryPrimitives.WriteUInt16LittleEndian(eliteRecord.AsSpan(6), checked((ushort)sequence++));
					BinaryPrimitives.WriteUInt32LittleEndian(eliteRecord.AsSpan(8), eliteId);
					eliteRecord[12] = checked((byte)rule.BasisLevel);
					eliteRecord[13] = 2; // named grade
					eliteRecord[15] = 0; // visible
					BinaryPrimitives.WriteUInt32LittleEndian(eliteRecord.AsSpan(17), 100u); // enemy team
					records.Add(eliteRecord);
				}
				room = room with
				{
					Compressed = true,
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with { Records = records.ToArray() }, compressed: true))
				};
			}
			rooms.Add(room);
		}
		QuestAdventureRoom[] bossRooms = rooms
			.Where(r => r.Map.Records.Any(rec =>
				BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == rule.BossMonster && rec[13] == 3))
			.ToArray();
		if (bossRooms.Length != 1 || bossRooms[0].Map.Prefix[0] != rule.BossPos.X || bossRooms[0].Map.Prefix[1] != rule.BossPos.Y)
		{
			throw Bad("Zodiac Library boss placement mismatch");
		}
		return Profile(rule.Dungeon, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = false,
			AutoRevivalDungeon = true,
			Graph = true,
			HuntMonster = rule.BossMonster,
			ClearMap = bossRooms[0].Map.MapId
		};
	}

	internal QuestAdventureProfile BuildMoonLakeFloor1(
		PvfMoonLakeCatalog rule,
		int mazeIndex,
		PvfAdventureEnvelope envelope)
	{
		PvfToken[] tokens = Read(rule.Floor1DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeIndex < 0 || mazeIndex >= mazeStarts.Length)
		{
			throw Bad("Invalid Moon Lake 1F maze index");
		}
		PvfToken[] slice = tokens[mazeStarts[mazeIndex]..(mazeIndex + 1 < mazeStarts.Length ? mazeStarts[mazeIndex + 1] : tokens.Length)];
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			QuestAdventureRoom room = Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope);
			uint? namedId = cell.Map switch
			{
				100012770 => rule.CampNamed,
				100012775 => rule.LakeNamed,
				100012780 => rule.ForestNamed,
				100012766 => rule.DoorKeeperNamed,
				_ => null
			};
			if (namedId.HasValue)
			{
				room = InjectEventMonster(room, cell.Map, namedId.Value, rule.BasisLevel, grade: 2, ref sequence);
			}
			rooms.Add(room);
		}
		QuestAdventureRoom endRoom = rooms[^1];
		return Profile(rule.Floor1Dungeon, mazeIndex, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			ContinuationPreservationMask = AuthoredContinuationMask(tokens),
			HuntMonster = 0u,
			ClearMap = endRoom.Map.MapId
		};
	}

	internal QuestAdventureProfile BuildMoonLakeFloor2(
		PvfMoonLakeCatalog rule,
		PvfAdventureEnvelope envelope)
	{
		PvfToken[] tokens = Read(rule.Floor2DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Moon Lake 2F missing maze info");
		}
		PvfToken[] slice = tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)];
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			QuestAdventureRoom room = Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope);
			if (rule.ZermioStops.Any(z => z.X == cell.Key.Item1 && z.Y == cell.Key.Item2))
			{
				room = InjectEventMonster(room, cell.Map, rule.ZermioNamed, rule.BasisLevel, grade: 2, ref sequence);
			}
			rooms.Add(room);
		}
		QuestAdventureRoom[] bossRooms = rooms
			.Where(r => r.Map.Records.Any(rec =>
				BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == rule.Floor2Boss && rec[13] == 3))
			.ToArray();
		if (bossRooms.Length != 1)
		{
			throw Bad("Moon Lake 2F boss placement mismatch");
		}
		return Profile(rule.Floor2Dungeon, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = false,
			Graph = true,
			ContinuationPreservationMask = AuthoredContinuationMask(tokens),
			HuntMonster = rule.Floor2Boss,
			ClearMap = bossRooms[0].Map.MapId
		};
	}

	internal QuestAdventureProfile BuildTempleOfDeathPhase(
		PvfTempleOfDeathCatalog rule,
		int phaseIndex,
		int mazeIndex,
		PvfAdventureEnvelope envelope)
	{
		if (phaseIndex < 0 || phaseIndex >= rule.PhaseDungeons.Length)
		{
			throw Bad("Invalid Temple of Death phase index");
		}
		int dungeonId = rule.PhaseDungeons[phaseIndex];
		PvfToken[] tokens = Read(rule.PhaseDungeonPaths[phaseIndex]);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Temple of Death phase missing maze info");
		}
		int clampedMaze = Math.Clamp(mazeIndex, 0, mazeStarts.Length - 1);
		PvfToken[] slice = tokens[mazeStarts[clampedMaze]..(clampedMaze + 1 < mazeStarts.Length ? mazeStarts[clampedMaze + 1] : tokens.Length)];
		(int, int)? bossOverride = phaseIndex switch
		{
			0 => (4, 1),
			1 => (5, 0),
			_ => null
		};
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0, ordinaryCompatibility: true, bossOverride: bossOverride, allowAuxiliaryRoom: true);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			QuestAdventureRoom room = Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope);
			if (phaseIndex < 2)
			{
				// Phase 0 (100004132) & Phase 1 (100004133) spawn ALL trash & major monsters dynamically via
				// [temple of death summon monster list] + N2613 + N2614 + C2269 + N2194 (never static N29 injection).
				QuestTempleSummonGroup[] groups = ParseTempleSummonGroups(Read(PathFor("map", cell.Map)));
				if (groups.Length > 0)
				{
					room = room with { TempleSummonGroups = groups };
				}
			}
			rooms.Add(room);
		}
		uint clearMap = phaseIndex switch
		{
			0 => rooms.First(r => r.Map.Prefix[0] == 4 && r.Map.Prefix[1] == 1).Map.MapId,
			1 => rooms.First(r => r.Map.Prefix[0] == 5 && r.Map.Prefix[1] == 0).Map.MapId,
			_ => rooms.First(r => r.Map.Records.Any(rec => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == rule.VissimaBoss && rec[13] == 3)).Map.MapId
		};
		return Profile(dungeonId, clampedMaze, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = phaseIndex < 2,
			Graph = true,
			MoveMapEvenEnemy = phaseIndex < 2,
			IndividualMapMovement = (PvfSpecialFields.OptionalInteger(tokens, "individual map movement") ?? 0) != 0,
			ContinuationPreservationMask = AuthoredContinuationMask(tokens),
			HuntMonster = phaseIndex == 2 ? rule.VissimaBoss : 0u,
			ClearMap = clearMap
		};
	}

	private static QuestTempleSummonGroup[] ParseTempleSummonGroups(IReadOnlyList<PvfToken> mapTokens)
	{
		List<QuestTempleSummonGroup> result = new();
		foreach (IReadOnlyList<PvfToken> listBlock in PvfSpecialFields.Blocks(mapTokens, "temple of death summon monster list"))
		{
			int i = 0;
			while (i < listBlock.Count)
			{
				PvfToken t = listBlock[i];
				if (t.Kind == 3 && (t.Label == "monster spawn object" || t.Label == "monster vote object"))
				{
					bool isVote = t.Label == "monster vote object";
					i++;
					List<int> objNums = new(4);
					while (i < listBlock.Count && listBlock[i].IsInteger && objNums.Count < 4)
					{
						objNums.Add(listBlock[i].Bits);
						i++;
					}
					List<QuestTempleSummonMonster> monsters = new();
					if (i < listBlock.Count && listBlock[i].Kind == 3 && listBlock[i].Label == "monsters")
					{
						i++;
						List<int> mobNums = new();
						while (i < listBlock.Count && !(listBlock[i].Kind == 3 && listBlock[i].Label == "/monsters"))
						{
							if (listBlock[i].IsInteger)
							{
								mobNums.Add(listBlock[i].Bits);
							}
							i++;
						}
						if (i < listBlock.Count && listBlock[i].Kind == 3 && listBlock[i].Label == "/monsters")
						{
							i++;
						}
						for (int m = 0; m + 3 < mobNums.Count; m += 4)
						{
							if (mobNums[m] > 0)
							{
								monsters.Add(new QuestTempleSummonMonster(
									checked((uint)mobNums[m]),
									mobNums[m + 1],
									mobNums[m + 2],
									mobNums[m + 3]));
							}
						}
					}
					if (objNums.Count >= 4 && objNums[0] > 0 && monsters.Count > 0)
					{
						result.Add(new QuestTempleSummonGroup(
							result.Count,
							checked((uint)objNums[0]),
							isVote,
							objNums[1],
							objNums[2],
							objNums[3],
							monsters.ToArray()));
					}
					continue;
				}
				i++;
			}
		}
		return result.ToArray();
	}

	internal QuestAdventureProfile BuildNightmareDungeon(
		PvfNightmareCatalog rule,
		int dungeonId,
		bool challenge,
		PvfAdventureEnvelope envelope)
	{
		PvfNightmareCatalog.DungeonSlot slot = (challenge ? rule.ChallengeSlots : rule.WeeklySlots)
			.Single(s => s.DungeonId == dungeonId);
		PvfToken[] tokens = Read(slot.DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Nightmare dungeon missing maze info");
		}
		PvfToken[] slice = tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)];
		// Moonlake_Challenge.dgn (100004531) authors [size] 4 3 with 1-row 6-char [greed] "BBFFEE" for 4 horizontal rooms at y=0.
		// Normalize [size] 4 3 -> 4 1 and [greed] "BBFFEE" -> "BBFFFFEE" so MazeOf builds all 4 authored rooms cleanly.
		for (int i = 0; i + 2 < slice.Length; i++)
		{
			if (slice[i].Kind == 3 && slice[i].Label == "size" &&
				slice[i + 1].Kind == 0 && slice[i + 1].Bits == 4 &&
				slice[i + 2].Kind == 0 && slice[i + 2].Bits == 3 &&
				slice.Any(t => t.Text == "BBFFEE"))
			{
				slice = slice.ToArray();
				slice[i + 2] = new PvfToken(0, 1, null);
				for (int j = 0; j + 1 < slice.Length; j++)
				{
					if (slice[j].Kind == 3 && slice[j].Label == "greed" && slice[j + 1].Text == "BBFFEE")
					{
						slice[j + 1] = new PvfToken(slice[j + 1].Kind, slice[j + 1].Bits, "BBFFFFEE");
						break;
					}
				}
				break;
			}
		}
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0, ordinaryCompatibility: true);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			rooms.Add(Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope));
		}
		QuestAdventureRoom bossRoom = rooms.Single(r =>
			r.Map.Records.Any(rec => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == slot.BossMonsterId && rec[13] == 3));
		return Profile(dungeonId, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = challenge,
			Graph = true,
			HuntMonster = slot.BossMonsterId,
			ClearMap = bossRoom.Map.MapId
		};
	}

	internal QuestAdventureProfile BuildEmberStage(
		PvfEmberResistanceCatalog rule,
		int dungeonId,
		PvfAdventureEnvelope envelope)
	{
		if (!rule.DungeonPaths.TryGetValue(dungeonId, out string? path))
		{
			throw Bad("Unknown Ember Resistance dungeon " + dungeonId);
		}
		PvfToken[] tokens = Read(path);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Ember Resistance dungeon missing maze info: " + dungeonId);
		}
		PvfToken[] slice = tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)];
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0, ordinaryCompatibility: true);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			rooms.Add(Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope));
		}
		QuestAdventureRoom bossRoom = rooms.FirstOrDefault(r => r.Map.Records.Any(rec => rec[13] == 3)) ?? rooms[^1];
		uint bossMonster = bossRoom.Map.Records
			.Where(rec => rec[13] == 3)
			.Select(rec => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)))
			.FirstOrDefault();
		bool isFinalStage = dungeonId is 100005311 or 100005312;
		return Profile(dungeonId, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = !isFinalStage,
			Graph = true,
			ContinuationPreservationMask = AuthoredContinuationMask(tokens),
			HuntMonster = bossMonster,
			ClearMap = bossRoom.Map.MapId
		};
	}

	internal static PvfToken[] NormalizePaddedGreed(PvfToken[] slice)
	{
		int[] size = PvfSpecialFields.Integers(slice, "size");
		if (size.Length < 2 || size[0] < 1)
		{
			return slice;
		}
		int expectedWidth = size[0] * 2;
		PvfToken[]? copy = null;
		for (int i = 0; i + 1 < slice.Length; i++)
		{
			if (slice[i].Kind == 3 && slice[i].Label == "greed" && slice[i + 1].Text is string raw)
			{
				string[] lines = raw.Replace("\r\n", "\n").Split('\n');
				bool changed = false;
				for (int r = 0; r < lines.Length; r++)
				{
					if (lines[r].Length > 0 && lines[r].Length < expectedWidth && lines[r].Length % 2 == 0)
					{
						lines[r] = lines[r] + new string('A', expectedWidth - lines[r].Length);
						changed = true;
					}
				}
				if (changed)
				{
					copy ??= slice.ToArray();
					copy[i + 1] = new PvfToken(slice[i + 1].Kind, slice[i + 1].Bits, string.Join("\r\n", lines));
				}
				break;
			}
		}
		return copy ?? slice;
	}

	internal QuestAdventureProfile BuildWorldBossDungeon(
		PvfWorldBossCatalog rule,
		int dungeonId,
		PvfAdventureEnvelope envelope)
	{
		if (!rule.DungeonPaths.TryGetValue(dungeonId, out string? path))
		{
			throw Bad("Unknown World Boss dungeon " + dungeonId);
		}
		PvfWorldBossCatalog.BossRotation rot = rule.RotationForDungeon(dungeonId);
		PvfToken[] tokens = Read(path);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("World Boss dungeon missing maze info: " + dungeonId);
		}
		PvfToken[] slice = NormalizePaddedGreed(tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)]);
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0, ordinaryCompatibility: true);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			rooms.Add(Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope));
		}
		QuestAdventureRoom bossRoom = rooms.FirstOrDefault(r =>
			r.Map.Records.Any(rec => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == rot.BossMonsterId)) ?? rooms[^1];
		return Profile(dungeonId, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			IsPractice = rule.IsPracticeDungeon(dungeonId),
			FreeSkillMaterials = rule.IsPracticeDungeon(dungeonId),
			Graph = true,
			HuntMonster = rot.BossMonsterId,
			ClearMap = bossRoom.Map.MapId
		};
	}

	internal QuestAdventureProfile BuildDreamTowerFloor(
		PvfDreamTowerCatalog rule,
		int floorLevel,
		PvfAdventureEnvelope envelope)
	{
		PvfDreamTowerCatalog.FloorInfo floor = rule.FloorByLevel(floorLevel);
		PvfToken[] tokens = Read(floor.DungeonPath);
		int[] mazeStarts = tokens.Select((t, i) => (t, i))
			.Where(p => p.t.Kind == 3 && p.t.Label == "maze info")
			.Select(p => p.i)
			.ToArray();
		if (mazeStarts.Length == 0)
		{
			throw Bad("Dream Tower floor missing maze info: " + floor.DungeonId);
		}
		PvfToken[] slice = NormalizePaddedGreed(tokens[mazeStarts[0]..(1 < mazeStarts.Length ? mazeStarts[1] : tokens.Length)]);
		Maze maze = MazeOf(slice, quest: false, Warps(tokens), 0, ordinaryCompatibility: true);
		int sequence = 1;
		List<QuestAdventureRoom> rooms = new(maze.Cells.Length);
		foreach (Cell cell in maze.Cells.OrderBy(c => c.Key != maze.Start).ThenBy(c => c.Key == maze.Boss))
		{
			rooms.Add(Room(cell, cell.Map, rule.BasisLevel, ref sequence, story: false, envelope));
		}
		uint finalBoss = floor.BossMonsters[^1];
		QuestAdventureRoom bossRoom = rooms.FirstOrDefault(r =>
			r.Map.Records.Any(rec => BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(8)) == finalBoss))
			?? rooms.FirstOrDefault(r => r.Map.Records.Any(rec => rec[13] == 3))
			?? rooms[^1];
		return Profile(floor.DungeonId, 0, maze, rule.BasisLevel, rule.MinimumLevel, 0, rooms.ToArray(), envelope) with
		{
			NoFatigue = true,
			NoClearGold = true,
			DisableDrop = true,
			DisableExperience = true,
			DisableCardReward = true,
			Graph = true,
			HuntMonster = finalBoss,
			ClearMap = bossRoom.Map.MapId
		};
	}

	private QuestAdventureRoom InjectEventMonster(
		QuestAdventureRoom room,
		int mapId,
		uint monsterId,
		int level,
		byte grade,
		ref int sequence)
	{
		StartMapCn115.Body map = room.Map;
		List<byte[]> records = map.Records.ToList();
		if (!records.Any(r => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == monsterId))
		{
			int[] positions = PvfSpecialFields.Integers(Read(PathFor("map", mapId)), "event monster position");
			if (positions.Length < 3 || positions.Length % 3 != 0)
			{
				throw Bad($"Map {mapId} missing event monster position");
			}
			byte[] record = new byte[StartMapCn115.RecordSize];
			BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(2), 10000u);
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), checked((ushort)sequence++));
			BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), monsterId);
			record[12] = checked((byte)level);
			record[13] = grade;
			record[15] = 0;
			BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(17), 100u);
			records.Add(record);
		}
		return room with
		{
			Compressed = true,
			BodyHex = Convert.ToHexString(StartMapCn115.Build(map with { Records = records.ToArray() }, compressed: true))
		};
	}
}

public sealed class PvfConquest115Adventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<int, QuestAdventureProfile> apostateCache = new();
	private readonly Dictionary<(int Floor, uint Boss), QuestAdventureProfile> finalTrialCache = new();
	private readonly Dictionary<int, QuestAdventureProfile> azureMainCache = new();
	private readonly Dictionary<string, QuestAdventureProfile> zodiacLibraryCache = new();
	private readonly Dictionary<string, QuestAdventureProfile> moonLakeCache = new();
	private readonly Dictionary<string, QuestAdventureProfile> templeOfDeathCache = new();
	private readonly Dictionary<(int DungeonId, bool Challenge), QuestAdventureProfile> nightmareCache = new();
	private readonly Dictionary<int, QuestAdventureProfile> emberCache = new();
	private readonly Dictionary<int, QuestAdventureProfile> worldBossCache = new();
	private readonly Dictionary<int, QuestAdventureProfile> dreamTowerCache = new();

	public QuestAdventureProfile ApostateCastle(int mazeIndex)
	{
		if (!apostateCache.TryGetValue(mazeIndex, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = apostateCache[mazeIndex] = builder.BuildApostateCastle(content.GetApostateCastle(), mazeIndex, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile FinalTrialFloor(int floorIndex, uint? bossMonsterId)
	{
		uint keyBoss = floorIndex == 0 ? 0u : (bossMonsterId ?? 0u);
		if (!finalTrialCache.TryGetValue((floorIndex, keyBoss), out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = finalTrialCache[(floorIndex, keyBoss)] = builder.BuildFinalTrialFloor(content.GetFinalTrial(), floorIndex, bossMonsterId, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile AzureMain(int mazeIndex)
	{
		if (!azureMainCache.TryGetValue(mazeIndex, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = azureMainCache[mazeIndex] = builder.BuildAzureMain(content.GetAzureMain(), mazeIndex, envelope) with
			{
				DisableCardReward = false
			};
		}
		return profile;
	}

	public QuestAdventureProfile ZodiacLibrary(IReadOnlyList<uint> namedMonsters)
	{
		string key = string.Join(",", namedMonsters);
		if (!zodiacLibraryCache.TryGetValue(key, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = zodiacLibraryCache[key] = builder.BuildZodiacLibrary(content.GetZodiacLibrary(), namedMonsters, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile MoonLakeFloor(int floor, int mazeIndex)
	{
		string key = floor == 0 ? $"1f:{mazeIndex}" : "2f";
		if (!moonLakeCache.TryGetValue(key, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = moonLakeCache[key] = floor == 0
				? builder.BuildMoonLakeFloor1(content.GetMoonLake(), mazeIndex, envelope)
				: builder.BuildMoonLakeFloor2(content.GetMoonLake(), envelope);
		}
		return profile;
	}

	public QuestAdventureProfile TempleOfDeathPhase(int phase, int mazeIndex)
	{
		string key = $"{phase}:{mazeIndex}";
		if (!templeOfDeathCache.TryGetValue(key, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = templeOfDeathCache[key] = builder.BuildTempleOfDeathPhase(content.GetTempleOfDeath(), phase, mazeIndex, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile NightmareDungeon(int dungeonId, bool challenge)
	{
		var key = (dungeonId, challenge);
		if (!nightmareCache.TryGetValue(key, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = nightmareCache[key] = builder.BuildNightmareDungeon(content.GetNightmare(), dungeonId, challenge, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile EmberStage(int dungeonId)
	{
		if (!emberCache.TryGetValue(dungeonId, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = emberCache[dungeonId] = builder.BuildEmberStage(content.GetEmberResistance(), dungeonId, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile WorldBossDungeon(int dungeonId)
	{
		if (!worldBossCache.TryGetValue(dungeonId, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = worldBossCache[dungeonId] = builder.BuildWorldBossDungeon(content.GetWorldBoss(), dungeonId, envelope);
		}
		return profile;
	}

	public QuestAdventureProfile DreamTowerFloor(int floorLevel)
	{
		if (!dreamTowerCache.TryGetValue(floorLevel, out QuestAdventureProfile? profile))
		{
			PvfAdventureBuilder builder = new(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
			profile = dreamTowerCache[floorLevel] = builder.BuildDreamTowerFloor(content.GetDreamTower(), floorLevel, envelope);
		}
		return profile;
	}
}
