using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WatcherAdmission(PvfWatcherCatalog catalog, PvfDungeonTownGates gates, Cn115PartyDirectory parties, SqliteCharacterStore characters, SqliteInventoryStore inventory, SqliteWatcherGaugeStore gauges, PvfContentStore content, Cn115Fatigue fatigue, bool neverExpire)
{
	public Cn115GmDropRules? GmDrops { get; set; }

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
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => catalog.Worlds.Contains(g.World) && g.Town == (c.QuestTownId ?? p.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : p.AreaId));
				}
			}
		}
		return false;
	}

	public SpecialDungeonEconomy Quote(GameConnectionState c, WatcherRun run, DateTimeOffset now)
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
						if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && (parties.Find(c) is not { } pComp || Cn115PartyDirectory.IsCompanionOnlyParty(pComp)) && run.Owns(new WatcherRun.Character(valueOrDefault, valueOrDefault2), c.ConnectionId) && run.State == WatcherRun.RunState.Ready && c.Cn115ServerNo == run.Server && c.Cn115ChannelNo == run.Channel && c.QuestAdventure == null && c.QuestDungeonMenu && (!c.SceneEntrySent || c.TutorialReturnSent))
						{
							CharacterRecord player = characters.Find(valueOrDefault, valueOrDefault2);
							if ((object)player != null && player.TutorialCompleted && player.Level >= run.Variant.Level)
							{
								IReadOnlyList<uint> complete = characters.CompletedQuests(valueOrDefault, valueOrDefault2);
								if (!catalog.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, complete)) || (run.Variant.Paid ? (!complete.Contains((uint)catalog.UnlockQuest)) : (!characters.ActiveQuests(valueOrDefault, valueOrDefault2).Any((QuestRecord q) => q.Id == catalog.UnlockQuest))))
								{
									throw Bad("gate/quest");
								}
								SpecialDungeonOwner owner = new SpecialDungeonOwner(valueOrDefault, valueOrDefault2);
								SavedWatcherGauge savedWatcherGauge;
								int num2;
								CharacterFatigueConsumption characterFatigueConsumption;
								IReadOnlyList<InventoryItemRecord> readOnlyList;
								Cn115EquipmentPayment.Plan plan;
								checked
								{
									uint num = (uint)inventory.Gold(valueOrDefault, valueOrDefault2);
									if (!run.Variant.Paid)
									{
										return new SpecialDungeonEconomy(owner, num, 0u, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>(), Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>());
									}
									savedWatcherGauge = gauges.Read(owner) ?? throw Bad("gauge owner");
									num2 = ((run.Encounter.Dungeon == catalog.RewardDungeon) ? catalog.RequiredGauge : 0);
									if (savedWatcherGauge.Gauge < num2)
									{
										throw Bad("gauge cost");
									}
									characterFatigueConsumption = fatigue.QuoteMinimum(valueOrDefault, valueOrDefault2, (ushort)run.Variant.Fatigue, (ushort)run.Variant.MinimumFatigue, now) ?? throw Bad("fatigue");
									readOnlyList = inventory.ListWithAccountCommonItems(valueOrDefault, valueOrDefault2);
									plan = null;
									Cn115GmDropRules? gmDrops = GmDrops;
									if (gmDrops != null && gmDrops.Access.FreeEntryMaterials)
									{
										plan = new Cn115EquipmentPayment.Plan(num, 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>());
									}
								}
								foreach (PvfWatcherCatalog.Pass pass in catalog.Passes.Where((PvfWatcherCatalog.Pass p) => p.Dungeon == run.Encounter.Dungeon))
								{
									if ((object)plan != null)
									{
										break;
									}
									if (readOnlyList.Any((InventoryItemRecord i) => i.Item == pass.Item))
									{
										try
										{
											plan = Cn115EquipmentPayment.Quote(inventory, player, content, readOnlyList, new Dictionary<uint, uint> { [(uint)pass.Item] = 1u }, neverExpire, now);
										}
										catch (InvalidDataException)
										{
											continue;
										}
										break;
									}
								}
								if ((object)plan == null)
								{
									int num3 = run.Variant.StoneCost;
									Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
									IReadOnlyDictionary<uint, uint> dictionary2 = inventory.SharedMaterials(valueOrDefault);
									checked
									{
										foreach (InventoryItemRecord item2 in from r in readOnlyList
											where ((r.Address.Space == 0 && r.Address.Slot >= 2) || SqliteAccountCommonItemStore.IsAccountSpace(r.Address.Space)) && catalog.Stones.Contains((int)r.Item) && !SqliteAccountMaterialStore.Contains(r.Item)
											orderby r.Address.Slot
											select r)
										{
											if (item2.State.Length != 212 || item2.Sockets.Length != 0 || item2.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(2)) != item2.Item)
											{
												continue;
											}
											PvfContentRecord pvfContentRecord = content.FindStackable(item2.Item);
											if ((object)pvfContentRecord == null || !Cn115MaterialInventory.CanConsume(item2, PvfStackableInventoryRules.Read(pvfContentRecord)) || Cn115ItemExpiration.IsExpired(item2.State, PvfStackableInventoryRules.Read(pvfContentRecord).ExpirationLocal, now, neverExpire))
											{
												continue;
											}
											uint num4 = Math.Min((uint)num3, BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(6)));
											if (num4 != 0)
											{
												dictionary[item2.Item] = dictionary.GetValueOrDefault(item2.Item) + num4;
												unchecked
												{
													num3 -= checked((int)num4);
													if (num3 == 0)
													{
														break;
													}
												}
											}
										}
									}
									if (num3 > 0)
									{
										foreach (int item3 in catalog.Stones.Where((int i) => SqliteAccountMaterialStore.Contains((uint)i)))
										{
											uint num5 = Math.Min(checked((uint)num3), dictionary2.GetValueOrDefault((uint)item3));
											if (num5 != 0)
											{
												dictionary[(uint)item3] = num5;
												num3 -= checked((int)num5);
												if (num3 == 0)
												{
													break;
												}
											}
										}
									}
									if (num3 > 0)
									{
										throw Bad("stones/pass");
									}
									plan = Cn115EquipmentPayment.Quote(inventory, player, content, readOnlyList, dictionary, neverExpire, now);
								}
								return new SpecialDungeonEconomy(owner, plan.GoldBefore, 0u, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
								{
									Fatigue = characterFatigueConsumption,
									WatcherGauge = new WatcherGaugeChange(savedWatcherGauge, savedWatcherGauge.Gauge - num2, catalog.MaximumGauge)
								};
							}
						}
					}
				}
			}
		}
		throw Bad("solo entry/session");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Watcher admission rejected: " + reason);
	}
}
