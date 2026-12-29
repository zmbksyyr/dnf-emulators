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
		if (command.Event == 662)
		{
			if (training != null)
			{
				await training.HandleAsync(connection, frame, ct);
			}
			return;
		}
		bool flag = events != null;
		if (flag)
		{
			flag = await events.HandleAsync(connection, opcode, command, ct);
		}
		if (!flag)
		{
			log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"C{opcode} event={command.Event} words={string.Join(',', command.Words)} 尚未接入或活动未开启，只记录", connection.ConnectionId);
		}
	}
}
