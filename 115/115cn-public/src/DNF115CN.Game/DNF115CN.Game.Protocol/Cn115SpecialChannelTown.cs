using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SpecialChannelTown(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfSpecialChannelRooms rooms, SqliteCharacterStore characters)
{
	public PvfSpecialChannelRooms.Room? Room(GameConnectionState c)
	{
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if ((object)entry == null)
		{
			return null;
		}
		return rooms.Rooms.GetValueOrDefault(entry.Type);
	}

	public bool Matches(GameConnectionState c)
	{
		return (object)Room(c) != null;
	}

	public bool IsArrivalReport(GameConnectionState c, Cn115TownAreaRequest request)
	{
		PvfSpecialChannelRooms.Room room = Room(c);
		if ((object)room != null && c.QuestTownId == request.TownId && c.QuestTownArea == request.AreaId && request.TownId == room.Town && request.AreaId == room.Area && request.X == room.X && request.Y == room.Y && request.Direction == 1 && request.Trailer.Length >= 8 && BinaryPrimitives.ReadUInt32LittleEndian(request.Trailer) == request.TownId)
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(request.Trailer.AsSpan(4)) == request.AreaId;
		}
		return false;
	}

	public bool Eligible(GameConnectionState c, CharacterRecord player)
	{
		PvfSpecialChannelRooms.Room room = Room(c);
		if ((object)room == null || c.Session.AccountId != player.AccountId || !player.TutorialCompleted)
		{
			return false;
		}
		if (!channels.Entries.TryGetValue(room.Type, out PvfSpecialChannelCatalog.Entry value))
		{
			return true;
		}
		if (player.Level >= (value.MinimumLevel ?? 1))
		{
			int? minimumGrowth = value.MinimumGrowth;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault = minimumGrowth.GetValueOrDefault();
				if (player.Growth < valueOrDefault)
				{
					goto IL_00cf;
				}
			}
			minimumGrowth = value.UnlockQuest;
			if (minimumGrowth.HasValue)
			{
				int valueOrDefault2 = minimumGrowth.GetValueOrDefault();
				return characters.CompletedQuests(player.AccountId, player.Id).Contains(checked((uint)valueOrDefault2));
			}
			return true;
		}
		goto IL_00cf;
		IL_00cf:
		return false;
	}

	public CharacterRecord Project(GameConnectionState c, CharacterRecord character)
	{
		PvfSpecialChannelRooms.Room room = Room(c);
		if ((object)room == null || !Eligible(c, character))
		{
			return character;
		}
		return character with
		{
			TownId = (uint)room.Town,
			AreaId = (uint)room.Area,
			X = checked((ushort)room.X),
			Y = checked((ushort)room.Y),
			TownState = 0
		};
	}

	public bool Contains(uint town)
	{
		return rooms.Rooms.Values.Any((PvfSpecialChannelRooms.Room r) => r.Town == town);
	}

	public bool AllowsTown(GameConnectionState c, uint town)
	{
		if (Contains(town))
		{
			return Room(c)?.Town == town;
		}
		return true;
	}

	public static CharacterRecord OrdinaryArrival(CharacterRecord character)
	{
		CharacterRecord characterRecord = new CharacterRecord(0L, 0L, 0, "", Array.Empty<byte>(), 0, 0, 0, 0L, TutorialCompleted: false, 0, 38u, 0u, 1677, 222, 5, 0, CreatedAsOdyssey: false, OdysseyGraduated: false, null, 0);
		return character with
		{
			TownId = characterRecord.TownId,
			AreaId = characterRecord.AreaId,
			X = characterRecord.X,
			Y = characterRecord.Y,
			TownState = characterRecord.TownState
		};
	}
}
