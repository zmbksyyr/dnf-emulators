using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class AsrahanLibraryBattle(string id, long attempt, QuestAdventureProfile profile, Cn115AsrahanLibraryPreparation preparation)
{
	public sealed record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }

		public bool ClearSent { get; set; }

		public bool RewardSent { get; set; }

		public bool LoadingRequested { get; set; }

		public byte? ExitOption { get; set; }
	}

	public string RunId { get; } = id;

	public long Attempt { get; } = attempt;

	public QuestAdventureProfile Profile { get; } = profile;

	public Cn115AsrahanLibraryPreparation Preparation { get; } = preparation;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();
}
