using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115EquipmentAwakeningHandler(ICharacterStore characters, Cn115EquipmentAwakening service, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2259;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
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
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		byte[] identity = null;
		try
		{
			identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult result = service.Awaken(character, $"equip-awake:{connection.ConnectionId}:{value}", identity);
			await inventory.SendBagsAsync(connection, character, ct);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Response, encrypt: true)), "CN115 equipment awakening", ct);
			await inventory.RefreshAsync(connection, character, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "EQUIPMENT-AWAKENING", "Rejected: " + ex.Message + "; body=" + ((identity == null) ? "<undecrypted>" : Convert.ToHexString(identity)), connection.ConnectionId);
		}
	}
}
