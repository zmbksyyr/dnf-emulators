using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class Conquest115Battle(string id, long attempt, QuestAdventureProfile profile, Cn115Conquest115Preparation preparation)
{
	public sealed record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }

		public bool FullRoomRequired { get; set; } = true;

		public bool ClearSent { get; set; }

		public bool ClearAcknowledged { get; set; }

		public bool RewardSent { get; set; }

		public bool LoadingRequested { get; set; }

		public bool PeerSyncPendingOnLoad { get; set; }

		public bool PreservePreviousScene { get; set; }

		public System.DateTimeOffset? SoloLobbyDue { get; set; }
	}

	public string RunId { get; } = id;

	public long Attempt { get; } = attempt;

	public QuestAdventureProfile Profile { get; } = profile;

	public Cn115Conquest115Preparation Preparation { get; } = preparation;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new();

	internal List<Participant> Roster { get; } = new();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();
}
