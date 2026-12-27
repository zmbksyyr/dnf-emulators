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

public sealed class Cn115EquipmentUpgradeHandler(ICharacterStore characters, Cn115EquipmentUpgrade service, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 2135;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 21 || connection.Session.State != SessionState.CharacterSelected)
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
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		var r44Identity = connection.Session.ReadIdentity();
        if (r44Identity.Account != character.AccountId || r44Identity.Character != character.Id ||
            !connection.Session.Owns(r44Identity)) return;
		byte[] array = null;
		Cn115EquipmentUpgrade.Outcome outcome = null;
		byte[] array2;
		try
		{
			array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			EquipmentUpgradeCn115.Request request = EquipmentUpgradeCn115.Parse(array);
			ushort sequenceR322 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string key = Cn110ArmoryWireReplayR322.Upgrade(valueOrDefault, valueOrDefault2, sequenceR322, array);
            if (!connection.Session.Owns(r44Identity)) return;
			outcome = service.Upgrade(character, key, request);
			array2 = outcome.Result.Response;
			log.Write(ProtocolLogLevel.Info, "UPGRADE", $"Upgraded mode={request.Mode} {outcome.Before}->{outcome.After} at {request.Space}/{request.Slot} replay={outcome.Result.Replayed}", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is Cn115EquipmentUpgrade.MaterialShortage) ? true : false)
		{
			array2 = EquipmentUpgradeCn115.Failure((ushort)((ex is Cn115EquipmentUpgrade.MaterialShortage) ? 17 : 19));
			log.Write(ProtocolLogLevel.Warn, "UPGRADE", "Rejected C2135: " + ex.Message + "; body=" + ((array == null) ? "<undecrypted>" : Convert.ToHexString(array)), connection.ConnectionId);
		}
		byte[] array3 = new byte[(array2.Length + 7) & -8];
		array2.CopyTo(array3, 0);
        if (!connection.Session.Owns(r44Identity)) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array3, encrypt: true)), "CN115 equipment upgrade result", ct);
		if ((object)outcome != null)
		{
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
            if (!connection.Session.Owns(r44Identity)) return;
            if (service.BulkPayments?.SelectedStorage(character) is { } vault) await vault.SendAsync(connection, character, ct);
			if (outcome.Worn)
			{
                if (!connection.Session.Owns(r44Identity)) return;
				await inventory.RefreshAsync(connection, character, ct);
			}
		}
	}
}
