using System;
using System.Collections.Generic;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class InflorescenceBattle(string id, long generation, GameConnectionState connection, QuestAdventureProfile profile, Cn115InflorescencePreparation preparation)
{
	public string RunId { get; } = id;

	public long Generation { get; } = generation;

	public GameConnectionState Connection { get; } = connection;

	public SpecialDungeonOwner Owner { get; } = new SpecialDungeonOwner(connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value);

	public QuestAdventureState State { get; } = new QuestAdventureState(profile)
	{
		RunId = $"{id}:{generation}:{connection.ConnectionId}"
	};

	public Cn115InflorescencePreparation Preparation { get; } = preparation;

	public bool EntrySent { get; set; }

	public bool RoomSent { get; set; }

	public bool LoadingRequested { get; set; }

	public byte[] Placement { get; set; } = Array.Empty<byte>();

	public HashSet<int> ActorsSent { get; } = new HashSet<int>();

	public HashSet<int> DeathsSent { get; } = new HashSet<int>();

	public HashSet<ushort> PhaseDeaths { get; } = new HashSet<ushort>();

	public byte[]? InfoView { get; set; }

	public bool RewardSent { get; set; }

	public bool ClearSent { get; set; }

	public bool QuestsPending { get; set; }

	public byte? ExitOption { get; set; }

	public DungeonCharacterLife? LifeSent { get; set; }
}
