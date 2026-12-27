using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SkinSlots(ICharacterStore characters, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity, bool directWindow)
	{
		return UseCore(character, key, identity, directWindow, out _);
	}

	private InventoryUseResult UseCore(CharacterRecord character, string key, byte[] identity, bool directWindow, out bool usedVault)
	{
		usedVault = false;
		character = characters.Find(character.AccountId, character.Id) ?? throw new InvalidDataException("Character is not owned");
		InventoryUseResult inventoryUseResult = items.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		SkinSlotCn115.Request request = (directWindow ? SkinSlotCn115.Parse(identity) : null);
		EtcItemCn115.Request request2 = (directWindow ? null : EtcItemCn115.Parse(identity));
		ushort num = request?.Slot ?? SkinSlotCn115.Slot(request2.Action);
		short sourceSlot = request?.SourceSlot ?? request2.SourceSlot;
		byte b = SkinSlotCn115.Mask(num);
		if ((object)request2 != null && (request2.SourceSpace != 0 || request2.TargetSpace != 0 || request2.TargetSlot != 0 || sourceSlot < 0))
		{
			throw new InvalidDataException("Invalid skin ticket source/target");
		}
		if ((character.EquipmentSlots & b) != 0)
		{
			if (directWindow)
			{
				return new InventoryUseResult(Replayed: true, SkinSlotCn115.Result(num, 0));
			}
			throw new InvalidDataException("Skin slot already unlocked");
		}
		DateTimeOffset utcNow = Clock.GetUtcNow();
		bool autoLookup = directWindow && sourceSlot <= 0;
		IEnumerable<InventoryItemRecord> bagCandidates = from i in items.List(character.AccountId, character.Id)
			where i.Address.Space == 0 && i.Address.Slot >= 3 && (autoLookup || i.Address.Slot == sourceSlot)
			orderby i.Address.Slot
			select i;
		InventoryItemRecord inventoryItemRecord = null;
		PvfSkinSlotTicket.Rule rule = null;
		FindEligible(bagCandidates, ref inventoryItemRecord, ref rule);
		if ((object)inventoryItemRecord == null && autoLookup && inventory.EquipmentVault?.Storage is { } storage)
		{
			StorageSnapshot snapshot = storage.Read(character.AccountId, character.Id);
			IEnumerable<InventoryItemRecord> vaultCandidates = snapshot.Items
				.Where((InventoryItemRecord i) =>
				{
					int capacity = i.Address.Space switch
					{
						2 => snapshot.FirstCapacity,
						49 => snapshot.SecondCapacity,
						12 => snapshot.AccountCapacity,
						_ => 0
					};
					return i.Address.Slot >= 0 && i.Address.Slot < capacity;
				})
				.OrderBy((InventoryItemRecord i) => i.Address.Space switch
				{
					2 => 1,
					49 => 2,
					12 => 3,
					_ => 4
				})
				.ThenBy((InventoryItemRecord i) => i.Address.Slot);
			FindEligible(vaultCandidates, ref inventoryItemRecord, ref rule);
		}
		if ((object)inventoryItemRecord == null || (object)rule == null)
		{
			throw new InvalidDataException("No eligible owned skin-slot ticket at the requested location");
		}
		uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		byte[] array = ((num3 == 1) ? null : inventoryItemRecord.State.ToArray());
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num3 - 1);
		}
		object obj;
		if (rule.Use.CooldownMilliseconds != 0)
		{
			int? cooldownGroup = rule.Use.CooldownGroup;
			string key2;
			if (cooldownGroup.HasValue)
			{
				int valueOrDefault = cooldownGroup.GetValueOrDefault();
				key2 = $"group:{valueOrDefault}";
			}
			else
			{
				key2 = $"item:{inventoryItemRecord.Item}";
			}
			obj = new InventoryUseCooldown(key2, utcNow.ToUnixTimeMilliseconds(), checked(utcNow.ToUnixTimeMilliseconds() + rule.Use.CooldownMilliseconds));
		}
		else
		{
			obj = null;
		}
		InventoryUseCooldown cooldown = (InventoryUseCooldown)obj;
		InventoryUseResult? result = items.UseOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, array, Array.Empty<InventoryGrant>(), directWindow ? SkinSlotCn115.Result(num, 0) : EtcItemCn115.Result(request2, 0), null, cooldown, null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, b) ?? throw new InvalidDataException("Skin ticket or lock changed before commit");
		usedVault = Cn115Storage.IsStorage(inventoryItemRecord.Address.Space);
		if (autoLookup)
		{
			log.Write(ProtocolLogLevel.Info, "SKIN-SLOT", $"Nonofficial local no-slot ticket lookup: slot={num}, item={inventoryItemRecord.Item}, space={inventoryItemRecord.Address.Space}, bagSlot={inventoryItemRecord.Address.Slot}");
		}
		return result;

		void FindEligible(IEnumerable<InventoryItemRecord> candidates, ref InventoryItemRecord matchedItem, ref PvfSkinSlotTicket.Rule matchedRule)
		{
			bool flag = default;
			foreach (InventoryItemRecord item in candidates)
			{
				try
				{
					PvfSkinSlotTicket.Rule rule2 = PvfSkinSlotTicket.Read(stackables.FindStackable(item.Item) ?? throw new InvalidDataException("Skin ticket PVF missing"), inventory.ItemsNeverExpire);
					flag = rule2.Slot != num || (!directWindow && rule2.WindowOnly) || character.Level < rule2.Use.MinimumLevel || item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || (item.Fusion != null && item.Fusion.Length > 0) || (rule2.Use.Jobs.Length != 0 && !rule2.Use.Jobs.Contains("[all]") && !rule2.Use.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(item.State, rule2.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire);
					if (!flag)
					{
						bool flag2 = !inventory.ItemsNeverExpire && rule2.PeriodDays.HasValue;
						if (flag2)
						{
							uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(56));
							bool flag3 = ((num2 == 0 || num2 == uint.MaxValue) ? true : false);
							flag2 = flag3;
						}
						flag = flag2;
					}
					if (flag || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0)
					{
						continue;
					}
					matchedItem = item;
					matchedRule = rule2;
					break;
				}
				catch (Exception ex) when (autoLookup && (ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException))
				{
				}
			}
		}
	}

	public async Task UseAsync(GameConnectionState connection, CharacterRecord character, byte[] identity, ushort sequence, bool directWindow, CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		ushort opcode = (ushort)(directWindow ? 857 : 507);
		SkinSlotCn115.Request request = (directWindow ? SkinSlotCn115.Parse(identity) : null);
		EtcItemCn115.Request r = (directWindow ? null : EtcItemCn115.Parse(identity));
		ushort? logSlot = directWindow ? request?.Slot : (SkinSlotCn115.Handles(r.Action) ? SkinSlotCn115.Slot(r.Action) : (ushort?)null);
		short logSourceSlot = directWindow ? request.SourceSlot : r.SourceSlot;
		InventoryUseResult result;
		bool usedVault = false;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Skin-slot unlock requires town");
			}
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			result = UseCore(character, Cn110AccountUnlockWireReplayR145.SkinSlot(character.AccountId, character.Id, opcode, sequence, identity), identity, directWindow, out usedVault);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SKIN-SLOT", $"Skin-slot ticket not consumed (opcode={opcode}, slot={logSlot}, sourceSlot={logSourceSlot}): {ex.Message}", connection.ConnectionId);
			if (connection.Session.Owns(stamp))
			{
				await Send(directWindow ? SkinSlotCn115.Result(request.Slot, options.SkinSlotFailureCode) : EtcItemCn115.Result(r, options.SkinSlotFailureCode));
			}
			return;
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		character = characters.Find(character.AccountId, character.Id);
		if (!directWindow)
		{
			await Send(result.Response);
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.SendBagsAsync(connection, character, ct);
		if (usedVault && inventory.EquipmentVault?.Storage is { } vaultStorage && connection.Session.Owns(stamp))
		{
			await vaultStorage.SendAsync(connection, character, ct);
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await inventory.RefreshAsync(connection, character, ct);
		if (directWindow && connection.Session.Owns(stamp))
		{
			await Send(result.Response);
		}
		log.Write(ProtocolLogLevel.Info, "SKIN-SLOT", $"Skin slot committed opcode={opcode} replay={result.Replayed}", connection.ConnectionId);
		Task Send(byte[] body)
		{
			return connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, opcode, body, encrypt: true)), "CN115 skin-slot result", ct);
		}
	}
}
