using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AsrahanScriptoriumAdmission(PvfAsrahanScriptoriumCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, SqliteInventoryStore storage, PvfContentStore content, Cn115Inventory inventory, Cn115Fatigue fatigue, AsrahanScriptoriumRunStore runs, Cn115AsrahanScriptoriumOptions options, bool neverExpire)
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

	public SpecialDungeonEconomy Quote(GameConnectionState c, AsrahanScriptoriumRun run, DateTimeOffset now)
	{
		options.Validate();
		checked
		{
			if (options.EnableLocalRules && c.Session.State == SessionState.CharacterSelected)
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
							if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == AsrahanScriptoriumRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
							{
								CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
								if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Level && inventory.Fame(player) >= rules.Fame)
								{
									if (run.Period != Cn115AsrahanScriptoriumOptions.Week(now) || runs.Entries(run.Owner, run.Period) >= runs.WeeklyEntryLimit)
									{
										throw new InvalidDataException("Scriptorium local weekly entry quota exhausted");
									}
									IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
									if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
									{
										throw new InvalidDataException("Scriptorium town gate rejected");
									}
									Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(storage, player, content, storage.List(valueOrDefault, valueOrDefault2), new Dictionary<uint, uint> { [(uint)rules.Ticket] = (uint)runs.EntryTicketCount }, neverExpire, now);
									CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(valueOrDefault, valueOrDefault2, (ushort)rules.Fatigue, now) ?? throw new InvalidDataException("Scriptorium requires the complete entry fatigue");
									return new SpecialDungeonEconomy(run.Owner, plan.GoldBefore, 0u, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
									{
										Fatigue = characterFatigueConsumption
									};
								}
							}
						}
					}
				}
			}
			throw new InvalidDataException("Scriptorium solo entry/session/level/fame rejected");
		}
	}
}
