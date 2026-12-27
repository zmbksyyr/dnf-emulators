using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PartyDiagnosticHandler(ushort opCode, IProtocolLog log, Cn115PartyDirectory? parties = null, Cn115RaidDirectory? raids = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode { get; } = opCode;

	public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		_ = parties;
		_ = raids;
		byte[]? keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334 || frame.Length < 13)
		{
			return Task.CompletedTask;
		}
		byte[] plain = Array.Empty<byte>();
		if (frame.Length > 13)
		{
			try
			{
				plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			}
			catch (ArgumentException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "PARTY-CHECK", $"C{OpCode} decrypt skipped: {ex.Message}", c.ConnectionId);
				return Task.CompletedTask;
			}
		}
		if (OpCode == 217 && plain.Length >= 3)
		{
			byte reportedCategory = plain[0];
			ushort reportedOpCode = BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(1, 2));
			log.Write(ProtocolLogLevel.Warn, "PROTOCOL",
				$"C217 client packet read-overflow reported category={reportedCategory} opcode={reportedOpCode} len={plain.Length} hex={Convert.ToHexString(plain)}",
				c.ConnectionId);
			return Task.CompletedTask;
		}
		log.Write(ProtocolLogLevel.Info, "PARTY-CHECK", $"C{OpCode} len={plain.Length} hex={Convert.ToHexString(plain)}", c.ConnectionId);
		return Task.CompletedTask;
	}
}
