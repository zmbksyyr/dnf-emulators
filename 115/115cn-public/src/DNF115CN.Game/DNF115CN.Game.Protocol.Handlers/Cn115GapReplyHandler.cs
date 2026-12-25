using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// 从成品服 1.1.0 采到的缺口回包：只在请求体与样本逐字节相同时回放，其它情况保持静默。
/// 默认不注册，由 game.bootstrap.gapProtocolEnabled 打开。
/// </summary>
public sealed class Cn115GapReplyHandler(ushort op, byte[] request, byte[] reply, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => op;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length <= 13)
		{
			return;
		}
		byte[] body;
		try
		{
			body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		}
		catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException)
		{
			return;
		}
		if (!body.AsSpan().SequenceEqual(request))
		{
			return;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 stolen gap reply", ct);
		log.Write(ProtocolLogLevel.Info, "GAP", $"C{OpCode} replayed stolen reply", connection.ConnectionId);
	}

	public static IReadOnlyList<IGameMessageHandler> CreateAll(IProtocolLog log)
	{
		return new IGameMessageHandler[]
		{
			new Cn115GapReplyHandler(187, Convert.FromHexString("0000000000ca3209001f000000000000000000080300000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000ffffff7f02000200020002000200020000000000000000000000000000000000000000000000000000000000000000000000000063000000000e0000000000"), Convert.FromHexString("0100000000000000"), log),
			new Cn115GapReplyHandler(188, Convert.FromHexString("0000000000000000"), Convert.FromHexString("0100000000000000"), log),
			new Cn115GapReplyHandler(409, Convert.FromHexString("85190000010000000000000000000000"), Convert.FromHexString("0185190000f301000000000000000000"), log),
			new Cn115GapReplyHandler(778, Convert.FromHexString("00110000000100000000000000000000"), Convert.FromHexString("0100000000000000"), log),
			new Cn115GapReplyHandler(1430, Convert.FromHexString("04000000333333330000000000000000"), Convert.FromHexString("01040000003333333300000000000000"), log),
			new Cn115GapReplyHandler(1436, Convert.FromHexString("0400000033333333"), Convert.FromHexString("01040000003333333300000000000000"), log),
			new Cn115GapReplyHandler(1445, Convert.FromHexString("02010000000000000000000000000000"), Convert.FromHexString("01000000000000000000000000000000"), log),
			new Cn115GapReplyHandler(1499, Convert.FromHexString("0000020000000000"), Convert.FromHexString("0100000000000000"), log),
			new Cn115GapReplyHandler(1716, Convert.FromHexString("40e37d0818000000"), Convert.FromHexString("01e37d0818000000"), log),
		};
	}
}
