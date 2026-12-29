using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115DazzlementAdmission(PvfDazzlementCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters)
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

	public void Validate(GameConnectionState c, DazzlementRun run)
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
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == DazzlementRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Variants[run.Dungeon].Level)
							{
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
								{
									throw new InvalidDataException("Dazzlement town gate rejected");
								}
								return;
							}
						}
					}
				}
			}
		}
		throw new InvalidDataException("Dazzlement solo entry/session rejected");
	}
}
