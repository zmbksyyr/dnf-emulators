using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class PlatformHandshakeHandler(ulong ackValue) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2496;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && frame.Length > 13 && (frame.Length - 13) % 16 == 0)
		{
			byte[] array = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(1), ackValue);
			byte[] array2 = GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true));
			await connection.Sink.SendAsync(array2, "CN115 platform ACK 2496 (local configured value)", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
