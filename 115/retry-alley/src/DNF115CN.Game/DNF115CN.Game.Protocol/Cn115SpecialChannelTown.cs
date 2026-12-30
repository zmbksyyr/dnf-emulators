using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SpecialChannelTown(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfSpecialChannelRooms rooms, SqliteCharacterStore characters, Func<CharacterRecord, uint> fame)
{
	private static readonly HashSet<int> FameGatedRaidChannelKinds = new HashSet<int> { 112, 121 };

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
		if (channels.Entries.TryGetValue(room.Type, out PvfSpecialChannelCatalog.Entry value))
		{
			if (player.Level < (value.MinimumLevel ?? 1))
			{
				return false;
			}
			int? minimumGrowth = value.MinimumGrowth;
			if (minimumGrowth.HasValue && player.Growth < minimumGrowth.GetValueOrDefault())
			{
				return false;
			}
			minimumGrowth = value.UnlockQuest;
			// 22949 is a server-group account quest. Use the same authoritative group as progression;
            // legacy rows follow the quest store’s own migration rules.
            if (minimumGrowth.HasValue && !(room.Type == PvfLibraryExpedition.Channel && minimumGrowth == PvfLibraryExpedition.Unlock
                ? characters.CompletedGroupQuests(player.AccountId, player.Id, c.Cn115ServerNo)
                : characters.CompletedQuests(player.AccountId, player.Id)).Contains(checked((uint)minimumGrowth.Value)))
			{
				return false;
			}
		}
        // Castle and Final Trial: CTP admission, no legacy row. The side quest requires a clear, not the reverse.
        if(room.Type is 117 or 122)return player.Level>=115 && channels.ChannelMinimumFame.TryGetValue(room.Type,out uint castleFame) && fame(player)>=castleFame;
		// These two 2026 raid channels have channel-entry fame data but no legacy admission rows.
		return !FameGatedRaidChannelKinds.Contains(room.Type) || !channels.ChannelMinimumFame.TryGetValue(room.Type, out uint minimumFame) || fame(player) >= minimumFame;
	}

	public bool CanEnter(GameConnectionState c)
	{
		long? accountId = c.Session.AccountId;
		long? characterId = c.Session.SelectedCharacterId;
		if (!Matches(c) || c.Session.State != SessionState.CharacterSelected || !accountId.HasValue || !characterId.HasValue)
		{
			return false;
		}
		CharacterRecord character = characters.Find(accountId.Value, characterId.Value);
		return character != null && Eligible(c, character);
	}

	public CharacterRecord? Project(GameConnectionState c, CharacterRecord character)
	{
		PvfSpecialChannelRooms.Room room = Room(c);
		if ((object)room == null)
		{
			return character;
		}
		if (!Eligible(c, character))
		{
			return null;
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
			if (Room(c)?.Town != town)
			{
				return false;
			}
			return CanEnter(c);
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
