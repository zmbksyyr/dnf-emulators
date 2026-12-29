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

public sealed class Cn115DiamondVendingHandler(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfDiamondVendingCatalog catalog, Cn115BlackDiamond membership, PvfPremiumCatalog premiumCatalog, Cn115Premiums premiums, IProtocolLog log, Func<int, int>? draw = null) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	private readonly Func<int, int> random = draw ?? new Func<int, int>(RandomNumberGenerator.GetInt32);

	public byte Category => 1;

	public ushort OpCode => 215;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, valueOrDefault);
		if ((object)character == null)
		{
			return;
		}
		byte[] body;
		try
		{
			if (frame.Length != 29)
			{
				throw new InvalidDataException("Invalid C215 frame length");
			}
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			DiamondVendingCn115.Request request = DiamondVendingCn115.Parse(array);
			array.AsSpan(11).Clear();
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110AccountServiceWireReplayR148.BlackDiamondVending(account, valueOrDefault, sequence, array);
			InventoryUseResult inventoryUseResult = store.FindUse(account, valueOrDefault, key, array);
			if ((object)inventoryUseResult != null)
			{
				body = inventoryUseResult.Response;
			}
			else
			{
				if (!c.QuestTownId.HasValue || c.QuestDungeonMenu || c.QuestAdventure != null || (c.SceneEntrySent && !c.TutorialReturnSent))
				{
					throw new InvalidDataException("Vending requires an owned town character");
				}
				DateTimeOffset utcNow = membership.Clock.GetUtcNow();
				if (!membership.Active(account, utcNow))
				{
					throw new InvalidDataException("Black Diamond is not active");
				}
				PvfDiamondVendingCatalog.Group group = catalog.Require(request.Machine, request.Group);
				IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.Items(character);
				InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, request.Slot)) ?? throw new InvalidDataException("Vending coin slot is missing");
				if (inventoryItemRecord.Item != group.Coin)
				{
					throw new InvalidDataException("Wrong vending coin");
				}
				PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(delivery.Stackable(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing coin PVF"));
				uint num;
				uint num2;
				PvfDiamondVendingCatalog.Reward[] array2;
				PremiumGrant[] array3;
				Cn115StackGrantPlanner.Plan plan;
				(InventoryConsumption, InventoryConsumption[], InventoryStackUpdate[]) tuple;
				checked
				{
					num = group.Cost * request.Count;
					num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
					if (num2 < num || !Cn115StackableSlots.CanPlace(rule, inventoryItemRecord.Address.Slot, options) || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, utcNow, inventory.ItemsNeverExpire))
					{
						throw new InvalidDataException("Vending coin quantity, location or expiry invalid");
					}
					foreach (PvfDiamondVendingCatalog.Reward item in group.Rewards.Where((PvfDiamondVendingCatalog.Reward r) => r.Weight > 0))
					{
						if ((object)premiumCatalog.Find(item.Item) == null && (delivery.Reject(item.Item) != null || delivery.Destination(item.Item).Space != 0 || item.Item <= 2))
						{
							throw new InvalidDataException($"Unsupported vending reward {item.Item}");
						}
					}
					Cn115ItemExchange cn115ItemExchange = new Cn115ItemExchange(readOnlyList, inventoryItemRecord, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((inventoryItemRecord.Item, num)));
					if (!Cn115SealedItemCapacity.Fits(delivery, options, cn115ItemExchange.AfterCosts(), new _003C_003Ez__ReadOnlySingleElementList<PvfBoosterTable.Candidate[]>((from r in @group.Rewards
						where r.Weight > 0 && (object)premiumCatalog.Find(r.Item) == null
						select new PvfBoosterTable.Candidate(r.Item, r.Weight, r.Count)).ToArray()), request.Count))
					{
						throw new InvalidDataException("No room for all possible vending outcomes");
					}
					array2 = (from _ in Enumerable.Range(0, request.Count)
						select @group.Draw(random)).ToArray();
					(uint, uint)[] rewards = (from r in array2
						where (object)premiumCatalog.Find(r.Item) == null
						select (Item: r.Item, Count: r.Count)).ToArray();
					array3 = (from r in array2
						where (object)premiumCatalog.Find(r.Item) != null
						select premiumCatalog.Find(r.Item) with
						{
							Seconds = premiumCatalog.Find(r.Item).Seconds * r.Count
						} into g
						group g by g.Type into g
						select new PremiumGrant(g.Key, g.Sum((PremiumGrant x) => x.Seconds))).ToArray();
					plan = delivery.Plan(cn115ItemExchange.AfterCosts(), rewards, avatarLastSlot: inventory.AvatarLastSlot(character)) ?? throw new InvalidDataException("Vending reward inventory full");
					tuple = cn115ItemExchange.Resolve(inventoryItemRecord, plan);
				}
				Dictionary<uint, Queue<(byte[], uint)>> dictionary = (from i in plan.NewItems.Select((CashShopDelivery i) => (Item: i.Item, State: i.State, Count: ((object)inventory.Rule(i.Item) != null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)))).Concat(plan.Updates.Select((InventoryStackUpdate u) => (Item: u.Before.Item, After: u.After, BinaryPrimitives.ReadUInt32LittleEndian(u.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(u.Before.State.AsSpan(6)))))
					group i by i.Item).ToDictionary((IGrouping<uint, (uint Item, byte[], uint)> g) => g.Key, (IGrouping<uint, (uint Item, byte[], uint)> g) => new Queue<(byte[], uint)>(g.Select(((uint Item, byte[], uint) i) => (i.Item2, i.Item3))));
				List<DiamondVendingCn115.Reward> list = new List<DiamondVendingCn115.Reward>();
				PvfDiamondVendingCatalog.Reward[] array4 = array2;
				foreach (PvfDiamondVendingCatalog.Reward reward in array4)
				{
					if ((object)premiumCatalog.Find(reward.Item) != null)
					{
						byte[] array5 = new byte[212];
						BinaryPrimitives.WriteUInt32LittleEndian(array5.AsSpan(2), reward.Item);
						list.Add(new DiamondVendingCn115.Reward(6, array5, reward.Count));
						continue;
					}
					Queue<(byte[], uint)> queue = dictionary[reward.Item];
					uint num4 = reward.Count;
					while (num4 != 0)
					{
						(byte[], uint) tuple2 = queue.Dequeue();
						uint num5 = Math.Min(num4, tuple2.Item2);
						list.Add(new DiamondVendingCn115.Reward(0, tuple2.Item1, num5));
						num4 -= num5;
						if (tuple2.Item2 > num5)
						{
							queue.Enqueue((tuple2.Item1, tuple2.Item2 - num5));
						}
					}
				}
				body = DiamondVendingCn115.Success(request.Slot, num2 - num, list);
				inventory.BuildBags(c, character);
				body = store.UseOnce(account, valueOrDefault, key, array, inventoryItemRecord, tuple.Item1.Remaining, Array.Empty<InventoryGrant>(), body, tuple.Item3, null, array3, utcNow.ToUnixTimeSeconds(), tuple.Item2, null, null, null, null, null, null, plan.NewItems, null, null, null, null, null, null, null, null, 0)?.Response ?? throw new InvalidDataException("Vending inventory changed before commit");
				log.Write(ProtocolLogLevel.Info, "VENDING", $"machine={request.Machine} draws={request.Count} rewards={list.Count}; committed", c.ConnectionId);
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "VENDING", "No coins consumed: " + ex.Message, c.ConnectionId);
			body = DiamondVendingCn115.Failure(1);
		}
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, SkillLearningCn115.Pad(body, 8), encrypt: true)), "CN115 diamond vending result", ct);
		await inventory.SendBagsAsync(c, character, ct);
		await premiums.SendAsync(c, account, ct);
	}
}
