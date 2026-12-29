using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Channels;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SpecialChannelTown(ChannelScriptCatalog script, PvfSpecialChannelCatalog channels, PvfSpecialChannelRooms rooms, SqliteCharacterStore characters)
{
	public Cn110SpecialAdmissionR24? SpecialAdmission { get; set; }

    public string? AdmissionRefusal(GameConnectionState c, CharacterRecord player, int? capacity = null, uint? dungeon = null)
    {
        return SpecialAdmission?.Refusal(script.Find(c.Cn115ServerNo, c.Cn115ChannelNo), player, capacity,
            c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, dungeon);
    }

    public bool MineRecruitment(GameConnectionState c, CharacterRecord player, uint? dungeon)
        => (c.QuestTownId ?? player.TownId) == 218 &&
            SpecialAdmission?.IsMine(script.Find(c.Cn115ServerNo,c.Cn115ChannelNo),dungeon) == true;

    public int? WorldBossDungeon(GameConnectionState c, CharacterRecord player, DateOnly day, uint? requested=null)
        => (c.QuestTownId ?? player.TownId)==230 ?
            SpecialAdmission?.WorldBossDungeon(script.Find(c.Cn115ServerNo,c.Cn115ChannelNo),day,requested) : null;

    public int? SharedRuntime(GameConnectionState c, CharacterRecord player, uint dungeon, DateOnly day)
    {
        var room = Room(c);
        if (room == null || (c.QuestTownId ?? player.TownId) != room.Town) return null;
        int? type = SpecialAdmission?.SharedRuntime(script.Find(c.Cn115ServerNo, c.Cn115ChannelNo), dungeon, day);
        if (type.HasValue)
        {
            string? refusal = type.Value == 101
                ? AdmissionRefusal(c, player, capacity: 1, dungeon: dungeon)
                : AdmissionRefusal(c, player, capacity: null, dungeon: dungeon);
            if (refusal != null) throw new InvalidOperationException(refusal);
            if (!Eligible(c, player)) throw new InvalidOperationException("当前角色不满足专用频道准入条件。");
        }
        return type;
    }

    public bool IsMoonLakeTarget(GameConnectionState c, uint? dungeon = null)
        => SpecialAdmission?.IsMoonLake(script.Find(c.Cn115ServerNo, c.Cn115ChannelNo), dungeon) == true;

    public bool IsNightmareTarget(GameConnectionState c, uint dungeon)
        => SpecialAdmission?.IsNightmare(script.Find(c.Cn115ServerNo,c.Cn115ChannelNo),dungeon) == true;

    public bool AllowsArrival(GameConnectionState c, CharacterRecord player, uint town)
    {
        return c.QuestTownId == town || Room(c)?.Town != town ||
            SpecialAdmission?.Applies(script.Find(c.Cn115ServerNo, c.Cn115ChannelNo)) != true || Eligible(c, player);
    }

    public PvfSpecialChannelRooms.Room? Room(GameConnectionState c)
	{
		ChannelScriptCatalog.Entry entry = script.Find(c.Cn115ServerNo, c.Cn115ChannelNo);
		if ((object)entry == null || rooms == null)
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
		if ((object)room != null && c.QuestTownId == request.TownId && c.QuestTownArea == request.AreaId && request.TownId == room.Town && request.AreaId == room.Area && request.X == room.X && request.Y == room.Y && request.Direction == 1)
		{
			return Cn110TownTravel.MatchesSource(request.Trailer, request.TownId, request.AreaId);
		}
		return false;
	}

	public string? IneligibilityReason(GameConnectionState c, CharacterRecord player)
	{
		PvfSpecialChannelRooms.Room? room = Room(c);
		if ((object)room == null)
		{
			return null;
		}
		if (c.Session.AccountId != player.AccountId)
		{
			return "当前账号状态异常，已返回普通城镇。";
		}
		if (!player.TutorialCompleted)
		{
			return "请先完成新手引导后再进入专用频道，已返回普通城镇。";
		}
		if (AdmissionRefusal(c, player) is { } admission)
		{
			return admission + " 已返回普通城镇。";
		}
		if (channels == null || !channels.Entries.TryGetValue(room.Type, out PvfSpecialChannelCatalog.Entry? value))
		{
			return null;
		}
		int minimumLevel = value.MinimumLevel ?? 1;
		if (player.Level < minimumLevel)
		{
			return $"进入该专用频道需要等级 {minimumLevel}（当前 {player.Level}），已返回普通城镇。";
		}
		if (value.MinimumGrowth is int minimumGrowth && player.Growth < minimumGrowth)
		{
			return "进入该专用频道需要满足转职要求，已返回普通城镇。";
		}
		if (value.UnlockQuest is int unlockQuest && !HasUnlockQuest(player.AccountId, player.Id, value, unlockQuest))
		{
			return value.OpenByQuestAccept
				? $"进入该专用频道需要先接取或完成前置任务 {unlockQuest}，已返回普通城镇。"
				: $"进入该专用频道需要先完成前置任务 {unlockQuest}，已返回普通城镇。";
		}
		return null;
	}

	private bool HasUnlockQuest(long accountId, long characterId, PvfSpecialChannelCatalog.Entry entry, int questId)
	{
		// Live PVF etc/enterablespecialchannel.cos leaves stale BleedingMine side quest 22949 on channel 116
		// (Grand Constellation Turtle Library), whereas etc/cs_channeldetails.cos and etc/contentsopencondition.ctp
		// gate channel 116 solely by Lv115 + Fame 91582 (checked above by MinimumLevel and AdmissionRefusal).
		if (entry.Channel == PvfZodiacLibraryCatalog.ChannelType && questId == 22949)
		{
			return true;
		}
		if (characters == null)
		{
			return false;
		}
		uint questKey = checked((uint)questId);
		if (characters.CompletedQuests(accountId, characterId).Contains(questKey))
		{
			return true;
		}
		if (entry.OpenByQuestAccept && characters.ActiveQuests(accountId, characterId).Any(q => q.Id == questId))
		{
			return true;
		}
		if (entry.AccountEnterQuestBitPosition.HasValue)
		{
			foreach (CharacterRecord sibling in characters.List(accountId))
			{
				if (sibling.Id == characterId)
				{
					continue;
				}
				if (characters.CompletedQuests(accountId, sibling.Id).Contains(questKey))
				{
					return true;
				}
				if (entry.OpenByQuestAccept && characters.ActiveQuests(accountId, sibling.Id).Any(q => q.Id == questId))
				{
					return true;
				}
			}
		}
		return false;
	}

	public bool Eligible(GameConnectionState c, CharacterRecord player)
	{
		return (object)Room(c) != null && IneligibilityReason(c, player) == null;
	}

	public CharacterRecord Project(GameConnectionState c, CharacterRecord character)
	{
		PvfSpecialChannelRooms.Room? room = Room(c);
		if ((object)room == null)
		{
			return character;
		}
		if (!Eligible(c, character))
		{
			return character.TownId == room.Town ? OrdinaryArrival(character) : character;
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
		return rooms != null && rooms.Rooms.Values.Any((PvfSpecialChannelRooms.Room r) => r.Town == town);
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
