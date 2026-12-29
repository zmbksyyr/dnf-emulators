#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Current empty C2S(1,1960) request for native u32 server-second synchronization.</summary>
public sealed class Cn115ClientClockSync1960Handler(TimeProvider clock, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1960;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static long ReadUnixSecondsBody(ReadOnlySpan<byte> body)
    {
        if (!body.IsEmpty) throw new InvalidDataException("C1960 current request must have an empty body");
        return 0;
    }

    /// <summary>Category-1 dispatch consumes a nonzero success byte before the opcode handler.
    /// C1960 then reads the following four bytes as serverSecond:u32LE.</summary>
    public static byte[] EncodeSuccessBody(long unixSeconds)
    {
        return Cn115GuildWire.EncodeClockSync(unixSeconds);
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is null || connection.Session.SelectedCharacterId is null)
            return;
        try
        {
            if (frame.Length != 13) throw new InvalidDataException("C1960 requires the exact empty CN115 frame");
            if (connection.Cn115KeyMaterial is not { Length: 334 })
                throw new InvalidDataException("C1960 has no current CN115 session key");
            long seconds = clock.GetUtcNow().ToUnixTimeSeconds();
            byte[] payload = EncodeSuccessBody(seconds); // native cat1 envelope consumes the success byte before serverSecond:u32LE
            await Cn115AvatarFamilyWire.SendAsync(connection, RequestOpCode, payload,
                "CN115 native current-client C1960 clock synchronization", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "CLIENT-CLOCK", $"C1960 empty request replied serverSecond={seconds}", connection.ConnectionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException)
        {
            log.Write(ProtocolLogLevel.Warn, "CLIENT-CLOCK", $"C1960 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
