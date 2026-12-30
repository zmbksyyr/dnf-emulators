using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfInaeAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public sealed record Spawn(uint Monster, int X, int Y, byte Level, byte Rank);

	private readonly Dictionary<int, QuestAdventureProfile> profiles = new Dictionary<int, QuestAdventureProfile>();

	public QuestAdventureProfile Build(int dungeon)
	{
		PvfModernRaidCatalog.Entry entry = content.GetPvfModernRaids().Entries.Values.SingleOrDefault((PvfModernRaidCatalog.Entry r) => r.Inae != null && r.Locations.Any((PvfModernRaidCatalog.Location l) => l.DungeonIndex == dungeon)) ?? throw new InvalidDataException("Dungeon is not an authored Inae battlefield");
		if (!profiles.TryGetValue(dungeon, out QuestAdventureProfile value))
		{
			HashSet<int> controlled = entry.Inae.Objects.Values.SelectMany((PvfInaeCatalog.ObjectRule o) => o.Monsters).Concat(entry.Locations.SelectMany((PvfModernRaidCatalog.Location l) => l.CreatableObjectIds)).ToHashSet();
			QuestAdventureProfile questAdventureProfile = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildObjectRaid(dungeon, envelope);
			QuestAdventureRoom[] rooms = questAdventureProfile.Rooms.Select(delegate(QuestAdventureRoom room)
			{
				StartMapCn115.Body map = room.Map;
				byte[][] array = map.Records.Where((byte[] r) => !controlled.Contains(BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(8)))).ToArray();
				HashSet<ushort> hashSet = array.Select((byte[] r) => BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6))).ToHashSet();
				return room with
				{
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
					{
						Records = array
					}, compressed: true)),
					NonBlockingEntities = room.NonBlockingEntities.Where(hashSet.Contains).ToArray(),
					ClearSignalEntities = room.ClearSignalEntities.Where(hashSet.Contains).ToArray()
				};
			}).ToArray();
			value = questAdventureProfile with
			{
				EntryDifficulties = new byte[1],
				Rooms = rooms,
				NoFatigue = true
			};
			profiles.Add(dungeon, value);
		}
		return value;
	}

	public Spawn Placement(int mapId, int monster, int basis, int ordinal = 0)
	{
		PvfToken[] tokens = content.Source.Read(content.Documents.Resolve("map", content.Documents.Index("map")[mapId])).ToArray();
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "monster");
		int num = 0;
		while (num < readOnlyList.Count)
		{
			PvfToken[] array = readOnlyList.Skip(num).Take(8).ToArray();
			if (array.Length != 8 || array.Any((PvfToken t) => !t.IsInteger))
			{
				throw new InvalidDataException("Invalid Inae map monster");
			}
			num += 8;
			List<string> list = new List<string>();
			for (; num < readOnlyList.Count; num++)
			{
				string text = readOnlyList[num].Text;
				if (text == null)
				{
					break;
				}
				list.Add(text);
			}
			if (array[0].Bits == monster)
			{
				return new Spawn((uint)monster, array[3].Bits, array[4].Bits, checked((byte)(array[2].Bits + ((array[1].Bits != 0) ? basis : 0))), (byte)(list.Contains("[boss]") ? 3 : 0));
			}
		}
		PvfInaeCatalog.ObjectRule objectRule = content.GetPvfModernRaids().Entries.Values.Single((PvfModernRaidCatalog.Entry r) => r.Inae != null).Inae.Objects.Values.FirstOrDefault((PvfInaeCatalog.ObjectRule o) => o.Monsters.Contains(monster));
		int[] array2 = (((object)objectRule != null && objectRule.Position.Length >= 3) ? objectRule.Position : PvfSpecialFields.Integers(tokens, "event monster position"));
		if (array2.Length < 3 || array2.Length % 3 != 0)
		{
			throw new InvalidDataException($"Inae monster {monster} has no authored placement on map {mapId}");
		}
		int num2 = ordinal % (array2.Length / 3) * 3;
		return new Spawn((uint)monster, array2[num2], array2[num2 + 1], checked((byte)basis), 0);
	}
}
