using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ExitGameHandler(Cn115BootstrapOptions options, IProtocolLog log, Cn115ChannelHandoffs? handoffs = null) : IGameMessageHandler
{
	private readonly byte[] reply = ExitGameCn115.Success(options.ExitGameReplyValue);

	public byte Category => 1;

	public ushort OpCode => 3;

	public Func<GameConnectionState, ushort, CancellationToken, Task>? BeforeExit { get; set; }

	public Action<GameConnectionState, byte>? OnExitDestination { get; set; }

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
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "EXIT", "Exit request rejected: " + ex.Message, connection.ConnectionId);
			return;
		}
		var identity = connection.Session.ReadIdentity();
		bool newRequest = connection.LastExitSequence != header.Sequence;
		if (newRequest)
		{
			if (BeforeExit != null)
			{
				await BeforeExit(connection, header.Sequence, ct);
			}
			if (connection.Session.ReadIdentity().Authentication != identity.Authentication)
                return;
            connection.LastExitSequence = header.Sequence;
            OnExitDestination?.Invoke(connection, destination);
            if (handoffs?.Leave(connection, destination == 1) == true)
                log.Write(ProtocolLogLevel.Info, "EXIT", $"Channel handoff armed; port={connection.LocalPort} server={connection.Cn115ServerNo} channel={connection.Cn115ChannelNo}", connection.ConnectionId);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 exit acknowledgement; client owns close", ct);

		log.Write(ProtocolLogLevel.Info, "EXIT", ((destination == 0) ? "Exit game" : "Leave channel") + " acknowledged; waiting for client disconnect", connection.ConnectionId);
	}
}
