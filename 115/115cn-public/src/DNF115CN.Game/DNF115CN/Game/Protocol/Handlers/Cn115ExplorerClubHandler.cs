using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ExplorerClubHandler(ushort opcode, Cn115ExplorerClub club, ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		ushort num = opcode;
		bool flag = (uint)(num - 1469) <= 1u;
		int num2 = (flag ? 21 : 29);
		if (frame.Length != num2 || connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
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
		if (!connection.QuestTownId.HasValue || connection.QuestAdventure != null || connection.QuestDungeonMenu)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(account, id);
		if ((object)characterRecord == null)
		{
			return;
		}
		GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
		if (gameHeaderC2S.Category != Category || gameHeaderC2S.OpCode != opcode || gameHeaderC2S.Length != frame.Length)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false);
		if (opcode == 1395)
		{
			ExplorerQueryCn115? explorerQueryCn = ExplorerClubCn115.ReadQuery(array);
			if (!explorerQueryCn.HasValue)
			{
				return;
			}
			ExplorerQueryCn115 request = explorerQueryCn.GetValueOrDefault();
			byte[] body = request.Character == id ? club.Query(connection, account, request) : club.QueryVisible(connection, request);
			if (body != null)
			{
				await Cn115ExplorerClub.SendAsync(connection, 1, opcode, body, ct);
				if (request.Mode == 2 && request.Character == id)
				{
					await club.SendBooksAsync(connection, account, ct);
				}
				log.Write(ProtocolLogLevel.Info, "EXPLORER", $"Query target={request.Character} mode={request.Mode}; semantic bytes={body.Length}", connection.ConnectionId);
			}
			return;
		}
		num = opcode;
		if ((num == 1468 || num == 1470) ? true : false)
		{
			ExplorerClassCn115? explorerClassCn = ExplorerCollectionCn115.ReadClass(array);
			if (explorerClassCn.HasValue)
			{
				ExplorerClassCn115 valueOrDefault = explorerClassCn.GetValueOrDefault();
                if (opcode == 1470 && !Cn110ExplorerWireReplayR144.BindCharacterRegistration(account, opcode,
                        BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array))
                {
                    await Cn115ExplorerClub.SendAsync(connection, 1, opcode, ExplorerClubCn115.PurchaseReply(false, 3), ct);
                    return;
                }
				byte[] body2 = ((opcode == 1468) ? club.Candidates(connection, account, valueOrDefault) : club.RemoveCharacter(account, valueOrDefault));
				await Cn115ExplorerClub.SendAsync(connection, 1, opcode, body2, ct);
			}
		}
		else if (opcode == 1469)
		{
			ExplorerCharacterRegistrationCn115? explorerCharacterRegistrationCn = ExplorerCollectionCn115.ReadCharacterRegistration(array);
			if (explorerCharacterRegistrationCn.HasValue)
			{
				ExplorerCharacterRegistrationCn115 valueOrDefault2 = explorerCharacterRegistrationCn.GetValueOrDefault();
                if (!Cn110ExplorerWireReplayR144.BindCharacterRegistration(account, opcode,
                        BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), array))
                {
                    await Cn115ExplorerClub.SendAsync(connection, 1, opcode, ExplorerClubCn115.PurchaseReply(false, 3), ct);
                    return;
                }
				await Cn115ExplorerClub.SendAsync(connection, 1, opcode, club.RegisterCharacter(connection, account, valueOrDefault2), ct);
			}
		}
		else if (opcode == 2139)
		{
			ExplorerBookRegistrationCn115? explorerBookRegistrationCn = ExplorerCollectionCn115.ReadBookRegistration(array);
			if (explorerBookRegistrationCn.HasValue)
			{
				ExplorerBookRegistrationCn115 request2 = explorerBookRegistrationCn.GetValueOrDefault();
				ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
				(ExplorerRegistrationStatus Status, uint Item) result;
				try
				{
                    string operation = Cn110ExplorerWireReplayR144.BookRegistration(account, id, value, array);
					result = club.RegisterBook(characterRecord, request2, operation);
				}
				catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is InvalidOperationException) ? true : false)
				{
					result = (Status: ExplorerRegistrationStatus.Invalid, Item: 0u);
					log.Write(ProtocolLogLevel.Warn, "EXPLORER", "Collection rejected: " + ex.Message, connection.ConnectionId);
				}
				ExplorerRegistrationStatus item = result.Status;
				bool flag2 = (uint)item <= 1u;
				bool success = flag2;
				if (success)
				{
					await inventory.SendBagsAsync(connection, characterRecord, ct);
					await club.SendBooksAsync(connection, account, ct);
					connection.MailPollAt = 0L;
				}
				await Cn115ExplorerClub.SendAsync(connection, 1, opcode, ExplorerCollectionCn115.BookReply(success, request2, result.Item, 3), ct);
				log.Write(ProtocolLogLevel.Info, "EXPLORER", $"Collection book={request2.Book} item={result.Item} result={result.Status}", connection.ConnectionId);
			}
		}
		else
		{
			if (opcode != 1406)
			{
				return;
			}
			ExplorerPurchaseCn115? explorerPurchaseCn = ExplorerClubCn115.ReadPurchase(array);
			if (explorerPurchaseCn.HasValue)
			{
				ExplorerPurchaseCn115 request3 = explorerPurchaseCn.GetValueOrDefault();
				ushort value2 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
                string operation = Cn110ExplorerWireReplayR144.Purchase(account, id, value2, array);
				ExplorerPurchaseStatus result2;
				try
				{
					result2 = club.Purchase(connection, characterRecord, operation, request3);
				}
				catch (Exception ex2) when ((ex2 is InvalidDataException || ex2 is ArgumentException || ex2 is OverflowException || ex2 is InvalidOperationException) ? true : false)
				{
					result2 = ExplorerPurchaseStatus.Invalid;
					log.Write(ProtocolLogLevel.Warn, "EXPLORER", "Purchase rejected: " + ex2.Message, connection.ConnectionId);
				}
				bool flag3 = (uint)result2 <= 1u;
				bool success = flag3;
				if (success)
				{
					await inventory.SendBagsAsync(connection, characterRecord, ct);
					await club.SendSnapshotAsync(connection, account, id, ct);
				}
				await Cn115ExplorerClub.SendAsync(connection, 1, opcode, ExplorerClubCn115.PurchaseReply(success, 3), ct);
				log.Write(ProtocolLogLevel.Info, "EXPLORER", $"Purchase shop={request3.Shop} item={request3.Item} quantity={request3.Quantity} result={result2}", connection.ConnectionId);
			}
		}
	}
}
