using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCurseAdmission(PvfRubyCurseCatalog catalog, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, SqliteInventoryStore inventory, Cn115Fatigue fatigue)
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
				CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
				if ((object)player != null)
				{
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => g.World == catalog.World && g.Town == (c.QuestTownId ?? player.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId));
				}
			}
		}
		return false;
	}

	public SpecialDungeonEconomy Quote(GameConnectionState c, int dungeon, bool continuing, DateTimeOffset now)
	{
		checked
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
							if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)))
							{
								CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
								if ((object)characterRecord != null && characterRecord.TutorialCompleted && characterRecord.Level >= catalog.MinimumLevel && (continuing || (c.QuestAdventure == null && c.QuestDungeonMenu && gates.Allows(catalog.World, c.QuestTownId ?? characterRecord.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : characterRecord.AreaId, characterRecord.Level, characters.CompletedQuests(valueOrDefault, valueOrDefault2)))))
								{
									PvfRubyCurseCatalog.FloorRule? floorRule = catalog.FindFloor(dungeon);
									int hiddenFatigue;
									if ((object)floorRule == null)
									{
										if (!catalog.HiddenDungeons.ContainsKey(dungeon))
										{
											throw Bad("dungeon");
										}
										hiddenFatigue = catalog.HiddenFatigue;
									}
									else
									{
										hiddenFatigue = floorRule.Fatigue;
									}
									int num = hiddenFatigue;
									CharacterFatigueConsumption characterFatigueConsumption = fatigue.Quote(valueOrDefault, valueOrDefault2, (ushort)num, now) ?? throw Bad("fatigue");
									return new SpecialDungeonEconomy(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), (uint)inventory.Gold(valueOrDefault, valueOrDefault2), 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
									{
										Fatigue = characterFatigueConsumption
									};
								}
							}
						}
					}
				}
			}
			throw Bad("solo member or entry gate");
		}
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Ruby admission rejected: " + detail);
	}
}
