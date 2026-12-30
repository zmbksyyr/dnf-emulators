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

public sealed class Cn115EquipmentEnhancementHandler(ICharacterStore characters, Cn115EquipmentEnhancements service, Cn115Inventory inventory, IProtocolLog log, ushort opCode) : IGameMessageHandler
{
	private readonly string purificationRun = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => opCode;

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
		byte[] identity = null;
		try
		{
			identity = Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			if (opCode is 204 or 81)
			{
				var selection = Cn115TitleSync.CaptureSelection(connection);
				void EnsureTown()
				{
					if (ct.IsCancellationRequested || connection.Disconnected.IsCancellationRequested
						|| !Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, valueOrDefault2, selection)
						|| connection.QuestAdventure != null || connection.QuestDungeonMenu
						|| (connection.SceneEntrySent && !connection.TutorialReturnSent))
						throw new InvalidDataException("Equipment changes require the same town selection");
				}
				EnsureTown();
				if (opCode == 81)
				{
					var adjusted = service.AdjustQuality(character, $"quality:{purificationRun}:{connection.ConnectionId}:{value}", identity, EnsureTown);
					EnsureTown();
					log.Write(ProtocolLogLevel.Info, "QUALITY", $"Committed character={character.Id} box={BinaryPrimitives.ReadUInt32LittleEndian(adjusted.Response)} seq={value}", connection.ConnectionId);
					// S13 carries the actual resulting equipment and the updated source stack; no speculative acknowledgement.
					await inventory.SendBagsAsync(connection, character, ct);
					EnsureTown();
					await inventory.RefreshAsync(connection, character, ct);
					return;
				}
				var result = service.Purify(character, $"purify:{purificationRun}:{connection.ConnectionId}:{value}", identity, EnsureTown);
				EnsureTown();
				log.Write(ProtocolLogLevel.Info, "PURIFY", $"Committed character={character.Id} option={result.Response[0]} seq={value}", connection.ConnectionId);
				await inventory.SendBagsAsync(connection, character, ct);
				EnsureTown();
				await inventory.RefreshAsync(connection, character, ct);
				return;
			}
			string key = $"enhance:{opCode}:{connection.ConnectionId}:{value}";
			InventoryUseResult inventoryUseResult = ((opCode == 272) ? service.Enchant(character, key, identity, Convert.FromHexString("0000000000")) : service.Invest(character, key, identity, Convert.FromHexString("0000000000")));
			byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opCode, inventoryUseResult.Response, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opCode, array), "CN115 enhancement result", ct);
			await inventory.SendBagsAsync(connection, character, ct);
			await inventory.RefreshAsync(connection, character, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "ENHANCE", $"Rejected op{opCode}: {ex.Message}; body={((identity == null) ? "<undecrypted>" : Convert.ToHexString(identity))}", connection.ConnectionId);
		}
	}
}
