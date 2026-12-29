using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115InflorescenceAdmission(PvfInflorescenceCatalog rules, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, SqliteInventoryStore storage, PvfContentStore content, Cn115Inventory inventory, Cn115Fatigue fatigue, InflorescenceRunStore runs, bool neverExpire)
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

	public SpecialDungeonEconomy Quote(GameConnectionState c, InflorescenceRun run, DateTimeOffset now)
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
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new SpecialDungeonOwner(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == InflorescenceRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= rules.Level)
							{
								if (inventory.Fame(player) < rules.Fame)
								{
									throw new InvalidDataException("Infinite Inflorescence fame requirement failed");
								}
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!rules.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)))
								{
									throw new InvalidDataException("Infinite Inflorescence town gate rejected");
								}
								IReadOnlyList<InventoryItemRecord> readOnlyList = storage.ListWithAccountCommonItems(valueOrDefault, valueOrDefault2);
								Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
								int num = runs.StoneCost;
								IReadOnlyDictionary<uint, uint> dictionary2 = ((num > 0) ? storage.SharedMaterials(valueOrDefault) : null);
								foreach (int item2 in rules.Stones.Where((int s) => !rules.UnavailableItems.Contains(s)))
								{
									if (num == 0)
									{
										break;
									}
									uint item;
									uint num3;
									checked
									{
										item = (uint)item2;
										uint num2 = 0u;
										if (SqliteAccountMaterialStore.Contains(item))
										{
											num2 = dictionary2.GetValueOrDefault(item);
										}
										else
										{
											PvfContentRecord pvfContentRecord = content.FindStackable(item);
											if ((object)pvfContentRecord != null)
											{
												PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
												foreach (InventoryItemRecord item3 in readOnlyList.Where((InventoryItemRecord r) => r.Item == item && Cn115MaterialInventory.CanConsume(r, rule)))
												{
													if (item3.State.Length == 212 && item3.Sockets.Length == 0 && item3.Auxiliary.Length == 0 && BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(2)) == item && !Cn115ItemExpiration.IsExpired(item3.State, rule.ExpirationLocal, now, neverExpire))
													{
														num2 += BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(6));
													}
												}
											}
										}
										num3 = Math.Min((uint)num, num2);
									}
									if (num3 != 0)
									{
										dictionary[item] = num3;
										num -= checked((int)num3);
									}
								}
								if (num != 0)
								{
									throw new InvalidDataException("Infinite Inflorescence entry stone missing");
								}
								Cn115EquipmentPayment.Plan plan = Cn115EquipmentPayment.Quote(storage, player, content, readOnlyList, dictionary, neverExpire, now);
								CharacterFatigueConsumption characterFatigueConsumption = checked(fatigue.QuoteMinimum(valueOrDefault, valueOrDefault2, (ushort)rules.Fatigue, (ushort)rules.MinimumFatigue, now)) ?? throw new InvalidDataException("Infinite Inflorescence requires the minimum entry fatigue");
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
		throw new InvalidDataException("Infinite Inflorescence solo entry/session/level rejected");
	}
}
