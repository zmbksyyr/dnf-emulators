using System;
using System.Collections.Generic;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class AsrahanScriptoriumBattle(string id, long generation, GameConnectionState connection, QuestAdventureProfile profile, Cn115AsrahanScriptoriumPreparation preparation)
{
	public string RunId { get; } = id;

	public long Generation { get; } = generation;

	public GameConnectionState Connection { get; } = connection;

	public SpecialDungeonOwner Owner { get; } = new SpecialDungeonOwner(connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value);

	public QuestAdventureState State { get; } = new QuestAdventureState(profile)
	{
		RunId = $"{id}:{generation}:{connection.ConnectionId}"
	};

	public Cn115AsrahanScriptoriumPreparation Preparation { get; } = preparation;

	public bool EntrySent { get; set; }

	public bool RoomSent { get; set; }

	public bool LoadingRequested { get; set; }

	public byte[] Placement { get; set; } = Array.Empty<byte>();

	public HashSet<ushort> ActorsSent { get; } = new HashSet<ushort>();

	public HashSet<ushort> DeathsSent { get; } = new HashSet<ushort>();

	public byte[]? RewardView { get; set; }

	public byte[]? PhaseView { get; set; }

	public bool KeySent { get; set; }

	public bool ChoiceSent { get; set; }

	public bool ExclusionsSent { get; set; }

	public bool ExcludedSent { get; set; }

	public bool ClearSent { get; set; }

	public bool QuestsPending { get; set; } = true;

	public bool ExitPending { get; set; }

	public byte? ExitOption { get; set; }

	public DungeonCharacterLife? LifeSent { get; set; }
}
