using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ActivityEventHandler(ushort opcode, Cn115ActivityEvents? events, Cn115BoostUpTrainingHandler? training, Cn115P0AActivityServices? p0a, ICharacterStore? characters, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

    /// <summary>Validate the shared C680/C681 header and the bounded block-aligned activity body.</summary>
    public static bool IsValidRequestFrame(ushort opcode, ReadOnlySpan<byte> frame)
    {
        int block = opcode switch { ActivityEventCn115.RewardCommand => 8, ActivityEventCn115.RequestCommand => 16, _ => 0 };
        if (block == 0 || frame.Length < 13 + block || frame.Length > 13 + 64)
            return false;
        return frame[0] == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == opcode
            && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length
            && (frame.Length - 13) % block == 0;
    }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || !IsValidRequestFrame(opcode, frame.Span))
		{
			return;
		}
		ActivityEventCn115.Command command;
		try
		{
			command = ActivityEventCn115.Parse(opcode, Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, frame.Span.Slice(13), encrypt: false));
		}
		catch (InvalidDataException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"C{opcode} rejected: {ex.Message}", connection.ConnectionId);
			return;
		}
		if (command.Event == 662)
		{
			if (training != null)
			{
				await training.HandleAsync(connection, frame, ct);
			}
			return;
		}
		// P0A wire-confirmed services must run before the generic activity
		// fallback.  Resolve the selected character from the authenticated
		// session; never infer an account/character from the request words.
		if (p0a != null && characters != null
			&& connection.Session.AccountId is long account
			&& connection.Session.SelectedCharacterId is long characterId
			&& connection.Session.State == SessionState.CharacterSelected)
		{
			CharacterRecord? character = characters.Find(account, characterId);
			if (character != null)
			{
				if (await p0a.HandleMiracleAsync(connection, character, opcode, command, ct).ConfigureAwait(false)
                    || await p0a.HandleAnotherWorldAsync(connection, character, opcode, command, ct).ConfigureAwait(false)
					|| await p0a.HandlePurifyAsync(connection, character, opcode, command, ct).ConfigureAwait(false))
					return;
			}
		}
		bool flag = events != null;
		if (flag)
		{
			flag = await events.HandleAsync(connection, opcode, command, ct);
		}
		if (!flag)
		{
			// sa-1：未接入 / 活动未开启 / 条件不满足都必须回结构化失败 —— 只写日志会让客户端 UI 一直等，
			// 用户侧表现为「点了没反应」，超时后还会自己断线。
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C{opcode} event={command.Event} words={string.Join(',', command.Words)} 尚未接入或活动未开启，回结构化失败", connection.ConnectionId);
			if (opcode == ActivityEventCn115.RewardCommand || opcode == ActivityEventCn115.RequestCommand)
			{
				byte[] body = ActivityEventCn115.Failure(opcode, ActivityEventCn115.SilentError, command.Event);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, body, encrypt: true)), "CN115 activity reply (event not available)", ct);
			}
		}
	}
}
