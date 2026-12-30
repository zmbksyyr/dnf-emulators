using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class ArbitratorEncounter
{
	public SemiraidEncounter Encounter { get; }

	public ArbitratorEncounter(PvfArbitratorCatalog rules, PvfLegacyRaidScene scene)
	{
		if (scene.Profile.Id != rules.Dungeon || !rules.Difficulties.Contains(scene.Profile.Difficulty) || scene.Profile.HuntMonster != rules.ClearActor)
		{
			throw new InvalidDataException("Arbitrator scene ownership changed");
		}
		PvfArbitratorCatalog.Route route = rules.Routes.Single((PvfArbitratorCatalog.Route r) => r.BossMap == scene.Profile.ClearMap);
		byte[][] source = scene.Profile.Rooms.Single((QuestAdventureRoom r) => r.Map.MapId == route.BossMap).Map.Records.Where((byte[] r) => Order(r) > 0).ToArray();
		if (!source.Select((byte[] r) => ((int, int))(Order(r), (int)Monster(r))).SequenceEqual<(int, int)>(route.Waves.Select((PvfArbitratorCatalog.Wave w) => (Order: w.Order, Monster: w.Monster))) || source.Any((byte[] r) => r[13] != 0 || r[15] != 1 || r[16] != byte.MaxValue))
		{
			throw new InvalidDataException("Arbitrator native waves changed");
		}
		Encounter = new SemiraidEncounter(scene, requireClear: true, 0);
	}

	private ArbitratorEncounter(SemiraidEncounter encounter)
	{
		Encounter = encounter;
	}

	public bool Kill(int room, int layer, int slot, uint monster)
	{
		if (!Encounter.ActorAlive(room, layer, slot) || room != Encounter.Room || layer != Encounter.Layer)
		{
			return false;
		}
		byte[][] records = Encounter.Current.Map.Records;
		byte[] target = records[slot];
		if (Monster(target) != monster || (Order(target) > 0 && records.Select((byte[] r, int i) => (r: r, i: i)).Any(((byte[] r, int i) p) => Order(p.r) > 0 && Order(p.r) < Order(target) && Encounter.ActorAlive(room, layer, p.i))))
		{
			return false;
		}
		if (monster == Encounter.Scene.Profile.HuntMonster && records.Select((byte[] r, int i) => (r: r, i: i)).Any(((byte[] r, int i) p) => p.i != slot && !Encounter.Current.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(p.r.AsSpan(6))) && Encounter.ActorAlive(room, layer, p.i)))
		{
			return false;
		}
		return Encounter.Kill(room, layer, slot, monster);
	}

	public static ArbitratorEncounter Restore(PvfArbitratorCatalog rules, SemiraidEncounter.Checkpoint saved)
	{
		new ArbitratorEncounter(rules, saved.Scene);
		if (!saved.RequireClear || saved.Quest != 0)
		{
			throw new InvalidDataException("Invalid Arbitrator encounter checkpoint");
		}
		SemiraidEncounter restored = SemiraidEncounter.Restore(saved);
		SemiraidEncounter.Death[] deaths = saved.Deaths;
		foreach (SemiraidEncounter.Death dead in deaths)
		{
			QuestAdventureRoom scene = saved.Scene.Profile.Rooms[dead.Room];
			byte[][] array = ((dead.Layer < 0) ? scene.Map.Records : scene.Layers[dead.Layer].Map.Records);
			ushort order = Order(array[dead.Slot]);
			if (order > 0 && array.Select((byte[] r, int item) => (r: r, i: item)).Any(((byte[] r, int i) p) => Order(p.r) > 0 && Order(p.r) < order && restored.ActorAlive(dead.Room, dead.Layer, p.i)))
			{
				throw new InvalidDataException("Arbitrator saved wave skipped its predecessor");
			}
			if (Monster(array[dead.Slot]) == rules.ClearActor && array.Select((byte[] r, int item) => (r: r, i: item)).Any(((byte[] r, int i) p) => p.i != dead.Slot && !scene.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(p.r.AsSpan(6))) && restored.ActorAlive(dead.Room, dead.Layer, p.i)))
			{
				throw new InvalidDataException("Arbitrator saved final dummy preceded room completion");
			}
		}
		return new ArbitratorEncounter(restored);
	}

	private static ushort Order(byte[] actor)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(actor);
	}

	private static uint Monster(byte[] actor)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8));
	}
}
