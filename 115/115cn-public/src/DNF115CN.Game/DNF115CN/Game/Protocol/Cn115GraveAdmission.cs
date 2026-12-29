using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GraveAdmission(PvfGraveCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, GraveRunStore runs)
{
	public bool AtGate(GameConnectionState c)
	{
		long? accountId = c.Session.AccountId;
		if (accountId.HasValue)
		{
			long valueOrDefault = accountId.GetValueOrDefault();
			accountId = c.Session.SelectedCharacterId;
			if (accountId.HasValue)
			{
				long valueOrDefault2 = accountId.GetValueOrDefault();
				CharacterRecord p = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)p != null)
				{
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => rules.Worlds.Contains(g.World) && g.Town == (c.QuestTownId ?? p.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : p.AreaId));
				}
			}
		}
		return false;
	}

	public void Validate(GameConnectionState c, GraveRun run)
	{
		if (c.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = c.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = c.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					if (!c.Disconnected.IsCancellationRequested)
					{
						byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == GraveRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Level)
							{
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
								{
									throw new InvalidDataException("Grave town gate rejected");
								}
								return;
							}
						}
					}
				}
			}
		}
		throw new InvalidDataException("Grave solo entry/session rejected");
	}

	public void CheckRoster(GraveRun run, DateTimeOffset now)
	{
		if (run.Period != GraveRun.Week(now) || !runs.CanEnter(run.Owner, run.Period))
		{
			throw new InvalidDataException("Grave weekly character roster is full");
		}
	}
}
