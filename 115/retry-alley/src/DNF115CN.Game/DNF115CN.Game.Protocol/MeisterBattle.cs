using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class MeisterBattle(string runId, long attempt, int phase, QuestAdventureProfile profile)
{
	public sealed record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }
	}

	public string RunId { get; } = runId;

	public long Attempt { get; } = attempt;

	public int Phase { get; } = phase;

	public QuestAdventureProfile Profile { get; } = profile;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	public static PvfMeisterCatalog.Cell Cell(QuestAdventureRoom room)
	{
		return new PvfMeisterCatalog.Cell(room.Map.Prefix[0], room.Map.Prefix[1]);
	}
}
