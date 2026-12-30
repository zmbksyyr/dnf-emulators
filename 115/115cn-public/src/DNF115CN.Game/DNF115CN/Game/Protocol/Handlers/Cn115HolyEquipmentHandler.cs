#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115HolyEquipmentHandler(ICharacterStore characters, Cn115ArmoryTransform service,
    Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => HolyEquipmentCn115.OpCode;

    internal static bool InTown(GameConnectionState c) =>
        c.QuestTownId.HasValue && Cn110CharacterBulk.InTown(c) && !c.ReturnRosterPending &&
        !c.PendingReturnTownCharacterId.HasValue && !c.PendingTownTeleport.HasValue && string.IsNullOrEmpty(c.BoardAiRunId);

    // Keep the selection stamp across N2610 and the optional extraction-usage notification.
    internal static async Task SendSnapshotAsync(GameConnectionState c, LogicalSession.IdentityStamp stamp,
        Cn115EquipmentArmory armory, CharacterRecord character, CancellationToken ct)
    {
        var packet = armory.Build(c, character);
        if (!c.Session.Owns(stamp) || c.StreamBroken || c.Disconnected.IsCancellationRequested) return;
        await c.Sink.SendAsync(packet, "CN115 character equipment armory", ct);
        if (armory.SendExtractionUsage is { } usage && c.Session.Owns(stamp) &&
            !c.StreamBroken && !c.Disconnected.IsCancellationRequested)
            await usage(c, character, ct);
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (frame.Length < 13 || stamp.State != SessionState.CharacterSelected ||
            stamp.Account is not long account || stamp.Character is not long id ||
            connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        bool Current() => connection.Session.Owns(stamp) && !connection.StreamBroken &&
            !connection.Disconnected.IsCancellationRequested && !ct.IsCancellationRequested;

        if (!Current() || characters.Find(account, id) is not { } character ||
            character.AccountId != account || character.Id != id) return;

        byte[] response = HolyEquipmentCn115.Result(false);
        if (frame.Length == 13 && InTown(connection))
        {
            try
            {
                var sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
                var identity = HolyEquipmentCn115.ReceiptIdentity();
                var key = Cn110EconomicWireReplayR130.Resolve(account, id, "armory-holy", sequence, identity);
                if (!Current()) return;
                response = service.Unseal(character, key, identity, HolyEquipmentCn115.Result(true)).Response;
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
            {
                log.Write(ProtocolLogLevel.Warn, "ARMORY-HOLY", "Unseal rejected: " + ex.GetType().Name, connection.ConnectionId);
            }
        }

        // The native C2474 order differs from C2260. A failed send after commit is
        // not a failed unseal: an exact retry republishes the current snapshot.
        if (!Current()) return;
        if (response[0] == 1)
            await SendSnapshotAsync(connection, stamp, inventory.Armory, character, ct);
        if (!Current()) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode,
            Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 holy equipment result", ct);
    }
}
