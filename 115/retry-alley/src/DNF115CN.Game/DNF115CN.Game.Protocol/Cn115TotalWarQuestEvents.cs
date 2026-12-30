using System;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115TotalWarQuestEvents
{
	public static SpecialDungeonQuestProgress[] Plan(Cn115QuestRuntime? runtime, SqliteCharacterStore characters, TotalWarBattle battle, TotalWarRun run, int monster, string eventKey)
	{
		if (runtime == null || run.State != TotalWarRun.RunState.Succeeded || run.Id.ToString("N") != battle.RunId || run.Attempt != battle.Attempt)
		{
			return Array.Empty<SpecialDungeonQuestProgress>();
		}
		PvfTotalWarCatalog.Cell cell = run.Position;
		QuestAdventureRoom room = battle.Profile.Rooms.SingleOrDefault((QuestAdventureRoom r) => TotalWarBattle.Cell(r) == cell)
			?? throw new InvalidOperationException("Total War success has no matching PVF room");
		PvfQuestObjectives.Run context = checked(new PvfQuestObjectives.Run((int)battle.Profile.Id, battle.Profile.Difficulty, (int)room.Map.MapId));
		return battle.Members.Where((TotalWarBattle.Participant member) => member.State.Loaded && member.Connection.QuestAdventure == member.State && run.Owns(member.Account, member.Character, member.Connection.ConnectionId))
			.SelectMany(member =>
			{
				CharacterRecord? character = characters.Find(member.Account, member.Character);
				return character == null
					? Array.Empty<SpecialDungeonQuestProgress>()
					: runtime.SpecialEventPlan(character, context, monster, eventKey, run.SceneClear(cell), dungeonCleared: true, serverGroup: member.Connection.Cn115ServerNo);
			})
			.ToArray();
	}
}
