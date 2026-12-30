using System;
using System.Collections.Generic;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class SpiritHeavenBattle(string id, long attempt, GameConnectionState connection, QuestAdventureProfile profile, Cn115SpiritHeavenPreparation preparation)
{
	public string RunId { get; } = id;

	public long Attempt { get; } = attempt;

	public GameConnectionState Connection { get; } = connection;

	public SpecialDungeonOwner Owner { get; } = new SpecialDungeonOwner(connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value);

	public QuestAdventureState State { get; } = new QuestAdventureState(profile)
	{
		RunId = $"{id}:{attempt}:{connection.ConnectionId}"
	};

	public Cn115SpiritHeavenPreparation Preparation { get; } = preparation;

	public bool EntrySent { get; set; }

	public bool RoomSent { get; set; }

	public bool LoadingRequested { get; set; }

	public byte[] Placement { get; set; } = Array.Empty<byte>();

	public bool QuestsPending { get; set; } = true;

	public byte? ExitOption { get; set; }

	public HashSet<SemiraidEncounter.Death> DeathsSent { get; } = new HashSet<SemiraidEncounter.Death>();

	public DungeonCharacterLife? LifeSent { get; set; }

	public SpiritHeavenCn115.Cell[] Cells { get; init; } = Array.Empty<SpiritHeavenCn115.Cell>();

	public bool FromMenu { get; init; }

	public bool RewardSent { get; set; }

	public int? TimerSent { get; set; }
}
