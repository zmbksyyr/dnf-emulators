#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current sender sub_142AC9640 has no fields. Category-0 sub_142F88080
/// reads a u16 count followed by u32 VariousBuffList indices and replaces
/// the server-controlled active set in qword_14F762668.
/// </summary>
public sealed class Cn115VariousBuffSnapshot475Handler(Cn115PrivilegeStore privileges, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 475;
    public const ushort GrantOpCode = 473;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static void ValidateRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length != 0 && (body.Length != 8 || body.IndexOfAnyExcept((byte)0) >= 0))
            throw new InvalidDataException("C475 requires an empty request or one zero cipher block");
    }

    public static IReadOnlyList<uint> ActiveBuffs(IReadOnlyList<Cn115PrivilegeState> rows,
        long account, long character, long now, bool roleEnabled, bool accountEnabled)
    {
        foreach (Cn115PrivilegeState row in rows)
        {
            if (row.AccountId != account || row.UntilSeconds <= now)
                continue;
            bool active = (roleEnabled && row.Scope == Cn115PrivilegeScope.Role && row.CharacterId == character)
                || (accountEnabled && row.Scope == Cn115PrivilegeScope.Account && row.CharacterId == 0);
            if (active)
                return new uint[] { Cn115PrivilegePvf.VariousBuffIndex };
        }
        return Array.Empty<uint>();
    }

    public static byte[] BuildSnapshot(IReadOnlyList<uint> ids)
    {
        if (ids.Count > ushort.MaxValue)
            throw new InvalidDataException("S475 count exceeds u16");
        byte[] body = new byte[2 + 4 * ids.Count];
        BinaryPrimitives.WriteUInt16LittleEndian(body, checked((ushort)ids.Count));
        uint previous = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            if (ids[i] == 0 || ids[i] <= previous)
                throw new InvalidDataException("S475 requires positive sorted unique PVF indices");
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2 + 4 * i), ids[i]);
            previous = ids[i];
        }
        return body;
    }

    public static byte[] BuildPrivilegeGrant()=>BuildGrant(Cn115PrivilegePvf.VariousBuffIndex);

    public static byte[] BuildGrant(uint index)
    {
        if(index==0)throw new InvalidDataException("Missing buff index");
        // sub_142F878B0 reads u8 count and four u32 words per entry.
        // [SERVER_POLICY] The supported privilege uses the current PVF's
        // authored effects and apply parameters. Its two context words and
        // stackable-list value are zero. Expiry is enforced by ActiveBuffs.
        byte[] body = new byte[17];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), index);
        return body;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return;
        try
        {
            ValidateRequest(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            // [SERVER_POLICY] Project currently supported persisted entitlements.
            // PrivilegeService explicitly names VariousBuffList index1298. Both
            // scopes share this index, so overlapping grants produce one entry.
            // Preserve expiry, selected-owner isolation and existing effect switches.
            IReadOnlyList<uint> ids = ActiveBuffs(privileges.List(account), account, character,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                Cn115PrivilegeService.EffectEnabled(Cn115PrivilegeScope.Role),
                Cn115PrivilegeService.EffectEnabled(Cn115PrivilegeScope.Account));
            long selection=connection.Session.SelectionRevision;
            void Current()
            {
                ct.ThrowIfCancellationRequested();connection.Disconnected.ThrowIfCancellationRequested();
                if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.SelectionRevision!=selection ||
                    connection.Session.AccountId!=account || connection.Session.SelectedCharacterId!=character)
                    throw new OperationCanceledException("Buff owner changed");
            }
            var stamp=connection.MainMissions?.StampTour?.Detail(account,character,Current);
            ids=ids.Concat(Cn115StampTourEffects.AllowedChannel(connection.MainMissions?.StampTour?.ChannelType(connection))
                ? stamp?.ActiveBuffs.Select(x=>checked((uint)x))??Enumerable.Empty<uint>() : Enumerable.Empty<uint>()).Distinct().Order().ToArray();
            // S475 only changes flags on existing native buff objects.
            // S473 creates/refreshes the PVF-backed object before that mask.
            foreach(uint index in ids)
            {
                byte[] grant = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, GrantOpCode, BuildGrant(index), true);
                await connection.Sink.SendAsync(GamePacketCn115.Seal(0, GrantOpCode, grant),
                    "CN115 persisted privilege various-buff grant S473", ct).ConfigureAwait(false);
            }
            byte[] body = BuildSnapshot(ids);
            byte[] encrypted = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial!, OpCode, body, true);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(0, OpCode, encrypted),
                "CN115 authoritative various-buff snapshot S475", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "VARIOUS-BUFF", $"C475 owner={character} count={ids.Count} plaintext={Convert.ToHexString(body)}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "VARIOUS-BUFF", $"C475 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
