using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ExitGameHandler(Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly byte[] reply = ExitGameCn115.Success(options.ExitGameReplyValue);

	public byte Category => 1;

	public ushort OpCode => 3;

	public Func<GameConnectionState, ushort, CancellationToken, Task>? BeforeExit { get; set; }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || !connection.Session.AccountId.HasValue || connection.Session.State < SessionState.Authenticated)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		GameHeaderC2S header = GameHeaderC2S.Parse(frame.Span);
		if (header.Category != Category || header.OpCode != OpCode || header.Length != frame.Length)
		{
			return;
		}
		byte destination;
		try
		{
			destination = ExitGameCn115.ParseDestination(Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false));
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "EXIT", "Exit request rejected: " + ex.Message, connection.ConnectionId);
			return;
		}
		if (connection.LastExitSequence != header.Sequence)
		{
			if (BeforeExit != null)
			{
				await BeforeExit(connection, header.Sequence, ct);
			}
			connection.LastExitSequence = header.Sequence;
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 exit acknowledgement; client owns close", ct);
		log.Write(ProtocolLogLevel.Info, "EXIT", ((destination == 0) ? "Exit game" : "Leave channel") + " acknowledged; waiting for client disconnect", connection.ConnectionId);
	}
}
