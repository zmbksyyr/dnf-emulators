using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// 2026-11-26 缺口回包族：为「客户端有 S2C 处理器、服务端此前无 handler」的号补最小实现。
/// 布局依据（本机 IDA 9.5 反编译 + reg_sites_v2 读宽）：
///   · 1907 cat0：ReadBytes(42) = 21 × u16（sub_143515F90 逐项灌 21 槽）
///   · 1592 cat0：u8 count + count × u8 + u32（sub_147505B50）
///   · 1317 cat0：u32（sub_144FCC630）
///   · 1982 cat1：ReadBytes(12) 单条记录（sub_145C814E0）
///   · 847  cat1：2 × u32（sub_141FF580 邻接，读宽 8B）
/// 这些处理器只保证「有回包、长度与客户端读宽一致」；字段业务含义未取证的部分用 0 填充并在日志标注。
/// </summary>
public sealed class Cn115MinimalReplyHandler(ushort opCode, byte requestCategory, byte replyCategory, Func<GameConnectionState, byte[]> build, IProtocolLog log, string label) : IGameMessageHandler
{
	public byte Category => requestCategory;

	public ushort OpCode => opCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys is not { Length: 334 })
		{
			return;
		}
		byte[] body = build(connection);
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(replyCategory, OpCode, Cn115PacketCipher.Transform(keys, OpCode, body, encrypt: true)),
			label, ct).ConfigureAwait(continueOnCapturedContext: false);
		log.Write(ProtocolLogLevel.Info, "GAP-REPLY", $"op={OpCode} reqcat={requestCategory} replycat={replyCategory} sent=1 bytes={body.Length} {label}", connection.ConnectionId);
	}
}

/// <summary>
/// Current-client 56.2.17 operation C1/op1963. The traced UI manager only emits
/// the canonical pair (1,0) for action 13, and its S2C consumer reads two U32s,
/// treating a zero first word as an early return.
/// [SERVER_POLICY]: on a selected-character session, acknowledge the one traced
/// selector/state pair verbatim; do not persist a client-local UI toggle as game state.
/// </summary>
public sealed class Cn115SessionStatusAck1963Handler(IProtocolLog log) : IGameMessageHandler
{
	private const byte RequestCategory = 1;
	private const byte ReplyCategory = 1;
	public const ushort RequestOpCode = 1963;
	private const int FrameHeaderLength = 13;
	private const uint CanonicalSelector = 1;
	private const uint CanonicalState = 0;

	private static bool IsCanonicalRequest(ReadOnlySpan<byte> request)
	{
		if ((request.Length != 8 && request.Length != 16)
			|| BinaryPrimitives.ReadUInt32LittleEndian(request[..4]) != CanonicalSelector
			|| BinaryPrimitives.ReadUInt32LittleEndian(request.Slice(4, 4)) != CanonicalState)
		{
			return false;
		}
		for (int i = 8; i < request.Length; i++)
		{
			if (request[i] != 0)
			{
				return false;
			}
		}
		return true;
	}
	public byte Category => RequestCategory;

	public ushort OpCode => RequestOpCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.SelectedCharacterId is not long characterId
			|| characterId <= 0)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", $"op=1963 rejected: selected-character session required state={connection.Session.State}", connection.ConnectionId);
			return;
		}

		if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", "op=1963 rejected: missing 334-byte session material", connection.ConnectionId);
			return;
		}

		if (frame.Length < FrameHeaderLength)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", $"op=1963 rejected: frame too short bytes={frame.Length}", connection.ConnectionId);
			return;
		}

		byte[] request;
		try
		{
			request = Cn115PacketCipher.Transform(keys, RequestOpCode, frame.Span[FrameHeaderLength..], encrypt: false);
		}
		catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", $"op=1963 rejected: body decrypt failed {ex.GetType().Name}", connection.ConnectionId);
			return;
		}

		if (!IsCanonicalRequest(request))
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", $"op=1963 rejected: expected canonical (1,0) u32 pair or zero-padded 16B form; len={request.Length} hex={Convert.ToHexString(request).ToLowerInvariant()}", connection.ConnectionId);
			return;
		}
		if (connection.Session.State != SessionState.CharacterSelected
			|| connection.Session.SelectedCharacterId != characterId)
		{
			log.Write(ProtocolLogLevel.Info, "GAP-REPLY", $"op=1963 response dropped: selected character changed character={characterId}", connection.ConnectionId);
			return;
		}

		byte[] reply = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(0, 4), CanonicalSelector);
		BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(4, 4), CanonicalState);
		byte[] encrypted = Cn115PacketCipher.Transform(keys, RequestOpCode, reply, encrypt: true);
		byte[] packet = GamePacketCn115.Seal(ReplyCategory, RequestOpCode, encrypted);
		await connection.Sink.SendAsync(packet, "CN115 C1/op1963 selected-session status acknowledgement", ct).ConfigureAwait(false);
		log.Write(ProtocolLogLevel.Info, "GAP-REPLY", $"op=1963 character={characterId} selector={CanonicalSelector} status={CanonicalState} sent=1 bytes={reply.Length}", connection.ConnectionId);
	}
}

public static class Cn115MinimalReplies
{
	/// <summary>847：2 × u32（取出/替换回执）。</summary>
	public static byte[] TitleMove(GameConnectionState _)
	{
		return new byte[8];
	}



	/// <summary>585：alt 读宽 1×U32 = 4B。</summary>
	public static byte[] OneWord(GameConnectionState _) => new byte[4];


	/// <summary>1716：客户端上报本地时间（4B），服务端回 u32 服务器时间（IDA: sub_144F6C870 读 4B 后算 (server-now - client) 偏移）。</summary>
	public static byte[] ServerTime(GameConnectionState _)
	{
		byte[] body = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
		return body;
	}


	public static IReadOnlyList<IGameMessageHandler> Attach(IProtocolLog log, IEnumerable<IGameMessageHandler> existing)
	{
		List<IGameMessageHandler> all = new List<IGameMessageHandler>(existing);
		HashSet<(byte, ushort)> used = all.Select(h => (h.Category, h.OpCode)).ToHashSet();
		(ushort Op, byte ReqCat, byte ReplyCat, Func<GameConnectionState, byte[]> Build, string Label)[] targets =
		{
            // C1907 is consumed by Cn115EpicCollect1907Handler.
            // C1/1592 is consumed by Cn115WeaponAppearance1592Handler.
			// C1/1317 is owned by its current-contract dedicated handler.
			// C1/1982 is owned by its current-contract dedicated handler.
			// C2S 847 is owned by Cn115TitleWire847Handler after title-book stores
			// are available; do not install a zero-state placeholder here.
			// C1270 is consumed by Cn115PeriodicProbe1270Handler.

			// C38 skill use is one-way. S0/38 belongs to monster death.
			(1716, 1, 1, ServerTime, "server time u32"),
		};
		foreach ((ushort op, byte reqCat, byte replyCat, Func<GameConnectionState, byte[]> build, string label) in targets)
		{
			if (used.Add((reqCat, op)))
			{
				all.Add(new Cn115MinimalReplyHandler(op, reqCat, replyCat, build, log, label));
				log.Write(ProtocolLogLevel.Info, "GAP-REPLY", $"[wire] 注册 req({reqCat},{op}) -> s2c cat {replyCat} {label}", null);
			}
			else
			{
				log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", $"[wire] ({reqCat},{op}) 已被占用，跳过 {label}", null);
			}
		}
		if (used.Add((1, Cn115SessionStatusAck1963Handler.RequestOpCode)))
		{
			all.Add(new Cn115SessionStatusAck1963Handler(log));
			log.Write(ProtocolLogLevel.Info, "GAP-REPLY", "[wire] 注册 req(1,1963) -> s2c cat 1 selected-session status acknowledgement", null);
		}
		else
		{
			log.Write(ProtocolLogLevel.Warn, "GAP-REPLY", "(1,1963) 已被占用，跳过 current-IDB status acknowledgement", null);
		}
		return all;
	}
}
