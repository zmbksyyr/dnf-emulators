#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current senders sub_146C3A500/sub_146C3A9B0 emit four u8 fields for a
/// client-local wire diagnostic. S2C(0,283) is an independent entity/string
/// notification, not its acknowledgement. [SERVER_POLICY] Validate the two
/// proven report variants, consume their diagnostics, and do not manufacture
/// an entity notification, change protection state, or mutate game/economy data.
/// </summary>
public sealed class Cn115ClientWireDiagnostic283Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 283;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Report(byte Source, byte Kind, byte Code, byte Detail);

    public static Report Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || body.Length >= 4 + Cn115GapAck.BlockSize(RequestOpCode)
            || body[4..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C283 requires four u8 fields plus zero cipher padding");
        Report report = new(body[0], body[1], body[2], body[3]);
        bool primary = report.Source == 1 && report.Kind == 2 && report.Detail == 1
            && report.Code is 4 or 5 or 6 or 7 or 9 or 11 or 12 or 13 or 16 or 17 or 18 or 19 or 20 or 21 or 22 or 23 or 24 or 25 or 26 or 27 or 39 or 44;
        bool secondary = report.Source == 3 && report.Kind == 3
            && report.Code is 8 or 28 or 29 or 31 or 32 && report.Detail is >= 1 and <= 3;
        if (!primary && !secondary)
            throw new InvalidDataException("C283 fields do not match either current-client sender variant");
        return report;
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId || accountId <= 0
            || connection.Session.SelectedCharacterId is not long characterId || characterId <= 0)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", "C283 rejected: authenticated selected character required", connection.ConnectionId);
            return Task.CompletedTask;
        }
        try
        {
            Report report = Parse(Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span));
            log.Write(ProtocolLogLevel.Info, "GAP26", $"C283 wire diagnostic consumed account={accountId} character={characterId} fields={report.Source}/{report.Kind}/{report.Code}/{report.Detail}; no S2C/state mutation [SERVER_POLICY]", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", $"C283 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
