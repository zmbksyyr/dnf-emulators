using System;
using System.Buffers.Binary;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DirigiArmorUpgradeProbeHandler(IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;

    public ushort OpCode => 2364;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
        {
            return Task.CompletedTask;
        }

        byte[] key = connection.Cn115KeyMaterial;
        if (key == null || key.Length != 334)
        {
            return Task.CompletedTask;
        }

        try
        {
            byte[] body = Cn115PacketCipher.Transform(key, OpCode, frame.Span.Slice(13), encrypt: false);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11, 2));
            string u16 = string.Join(",", Enumerable.Range(0, body.Length / 2)
                .Select(i => BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(i * 2, 2))));
            string u32 = string.Join(",", Enumerable.Range(0, body.Length / 4)
                .Select(i => BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i * 4, 4))));
            log.Write(
                ProtocolLogLevel.Info,
                "DIRIGI-ARMOR-UPGRADE",
                $"Probe C2364 seq={sequence} body={Convert.ToHexString(body)} u16=[{u16}] u32=[{u32}]",
                connection.ConnectionId);
        }
        catch (Exception ex)
        {
            log.Write(
                ProtocolLogLevel.Warn,
                "DIRIGI-ARMOR-UPGRADE",
                "C2364 decrypt probe failed: " + ex.Message,
                connection.ConnectionId);
        }

        return Task.CompletedTask;
    }
}
