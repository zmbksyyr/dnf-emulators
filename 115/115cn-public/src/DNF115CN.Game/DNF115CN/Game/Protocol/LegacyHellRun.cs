using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class LegacyHellRun(PvfLegacyHellCatalog.Route route, PvfLegacyHellCatalog.Selection selection, int rolls)
{
	public PvfLegacyHellCatalog.Route Route { get; } = route;

	public PvfLegacyHellCatalog.Selection Selection { get; } = selection;

	public int Rolls { get; } = rolls;

	public bool ClearSent { get; set; }

	public LegacyHellCn115.Apc[] Apcs => (from a in Selection.Groups.SelectMany((PvfLegacyHellCatalog.SelectedGroup g) => g.Actors)
		where a.Actor.Type == 1
		select new LegacyHellCn115.Apc((uint)a.Actor.Template, a.Level)).Distinct().ToArray();

	public bool Cleared(QuestAdventureState run)
	{
		if (run.CurrentRoom.Map.MapId == Route.Map)
		{
			return Hidden(run).All((byte[] r) => run.Dead.Contains(Entity(r)));
		}
		return false;
	}

	private static ushort Entity(byte[] row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
	}

	private static ushort Order(byte[] row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row);
	}

	private static byte[][] Hidden(QuestAdventureState run)
	{
		return run.CurrentRoom.Map.Records.Where((byte[] r) => r[15] == 1).ToArray();
	}

	public bool AllowsDeath(QuestAdventureState run, byte[] actor)
	{
		if (run.CurrentRoom.Map.MapId == Route.Map && actor[15] == 1 && !run.Dead.Contains(Entity(actor)))
		{
			return (from r in Hidden(run)
				where Order(r) < Order(actor)
				select r).All((byte[] r) => run.Dead.Contains(Entity(r)));
		}
		return true;
	}

	public bool Reward(QuestAdventureState run, byte[] actor)
	{
		if (run.CurrentRoom.Map.MapId != Route.Map || actor[15] != 1 || run.Dead.Contains(Entity(actor)))
		{
			return false;
		}
		PvfLegacyHellCatalog.SelectedGroup group = Selection.Groups.Single((PvfLegacyHellCatalog.SelectedGroup g) => g.Order == Order(actor));
		if (!Pillar(actor))
		{
			return (from r in Hidden(run)
				where Order(r) == @group.Order && !Pillar(r)
				select r).All((byte[] r) => Entity(r) == Entity(actor) || run.Dead.Contains(Entity(r)));
		}
		return false;
		bool Pillar(byte[] row)
		{
			return group.Actors.Any((PvfLegacyHellCatalog.ActorSource a) => a.HellMonster && a.Actor.Type == ((row[13] == 5) ? 1 : 0) && a.Actor.Template == BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8)));
		}
	}

	public QuestAdventureProfile Populate(QuestAdventureProfile profile)
	{
		int num = Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == Route.Map && r.Map.Prefix[0] == Route.X && r.Map.Prefix[1] == Route.Y);
		if (num < 0)
		{
			throw new InvalidDataException("Missing Hell room");
		}
		QuestAdventureRoom questAdventureRoom = profile.Rooms[num];
		StartMapCn115.Body map = questAdventureRoom.Map;
		List<byte[]> list = map.Records.ToList();
		int num2 = profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Select((Func<byte[], int>)((byte[] r) => Entity(r)))
			.DefaultIfEmpty(0)
			.Max() + 1;
		uint count = (uint)list.Count;
		PvfLegacyHellCatalog.SelectedGroup[] groups = Selection.Groups;
		foreach (PvfLegacyHellCatalog.SelectedGroup selectedGroup in groups)
		{
			PvfLegacyHellCatalog.ActorSource[] actors = selectedGroup.Actors;
			foreach (PvfLegacyHellCatalog.ActorSource actorSource in actors)
			{
				byte[] array = ArbitratorCn115.HellActor(selectedGroup.Order, count++, checked((ushort)num2++), (uint)actorSource.Actor.Template, (actorSource.Actor.Type == 1) ? actorSource.Level : profile.BasisLevel);
				array[13] = (byte)((actorSource.Actor.Type == 1) ? 5 : 0);
				list.Add(array);
			}
		}
		map = map with
		{
			Records = list.ToArray(),
			HellFog = true
		};
		QuestAdventureRoom[] array2 = profile.Rooms.ToArray();
		array2[num] = questAdventureRoom with
		{
			BodyHex = Convert.ToHexString(StartMapCn115.Build(map, questAdventureRoom.Compressed))
		};
		byte[] array3 = Convert.FromHexString(profile.RequestHex);
		array3[7] = 1;
		return profile with
		{
			Rooms = array2,
			RequestHex = Convert.ToHexString(array3),
			InfoHex = Convert.ToHexString(LegacyHellCn115.Entry(Convert.FromHexString(profile.InfoHex), Route.X, Route.Y, Selection.Mode))
		};
	}
}
