#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110LatencyEchoHandler : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 1716;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 21 || connection.Cn115KeyMaterial is not { Length: 334 } keys)
            return Task.CompletedTask;

        byte[] request = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
        if (request.Length != 8 || request.AsSpan(5).IndexOfAnyExcept((byte)0) >= 0)
            return Task.CompletedTask;

        request[0] = 1;
        byte[] encrypted = Cn115PacketCipher.Transform(keys, OpCode, request.AsSpan(0, 5), encrypt: true);
        return connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, encrypted), "CN115 latency echo", ct);
    }
}
