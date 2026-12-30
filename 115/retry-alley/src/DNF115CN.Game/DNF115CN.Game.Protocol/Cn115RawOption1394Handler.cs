#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Game.Protocol;

public sealed class Cn115RawOption1394Handler(SqliteRawOption1394Store store, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => RawOption1394Cn115.OpCode;
    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long revision = connection.Session.SelectionRevision;
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character || character is < 1 or > ushort.MaxValue)
            return;
        if (connection.LiveCn115KeyMaterial is not { Length: 334 } keys) return;
        var current = Capture(connection, account, character, revision, keys, ct);
        if (!current()) return;
        using var projection = connection.GuardRequestProjection(keys, current);
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!current()) throw new OperationCanceledException("Option selection changed");
        }
        try
        {
            if (!RawOption1394Cn115.IsValidRequestFrame(frame.Span)) throw new InvalidDataException("C1394 requires category1/op1394/declared21B frame");
            var body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            if (!RawOption1394Cn115.TryRead(body, out bool enabled)) throw new InvalidDataException("C1394 requires boolean1B/8B with zero padding");
            bool changed = store.Save(account, character, enabled, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), Check);
            if (!current()) return;
            log.Write(ProtocolLogLevel.Info, "RAW-OPTION1394", $"C1394 owner={character} enabled={enabled} changed={changed}", connection.ConnectionId);
            // Current selection and town entity builders encode character.Id as their u16 entity id.
            // Server policy persists this boolean and publishes the proven entity flag to its owner.
            await SendAsync(connection, character, enabled, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && !current()) { return; }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "RAW-OPTION1394", $"C1394 rejected {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }
    public async Task RestoreAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
    {
        long revision = connection.Session.SelectionRevision;
        if (connection.Session.State != SessionState.CharacterSelected || connection.Session.AccountId != account
            || connection.Session.SelectedCharacterId != character || character is < 1 or > ushort.MaxValue) return;
        if (connection.LiveCn115KeyMaterial is not { Length: 334 } keys) return;
        var current = Capture(connection, account, character, revision, keys, ct);
        if (!current()) return;
        using var projection = connection.GuardRequestProjection(keys, current);
        if (store.Read(account, character) is bool enabled && current())
            await SendAsync(connection, character, enabled, ct).ConfigureAwait(false);
    }
    private static Func<bool> Capture(GameConnectionState connection, long account, long character,
        long revision, byte[] keys, CancellationToken ct)
    {
        var selection = Cn115TitleSync.CaptureSelection(connection);
        return () => !ct.IsCancellationRequested && connection.Session.State == SessionState.CharacterSelected
            && revision == connection.Session.SelectionRevision && ReferenceEquals(connection.LiveCn115KeyMaterial, keys)
            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection);
    }
    private async Task SendAsync(GameConnectionState connection, long character, bool enabled, CancellationToken ct)
    {
        byte[] reply = RawOption1394Cn115.EntityFlag(checked((ushort)character), enabled);
        await Cn115AvatarFamilyWire.SendAsync(connection, OpCode, reply, "CN115 C1394 saved entity option", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "RAW-OPTION1394", $"S1394 entity={character} enabled={enabled}", connection.ConnectionId);
    }
}
