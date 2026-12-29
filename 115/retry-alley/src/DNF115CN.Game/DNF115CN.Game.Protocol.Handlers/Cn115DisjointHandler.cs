using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DisjointHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfContentStore equipment, Cn115DisjointRules rules, PvfDisjointNpcCatalog npcs, IProtocolLog log, uint sellPermille, PvfWeiyangDisjointCatalog? weiyang = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public Cn115BoostUpTraining? Training { get; init; }

	public Cn115PassActivities? PassActivities { get; init; }

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public Func<int, int>? Draw { get; init; }

	public byte Category => 1;

	public ushort OpCode => 26;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 29)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		string key = $"disjoint:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		bool journalWindow = false;
		checked
		{
			byte[] response;
			try
			{
				DisjointCn115.Request request = DisjointCn115.Parse(array);
				journalWindow = request.Space == 0 && request.Tool == -1 && npcs.IsEquipmentJournalWindow(request.Npc);
				InventoryUseResult inventoryUseResult = store.FindUse(valueOrDefault, valueOrDefault2, key, array);
				InventoryItemRecord[] array2;
				Dictionary<uint, uint> dictionary;
				uint num3;
				OptionCollectionChange[] collection;
				SqliteInventoryStore sqliteInventoryStore;
				CashShopDelivery[] newItems2;
				InventoryStackUpdate[] updates2;
				byte[] response2;
				ArmoryAddition[] armory;
				object trainingMission;
				IReadOnlyList<ActivityStateGrant> activityProgress = Array.Empty<ActivityStateGrant>();
				if ((object)inventoryUseResult == null)
				{
					byte space = request.Space;
					bool flag = ((space == 0 || space == 47) ? true : false);
					if (!flag || request.Tool != -1 || (request.Space == 47 && weiyang == null))
					{
						throw new InvalidDataException($"Unverified disjoint source space={request.Space} tool={request.Tool} npc={request.Npc}");
					}
					if (!npcs.Allows(request.Npc))
					{
						throw new InvalidDataException($"NPC {request.Npc} has no PVF [disjoint item] role");
					}
					store.SharedMaterials(valueOrDefault);
					IReadOnlyList<InventoryItemRecord> owned = inventory.Items(character);
					array2 = request.Slots.Select((ushort slot) => owned.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.Space, (short)slot)) ?? throw new InvalidDataException("Disjoint source missing")).ToArray();
					dictionary = new Dictionary<uint, uint>();
					Dictionary<uint, uint> dictionary2 = new Dictionary<uint, uint>();
					Dictionary<uint, ArmoryAddition> dictionary3 = new Dictionary<uint, ArmoryAddition>();
					List<PvfWeiyangDisjointCatalog.Reward> list = new List<PvfWeiyangDisjointCatalog.Reward>();
					inventory.Armory.Initialize(character);
					InventoryItemRecord[] array3 = array2;
					foreach (InventoryItemRecord inventoryItemRecord in array3)
					{
						if (inventoryItemRecord.State.Length != 212 || inventoryItemRecord.State[10] != 0 || (request.Space == 0 && inventoryItemRecord.Address.Slot < 9))
						{
							throw new InvalidDataException("Source requires separate disjoint handling");
						}
                        // [SERVER_POLICY] The rental selector requires a disjoint restriction but does
                        // not declare a training group. Do not mint permanent materials from rentals.
                        if (Cn115EventJewelry.IsRental(inventoryItemRecord.Item))
                            throw new InvalidDataException("Timed rental jewelry cannot be dismantled");
						PvfBoostUpTrainingItemRestrictions pvfBoostUpTrainingItemRestrictions = Training?.Restrictions;
						bool flag2 = journalWindow && (Training?.Owns(connection, character) ?? false) && (object)pvfBoostUpTrainingItemRestrictions?.Read(inventoryItemRecord) != null && (pvfBoostUpTrainingItemRestrictions.JournalOnly(inventoryItemRecord) || pvfBoostUpTrainingItemRestrictions.BanTradableSoul(inventoryItemRecord));
						bool flag3 = request.Space == 0 && npcs.RegistersEquipment(request.Npc);
						if (pvfBoostUpTrainingItemRestrictions != null)
						{
							PvfBoostUpTrainingItemRestrictions pvfBoostUpTrainingItemRestrictions2 = pvfBoostUpTrainingItemRestrictions;
							if (!flag3)
							{
								if (!pvfBoostUpTrainingItemRestrictions2.JournalOnly(inventoryItemRecord))
								{
									PvfBoostUpTrainingItemRestrictions.Rule? rule = pvfBoostUpTrainingItemRestrictions2.Read(inventoryItemRecord);
									if ((object)rule == null || !rule.Properties.Contains("restrict disjoint"))
									{
										goto IL_04d5;
									}
								}
								throw new InvalidDataException("Training equipment permits equipment-journal disjoint only");
							}
						}
						goto IL_04d5;
						IL_04d5:
						PvfContentRecord pvfContentRecord = equipment.FindEquipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Source is not equipment");
						if (request.Space == 47)
						{
							(short, short)? tuple = inventory.OddBagRange(inventoryItemRecord.Item);
							if (tuple.HasValue)
							{
								(short, short) valueOrDefault3 = tuple.GetValueOrDefault();
								if (inventoryItemRecord.Address.Slot >= valueOrDefault3.Item1 && inventoryItemRecord.Address.Slot <= valueOrDefault3.Item2)
								{
									PvfWeiyangDisjointCatalog.Reward reward = weiyang.Quote(pvfContentRecord);
									list.Add(reward);
									dictionary[reward.Item] = dictionary.GetValueOrDefault(reward.Item) + reward.Count;
									continue;
								}
							}
							throw new InvalidDataException("Odd disjoint requires an owned unequipped source");
						}
						if (PvfEquipmentRules.Read(pvfContentRecord)?.Type == "[odd]")
						{
							throw new InvalidDataException("Odd source is outside its dedicated bag");
						}
						if (flag3)
						{
							ArmoryAddition addition = PvfEquipmentArmory.Default.Registration(pvfContentRecord, id => equipment.FindEquipment(id));
							if (addition != null)
							{
								ArmoryAddition prior = dictionary3.GetValueOrDefault(addition.Item);
								dictionary3[addition.Item] = addition with { Quantity = checked((prior?.Quantity ?? 0) + addition.Quantity) };
							}
						}
						foreach (var item5 in rules.Roll(pvfContentRecord, sellPermille, Draw, flag3, PvfBoostUpTrainingItemRestrictions.ZeroPrice(inventoryItemRecord.State), PvfPackageResultFlags.BansTradableSoul(inventoryItemRecord.State)))
						{
							uint item3 = item5.Item;
							uint item4 = item5.Count;
							dictionary[item3] = dictionary.GetValueOrDefault(item3) + item4;
						}
						if (flag2)
						{
							(uint, uint)? tuple2 = Training.TrainingJournalNotice(character, inventoryItemRecord, pvfContentRecord);
							if (tuple2.HasValue)
							{
								(uint, uint) valueOrDefault5 = tuple2.GetValueOrDefault();
								dictionary2[valueOrDefault5.Item1] = dictionary2.GetValueOrDefault(valueOrDefault5.Item1) + valueOrDefault5.Item2;
							}
						}
					}
					Cn115StackGrantPlanner.Plan plan = delivery.Plan(owned, dictionary.Select((KeyValuePair<uint, uint> p) => (Key: p.Key, Value: p.Value)).ToArray()) ?? throw new InvalidDataException("Disjoint rewards do not fit inventory");
					List<DisjointCn115.Reward> list2 = new List<DisjointCn115.Reward>();
					CashShopDelivery[] newItems = plan.NewItems;
					foreach (CashShopDelivery cashShopDelivery in newItems)
					{
						list2.Add(new DisjointCn115.Reward((ushort)cashShopDelivery.Address.Slot, cashShopDelivery.Item, BinaryPrimitives.ReadUInt32LittleEndian(cashShopDelivery.State.AsSpan(6))));
					}
					InventoryStackUpdate[] updates = plan.Updates;
					foreach (InventoryStackUpdate inventoryStackUpdate in updates)
					{
						list2.Add(new DisjointCn115.Reward((ushort)inventoryStackUpdate.Before.Address.Slot, inventoryStackUpdate.Before.Item, BinaryPrimitives.ReadUInt32LittleEndian(inventoryStackUpdate.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(inventoryStackUpdate.Before.State.AsSpan(6))));
					}
					list2.AddRange(dictionary2.Select((KeyValuePair<uint, uint> n) => new DisjointCn115.Reward(ushort.MaxValue, n.Key, n.Value)));
					if (list.Count > 0)
					{
						list2 = OddRewards(list, list2);
					}
					num3 = (uint)store.Gold(valueOrDefault, valueOrDefault2);
					response = DisjointCn115.Success(request.Slots, list2, num3, request.Space);
					collection = inventory.OptionCollection?.Collect(character, array2);
					sqliteInventoryStore = store;
					newItems2 = plan.NewItems;
					updates2 = plan.Updates;
					response2 = response;
					// A disjoint request may contain several copies of the same equipment.
					// PVF armory caps are per item, while the source rows must still be
					// consumed and their normal materials/gold rewards applied.  Clamp only
					// the journal addition to the remaining per-item capacity; passing the
					// aggregate quantity directly makes SqliteInventoryStore reject the
					// entire transaction (and reports "Invalid armory additions").
					Dictionary<uint, uint> currentArmory = store.Armory(valueOrDefault, valueOrDefault2)
						.ToDictionary((ArmoryItemRecord item) => item.Item, (ArmoryItemRecord item) => item.Quantity);
					armory = ClampArmoryAdditions(dictionary3.Values, currentArmory).ToArray();
					trainingMission = null;
					if (Training?.Owns(connection, character) ?? false)
					{
						BoostUpTrainingState boostUpTrainingState = Training.State(character);
						if ((object)boostUpTrainingState != null && boostUpTrainingState.Step == 9 && boostUpTrainingState.Guide == 2 && array2.Any((InventoryItemRecord s) => s.Item == 100051281) && dictionary3.ContainsKey(100051281u))
						{
							trainingMission = boostUpTrainingState;
						}
					}
					goto IL_09b3;
				}
				response = inventoryUseResult.Response;
				goto end_IL_0187;
				IL_09b3:
				if (PassActivities != null && request.Space == 0 && !journalWindow)
				{
					byte[] fingerprintBytes = array2.OrderBy(static source => source.Instance)
						.SelectMany(static source => BitConverter.GetBytes(source.Instance).Concat(BitConverter.GetBytes(source.Item)).Concat(source.State))
						.ToArray();
					string sourceFingerprint = Convert.ToHexString(SHA256.HashData(fingerprintBytes)).ToLowerInvariant();
					string operationFingerprint = Convert.ToHexString(SHA256.HashData(SHA256.HashData(array).Concat(SHA256.HashData(fingerprintBytes)).ToArray())).ToLowerInvariant();
					string recordKey = "disjoint-progress:" + operationFingerprint;
					activityProgress = PassActivities.ProgressGrants(character, "Equipment_Disjoint", recordKey, array2.Length, sourceFingerprint);
				}
				var committedDisjoint = sqliteInventoryStore.DisjointOnce(valueOrDefault, valueOrDefault2, key, array, array2, newItems2, updates2, num3, response2, armory, collection, requireUnreferencedSources: false, null, (BoostUpTrainingState?)trainingMission, activityProgress, Clock.GetUtcNow().ToUnixTimeSeconds());
				if (committedDisjoint == null)
				{
					throw new InvalidDataException("Inventory changed before disjoint commit");
				}
                // Follow the same equipment boundary as the existing pass event. A batch counts its sources once.
                if (!committedDisjoint.Replayed && request.Space == 0 && !journalWindow && array2.Length > 0)
                    Cn115MainMissionBusiness.Record(connection, new MainMissionSignal(key, "disjoint equip", array2.Length),
                        log, valueOrDefault, valueOrDefault2);
				log.Write(ProtocolLogLevel.Info, "DISJOINT", $"Committed npc={request.Npc} role={npcs.Role(request.Npc)} sources={array2.Length} rewards={string.Join(',', dictionary.Select((KeyValuePair<uint, uint> a) => $"{a.Key}:{a.Value}"))}", connection.ConnectionId);
				end_IL_0187:;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "DISJOINT", "Not applied: " + ex.Message, connection.ConnectionId);
				response = DisjointCn115.Failure();
			}
			if (!journalWindow)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 26, Cn115PacketCipher.Transform(keys, 26, response, encrypt: true)), "CN115 disjoint result", ct);
			}
			await inventory.SendBagsAsync(connection, character, ct);
			await inventory.Armory.SendAsync(connection, character, ct);
			Cn115OptionCollection optionCollection = inventory.OptionCollection;
			if (optionCollection != null)
			{
				await optionCollection.SendAsync(connection, character, ct);
			}
			if (journalWindow)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 26, Cn115PacketCipher.Transform(keys, 26, response, encrypt: true)), "CN115 disjoint result", ct);
			}
		}
	}

	/// <summary>
	/// Limits aggregated journal registrations to each item's remaining PVF cap.
	/// Source equipment is handled separately by the disjoint transaction, so a
	/// zero-capacity registration must be omitted rather than rejecting the whole
	/// operation.
	/// </summary>
	public static IReadOnlyList<ArmoryAddition> ClampArmoryAdditions(IEnumerable<ArmoryAddition> additions, IReadOnlyDictionary<uint, uint> current)
	{
		ArgumentNullException.ThrowIfNull(additions);
		ArgumentNullException.ThrowIfNull(current);
		return additions
			.Select((ArmoryAddition addition) =>
			{
				uint held = current.GetValueOrDefault(addition.Item);
				uint remaining = addition.Maximum > held ? addition.Maximum - held : 0u;
				uint quantity = Math.Min(addition.Quantity, remaining);
				return quantity == 0 ? null : addition with { Quantity = quantity };
			})
			.Where((ArmoryAddition? addition) => addition is not null)
			.Select((ArmoryAddition? addition) => addition!)
			.ToArray();
	}

	private static List<DisjointCn115.Reward> OddRewards(IReadOnlyList<PvfWeiyangDisjointCatalog.Reward> awards, IReadOnlyList<DisjointCn115.Reward> allocated)
	{
		uint[] array = allocated.Select((DisjointCn115.Reward r) => r.Count).ToArray();
		List<DisjointCn115.Reward> list = new List<DisjointCn115.Reward>();
		foreach (PvfWeiyangDisjointCatalog.Reward award in awards)
		{
			uint num = award.Count;
			for (int num2 = 0; num2 < allocated.Count; num2++)
			{
				if (num == 0)
				{
					break;
				}
				if (allocated[num2].Item == award.Item && array[num2] != 0)
				{
					uint num3 = Math.Min(num, array[num2]);
					num -= num3;
					array[num2] -= num3;
					list.Add(allocated[num2]with
					{
						Count = num3
					});
				}
			}
			if (num != 0)
			{
				throw new InvalidDataException("Unallocated odd disjoint material");
			}
		}
		if (array.Any((uint n) => n != 0))
		{
			throw new InvalidDataException("Unexpected odd disjoint allocation");
		}
		return list;
	}
}
