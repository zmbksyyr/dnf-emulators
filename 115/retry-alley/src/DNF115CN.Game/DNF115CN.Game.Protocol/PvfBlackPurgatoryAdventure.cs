using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class PvfBlackPurgatoryAdventure
{
	public static PvfLegacyRaidScene Apply(PvfBlackPurgatoryCatalog catalog, BlackPurgatoryLayout layout, PvfLegacyRaidScene source)
	{
		BlackPurgatoryLayout.Restore(catalog, layout.Capture());
		PvfBlackPurgatoryCatalog.Mode mode = catalog.Modes[layout.Mode];
		byte[] array = Convert.FromHexString(source.Profile.InfoHex);
		if (source.Profile.Id != mode.Dungeon || array.Length != 64 || array[7] != layout.Maze)
		{
			throw new InvalidDataException("Black Purgatory scene/layout identity differs");
		}
		checked
		{
			source = source with
			{
				Profile = source.Profile with
				{
					Rooms = source.Profile.Rooms.Select(ClearPolicy).ToArray(),
					HuntMonster = (uint)mode.Boss
				}
			};
			if (layout.Invasion < 0)
			{
				return source;
			}
			PvfBlackPurgatoryCatalog.Invasion invasion = mode.Mazes[layout.Maze].Invasions[layout.Invasion];
			QuestAdventureRoom[] source2 = source.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).ToArray();
			QuestAdventureRoom[] array2 = source2.Where((QuestAdventureRoom r) => r.Map.MapId == invasion.Map).ToArray();
			if (array2.Length != 1)
			{
				throw new InvalidDataException("Invasion requires its unique authored map");
			}
			(QuestAdventureRoom, byte[])[] array3 = (from a in source2.SelectMany((QuestAdventureRoom r) => r.Map.Records.Select((byte[] a) => (Room: r, Actor: a)))
				where BinaryPrimitives.ReadUInt32LittleEndian(a.Actor.AsSpan(8)) == invasion.Monster
				select a).ToArray();
			if (array3.Length == 0 || array3.Select(((QuestAdventureRoom Room, byte[] Actor) a) => (a.Actor[13], a.Room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.Actor.AsSpan(6))), a.Room.ClearSignalEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(a.Actor.AsSpan(6))))).Distinct().Count() != 1)
			{
				throw new InvalidDataException("Invasion actor rank/clear policy is ambiguous");
			}
			QuestAdventureRoom target = array2[0];
			byte[][] records = target.Map.Records.Select((byte[] r) => r.ToArray()).ToArray();
			int[] array4 = (from i in Enumerable.Range(0, records.Length)
				where BinaryPrimitives.ReadUInt32LittleEndian(records[i].AsSpan(8)) == invasion.ReplacedMonster
				select i).ToArray();
			if (array4.Length != 1)
			{
				throw new InvalidDataException("Invasion replacement actor is missing or duplicated");
			}
			byte[] array5 = records[array4[0]];
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(array5.AsSpan(6));
			BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(8), (uint)invasion.Monster);
			array5[13] = array3[0].Item2[13];
			(QuestAdventureRoom, byte[]) tuple = array3[0];
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(tuple.Item2.AsSpan(6));
			List<ushort> list = target.NonBlockingEntities.Where((ushort a) => a != actor).ToList();
			List<ushort> list2 = target.ClearSignalEntities.Where((ushort a) => a != actor).ToList();
			if (tuple.Item1.NonBlockingEntities.Contains(value))
			{
				list.Add(actor);
			}
			if (tuple.Item1.ClearSignalEntities.Contains(value))
			{
				list2.Add(actor);
			}
			QuestAdventureRoom changed = target with
			{
				BodyHex = Convert.ToHexString(StartMapCn115.Build(target.Map with
				{
					Records = records
				}, target.Compressed)),
				NonBlockingEntities = list.ToArray(),
				ClearSignalEntities = list2.ToArray()
			};
			QuestAdventureRoom[] rooms = source.Profile.Rooms.Select((QuestAdventureRoom r) => ((object)r != target) ? r with
			{
				Layers = r.Layers.Select((QuestAdventureRoom l) => ((object)l != target) ? l : changed).ToArray()
			} : changed).ToArray();
			return source with
			{
				Profile = source.Profile with
				{
					Rooms = rooms
				}
			};
		}
		QuestAdventureRoom ClearPolicy(QuestAdventureRoom room)
		{
			return room with
			{
				NonBlockingEntities = room.NonBlockingEntities.Concat(from a in room.Map.Records
					where catalog.ClearTriggers.Contains(checked((int)BinaryPrimitives.ReadUInt32LittleEndian(a.AsSpan(8))))
					select BinaryPrimitives.ReadUInt16LittleEndian(a.AsSpan(6))).Distinct().ToArray(),
				Layers = room.Layers.Select(ClearPolicy).ToArray()
			};
		}
	}
}
