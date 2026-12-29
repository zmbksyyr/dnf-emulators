using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ActivityEventHandler(ushort opcode, Cn115ActivityEvents? events, Cn115BoostUpTrainingHandler? training, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 21)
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
		var owner = connection.Session.ReadIdentity();
		if (!connection.Session.Owns(owner)) return;
		if (command.Event == 662 && training != null)
		{
			await training.HandleAsync(connection, frame, ct);
			return;
		}
		if (events != null && await events.HandleAsync(connection, opcode, command, ct)) return;
		if (!connection.Session.Owns(owner)) return;
		// C680 is a claim. C681 also carries one-way UI probes: e.g. 2791/2938
		// at login had no paired S681 in the captured traffic.
		if (opcode == 680 || command.Event is 313 or 2662 or 2833 or 2966)
		{
			byte[] failure = ActivityEventCn115.Failure(opcode, ActivityEventCn115.SilentError, command.Event);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
				Cn115PacketCipher.Transform(cn115KeyMaterial, opcode, failure, encrypt: true)), "CN115 unavailable activity", ct);
		}
		log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C{opcode} event={command.Event} inactive or unsupported", connection.ConnectionId);
	}
}
