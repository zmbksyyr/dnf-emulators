#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Current native category-1 request and category-0 grouped-index snapshot.</summary>
public sealed class Cn115GroupedIndex1280Handler(Cn115WishItemsHandler wishItems, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1280;
    public const int RequestWordBytes = 4;
    public const int MaximumResponseBytes = ushort.MaxValue;

    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    /// <summary>The native sender writes one opaque u32 and the cipher body is 8 or 16 bytes.</summary>
    public static uint ParseRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (8 or 16))
            throw new InvalidDataException("C1280 request body must be 8 or 16 bytes");
        if (body[RequestWordBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1280 request padding must be zero");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }

    public readonly record struct GroupEntry(byte GroupId, IReadOnlyList<uint> ItemIds);

    /// <summary>
    /// Native consumer sub_147513A00 reads groupCount:u8, then each groupId:u8,
    /// itemCount:u8 and itemCount u32LE item IDs. IDs remain opaque.
    /// </summary>
    public static byte[] EncodeGroups(IReadOnlyList<GroupEntry> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count > byte.MaxValue)
            throw new InvalidDataException("C1280 group count exceeds u8");

        long length = 1;
        foreach (GroupEntry group in groups)
        {
            if (group.ItemIds is null || group.ItemIds.Count > byte.MaxValue)
                throw new InvalidDataException("C1280 item count exceeds u8");
            length = checked(length + 2L + 4L * group.ItemIds.Count);
            if (length > MaximumResponseBytes)
                throw new InvalidDataException("C1280 grouped response exceeds frame limit");
        }

        byte[] body = new byte[(int)length];
        body[0] = (byte)groups.Count;
        int offset = 1;
        foreach (GroupEntry group in groups)
        {
            body[offset++] = group.GroupId;
            body[offset++] = (byte)group.ItemIds.Count;
            foreach (uint itemId in group.ItemIds)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset, sizeof(uint)), itemId);
                offset += sizeof(uint);
            }
        }
        return body;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is null
            || connection.Session.SelectedCharacterId is null)
            return;
        long account = connection.Session.AccountId.Value;
        long character = connection.Session.SelectedCharacterId.Value;

        try
        {
            uint queryWord = ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span));
            if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
                throw new InvalidDataException("C1280 has no current CN115 session key");

            // The same category-0 snapshot consumer is the existing WishItems
            // path: reuse its selected-character SQLite rows and exact wire writer.
            // No IDs are synthesized from the opaque C2S query word.
            await wishItems.RestoreAsync(connection, account, character, ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "GROUPED-INDEX-1280",
                $"C1280 queryWord={queryWord} source=character_wish_item snapshot=restored", connection.ConnectionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "GROUPED-INDEX-1280", $"C1280 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
