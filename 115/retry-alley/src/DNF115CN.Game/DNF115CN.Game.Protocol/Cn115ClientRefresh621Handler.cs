#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current-client sub_14081CE80 sends an exact empty request. Its registered
/// category-1 callback sub_14081CA70 only handles a false status/error and reads
/// no success payload. [SERVER_POLICY] A selected local session acknowledges
/// this refresh trigger without changing economy/inventory or claiming factory
/// feature field names; the dispatcher consumes the single nonzero status byte.
/// </summary>
public sealed class Cn115ClientRefresh621Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 621;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static byte[] BuildSuccess(ReadOnlySpan<byte> request)
    {
        if (!request.IsEmpty)
            throw new InvalidDataException("C621 requires the exact empty current-client request");
        return new byte[] { 1 };
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId || accountId <= 0
            || connection.Session.SelectedCharacterId is not long characterId || characterId <= 0)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", "C621 rejected: authenticated selected character required", connection.ConnectionId);
            return;
        }
        try
        {
            if (frame.Length != 13 || connection.Cn115KeyMaterial is not { Length: 334 })
                throw new InvalidDataException("C621 requires the exact empty 13-byte frame and current session material");
            byte[] response = BuildSuccess(ReadOnlySpan<byte>.Empty);
            await Cn115AvatarFamilyWire.SendAsync(connection, RequestOpCode, response,
                "C621 current empty refresh acknowledged [SERVER_POLICY]", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "GAP26", $"C621 current refresh acknowledged account={accountId} character={characterId} success=1 no body fields or persistent state mutation [SERVER_POLICY]", connection.ConnectionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", $"C621 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
