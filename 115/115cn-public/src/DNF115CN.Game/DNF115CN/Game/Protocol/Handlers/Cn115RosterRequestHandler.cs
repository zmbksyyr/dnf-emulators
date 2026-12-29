using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RosterRequestHandler(Cn115BootstrapFlow bootstrap) : IGameMessageHandler
{
	public Cn115PartyCreateHandler? Social { get; set; }

    public byte Category => 1;

	public ushort OpCode => 8;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		// Selected-town C8: u16 actor + u8 view. Keep the roster path separate.
        if (frame.Length == 21 && Social != null && connection.Session.State == SessionState.CharacterSelected &&
            connection.Cn115KeyMaterial is { Length: 334 } keys)
        {
            var request = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false);
            ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(request);
            if (actor is > 0 and < ushort.MaxValue && request[2] is 3 or 16)
                await Social.InspectTownActorAsync(connection, actor, request[2], ct);
            return;
        }
        if (frame.Length == 21 && connection.ReturnRosterPending && connection.Session.State == SessionState.RosterReady)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334 && ((ReadOnlySpan<byte>)Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)new byte[8] { 255, 255, 2, 0, 0, 0, 0, 0 }))
			{
				await bootstrap.SendRosterAsync(connection, ct);
				connection.ReturnRosterPending = false;
			}
		}
	}
}
