using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOculusAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public PvfOculusTemplate Template(PvfOculusCatalog rules, int mode)
	{
		PvfLegacyRaidScene pvfLegacyRaidScene = new PvfLegacyRaidAdventure(content, envelope).Build(rules, mode);
		List<uint> list = new List<uint>();
		QuestAdventureRoom[] rooms = pvfLegacyRaidScene.Profile.Rooms;
		for (int i = 0; i < rooms.Length; i++)
		{
			StartMapCn115.Body map = rooms[i].Map;
			int[] array = PvfSpecialFields.Integers(content.Source.Read(content.Documents.Resolve("map", content.Documents.Index("map")[checked((int)map.MapId)])), "event monster position");
			if (array.Length % 3 != 0)
			{
				throw Bad("event positions");
			}
			if (array.Length != 0)
			{
				list.Add(map.MapId);
			}
		}
		return new PvfOculusTemplate(pvfLegacyRaidScene, list.Distinct().ToArray());
	}

	public static PvfLegacyRaidScene Compose(PvfOculusCatalog rules, OculusBoard board, PvfOculusTemplate template) =>
        Compose(rules, board, template, legacy: false);

    internal static PvfLegacyRaidScene Compose(PvfOculusCatalog rules, OculusBoard board, PvfOculusTemplate template, bool legacy)
	{
		OculusBoard oculusBoard = OculusBoard.Restore(rules, board.Capture());
		PvfOculusCatalog.Mode mode = rules.Modes[oculusBoard.Mode];
		QuestAdventureProfile profile = template.Scene.Profile;
		if (profile.Id != mode.Dungeon || profile.Rooms.Length != mode.Maps.Length || template.Scene.IndividualMovement || profile.BasisLevel != mode.BasisLevel || profile.Difficulty != mode.Difficulty)
		{
			throw Bad("template identity");
		}
		int num = 1;
		List<QuestAdventureRoom> list = new List<QuestAdventureRoom>();
		QuestAdventureRoom[] rooms = profile.Rooms;
		checked
		{
			foreach (QuestAdventureRoom questAdventureRoom in rooms)
			{
				StartMapCn115.Body map = questAdventureRoom.Map;
				PvfSeonDungeon.Cell cell = new PvfSeonDungeon.Cell(map.Prefix[0], map.Prefix[1]);
				PvfOculusCatalog.Map map2 = mode.Maps.SingleOrDefault((PvfOculusCatalog.Map m) => m.Cell == cell);
				if ((object)map2 == null || map2.MapId != map.MapId || questAdventureRoom.Layers.Length != 0 || map2.Doors != questAdventureRoom.Doors)
				{
					throw Bad("template map");
				}
				byte[][] array = map.Records;
				OculusBoard.Encounter encounter = oculusBoard.Encounters.SingleOrDefault((OculusBoard.Encounter e) => e.Cell == cell);
				bool flag = (object)encounter != null && encounter.Monster > 0;
				if (flag)
				{
					bool flag2 = array.Length == 0;
					if (flag2 && !template.EventMaps.Contains(map.MapId))
					{
						throw Bad("missing event placement");
					}
					byte[] array2 = new byte[22];
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(2), flag2 ? 10000u : 0u);
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(8), (uint)encounter.Monster);
					array2[12] = (byte)mode.BasisLevel;
					byte[] array3 = array2;
					byte type = encounter.Type;
					bool flag3 = ((type == 1 || type == 4) ? true : false);
					array3[13] = unchecked((byte)(flag3 ? 3 : 2));
					Cn110OculusCombat.SetEncounterTeam(array2, flag2, legacy);
					array = new byte[1][] { array2 };
				}
				List<ushort> list2 = new List<ushort>();
				List<ushort> list3 = new List<ushort>();
				byte[][] array4 = array;
				foreach (byte[] array5 in array4)
				{
					ushort value = BinaryPrimitives.ReadUInt16LittleEndian(array5.AsSpan(6));
					ushort num3 = (ushort)num++;
					if (!flag && questAdventureRoom.NonBlockingEntities.Contains(value))
					{
						list2.Add(num3);
					}
					if (!flag && questAdventureRoom.ClearSignalEntities.Contains(value))
					{
						list3.Add(num3);
					}
					BinaryPrimitives.WriteUInt16LittleEndian(array5.AsSpan(6), num3);
				}
				list.Add(questAdventureRoom with
				{
					BodyHex = Convert.ToHexString(StartMapCn115.Build(map with
					{
						Records = array
					}, questAdventureRoom.Compressed)),
					NonBlockingEntities = list2.ToArray(),
					ClearSignalEntities = list3.ToArray()
				});
			}
			if (list.Select((QuestAdventureRoom r) => (r.Map.Prefix[0], r.Map.Prefix[1])).Distinct().Count() != list.Count)
			{
				throw Bad("duplicate template cell");
			}
			return template.Scene with
			{
				Profile = profile with
				{
					Rooms = list.ToArray(),
					HuntMonster = (uint)mode.Boss
				}
			};
		}
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid Oculus adventure " + why);
	}
}
