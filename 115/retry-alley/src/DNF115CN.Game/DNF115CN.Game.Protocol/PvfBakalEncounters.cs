using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBakalEncounters
{
	public sealed record Encounter(string Name, int Location, int Dungeon, int Monster, int NormalMap, int BattleMap, int NormalX, int NormalY, int BattleX, int BattleY, int MonsterX, int MonsterY, int ReturnX, int ReturnY, int ReturnWidthX, int ReturnWidthY, string DeathAction);

	public sealed record PalaceSettings(int Dungeon, int Location, int IntroMap, int HumanMap, int DragonMap, int HumanX, int HumanY, int DragonX, int DragonY, int SpawnX, int SpawnY, int Width, int Height, int PhaseHpPercent, int FinaleDungeon, int FinaleX, int FinaleY)
	{
		public int[] FinaleMaps { get; init; } = Array.Empty<int>();
	}

	public IReadOnlyDictionary<int, Encounter> Encounters { get; }

	public PalaceSettings Palace { get; }

	public string Fingerprint { get; }

	public PvfBakalEncounters(PvfModernRaidCatalog.Entry rules, Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		SortedDictionary<string, IReadOnlyList<PvfToken>> scripts;
		if (rules.Id == 8)
		{
			PvfBakalNavigation bakalNavigation = rules.BakalNavigation;
			if (bakalNavigation != null)
			{
				PvfBakalMonsterCatalog bakalMonsters = rules.BakalMonsters;
				if (bakalMonsters != null)
				{
					scripts = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
					IReadOnlyDictionary<int, string> worldMonsters = new ModernRaidPhase(rules.Phases[0], DateTimeOffset.UnixEpoch).WorldMonsters;
					Dictionary<int, Encounter> dictionary = new Dictionary<int, Encounter>();
					foreach (PvfBakalNavigation.Slot item in bakalNavigation.Slots.Values.Where(delegate(PvfBakalNavigation.Slot slot2)
					{
						string type = slot2.Type;
						return (type == "gatekeeper" || type == "dragon") ? true : false;
					}))
					{
						PvfBakalNavigation.Slot slot = item;
						if (!worldMonsters.TryGetValue(slot.Index, out var value) || !bakalMonsters.Monsters.TryGetValue(value, out PvfBakalMonsterCatalog.Monster value2))
						{
							throw new InvalidDataException("Bakal encounter has no authored initial monster");
						}
						IReadOnlyList<PvfToken> dungeon = Read(resolve("dungeon", slot.Dungeon));
						int[] start = PvfSpecialFields.Integers(dungeon, "start map");
						if (start.Length != 4 || start.Any((int i) => i < 0))
						{
							throw new InvalidDataException("Unresolved Bakal battle/road entries");
						}
						string text = resolve("monster", value2.Index);
						string text2 = PvfSpecialFields.Text(Read(text), "last action");
						string text3 = new Uri(new Uri("https://pvf.invalid/" + text), text2.Replace('\\', '/')).AbsolutePath.TrimStart('/').ToLowerInvariant();
						IReadOnlyList<PvfToken>[] array = PvfSpecialFields.Blocks(Read(text3), "bakal dungeon start movemap").ToArray();
						if (array.Length != 1 || !array[0].Any((PvfToken t) => t.Kind == 3 && t.Label == "move normal map"))
						{
							throw new InvalidDataException("Bakal monster death has no unique normal-map return");
						}
						int[] array2 = PvfSpecialFields.Integers(array[0], "spawn pos");
						int[] array3 = PvfSpecialFields.Integers(array[0], "spawn width");
						if (array2.Length != 2 || array3.Length != 2 || array3.Any((int n) => n < 0))
						{
							throw new InvalidDataException("Invalid Bakal death return position");
						}
						Encounter encounter = new Encounter(value, slot.Index, slot.Dungeon, value2.Index, Map(0), Map(2), start[0], start[1], start[2], start[3], value2.X, value2.Y, array2[0], array2[1], array3[0], array3[1], text3);
						if (!slot.Maps.Contains(encounter.NormalMap) || !slot.Maps.Contains(encounter.BattleMap))
						{
							throw new InvalidDataException("Bakal encounter leaves its world location");
						}
						dictionary.Add(slot.Dungeon, encounter);
						int Map(int at)
						{
							return PvfBakalNavigation.ResolveMap(dungeon, new PvfBakalNavigation.Destination(slot.Dungeon, 0, start[at], start[at + 1], 0, 0, 0, 0));
						}
					}
					Encounters = dictionary;
					Palace = ReadPalace(rules, Read, resolve);
					string s = string.Join("\n", scripts.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> keyValuePair) => new string[1] { keyValuePair.Key }.Concat(keyValuePair.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))));
					Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
					return;
				}
			}
		}
		throw new InvalidDataException("Missing current Bakal catalog");
		IReadOnlyList<PvfToken> Read(string path)
		{
			path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
			if (!scripts.TryGetValue(path, out IReadOnlyList<PvfToken> value3))
			{
				scripts.Add(path, value3 = read(path));
			}
			return value3;
		}
	}

	private static PalaceSettings ReadPalace(PvfModernRaidCatalog.Entry rules, Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		PvfBakalNavigation.Slot slot = rules.BakalNavigation.Slots.Values.Single((PvfBakalNavigation.Slot s) => s.Type == "bakal");
		PvfBakalMonsterCatalog.Monster value = rules.BakalMonsters.Monsters.Single<KeyValuePair<string, PvfBakalMonsterCatalog.Monster>>((KeyValuePair<string, PvfBakalMonsterCatalog.Monster> p) => p.Value.SecondIndex.HasValue).Value;
		IReadOnlyList<PvfToken> dungeon = read(resolve("dungeon", slot.Dungeon));
		int[] start = PvfSpecialFields.Integers(dungeon, "start map");
		if (start.Length != 4 || !value.SecondGrid.SequenceEqual(start[2..]))
		{
			throw new InvalidDataException("Inconsistent Bakal palace grids");
		}
		int human = Map(0);
		int dragonMap = Map(2);
		int introMap = slot.Maps.Where((int map) => map != human && PvfSpecialFields.Blocks(read(resolve("map", map)), "phase shift map").SelectMany((IReadOnlyList<PvfToken> shift) => PvfSpecialFields.Blocks(shift, "phase")).Any((IReadOnlyList<PvfToken> phase) => PvfSpecialFields.Integer(phase, "map index") == human)).Single();
		string text = resolve("monster", value.Index);
		text = text.Substring(0, text.LastIndexOf('/') + 1);
		if (!PvfSpecialFields.Integers(read(text + "passiveobject/incomingobject/action/sequence_2.act"), "phase shift map").SequenceEqual(start[..2]))
		{
			throw new InvalidDataException("Inconsistent Bakal intro shift");
		}
		IReadOnlyList<PvfToken> tokens = PvfSpecialFields.Blocks(read(text + "passiveobject/phaseshiftobject/action/die.act"), "bakal dungeon start movemap").Single();
		int[] array = PvfSpecialFields.Integers(tokens, "spawn pos");
		int[] array2 = PvfSpecialFields.Integers(tokens, "spawn width");
		if (array.Length != 2 || array2.Length != 2 || array2.Any((int n) => n < 0))
		{
			throw new InvalidDataException("Invalid Bakal body transition placement");
		}
		PvfSection[] array3 = PvfTokens.Sections(read(text + "action/proc.act"), quotedLabels: false).ToArray();
		List<int> list = new List<int>();
		int result = default(int);
		for (int num = 0; num + 1 < array3.Length; num++)
		{
			if (!(array3[num].Name == "filter var"))
			{
				continue;
			}
			IReadOnlyList<PvfToken> values = array3[num].Values;
			if (values == null || values.Count != 1)
			{
				continue;
			}
			PvfToken pvfToken = values[0];
			if ((object)pvfToken != null && pvfToken.Text == "toint(o:getHpRate())" && array3[num + 1].Name == "<=")
			{
				bool flag = array3[num + 1].Values.Count != 1 || !int.TryParse(array3[num + 1].Values[0].Text, out result);
				if (!flag)
				{
					bool flag2 = ((result < 1 || result > 99) ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					throw new InvalidDataException("Invalid Bakal body HP threshold");
				}
				list.Add(result);
			}
		}
		int num2 = rules.Phases[0].Rules.Where((PvfModernRaidCatalog.Rule r) => r.Behavior.Any((PvfSection a) => a.Name == "clear phase")).SelectMany((PvfModernRaidCatalog.Rule r) => r.Behavior.Where((PvfSection a) => a.Name == "kick out dungeon no penalty").SelectMany((PvfSection a) => a.Integers)).Distinct()
			.Single();
		IReadOnlyList<PvfToken> readOnlyList = read(resolve("dungeon", num2));
		int[] array4 = PvfSpecialFields.Integers(readOnlyList, "start map");
		if (array4.Length != 2)
		{
			throw new InvalidDataException("Ambiguous Bakal finale entry");
		}
		List<int> list2 = new List<int>();
		int[][] array5 = new int[2][]
		{
			array4,
			PvfSpecialFields.Integers(readOnlyList, "boss map")
		};
		foreach (int[] array6 in array5)
		{
			if (array6.Length != 2)
			{
				throw new InvalidDataException("Ambiguous Bakal finale boss map");
			}
			int num4 = PvfBakalNavigation.ResolveMap(readOnlyList, new PvfBakalNavigation.Destination(num2, 0, array6[0], array6[1], 0, 0, 0, 0));
			list2.Add(num4);
			read(resolve("map", num4));
		}
		return new PalaceSettings(slot.Dungeon, slot.Index, introMap, human, dragonMap, start[0], start[1], start[2], start[3], array[0], array[1], array2[0], array2[1], list.Distinct().Single(), num2, array4[0], array4[1])
		{
			FinaleMaps = list2.Distinct().ToArray()
		};
		int Map(int at)
		{
			return PvfBakalNavigation.ResolveMap(dungeon, new PvfBakalNavigation.Destination(slot.Dungeon, 0, start[at], start[at + 1], 0, 0, 0, 0));
		}
	}
}
