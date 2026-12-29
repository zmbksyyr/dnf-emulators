#nullable enable
using System;
using System.Buffers.Binary;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

// [SERVER_POLICY V5-WINDOW-REPLY-1] Return the actual local business result through
// the existing private S27 channel. This is separate from native window rendering.
// Numeric equality between a C1 opcode and an S0 opcode does not establish a pair.
internal static class Cn115WindowPolicyReply
{
    public static async Task SendAsync(GameConnectionState connection, WindowOutcome outcome,
        Func<bool> selected, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!selected() || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] text = Encoding.GetEncoding(936).GetBytes(outcome.Message);
        byte[] body = new byte[checked((8 + text.Length + 15) & ~15)];
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), text.Length);
        text.CopyTo(body, 8);
        byte[] encrypted = Cn115PacketCipher.Transform(keys, 27, body, encrypt: true);
        byte[] frame = GamePacketCn115.Seal(1, 27, encrypted);
        if (connection.Sink is IGuardedPacketSink sink)
            await sink.SendGuardedAsync(frame, "CN115 private window policy result", selected, ct).ConfigureAwait(false);
        else if (selected())
            await connection.Sink.SendAsync(frame, "CN115 private window policy result", ct).ConfigureAwait(false);
    }
}
