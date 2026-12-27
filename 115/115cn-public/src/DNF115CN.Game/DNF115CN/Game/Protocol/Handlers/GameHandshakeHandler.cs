using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class GameHandshakeHandler(ulong ackValue) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1554;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && frame.Length > 13 && (frame.Length - 13) % 8 == 0)
		{
			byte[] array = new byte[16]
			{
				1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
				0, 0, 0, 0, 0, 0
			};
			BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(1), ackValue);
			byte[] array2 = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, array2), "CN115 handshake ACK 1554 (local configured value)", ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}
}
