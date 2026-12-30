using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class RaidBattle(string runId, byte party, QuestAdventureProfile profile)
{
	public sealed class Participant(long account, long character, byte seat, GameConnectionState connection, QuestAdventureState state)
	{
		public long Account { get; } = account;

		public long Character { get; } = character;

		public byte Seat { get; } = seat;

		public GameConnectionState Connection { get; } = connection;

		public QuestAdventureState State { get; } = state;

		public bool EntrySent { get; set; }

		public bool RoomSent { get; set; }

		public bool ClearSent { get; set; }

		public bool MistReady { get; set; }

		public HashSet<(int Generation, int Actor)> Spawned { get; } = new HashSet<(int, int)>();
	}

	public sealed record Actor(int Location, long Generation, string Monster, int Room, BakalBattleCn115.Monster Wire)
	{
		public bool Defeated { get; set; }

		public bool DeathReported { get; set; }
	}

	public string RunId { get; } = runId;

	public string SceneId { get; } = Guid.NewGuid().ToString("N");

	public byte Party { get; } = party;

	public QuestAdventureProfile Profile { get; } = profile;

	internal Dictionary<(int, int), HashSet<ushort>> Deaths { get; } = new Dictionary<(int, int), HashSet<ushort>>();

	internal List<Participant> Roster { get; } = new List<Participant>();

	public IReadOnlyList<Participant> Members => Roster.AsReadOnly();

	public List<Actor> Actors { get; } = new List<Actor>();

	public long ReturnSerial { get; set; }

	public bool IndependentRooms { get; internal set; }

	public long Leader => Roster.OrderBy((Participant m) => m.Seat).First().Character;
}
