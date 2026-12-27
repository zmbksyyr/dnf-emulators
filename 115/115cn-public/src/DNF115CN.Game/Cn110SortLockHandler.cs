using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110SortLockHandler(ushort op, ICharacterStore characters, Cn115Storage storage,
    Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => op;
    private readonly string instance = Guid.NewGuid().ToString("N");

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long id || !connection.Session.Owns(stamp) ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length != 21) return;
        var character = characters.Find(account, id);
        if (character is null) return;
        byte[] body = Cn115PacketCipher.Transform(keys, op, frame.Span[13..], false);
        var address = new ItemAddress(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1)));
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
        string key = $"sortlock:{instance}:{connection.ConnectionId}:{stamp.Selection}:{op}:{sequence}";
        byte[] reply;
        try
        {
            if (!connection.Session.Owns(stamp)) return;
            reply = storage.SetSortLock(character, address, op == 705, key).Response;
        }
        catch (InvalidDataException ex)
        {
            log.Write(ProtocolLogLevel.Warn, "SORT-LOCK", ex.Message, connection.ConnectionId);
            reply = new byte[8];
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1), 19);
            reply[3] = address.Space;
        }
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, op,
            Cn115PacketCipher.Transform(keys, op, reply, true)), $"CN115 inventory sort lock C{op}", ct);
        if (reply[0] == 0 || !connection.Session.Owns(stamp)) return;
        if (Cn115Storage.IsStorage(address.Space)) await storage.SendAsync(connection, character, ct);
        else await inventory.SendBagsAsync(connection, character, ct);
    }
}
