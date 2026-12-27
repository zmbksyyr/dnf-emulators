using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfLegacyRaidAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<(int Dungeon, int Maze, int Choice), PvfLegacyRaidScene> scenes = new Dictionary<(int, int, int), PvfLegacyRaidScene>();

	public int MazeCount(int dungeon)
	{
		IReadOnlyList<PvfToken> source = content.Source.Read(content.Documents.Resolve("dungeon", content.Documents.Index("dungeon")[dungeon]));
		return Math.Max(1, Enumerable.Count(source, (PvfToken t) => t.Kind == 3 && t.Label == "maze info"));
	}

	public int Choices(int dungeon, int maze)
	{
		return PvfAdventureBuilder.LegacyChoices(PvfAdventureBuilder.LegacyBlock(content.Source.Read(content.Documents.Resolve("dungeon", content.Documents.Index("dungeon")[dungeon])).ToArray(), maze).Block);
	}

	public PvfLegacyRaidScene Build(PvfRaidCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Supports(dungeon))
		{
			throw new InvalidDataException("Dungeon is not owned by this raid catalog");
		}
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(dungeon, maze, choice);
		return pvfLegacyRaidScene with
		{
			Profile = pvfLegacyRaidScene.Profile with
			{
				DisableDrop = true
			}
		};
	}

	public PvfLegacyRaidScene Build(PvfSemiraidCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Dungeons.Contains(dungeon))
		{
			throw new InvalidDataException("Dungeon is not owned by this semi-raid catalog");
		}
		return Build(dungeon, maze, choice);
	}

	public PvfLegacyRaidScene Build(PvfTayberrsCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Variants.ContainsKey(dungeon))
		{
			throw new InvalidDataException("Dungeon is not owned by the Tayberrs catalog");
		}
		return Build(dungeon, maze, choice);
	}

	public PvfLegacyRaidScene Build(PvfAssaultCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Missions.ContainsKey(dungeon))
		{
			throw new InvalidDataException("Dungeon is not owned by the Assault catalog");
		}
		return Build(dungeon, maze, choice);
	}

	public PvfLegacyRaidScene Build(PvfStormCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Variants.TryGetValue(dungeon, out PvfStormCatalog.Variant value))
		{
			throw new InvalidDataException("Dungeon is not owned by the Storm catalog");
		}
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(dungeon, maze, choice);
		return pvfLegacyRaidScene with
		{
			Profile = pvfLegacyRaidScene.Profile with
			{
				DisableCardReward = (value.DisableClearReward || !value.RewardCard),
				NoClearGold = (pvfLegacyRaidScene.Profile.NoClearGold || value.DisableClearReward)
			}
		};
	}

	public PvfLegacyRaidScene Build(PvfAsrahanScriptoriumCatalog rules)
	{
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(rules.Dungeon, 0, 0);
		checked
		{
			if (pvfLegacyRaidScene.Profile.Rooms.Length != rules.Rooms.Length || !pvfLegacyRaidScene.Profile.Rooms.Select((QuestAdventureRoom r) => r.Map.MapId).ToHashSet().SetEquals(rules.Rooms.Select((PvfAsrahanScriptoriumCatalog.Room r) => (uint)r.Map)) || pvfLegacyRaidScene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) => r.Map.Records.Length != 0))
			{
				throw new InvalidDataException("Scriptorium authored empty rooms changed");
			}
			return pvfLegacyRaidScene with
			{
				Profile = pvfLegacyRaidScene.Profile with
				{
					EntryDifficulties = new byte[1] { (byte)rules.Difficulty },
					DisableCardReward = true,
					NoClearGold = true
				}
			};
		}
	}

	public PvfLegacyRaidScene Build(PvfInflorescenceCatalog rules)
	{
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(rules.Dungeon, 0, 0);
		QuestAdventureRoom[] rooms = pvfLegacyRaidScene.Profile.Rooms;
		if (rooms != null && rooms.Length == 1)
		{
			QuestAdventureRoom questAdventureRoom = rooms[0];
			if (questAdventureRoom.Map.MapId == rules.StartMap && questAdventureRoom.Map.Records.Length == 0 && questAdventureRoom.Layers.Length == 0)
			{
				return pvfLegacyRaidScene with
				{
					Profile = pvfLegacyRaidScene.Profile with
					{
						EntryDifficulties = new byte[1],
						HuntMonster = 0u,
						DisableExperience = true,
						DisableCardReward = true,
						NoClearGold = true,
						DisableDrop = true
					}
				};
			}
		}
		throw new InvalidDataException("Infinite Inflorescence start map changed");
	}

	public PvfLegacyRaidScene Build(PvfAsrahanLibraryCatalog rules)
	{
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(rules.Dungeon, 0, 0);
		if (pvfLegacyRaidScene.Profile.Rooms.Length != 1 || pvfLegacyRaidScene.Profile.Rooms[0].Map.MapId != rules.Map)
		{
			throw new InvalidDataException("Library room changed");
		}
		QuestAdventureRoom questAdventureRoom = pvfLegacyRaidScene.Profile.Rooms[0];
		byte[] array = (byte[])questAdventureRoom.Map.Prefix.Clone();
		array[7] = 1;
		questAdventureRoom = questAdventureRoom with
		{
			BodyHex = Convert.ToHexString(StartMapCn115.Build(questAdventureRoom.Map with
			{
				Prefix = array
			}, questAdventureRoom.Compressed))
		};
		if (questAdventureRoom.Map.Records.Count((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)) == rules.ClearActor) != 1)
		{
			throw new InvalidDataException("Library hunt actor missing or duplicated");
		}
		return pvfLegacyRaidScene with
		{
			Profile = checked(pvfLegacyRaidScene.Profile with
			{
				Rooms = new QuestAdventureRoom[1] { questAdventureRoom },
				InfoHex = Convert.ToHexString(ArbitratorCn115.EntryInfo(Convert.FromHexString(pvfLegacyRaidScene.Profile.InfoHex), questAdventureRoom.Map.Prefix[0], questAdventureRoom.Map.Prefix[1])),
				EntryDifficulties = new byte[1] { (byte)rules.Difficulty },
				HuntMonster = (uint)rules.ClearActor,
				DisableExperience = true,
				DisableCardReward = true,
				NoClearGold = true
			})
		};
	}

	public PvfLegacyRaidScene Build(PvfArbitratorCatalog rules, int maze, int difficulty)
	{
		if (!rules.Difficulties.Contains(difficulty) || maze < 0 || maze >= rules.Routes.Length)
		{
			throw new InvalidDataException("Unregistered Arbitrator route/difficulty");
		}
		PvfLegacyRaidScene pvfLegacyRaidScene = Build(rules.Dungeon, maze, 0);
		PvfArbitratorCatalog.Route route = rules.Routes[maze];
		int sequence = pvfLegacyRaidScene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))))
			.DefaultIfEmpty(0)
			.Max() + 1;
		checked
		{
			QuestAdventureRoom[] array = pvfLegacyRaidScene.Profile.Rooms.Select((QuestAdventureRoom room) =>
			{
				StartMapCn115.Body map = room.Map;
				byte[] array2 = (byte[])map.Prefix.Clone();
				array2[7] = 1;
				byte[][] array3 = map.Records;
				if (map.MapId == route.BossMap)
				{
					List<byte[]> list = new List<byte[]>();
					list.AddRange(array3);
					list.AddRange(route.Waves.Select((PvfArbitratorCatalog.Wave w, int i) =>
					{
						ushort order = (ushort)w.Order;
						uint slot = (uint)(map.Records.Length + i);
						int num = sequence;
						sequence = num + 1;
						return ArbitratorCn115.HellActor(order, slot, (ushort)num, (uint)w.Monster, (byte)rules.BasisLevel);
					}));
					array3 = list.ToArray();
				}
				return room with
				{
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
					{
						Prefix = array2,
						Records = array3,
						HellFog = (map.MapId == route.BossMap)
					}, room.Compressed))
				};
			}).ToArray();
			QuestAdventureRoom questAdventureRoom = array.Single((QuestAdventureRoom r) => r.Map.MapId == route.BossMap);
			return pvfLegacyRaidScene with
			{
				Profile = (pvfLegacyRaidScene.Profile with
				{
					Rooms = array,
					InfoHex = Convert.ToHexString(ArbitratorCn115.EntryInfo(Convert.FromHexString(pvfLegacyRaidScene.Profile.InfoHex), questAdventureRoom.Map.Prefix[0], questAdventureRoom.Map.Prefix[1])),
					EntryDifficulties = rules.Difficulties.Select((int d) => (byte)d).ToArray(),
					HuntMonster = (uint)rules.ClearActor,
					DisableExperience = true,
					DisableCardReward = true,
					NoClearGold = true
				}).SelectDifficulty((byte)difficulty)
			};
		}
	}

	public PvfLegacyRaidScene Build(PvfWatcherCatalog rules, int dungeon, int maze, int choice = 0)
	{
		if (!rules.Variants.ContainsKey(dungeon))
		{
			throw new InvalidDataException("Dungeon is not owned by the Watcher catalog");
		}
		if (dungeon == rules.QuestDungeon)
		{
			if (!scenes.TryGetValue((dungeon, maze, choice), out PvfLegacyRaidScene value))
			{
				Dictionary<(int Dungeon, int Maze, int Choice), PvfLegacyRaidScene> dictionary = scenes;
				(int, int, int) key = (dungeon, maze, choice);
				PvfAdventureBuilder pvfAdventureBuilder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));
				PvfAdventureEnvelope pvfAdventureEnvelope = envelope;
				ushort? questConnection = checked((ushort)rules.UnlockQuest);
				value = (dictionary[key] = pvfAdventureBuilder.BuildLegacyRaid(dungeon, maze, choice, pvfAdventureEnvelope, null, questConnection));
			}
			return value;
		}
		PvfLegacyRaidScene pvfLegacyRaidScene2 = Build(dungeon, maze, choice);
		PvfWatcherCatalog.Variant variant = rules.Variants[dungeon];
		return pvfLegacyRaidScene2 with
		{
			Profile = pvfLegacyRaidScene2.Profile with
			{
				DisableCardReward = (variant.DisableClearReward || !variant.RewardCard),
				NoClearGold = (pvfLegacyRaidScene2.Profile.NoClearGold || variant.DisableClearReward)
			}
		};
	}

	public PvfLegacyRaidScene Build(PvfOculusCatalog rules, int mode)
	{
		int dungeon = rules.Modes[mode].Dungeon;
		if (!scenes.TryGetValue((dungeon, 0, 0), out PvfLegacyRaidScene value))
		{
			value = (scenes[(dungeon, 0, 0)] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildLegacyRaid(dungeon, 0, 0, envelope, 0));
		}
		return value;
	}

	public PvfLegacyRaidScene Build(PvfBlackPurgatoryCatalog rules, int mode, int maze, int choice = 0)
	{
		PvfBlackPurgatoryCatalog.Mode mode2 = rules.Modes[mode];
		if (maze < 0 || maze >= mode2.Mazes.Length)
		{
			throw new InvalidDataException("Unregistered Black Purgatory maze");
		}
		if (!scenes.TryGetValue((mode2.Dungeon, maze, choice), out PvfLegacyRaidScene value))
		{
			value = (scenes[(mode2.Dungeon, maze, choice)] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildLegacyRaid(mode2.Dungeon, maze, choice, envelope, 0));
		}
		return value;
	}

	private PvfLegacyRaidScene Build(int dungeon, int maze, int choice)
	{
		if (!scenes.TryGetValue((dungeon, maze, choice), out PvfLegacyRaidScene value))
		{
			value = (scenes[(dungeon, maze, choice)] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildLegacyRaid(dungeon, maze, choice, envelope));
		}
		return value;
	}
}
