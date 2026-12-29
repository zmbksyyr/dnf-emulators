#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SymbolEmblemResonanceHandler(
	ushort opCode,
	ICharacterStore characters,
	Cn115SymbolEmblemResonance service,
	Cn115Inventory inventory,
	Cn115BootstrapOptions options,
	IProtocolLog log,
	Cn115Mail? mail = null) : IGameMessageHandler
{
	private readonly string _instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode { get; } = opCode is SymbolEmblemResonanceCn115.StartOpCode or SymbolEmblemResonanceCn115.AttemptOpCode
		? opCode
		: throw new ArgumentOutOfRangeException(nameof(opCode), "Unsupported symbol emblem resonance opcode");

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[]? keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long? accountIdOpt = c.Session.AccountId;
		long? characterIdOpt = c.Session.SelectedCharacterId;
		if (!accountIdOpt.HasValue || !characterIdOpt.HasValue)
		{
			return;
		}
		long accountId = accountIdOpt.Value;
		long characterId = characterIdOpt.Value;
		CharacterRecord? character = characters.Find(accountId, characterId);
		if (character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !c.Session.Owns(stamp))
		{
			return;
		}

		Cn115SymbolEmblemResonance.Result? result = null;
		byte[] response;
		try
		{
			if (frame.Length != 29
				|| (c.SceneEntrySent && !c.TutorialReturnSent)
				|| c.QuestDungeonMenu
				|| c.QuestAdventure != null)
			{
				throw new InvalidDataException("Symbol emblem resonance requires town and exact 16-byte request body");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = ResolveOperationKey(accountId, characterId, c.ConnectionId, sequence, identity);
			if (!c.Session.Owns(stamp))
			{
				return;
			}
			result = OpCode == SymbolEmblemResonanceCn115.StartOpCode
				? service.Start(character, operationKey, identity)
				: service.Attempt(character, operationKey, identity);
			response = result.Response;
			log.Write(
				ProtocolLogLevel.Info,
				"SYMBOL-RESONANCE",
				$"Op={OpCode} replayed={result.Replayed} mailQueued={result.MailQueued}",
				c.ConnectionId);
		}
		catch (SymbolEmblemResonanceException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "SYMBOL-RESONANCE", $"Op={OpCode} rejected (code={ex.ErrorCode}): {ex.Message}", c.ConnectionId);
			response = SymbolEmblemResonanceCn115.Failure(ex.ErrorCode);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "SYMBOL-RESONANCE", $"Op={OpCode} not applied: {ex.Message}", c.ConnectionId);
			response = SymbolEmblemResonanceCn115.Failure(options.EmblemUpgradeFailureCode);
		}

		if (!c.Session.Owns(stamp))
		{
			return;
		}

		if (OpCode == SymbolEmblemResonanceCn115.AttemptOpCode)
		{
			await inventory.SendBagsAsync(c, character, ct, includeSymbolResonance: false).ConfigureAwait(false);
			if (!c.Session.Owns(stamp))
			{
				return;
			}
			if (result != null && result.MailQueued && mail != null)
			{
				await mail.RefreshAlarmAsync(c, ct).ConfigureAwait(false);
				if (!c.Session.Owns(stamp))
				{
					return;
				}
			}
		}

		if (result != null)
		{
			await service.SendBoardAsync(c, result.Board, ct).ConfigureAwait(false);
			if (!c.Session.Owns(stamp))
			{
				return;
			}
		}

		await c.Sink.SendAsync(
			GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)),
			"CN115 symbol emblem resonance result",
			ct).ConfigureAwait(false);

		if (result != null && OpCode == SymbolEmblemResonanceCn115.AttemptOpCode && c.Session.Owns(stamp))
		{
			await inventory.RefreshAsync(c, character, ct, includeBuffSwap: false, includeOath: false).ConfigureAwait(false);
		}
	}

	private string ResolveOperationKey(long accountId, long characterId, long connectionId, ushort sequence, byte[] identity)
	{
		try
		{
			return Cn110EconomicWireReplayR130.Resolve(accountId, characterId, $"symbol-resonance-{OpCode}", sequence, identity);
		}
		catch (InvalidOperationException)
		{
			return $"symbol-resonance:{_instance}:{connectionId}:{OpCode}:{sequence}";
		}
	}
}
