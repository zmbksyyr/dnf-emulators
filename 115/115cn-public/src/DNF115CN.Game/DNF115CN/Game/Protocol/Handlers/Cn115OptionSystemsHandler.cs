using System;
using System.Buffers.Binary;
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

public sealed class Cn115OptionSystemsHandler(ICharacterStore characters, Cn115OptionSystems service, Cn115Inventory inventory, IProtocolLog log, ushort opCode) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public Cn115EquipmentFusion? Fusion { get; set; }

	public ushort FailureCode { get; set; } = 19;

	public byte Category => 1;

	public ushort OpCode => opCode;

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
		bool flag = false;
		ItemAddress? targetAddress = null;
		byte[] response2;
		ushort num;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Equipment option operations require town");
			}
			byte[] array = Cn115PacketCipher.Transform(keys, opCode, frame.Span.Slice(13), encrypt: false);
			ushort economicSequenceR131=BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = opCode is 1739 or 1740 ? Cn110EconomicWireReplayR131.Fusion(character.AccountId,character.Id,opCode,economicSequenceR131,array) :
                Cn110ServiceDurableWireReplayR420.Option(character.AccountId, character.Id, opCode, economicSequenceR131, array);
			byte[] response;
			switch (opCode)
			{
			case 2173:
				response = service.Grow(character, key, array).Response;
				break;
			case 2014:
				response = service.Transfer(character, key, array).Response;
				break;
			case 2013:
				response = service.TransferLevel(character, key, array).Response;
				break;
			case 2136:
				response = inventory.OptionCollection.Extract(character, key, array).Response;
				break;
			case 2137:
				response = inventory.OptionCollection.Exchange(character, key, array).Response;
				break;
			case 1739:
			case 1740:
				response = Fusion.Use(character, key, array, opCode == 1740).Response;
				break;
			default:
				throw new InvalidDataException("Unregistered option-system operation");
			}
			response2 = response;
			num = opCode;
			if (((uint)(num - 2013) <= 1u || num == 2173) ? true : false)
			{
				targetAddress = new ItemAddress(array[1], BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(2)));
			}
			else
			{
				num = opCode;
				if ((uint)(num - 1739) <= 1u)
				{
					targetAddress = new ItemAddress(array[6], BinaryPrimitives.ReadInt16LittleEndian(array));
				}
			}
			flag = true;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "OPTION-SYSTEMS", $"C{opCode} rejected: {ex.Message}", connection.ConnectionId);
			response2 = OptionGrowthCn115.Failure(FailureCode);
		}
		if (flag)
		{
			InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) =>
			{
				ItemAddress address = i.Address;
				ItemAddress? itemAddress = targetAddress;
				return address == itemAddress;
			});
			if ((object)inventoryItemRecord != null)
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, CustomOptionCubeCn115.Update(inventoryItemRecord.Address.Space, inventoryItemRecord.Address.Slot, inventoryItemRecord.State), encrypt: true)), "CN115 option target committed", ct);
			}
			await inventory.SendBagsAsync(connection, character, ct);
			if (targetAddress?.Space == 3)
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
			Cn115OptionCollection optionCollection = inventory.OptionCollection;
			if (optionCollection != null)
			{
				await optionCollection.SendAsync(connection, character, ct);
			}
		}
		num = opCode;
		bool flag2 = ((num == 2013 || num == 2136) ? true : false);
		byte[] array2 = new byte[flag2 ? 8 : 16];
		response2.CopyTo(array2, 0);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opCode, Cn115PacketCipher.Transform(keys, opCode, array2, encrypt: true)), "CN115 option-system result", ct);
	}
}
