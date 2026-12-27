using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GriefAdmission(PvfGriefCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, SqliteInventoryStore inventory, PvfContentStore content, GriefRunStore runs, bool neverExpire)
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

	public void Validate(GameConnectionState c, GriefRun run)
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
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == GriefRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Level)
							{
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
								{
									throw new InvalidDataException("Grief town gate rejected");
								}
								return;
							}
						}
					}
				}
			}
		}
		throw new InvalidDataException("Grief solo entry/session rejected");
	}

	public Cn115EquipmentPayment.Plan Quote(GameConnectionState c, GriefRun run, DateTimeOffset now)
	{
		Validate(c, run);
		CharacterRecord character = characters.Find(run.Owner.Account, run.Owner.Character);
		IReadOnlyList<InventoryItemRecord> items = inventory.List(run.Owner.Account, run.Owner.Character);
		if (run.Access.FreeEntryMaterials || runs.Entries(run.Owner, now) < rules.EnterableCount)
		{
			return Cn115EquipmentPayment.Quote(inventory, character, content, items, new Dictionary<uint, uint>(), neverExpire, now);
		}
		foreach (PvfGriefCatalog.Ticket item2 in rules.Floors[run.Floor].Tickets.Where((PvfGriefCatalog.Ticket t) => t.Mode == 1))
		{
			try
			{
				return Cn115EquipmentPayment.Quote(inventory, character, content, items, new Dictionary<uint, uint> { [(uint)item2.Item] = (uint)item2.Count }, neverExpire, now);
			}
			catch (InvalidDataException)
			{
			}
		}
		throw new InvalidDataException("Grief retry invitation missing");
	}
}
