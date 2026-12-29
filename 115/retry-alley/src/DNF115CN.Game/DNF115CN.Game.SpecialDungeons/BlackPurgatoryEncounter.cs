using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class BlackPurgatoryEncounter
{
	public sealed record Checkpoint(string RulesHash, BlackPurgatoryLayout.Checkpoint Layout, SemiraidEncounter.Checkpoint Combat, int[] RescuedMaps);

	private readonly PvfBlackPurgatoryCatalog catalog;

	private readonly PvfLegacyRaidScene scene;

	private readonly List<int> rescuedMaps = new List<int>();

	private SemiraidEncounter combat;

	public string RulesHash { get; }

	public BlackPurgatoryLayout Layout { get; }

	public PvfBlackPurgatoryCatalog.Mode Mode => catalog.Modes[Layout.Mode];

	public PvfLegacyRaidScene Scene => combat.Scene;

	public int Room => combat.Room;

	public int Layer => combat.Layer;

	public QuestAdventureRoom Current => combat.Current;

	public PvfSeonDungeon.Cell Cell => new PvfSeonDungeon.Cell(Current.Map.Prefix[0], Current.Map.Prefix[1]);

	public bool Cleared => combat.Cleared;

	public bool Complete => combat.Defeated;

	public IReadOnlySet<SemiraidEncounter.Death> Deaths => combat.Deaths;

	public IReadOnlyList<int> RescuedMaps => rescuedMaps.ToArray();

	private IEnumerable<(int Map, int Monster)> Kills => combat.Deaths.Select(delegate(SemiraidEncounter.Death d)
	{
		QuestAdventureRoom questAdventureRoom = ((d.Layer < 0) ? scene.Profile.Rooms[d.Room] : scene.Profile.Rooms[d.Room].Layers[d.Layer]);
		return checked(((int)questAdventureRoom.Map.MapId, (int)Code(questAdventureRoom.Map.Records[d.Slot])));
	});

	public int Stage
	{
		get
		{
			int id = Mode.Id;
			if ((id != 2 && id != 5) || 1 == 0)
			{
				return Kills.Count(((int Map, int Monster) k) => Mode.DarkMonsters.Contains(k.Monster));
			}
			return 0;
		}
	}

	public int Upgrade => Kills.Count(((int Map, int Monster) k) => Mode.DarkMonsters.Contains(k.Monster) && Mode.Mazes[Layout.Maze].DarkMaps.Contains(k.Map));

	public int Buff => Kills.Count(((int Map, int Monster) k) => Mode.Followers.Contains(k.Monster));

	public PvfBlackPurgatoryCatalog.Apc? Apc
	{
		get
		{
			if (rescuedMaps.Count != 0)
			{
				return Mode.Apcs.Single(delegate(PvfBlackPurgatoryCatalog.Apc a)
				{
					int rescue = a.Rescue;
					List<int> list = rescuedMaps;
					return rescue == Rescue(list[list.Count - 1]);
				});
			}
			return null;
		}
	}

	public BlackPurgatoryEncounter(PvfBlackPurgatoryCatalog catalog, BlackPurgatoryLayout layout, PvfLegacyRaidScene template)
	{
		this.catalog = catalog;
		Layout = BlackPurgatoryLayout.Restore(catalog, layout.Capture());
		scene = PvfBlackPurgatoryAdventure.Apply(catalog, Layout, template);
		combat = new SemiraidEncounter(scene, requireClear: false, 0);
		if (!scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) => r.Map.MapId == scene.Profile.ClearMap && r.Map.Records.Any((byte[] a) => Code(a) == Mode.Boss)))
		{
			throw Bad("authored final boss");
		}
		foreach (int map in Mode.Mazes[layout.Maze].SelectedApcMaps.Concat(layout.FixedApcs.Keys))
		{
			QuestAdventureRoom questAdventureRoom = scene.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Single((QuestAdventureRoom r) => r.Map.MapId == map);
			byte[] array = questAdventureRoom.Map.Records.SingleOrDefault((byte[] a) => Code(a) == Mode.RescueTrigger);
			if (array == null || !questAdventureRoom.NonBlockingEntities.Contains(Actor(array)))
			{
				throw Bad("rescue trigger must not lock its room");
			}
		}
		RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { catalog.Fingerprint, scene }))).ToLowerInvariant();
	}

	private int Rescue(int map)
	{
		if (!Layout.FixedApcs.TryGetValue(map, out var value))
		{
			if (!Mode.Mazes[Layout.Maze].SelectedApcMaps.Contains(map))
			{
				return 0;
			}
			return Mode.SelectedApcs.Single();
		}
		return value;
	}

	public bool ActorAlive(int room, int layer, int slot)
	{
		return combat.ActorAlive(room, layer, slot);
	}

	public bool Move(int x, int y, bool nextLayer = false, bool allowUncleared = false)
	{
		return combat.Move(x, y, nextLayer, allowUncleared);
	}

	public bool Kill(int room, int layer, int slot, uint monster)
	{
		if (!combat.Kill(room, layer, slot, monster))
		{
			return false;
		}
		int num = checked((int)Current.Map.MapId);
		if (Cleared && Rescue(num) > 0 && !rescuedMaps.Contains(num))
		{
			rescuedMaps.Add(num);
		}
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(RulesHash, Layout.Capture(), combat.Capture(), rescuedMaps.ToArray());
	}

	public static BlackPurgatoryEncounter Restore(PvfBlackPurgatoryCatalog catalog, PvfLegacyRaidScene template, Checkpoint saved)
	{
		BlackPurgatoryEncounter result = new BlackPurgatoryEncounter(catalog, BlackPurgatoryLayout.Restore(catalog, saved.Layout), template);
		if (saved.RulesHash != result.RulesHash || JsonSerializer.Serialize(saved.Combat.Scene) != JsonSerializer.Serialize(result.scene))
		{
			throw Bad("scene/rules changed");
		}
		result.combat = SemiraidEncounter.Restore(saved.Combat);
		if (saved.RescuedMaps.Distinct().Count() != saved.RescuedMaps.Length || saved.RescuedMaps.Any((int map) => result.Rescue(map) == 0 || !RoomDead(map)))
		{
			throw Bad("rescue/reset checkpoint");
		}
		result.rescuedMaps.AddRange(saved.RescuedMaps);
		return result;
		bool RoomDead(int map)
		{
			for (int room = 0; room < result.scene.Profile.Rooms.Length; room++)
			{
				QuestAdventureRoom questAdventureRoom = result.scene.Profile.Rooms[room];
				for (int layer = -1; layer < questAdventureRoom.Layers.Length; layer++)
				{
					QuestAdventureRoom r = ((layer < 0) ? questAdventureRoom : questAdventureRoom.Layers[layer]);
					if (r.Map.MapId == map)
					{
						return r.Map.Records.Select((byte[] a, int slot) => (a: a, slot: slot)).All(((byte[] a, int slot) p) => r.NonBlockingEntities.Contains(Actor(p.a)) || result.combat.Deaths.Contains(new SemiraidEncounter.Death(room, layer, p.slot)));
					}
				}
			}
			return false;
		}
	}

	private static uint Code(byte[] actor)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(actor.AsSpan(8));
	}

	private static ushort Actor(byte[] actor)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(actor.AsSpan(6));
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid Black Purgatory encounter " + why);
	}
}
