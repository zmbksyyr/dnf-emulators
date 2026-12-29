using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class WatcherEncounter
{
	public sealed record Checkpoint(string RulesHash, PvfLegacyRaidScene BaseScene, int? Intruder, bool Spawned, SemiraidEncounter.Checkpoint Encounter);

	private readonly PvfWatcherCatalog catalog;

	private readonly PvfLegacyRaidScene original;

	public PvfWatcherCatalog.Intruder? Intruder { get; }

	public SemiraidEncounter Encounter { get; private set; }

	public int IntruderRoom { get; } = -1;

	public int IntruderSlot { get; } = -1;

	public ushort IntruderSequence { get; }

	public bool Spawned { get; private set; }

	public bool Paid => catalog.Variants[Encounter.Dungeon].Paid;

	public WatcherEncounter(PvfWatcherCatalog catalog, PvfLegacyRaidScene scene, int? intruder)
	{
		this.catalog = catalog;
		original = Copy(scene);
		checked
		{
			if (!catalog.Variants.TryGetValue((int)scene.Profile.Id, out PvfWatcherCatalog.Variant value) || scene.Profile.Difficulty != value.Difficulty || scene.Profile.Quest != ((!value.Paid) ? catalog.UnlockQuest : 0))
			{
				throw Bad("variant");
			}
			PvfWatcherCatalog.Chance[] source = ((value.Dungeon == catalog.BasicDungeon) ? catalog.BasicChances : ((value.Dungeon == catalog.RewardDungeon) ? catalog.RewardChances : Array.Empty<PvfWatcherCatalog.Chance>()));
			PvfLegacyRaidScene logical = Copy(scene);
			if (intruder.HasValue)
			{
				int monster = intruder.GetValueOrDefault();
				if (!source.Any((PvfWatcherCatalog.Chance c) => c.Monster == monster && c.Weight > 0))
				{
					throw Bad("intruder ownership");
				}
				Intruder = catalog.Intruders.Single((PvfWatcherCatalog.Intruder i) => i.Monster == monster);
				IntruderRoom = Array.FindIndex(logical.Profile.Rooms, (QuestAdventureRoom r) => r.Map.MapId == logical.Profile.ClearMap);
				if (IntruderRoom < 0)
				{
					throw Bad("intruder room");
				}
				QuestAdventureRoom questAdventureRoom = logical.Profile.Rooms[IntruderRoom];
				IntruderSlot = questAdventureRoom.Map.Records.Length;
				IntruderSequence = (ushort)(logical.Profile.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).SelectMany((QuestAdventureRoom r) => r.Map.Records).Max((Func<byte[], ushort>)Sequence) + 1);
				byte[] array = new byte[22];
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), 10000u);
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), IntruderSequence);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), (uint)monster);
				array[12] = (byte)Intruder.Level;
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(17), 100u);
				QuestAdventureRoom[] rooms = logical.Profile.Rooms;
				int intruderRoom = IntruderRoom;
				QuestAdventureRoom questAdventureRoom2 = questAdventureRoom;
				StartMapCn115.Body body = questAdventureRoom.Map;
				byte[][] records = questAdventureRoom.Map.Records;
				int num = 0;
				unchecked
				{
					byte[][] array2 = new byte[1 + records.Length][];
					ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(records);
					readOnlySpan.CopyTo(new Span<byte[]>(array2).Slice(num, readOnlySpan.Length));
					num += readOnlySpan.Length;
					array2[num] = array;
					body = body with { Records = array2 };
					questAdventureRoom2 = questAdventureRoom2 with { BodyHex = Convert.ToHexString(StartMapCn115.Build(body, questAdventureRoom.Compressed)) };
					rooms[intruderRoom] = questAdventureRoom2;
				}
			}
			Encounter = new SemiraidEncounter(logical, requireClear: true, (ushort)((!value.Paid) ? catalog.UnlockQuest : 0));
		}
	}

	public bool MarkSpawned()
	{
		if ((object)Intruder == null || Spawned || Encounter.Room != IntruderRoom || Encounter.Layer != -1 || Encounter.Defeated)
		{
			return false;
		}
		Spawned = true;
		return true;
	}

	public QuestAdventureRoom ProjectRoom()
	{
		QuestAdventureRoom current = Encounter.Current;
		if ((object)Intruder == null || Encounter.Room != IntruderRoom || Encounter.Layer != -1)
		{
			return current;
		}
		return current with
		{
			BodyHex = Convert.ToHexString(StartMapCn115.Build(current.Map with
			{
				Records = current.Map.Records.Where((byte[] _, int slot) => slot != IntruderSlot).ToArray()
			}, current.Compressed))
		};
	}

	public SemiraidEncounter.Death[] Kill(int room, int layer, int slot, uint monster)
	{
		if (room != Encounter.Room || layer != Encounter.Layer || !Encounter.ActorAlive(room, layer, slot))
		{
			return Array.Empty<SemiraidEncounter.Death>();
		}
		byte[][] rows = Encounter.Current.Map.Records;
		checked
		{
			bool num = catalog.Dummies.Contains((int)monster);
			bool flag = (object)Intruder != null && room == IntruderRoom && layer == -1 && slot == IntruderSlot;
			if (num && rows.Where((byte[] r, int i) => i != slot && !catalog.Dummies.Contains((int)Monster(r))).Any((byte[] r) => Encounter.ActorAlive(room, layer, Array.IndexOf(rows, r))))
			{
				return Array.Empty<SemiraidEncounter.Death>();
			}
			if (flag && (!Spawned || rows.Where((byte[] r, int i) => i != slot && catalog.HellActors.Contains((int)Monster(r))).Any((byte[] r) => Encounter.ActorAlive(room, layer, Array.IndexOf(rows, r)))))
			{
				return Array.Empty<SemiraidEncounter.Death>();
			}
			if (!Encounter.Kill(room, layer, slot, monster))
			{
				return Array.Empty<SemiraidEncounter.Death>();
			}
			List<SemiraidEncounter.Death> list = new List<SemiraidEncounter.Death>
			{
				new SemiraidEncounter.Death(room, layer, slot)
			};
			if (rows.Select((byte[] r, int i) => (r: r, i: i)).All(((byte[] r, int i) p) => catalog.Dummies.Contains((int)Monster(p.r)) || !Encounter.ActorAlive(room, layer, p.i)))
			{
				foreach (var (row, slot2) in from p in rows.Select((byte[] r, int i) => (r: r, i: i))
					where catalog.Dummies.Contains((int)Monster(p.r))
					select p)
				{
					if (Encounter.Kill(room, layer, slot2, Monster(row)))
					{
						list.Add(new SemiraidEncounter.Death(room, layer, slot2));
					}
				}
			}
			return list.ToArray();
		}
	}

	public long GaugeGain(IReadOnlyCollection<SemiraidEncounter.Death> deaths)
	{
		if (deaths.Distinct().Count() != deaths.Count || deaths.Any((SemiraidEncounter.Death d) => !Encounter.Deaths.Contains(d)))
		{
			throw Bad("gauge deaths");
		}
		if (!Paid)
		{
			return 0L;
		}
		QuestAdventureProfile profile = Encounter.Scene.Profile;
		return ((IEnumerable<SemiraidEncounter.Death>)deaths).Sum((Func<SemiraidEncounter.Death, long>)((SemiraidEncounter.Death d) => catalog.GaugeEarnings.GetValueOrDefault(checked((int)Monster(((d.Layer < 0) ? profile.Rooms[d.Room] : profile.Rooms[d.Room].Layers[d.Layer]).Map.Records[d.Slot])))));
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(catalog.Fingerprint, Copy(original), Intruder?.Monster, Spawned, Encounter.Capture());
	}

	public static WatcherEncounter Restore(PvfWatcherCatalog catalog, Checkpoint saved)
	{
		WatcherEncounter watcherEncounter = new WatcherEncounter(catalog, saved.BaseScene, saved.Intruder);
		if (saved.RulesHash != catalog.Fingerprint || !saved.Encounter.RequireClear || saved.Encounter.Quest != watcherEncounter.Encounter.Capture().Quest || !((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(saved.Encounter.Scene).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)JsonSerializer.SerializeToUtf8Bytes(watcherEncounter.Encounter.Scene)) || (saved.Spawned && !saved.Intruder.HasValue))
		{
			throw Bad("checkpoint");
		}
		watcherEncounter.Encounter = SemiraidEncounter.Restore(saved.Encounter);
		watcherEncounter.Spawned = saved.Spawned;
		if ((object)watcherEncounter.Intruder != null && !saved.Spawned && !watcherEncounter.Encounter.ActorAlive(watcherEncounter.IntruderRoom, -1, watcherEncounter.IntruderSlot))
		{
			throw Bad("unspawned death");
		}
		return watcherEncounter;
	}

	private static ushort Sequence(byte[] row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
	}

	private static uint Monster(byte[] row)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
	}

	private static PvfLegacyRaidScene Copy(PvfLegacyRaidScene scene)
	{
		return JsonSerializer.Deserialize<PvfLegacyRaidScene>(JsonSerializer.SerializeToUtf8Bytes(scene));
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Invalid Watcher encounter " + reason);
	}
}
