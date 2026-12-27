using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class BlackPurgatoryBattle(string runId, long attempt, QuestAdventureProfile profile, Cn115BlackPurgatoryPreparation preparation)
{
	public sealed record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		internal Cn110MovieDelivery Delivery { get; } = new(Connection.Session.ReadIdentity());

		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }
	}

	public Cn115BlackPurgatoryPreparation Preparation { get; } = preparation;

	public string RunId { get; } = runId;

	public long Attempt { get; } = attempt;

	public QuestAdventureProfile Profile { get; } = profile;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	public static PvfSeonDungeon.Cell Cell(QuestAdventureRoom room)
	{
		return new PvfSeonDungeon.Cell(room.Map.Prefix[0], room.Map.Prefix[1]);
	}
}
