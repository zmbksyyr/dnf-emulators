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

internal sealed partial class PvfAdventureBuilder
{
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
		if (altars.Any(((int X, int Y) p) => !maze.Cells.Any((Cell c) =>
		{
			(int, int) key = c.Key;
			(int, int) tuple = p;
			return key.Item1 == tuple.Item1 && key.Item2 == tuple.Item2;
		})))
		{
			throw Bad("Altar cell missing from selected maze");
		}
		Cell[] ordinary = maze.Cells.Where((Cell c) =>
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
        if (compass.Length != 212 || !catalog.Routes.TryGetValue(checked((int)BinaryPrimitives.ReadUInt32LittleEndian(compass.AsSpan(2))), out var route) || route.Route.Dungeon != dungeonId)
            throw Bad("Compass route differs from selected Weiyang dungeon");
        Distribute(pvfWeiyangPopulation.CommonCountFor(compass, route.Floor), pvfWeiyangPopulation.Common, 0);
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
				if (array5.Length != 1 || effect.Value < 0 || (effect.Value > 0 && array3.Length == 0))
				{
					throw Bad("Unresolved compass extra-monster placement");
				}
				for (int num4 = 0; num4 < effect.Value; num4++)
				{
					pending[array3[num2++ % array3.Length]].Add((array5[0].Key, 2, 1));
				}
			}
		}
        // Native 1215e20: villains wrap over altars; ordinary followers use remaining ones.
        int followers = pvfWeiyangPopulation.FollowerCountFor(compass.AsSpan(128, 8), effects);
        for (int i = 0; i < followers; i++)
            pending[array3[num2 + i]].Add((pvfWeiyangPopulation.Followers[random.Next(pvfWeiyangPopulation.Followers.Length)], 2, 0));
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
		int num5 = default;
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

}
