using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110ItemSpaceSyncHandler(ICharacterStore characters, Cn115Inventory inventory,
    Cn115Storage storage) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 862;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long id || !connection.Session.Owns(stamp) ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length is not (21 or 29)) return;
        byte[] body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
        if (body.AsSpan(1).ContainsAnyExcept((byte)0)) return;
        var character = characters.Find(account, id);
        if (character is null || !connection.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(connection, character, ct);
        if (!connection.Session.Owns(stamp)) return;
        if (Cn115Storage.IsStorage(body[0])) await storage.SendAsync(connection, character, ct);
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode,
            Cn115PacketCipher.Transform(keys, OpCode, new byte[] { 1 }, true)), "CN115 item space synchronization", ct);
    }
}
