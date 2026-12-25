using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115SkinSlots(ICharacterStore characters, SqliteInventoryStore items, PvfContentStore stackables, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity, bool directWindow)
	{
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
		IOrderedEnumerable<InventoryItemRecord> orderedEnumerable = from i in items.List(character.AccountId, character.Id)
			where i.Address.Space == 0 && (sourceSlot == -1 || i.Address.Slot == sourceSlot)
			orderby i.Address.Slot
			select i;
		InventoryItemRecord inventoryItemRecord = null;
		PvfSkinSlotTicket.Rule rule = null;
		bool flag = default;
		foreach (InventoryItemRecord item in orderedEnumerable)
		{
			try
			{
				PvfSkinSlotTicket.Rule rule2 = PvfSkinSlotTicket.Read(stackables.FindStackable(item.Item) ?? throw new InvalidDataException("Skin ticket PVF missing"), inventory.ItemsNeverExpire);
				flag = rule2.Slot != num || (!directWindow && rule2.WindowOnly) || character.Level < rule2.Use.MinimumLevel || item.State.Length != 212 || (rule2.Use.Jobs.Length != 0 && !rule2.Use.Jobs.Contains("[all]") && !rule2.Use.Jobs.Contains(inventory.JobToken(character))) || Cn115ItemExpiration.IsExpired(item.State, rule2.Use.ExpirationLocal, utcNow, inventory.ItemsNeverExpire);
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
				inventoryItemRecord = item;
				rule = rule2;
				break;
			}
			catch (Exception ex) when (((Func<bool>)delegate
			{
				// Could not convert BlockContainer to single expression
				flag = sourceSlot == -1;
				if (flag)
				{
					flag = ((ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException) ? true : false);
				}
				return flag;
			}).Invoke())
			{
			}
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
		if (sourceSlot == -1)
		{
			log.Write(ProtocolLogLevel.Info, "SKIN-SLOT", $"Nonofficial local no-slot ticket lookup: slot={num}, item={inventoryItemRecord.Item}, bagSlot={inventoryItemRecord.Address.Slot}");
		}
		return result;
	}

	public async Task UseAsync(GameConnectionState connection, CharacterRecord character, byte[] identity, ushort sequence, bool directWindow, CancellationToken ct)
	{
		ushort opcode = (ushort)(directWindow ? 857 : 507);
		SkinSlotCn115.Request request = (directWindow ? SkinSlotCn115.Parse(identity) : null);
		EtcItemCn115.Request r = (directWindow ? null : EtcItemCn115.Parse(identity));
		InventoryUseResult result;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Skin-slot unlock requires town");
			}
			result = Use(character, $"skin-slot:{opcode}:{instance}:{connection.ConnectionId}:{sequence}", identity, directWindow);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is InvalidOperationException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "SKIN-SLOT", "Skin-slot ticket not consumed: " + ex.Message, connection.ConnectionId);
			await Send(directWindow ? SkinSlotCn115.Result(request.Slot, options.SkinSlotFailureCode) : EtcItemCn115.Result(r, options.SkinSlotFailureCode));
			return;
		}
		character = characters.Find(character.AccountId, character.Id);
		if (!directWindow)
		{
			await Send(result.Response);
		}
		await inventory.SendBagsAsync(connection, character, ct);
		await inventory.RefreshAsync(connection, character, ct);
		if (directWindow)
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
