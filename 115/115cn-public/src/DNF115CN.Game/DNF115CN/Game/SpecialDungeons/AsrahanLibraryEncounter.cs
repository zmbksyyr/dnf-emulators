using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanLibraryEncounter
{
	private readonly PvfAsrahanLibraryCatalog rules;

	public SemiraidEncounter Encounter { get; }

	public AsrahanLibraryEncounter(PvfAsrahanLibraryCatalog rules, PvfLegacyRaidScene scene)
	{
		this.rules = rules;
		if (scene.Profile.Id != rules.Dungeon || scene.Profile.Difficulty != rules.Difficulty || scene.Profile.Rooms.Length != 1 || scene.Profile.ClearMap != rules.Map || scene.Profile.HuntMonster != rules.ClearActor || !scene.Profile.DisableExperience || !scene.Profile.DisableCardReward || !scene.Profile.NoClearGold)
		{
			throw Bad("scene");
		}
		QuestAdventureRoom questAdventureRoom = scene.Profile.Rooms[0];
		byte[][] records = questAdventureRoom.Map.Records;
		if (questAdventureRoom.Map.MapId != rules.Map || questAdventureRoom.Layers.Length != 0 || records.Length != rules.SpawnTriggers.Length || !records.Select((byte[] r) => BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(2))).SequenceEqual(from i in Enumerable.Range(0, records.Length)
			select (uint)i) || !records.Select(Monster).SequenceEqual(rules.ActorTemplates) || records.Count((byte[] r) => Monster(r) == rules.ClearActor) != 1 || (from p in records.Select((byte[] r, int i) => (r: r, i: i))
			where Monster(p.r) == rules.ClearActor
			select p).Any(((byte[] r, int i) p) => rules.SpawnTriggers[p.i] != rules.HighestTrigger))
		{
			throw Bad("spawn order");
		}
		Encounter = new SemiraidEncounter(scene, requireClear: true, 0);
	}

	private AsrahanLibraryEncounter(PvfAsrahanLibraryCatalog rules, SemiraidEncounter encounter)
	{
		this.rules = rules;
		Encounter = encounter;
	}

	public bool Kill(int room, int layer, int slot, uint monster)
	{
		if (room != 0 || layer != -1 || !Encounter.ActorAlive(room, layer, slot) || Monster(Encounter.Current.Map.Records[slot]) != monster || EarlierAlive(slot))
		{
			return false;
		}
		return Encounter.Kill(room, layer, slot, monster);
	}

	private bool EarlierAlive(int slot)
	{
		return rules.SpawnTriggers.Select((int order, int index) => (order: order, index: index)).Any(((int order, int index) p) => p.order < rules.SpawnTriggers[slot] && Encounter.ActorAlive(0, -1, p.index));
	}

	public static AsrahanLibraryEncounter Restore(PvfAsrahanLibraryCatalog rules, SemiraidEncounter.Checkpoint saved)
	{
		new AsrahanLibraryEncounter(rules, saved.Scene);
		if (!saved.RequireClear || saved.Quest != 0)
		{
			throw Bad("checkpoint policy");
		}
		AsrahanLibraryEncounter result = new AsrahanLibraryEncounter(rules, SemiraidEncounter.Restore(saved));
		if (saved.Deaths.Any((SemiraidEncounter.Death d) => result.EarlierAlive(d.Slot)))
		{
			throw Bad("checkpoint skipped a spawn group");
		}
		return result;
	}

	private static uint Monster(byte[] record)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(8));
	}

	private static InvalidDataException Bad(string value)
	{
		return new InvalidDataException("Invalid Library " + value);
	}
}
