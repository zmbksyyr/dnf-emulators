using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMistRaidAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public const string MonsterPath = "contents/2024/asrahanraid/etc/asrahanmonster.cos";

	public const int InitialMuDungeon = 100003667;

	public const int TerminusDungeon = 100003684;

	public const int Terminus2Dungeon = 100003685;

	private readonly Dictionary<(int Dungeon, int Maze), QuestAdventureProfile> scenes = new Dictionary<(int, int), QuestAdventureProfile>();

	private PvfMistRaidTravel? travel;

	internal static string? InitialActorType(PvfRaidSymbols symbols, int dungeon, string? dungeonType)
	{
		if (dungeonType == "sun moon")return PvfMistSunMoon.Actor(dungeon);
		if (dungeonType != "mu")
		{
			if ((!(dungeonType == "terminus") && !(dungeonType == "terminus2")) || 1 == 0)
			{
				return dungeonType;
			}
			return null;
		}
		int[][] array = symbols.Groups.Where((int[] g) => g.Length > 10 && g[1] == dungeon).ToArray();
		if (array != null && array.Length == 1)
		{
			int[] array2 = array[0];
			if (symbols.Names.TryGetValue(array2[3], out string value))
			{
				switch (value)
				{
				case "mu hp":
					if (dungeon == 100003667)
					{
						return "mu";
					}
					break;
				case "terminus hp":
					if (dungeon == 100003684)
					{
						return "terminus";
					}
					break;
				case "terminus2 hp":
					if (dungeon == 100003685)
					{
						return "terminus2";
					}
					break;
				}
				return null;
			}
		}
		return null;
	}

	internal static bool InitialActorCodeMatches(PvfRaidSymbols symbols, int dungeon, uint code)
	{
		return symbols.Groups.Any((int[] g) => g.Length > 10 && g[1] == dungeon && g[10] > 0 && g[10] == (int)code);
	}

	internal static bool IsInitialTerminus(int dungeon, string? type)
	{
		if (dungeon != 100003684 || !(type == "terminus"))
		{
			if (dungeon == 100003685)
			{
				return type == "terminus2";
			}
			return false;
		}
		return true;
	}

	public PvfMistRaidTravel.Destination Cross(PvfModernRaidCatalog.Entry rule, int sourceDungeon, int sourceMap, BakalBattleCn115.Crossing request, IReadOnlyDictionary<string, int> symbols)
	{
		return (travel ?? (travel = new PvfMistRaidTravel((string path) => content.Source.Read(path), (string kind, int id) => content.Documents.Resolve(kind, content.Documents.Index(kind)[id])))).Cross(rule, sourceDungeon, sourceMap, request, symbols);
	}

	public BakalBattleCn115.Monster Spawn(PvfModernRaidCatalog.Entry rule, int dungeon, int actor)
	{
		QuestAdventureProfile questAdventureProfile = Build(rule, dungeon);
		if (questAdventureProfile.Rooms.Any((QuestAdventureRoom r) => r.Map.Records.Length != 0))
		{
			throw new InvalidDataException("Mist static MAP actors require owned N29 entry rather than dynamic spawn");
		}
		if (questAdventureProfile.Rooms.Length != 1 && (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			where d.Index == dungeon
			select d).Any((PvfModernRaidCatalog.Dungeon d) => d.Type != "fors" && !(d.Type=="sun moon" && PvfMistSunMoon.Known(dungeon))))
		{
			throw new InvalidDataException("Mist multi-room mechanism transitions are not implemented");
		}
		return Spawn(rule, dungeon, actor, content.Source.Read("contents/2024/asrahanraid/etc/asrahanmonster.cos").ToArray(), (int code) => content.Documents.Index("monster").ContainsKey(code));
	}

	public static BakalBattleCn115.Monster Spawn(PvfModernRaidCatalog.Entry rule, int dungeon, int actor, IReadOnlyList<PvfToken> monsterTokens, Func<int, bool> isKnownMonster)
	{
		if (rule.Id != 11 || actor <= 0 || actor > 65535)
		{
			throw new InvalidDataException("Invalid Mist actor source");
		}
		string[] array = (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			where d.Index == dungeon
			select d.Type).Distinct().ToArray();
		checked
		{
			if (array != null && array.Length == 1)
			{
				string dungeonType = array[0];
				string type = InitialActorType(rule.Symbols, dungeon, dungeonType);
				bool flag;
				switch (type)
				{
				case "rosalind":
                case "savelli":
                case "brim":
				case "fors":
				case "semiani":
				case "diane":
				case "cladis":
				case "mu":
				case "terminus":
				case "terminus2":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (!flag)
				{
					throw new InvalidDataException("Mist dynamic scene transition is not implemented for this COS type");
				}
				IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(monsterTokens, "monster info").Single((IReadOnlyList<PvfToken> b) => PvfSpecialFields.Text(b, "monster type") == type);
				int num = PvfSpecialFields.Integer(tokens, "monster index");
				int[] array2 = PvfSpecialFields.Integers(tokens, "position");
				if (num <= 0 || array2 == null || array2.Length != 2 || !isKnownMonster(num) || (IsInitialTerminus(dungeon, type) && !InitialActorCodeMatches(rule.Symbols, dungeon, (uint)num)))
				{
					throw new InvalidDataException("Mist actor differs from current PVF monster directory");
				}
				var spawned=new BakalBattleCn115.Monster(-1, -1, actor, (uint)num, 1, 3, array2[0], array2[1])
				{
					NativeTail = new byte[8] { 255, 255, 255, 255, 0, 0, 0, 0 }
                };
                if(PvfMistSunMoon.Known(dungeon) && (dungeonType!="sun moon" || !PvfMistSunMoon.Matches(dungeon,type,spawned)))
                    throw new InvalidDataException("Mist door actor differs from the monster COS");
                return spawned;
			}
			throw new InvalidDataException("Mist dungeon has ambiguous current COS type");
		}
	}

	internal static ModernRaidRun.MistStaticActor[] LopesStatics(PvfModernRaidCatalog.Entry rule, QuestAdventureProfile profile)
	{
		string[] array = (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			where d.Index == profile.Id
			select d.Type).Distinct().ToArray();
		if (rule.Id != 11 || array == null || array.Length != 1 || !(array[0] == "lopes") || !profile.UsesGraph || !profile.DisableDrop || !profile.DisableCardReward || profile.Rooms.Length == 0 || profile.Rooms.Any((QuestAdventureRoom r) => r.Layers.Length != 0))
		{
			throw new InvalidDataException("Mist static scene is not the current Lopes MAP graph");
		}
		ModernRaidRun.MistStaticActor[] array2 = profile.Rooms.SelectMany((QuestAdventureRoom r, int i) => r.Map.Records.Select((byte[] row) => new ModernRaidRun.MistStaticActor(i, r.Map.MapId, row.ToArray()))).ToArray();
		if (array2 != null && array2.Length == 1)
		{
			ModernRaidRun.MistStaticActor mistStaticActor = array2[0];
			if ((object)mistStaticActor != null && mistStaticActor.Room == 0 && array2[0].Record.Length == 22 && array2[0].Instance != 0 && BinaryPrimitives.ReadUInt32LittleEndian(array2[0].Record.AsSpan(8)) != 0)
			{
				return array2;
			}
		}
		throw new InvalidDataException("Mist Lopes initial static actor differs from authored MAP");
	}

	internal static QuestAdventureProfile InitialTerminusWireProfile(PvfModernRaidCatalog.Entry rule, QuestAdventureProfile profile)
	{
		string[] array = (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			where d.Index == profile.Id
			select d.Type).Distinct().ToArray();
		if (rule.Id != 11 || array == null || array.Length != 1 || !(array[0] == "mu") || !checked(IsInitialTerminus((int)profile.Id, InitialActorType(rule.Symbols, (int)profile.Id, "mu"))) || !profile.UsesGraph || profile.Rooms.Length != 1 || profile.Rooms[0].Map.Records.Length != 0 || profile.Rooms[0].Layers.Length != 0 || !profile.DisableDrop || !profile.DisableCardReward)
		{
			throw new InvalidDataException("Mist initial Terminus scene differs from current DGN");
		}
		return profile with
		{
			Rooms = profile.Rooms.Select((QuestAdventureRoom r) => r with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(r.Map, compressed: false)),
				Compressed = false
			}).ToArray()
		};
	}

	internal static QuestAdventureProfile InitialMuWireProfile(PvfModernRaidCatalog.Entry rule, QuestAdventureProfile profile)
	{
		string[] array = (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			where d.Index == profile.Id
			select d.Type).Distinct().ToArray();
		if (rule.Id != 11 || profile.Id != 100003667 || array == null || array.Length != 1 || !(array[0] == "mu") || !profile.UsesGraph || profile.Rooms.Length != 1 || profile.Rooms[0].Map.Records.Length != 0 || profile.Rooms[0].Layers.Length != 0 || !profile.DisableDrop || !profile.DisableCardReward)
		{
			throw new InvalidDataException("Mist initial Mu scene differs from its current DGN");
		}
		return profile with
		{
			Rooms = profile.Rooms.Select((QuestAdventureRoom r) => r with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(r.Map, compressed: false)),
				Compressed = false
			}).ToArray()
		};
	}

	internal static QuestAdventureProfile LopesWireProfile(PvfModernRaidCatalog.Entry rule, QuestAdventureProfile profile)
	{
		LopesStatics(rule, profile);
		return profile with
		{
			Rooms = profile.Rooms.Select((QuestAdventureRoom r) => r with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(r.Map, compressed: false)),
				Compressed = false
			}).ToArray()
		};
	}

	public QuestAdventureProfile Build(PvfModernRaidCatalog.Entry rule, int dungeon)
	{
		return Build(rule, dungeon, PvfMistSunMoon.Maze(dungeon));
	}

	public QuestAdventureProfile Build(PvfModernRaidCatalog.Entry rule, int dungeon, int maze)
	{
		if (rule.Id != 11 || !rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons).Any((PvfModernRaidCatalog.Dungeon d) => d.Index == dungeon))
		{
			throw new InvalidDataException("Dungeon is outside current Mist raid COS");
		}
		if (!scenes.TryGetValue((dungeon, maze), out QuestAdventureProfile value))
		{
			value = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildMistRaid(dungeon, envelope, maze);
			value = value with
			{
				DisableExperience = true,
				DisableCardReward = true,
				NoClearGold = true,
				DisableDrop = true
			};
			value=PvfMistSunMoon.Bind(content,rule,value,maze);
			scenes.Add((dungeon, maze), value);
		}
		return value;
	}
}
