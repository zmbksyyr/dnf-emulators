using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Protocol.Handlers;

namespace DNF115CN.Game.Protocol;

public sealed record GmRoomTarget(int Room, byte X, byte Y, byte Direction, byte[] Placement, byte[] Identity)
{
	public string Receipt { get; } = "gm-room:" + Guid.NewGuid().ToString("N");

	public static bool PartyReady(GameConnectionState actor, IEnumerable<(GameConnectionState Connection, QuestAdventureState State, long Account, long Character)> members)
	{
		(GameConnectionState, QuestAdventureState, long, long)[] source = members.ToArray();
		QuestAdventureState current = actor.QuestAdventure;
		if (current != null && source.Any(((GameConnectionState Connection, QuestAdventureState State, long Account, long Character) p) => p.Connection == actor && p.State == current))
		{
			return source.All(delegate((GameConnectionState Connection, QuestAdventureState State, long Account, long Character) p)
			{
				if (p.Connection.QuestAdventure == p.State && !p.Connection.Disconnected.IsCancellationRequested && p.Connection.Session.AccountId == p.Account && p.Connection.Session.SelectedCharacterId == p.Character && p.State.Loaded && !p.State.Clear && !p.State.Settled)
				{
					DungeonCharacterLife life = p.State.Life;
					if ((object)life == null || !life.Dead)
					{
						return p.State.Room == current.Room;
					}
				}
				return false;
			});
		}
		return false;
	}
}
