using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArbitratorAdmission(PvfArbitratorCatalog catalog, PvfDungeonTownGates gates, SqliteCharacterStore characters, SqliteInventoryStore storage, SqliteArbitratorProgressStore progress, PvfContentStore content, Cn115Inventory inventory, Cn115Fatigue fatigue, bool neverExpire, Cn115ArbitratorQualifications? qualifications = null)
{
	public Cn115GmDropRules? GmDrops { get; init; }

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
					return gates.Gates.Any((PvfDungeonTownGates.Gate g) => catalog.Worlds.Contains(g.World) && g.Town == (c.QuestTownId ?? player.TownId) && g.Area == (c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId));
				}
			}
		}
		return false;
	}

	public SpecialDungeonEconomy[] Quote(GameConnectionState leader, ArbitratorRun run, IReadOnlyList<Cn115PartyDirectory.Member> roster, DateTimeOffset now)
	{
		if (run.State != ArbitratorRun.RunState.Ready || leader.Session.SelectedCharacterId != run.Leader || !leader.QuestDungeonMenu || roster.Count < 1 || roster.Count > catalog.PartyLimit || !roster.Select((Cn115PartyDirectory.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat)).ToHashSet().SetEquals(run.Members.Select((ArbitratorRun.Member m) => (Account: m.Account, Character: m.Character, Seat: m.Seat))))
		{
			throw Bad("leader/roster");
		}
		List<SpecialDungeonEconomy> list = new List<SpecialDungeonEconomy>();
		checked
		{
			foreach (Cn115PartyDirectory.Member member in roster)
			{
				GameConnectionState c = member.Connection;
				CharacterRecord player = characters.Find(member.Account, member.Character);
				if (c != null && (object)player != null && player.TutorialCompleted && player.Level >= catalog.Level && inventory.Fame(player) >= catalog.Fame[run.Difficulty] && !c.Disconnected.IsCancellationRequested && c.Session.State == SessionState.CharacterSelected && c.Session.AccountId == member.Account && c.Session.SelectedCharacterId == member.Character)
				{
					byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
					if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && c.Cn115ServerNo == leader.Cn115ServerNo && c.Cn115ChannelNo == leader.Cn115ChannelNo && c.QuestAdventure == null && (!c.SceneEntrySent || c.TutorialReturnSent) && run.Owns(member.Account, member.Character, c.ConnectionId))
					{
						IReadOnlyList<uint> completed = characters.CompletedQuests(member.Account, member.Character);
						if (!completed.Contains((uint)catalog.Quest) || !catalog.Worlds.Any((int world) => gates.Allows(world, c.QuestTownId ?? player.TownId, c.QuestTownId.HasValue ? c.QuestTownArea : player.AreaId, player.Level, completed)))
						{
							throw Bad("town gate/quest");
						}
						SpecialDungeonOwner specialDungeonOwner = new SpecialDungeonOwner(member.Account, member.Character);
						SavedArbitratorProgress savedArbitratorProgress = progress.Read(specialDungeonOwner) ?? throw Bad("progress owner");
						if (savedArbitratorProgress != run.PreparedRewards.Single((ArbitratorRun.Reward r) => r.Character == member.Character).Before)
						{
							throw Bad("prepared progress changed");
						}
						IReadOnlyList<InventoryItemRecord> readOnlyList = storage.ListWithAccountCommonItems(specialDungeonOwner.Account, specialDungeonOwner.Character);
						Cn115EquipmentPayment.Plan plan = null;
						bool flag = false;
						Cn115GmDropRules? gmDrops = GmDrops;
						if (gmDrops != null && gmDrops.Access.FreeEntryMaterials)
						{
							plan = new Cn115EquipmentPayment.Plan((uint)storage.Gold(specialDungeonOwner.Account, specialDungeonOwner.Character), 0u, Array.Empty<EquipmentMaterialConsumption>(), Array.Empty<EquipmentSharedConsumption>());
						}
						foreach (PvfArbitratorCatalog.Pass pass in from p in catalog.Passes
							orderby p.FatigueFree descending
							where !catalog.UnavailableItems.Contains(p.Item)
							select p)
						{
							if ((object)plan != null)
							{
								break;
							}
							if (readOnlyList.Any((InventoryItemRecord r) => r.Item == pass.Item))
							{
								try
								{
									plan = Cn115EquipmentPayment.Quote(storage, player, content, readOnlyList, new Dictionary<uint, uint> { [(uint)pass.Item] = (uint)pass.Count }, neverExpire, now);
									flag = pass.FatigueFree;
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
							int num = qualifications?.Cost(specialDungeonOwner.Account, now) ?? catalog.StoneCost;
							Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
							IReadOnlyDictionary<uint, uint> dictionary2 = storage.SharedMaterials(specialDungeonOwner.Account);
							foreach (int item2 in catalog.Stones.Where((int i) => !catalog.UnavailableItems.Contains(i)))
							{
								uint item = (uint)item2;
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
								uint num3 = Math.Min((uint)num, num2);
								unchecked
								{
									if (num3 != 0)
									{
										dictionary[item] = num3;
										num -= checked((int)num3);
										if (num == 0)
										{
											break;
										}
									}
								}
							}
							if (num != 0)
							{
								throw Bad("stones/pass");
							}
							plan = Cn115EquipmentPayment.Quote(storage, player, content, readOnlyList, dictionary, neverExpire, now);
						}
						CharacterFatigueConsumption characterFatigueConsumption = (flag ? null : fatigue.QuoteMinimum(specialDungeonOwner.Account, specialDungeonOwner.Character, (ushort)catalog.Fatigue, (ushort)catalog.MinimumFatigue, now));
						if (!flag && (object)characterFatigueConsumption == null)
						{
							throw Bad("fatigue");
						}
						list.Add(new SpecialDungeonEconomy(specialDungeonOwner, plan.GoldBefore, 0u, 0u, plan.Materials, plan.Shared, Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(), Array.Empty<SpecialDungeonUsage>())
						{
							Fatigue = characterFatigueConsumption,
							ArbitratorProgress = new ArbitratorProgressChange(savedArbitratorProgress, savedArbitratorProgress.Gauge, savedArbitratorProgress.Safety, catalog.MaximumGauge, catalog.SafetyMaximum)
						});
						continue;
					}
				}
				throw Bad("member session/level/fame");
			}
			return list.ToArray();
		}
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Arbitrator admission rejected: " + reason);
	}
}
