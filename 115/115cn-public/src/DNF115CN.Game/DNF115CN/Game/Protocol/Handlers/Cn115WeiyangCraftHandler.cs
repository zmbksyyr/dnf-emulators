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

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115WeiyangCraftHandler(ushort op, ICharacterStore characters, Cn115WeiyangCraftRequests service, Cn115Inventory inventory, SqliteInventoryStore store, IProtocolLog log, ushort failureCode = 1) : IGameMessageHandler
{
	public Cn115Storage? Storage { get; set; }

	public byte Category => 1;

	public ushort OpCode
	{
		get
		{
			ushort num = op;
			if (((uint)(num - 1784) > 1u && (uint)(num - 1823) > 1u) || 1 == 0)
			{
				throw new ArgumentException("Invalid craft opcode");
			}
			return op;
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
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
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		IReadOnlyList<InventoryItemRecord> before = null;
		bool committed = false;
		uint goldBefore = 0u;
		ushort sequence = 0;
		byte[] response;
		try
		{
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestDungeonMenu || connection.QuestAdventure != null)
			{
				throw new InvalidDataException("Weiyang craft requires town");
			}
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			before = inventory.Items(character);
			goldBefore = checked((uint)store.Gold(account, id));
			Cn115WeiyangCraftIntent intent = Cn115WeiyangCraftViews.Intent(connection, character, OpCode, sequence, array, service, store);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			InventoryUseResult inventoryUseResult = service.ExecutePrepared(character, intent);
			response = inventoryUseResult.Response;
			committed = true;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			Cn115WeiyangCraftViews.ClearIntent(connection, id, OpCode, sequence);
			log.Write(ProtocolLogLevel.Warn, "WEIYANG-CRAFT", $"C{OpCode} not applied: {ex.Message}", connection.ConnectionId);
			response = WeiyangCraftCn115.Failure(failureCode);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			if (OpCode is 1784 or 1823 && Storage != null)
            {
                if (OpCode == 1784) await Storage.SendAsync(connection, character, ct);
                else await Storage.SendAccountAsync(connection, character, ct);
            }
			await inventory.SendBagsAsync(connection, character, ct);
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		if (committed)
		{
			IReadOnlyList<InventoryItemRecord> after = inventory.Items(character);
			foreach (InventoryItemRecord item in from r in after
				where r.Address.Space == 0 && before.Any((InventoryItemRecord b) => b.Instance == r.Instance && !((ReadOnlySpan<byte>)b.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)r.State))
				orderby r.Address.Slot
				select r)
			{
				await Delta(item.Address, item.State);
			}
			foreach (InventoryItemRecord item2 in from r in before
				where r.Address.Space == 0 && !after.Any((InventoryItemRecord a) => a.Instance == r.Instance)
				orderby r.Address.Slot
				select r)
			{
				await Removed(item2);
			}
			uint num = checked((uint)store.Gold(account, id));
			if (num != goldBefore)
			{
				byte[] array2 = new byte[212];
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num);
				await Delta(new ItemAddress(0, 0), array2);
			}
			foreach (InventoryItemRecord item3 in from r in before.Where((InventoryItemRecord b) =>
				{
					byte space = b.Address.Space;
					return (uint)(space - 47) <= 1u && !after.Any((InventoryItemRecord a) => a.Instance == b.Instance);
				})
				orderby r.Address.Slot
				select r)
			{
				await Removed(item3);
			}
			foreach (InventoryItemRecord item4 in from r in after.Where((InventoryItemRecord r) =>
				{
					byte space = r.Address.Space;
					return (uint)(space - 47) <= 1u && !before.Any((InventoryItemRecord b) => b.Instance == r.Instance && ((ReadOnlySpan<byte>)b.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)r.State));
				})
				orderby r.Address.Slot
				select r)
			{
				await Delta(item4.Address, item4.State);
			}
			if (OpCode is 1784 or 1823 && Storage != null)
            {
                if (OpCode == 1784) await Storage.SendAsync(connection, character, ct);
                else await Storage.SendAccountAsync(connection, character, ct);
            }
			await inventory.SendBagsAsync(connection, character, ct);
		}
		byte[] array3 = new byte[16];
		response.CopyTo(array3, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, array3, encrypt: true)), "CN115 Weiyang craft result", ct);
		Task Delta(ItemAddress address, byte[] core)
		{
			return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, WeiyangCraftCn115.Update(address.Space, address.Slot, core), encrypt: true)), "CN115 committed Weiyang craft inventory", ct);
		}
		Task Removed(InventoryItemRecord row)
		{
			byte[] array4 = new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(2), uint.MaxValue);
			return Delta(row.Address, array4);
		}
	}
}
