#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110MoodHandler(ICharacterStore characters, Cn110MoodStore moods, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 254;
    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (stamp.Account is not long account || stamp.Character is not long character || !connection.Session.Owns(stamp) || frame.Length != 29 ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        byte[] response; bool saved = false;
        try
        {
            byte[] body = Cn115PacketCipher.Transform(keys, 254, frame.Span.Slice(13), false);
            if (body.Length != 16 || body.AsSpan(2).IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Invalid C254 mood request");
            ushort selected = BinaryPrimitives.ReadUInt16LittleEndian(body);
            saved = connection.Session.Owns(stamp) && moods.Select(account, character, selected);
            response = saved ? [1, (byte)selected, (byte)(selected >> 8)] : [0, 3, 0];
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or SqliteException)
        { response = [0, 1, 0]; log.Write(ProtocolLogLevel.Warn, "MOOD", ex.Message, connection.ConnectionId); }
        await Cn110ClientPreferences.SendAsync(connection, stamp, 1, 254, response, false, ct);
        if (saved && connection.Session.Owns(stamp) && characters.Find(account, character) is CharacterRecord owned &&
            connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent))
            await connection.Sink.SendAsync(inventory.BuildAppearance(connection, owned), "CN110 selected mood appearance", ct);
    }
}
