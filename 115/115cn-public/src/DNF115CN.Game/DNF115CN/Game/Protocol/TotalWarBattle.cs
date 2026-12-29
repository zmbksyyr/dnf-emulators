using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed partial class TotalWarBattle(string runId, long attempt, QuestAdventureProfile profile)
{
	public sealed partial record Participant(long Account, long Character, byte Seat, GameConnectionState Connection, QuestAdventureState State)
	{
		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }

		public HashSet<(int Generation, int Actor)> Spawned { get; } = new HashSet<(int, int)>();
	}

	public sealed record PatrolActor(int Id, ushort Actor, byte[] Record, int SpawnX, int SpawnY)
	{
		public int Slot => -Id;

		public uint Monster => BinaryPrimitives.ReadUInt32LittleEndian(Record.AsSpan(8));
	}

	public string RunId { get; } = runId;

	public long Attempt { get; } = attempt;

	public QuestAdventureProfile Profile { get; } = profile;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	internal List<PatrolActor> PatrolRoster { get; } = new List<PatrolActor>();

	public IReadOnlyList<PatrolActor> PatrolActors => PatrolRoster.AsReadOnly();

	public static PvfTotalWarCatalog.Cell Cell(QuestAdventureRoom room)
	{
		return new PvfTotalWarCatalog.Cell(room.Map.Prefix[0], room.Map.Prefix[1]);
	}
}
