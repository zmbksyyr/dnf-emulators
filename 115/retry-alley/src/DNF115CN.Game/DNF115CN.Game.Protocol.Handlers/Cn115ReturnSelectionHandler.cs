using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ReturnSelectionHandler : IGameMessageHandler
{
	private readonly byte[] reply;

	private readonly IProtocolLog log;

	public byte Category => 1;

	public ushort OpCode => 7;

	public Func<GameConnectionState, ushort, CancellationToken, Task>? BeforeReturnSelection { get; init; }

	public Cn115ReturnSelectionHandler(Cn115BootstrapOptions options, IProtocolLog log)
	{
		reply = Convert.FromHexString(options.ReturnSelectionReplyHex);
		this.log = log;
		if (reply.Length != 16 || reply[0] != 1)
		{
			throw new ArgumentException("Invalid return-selection reply");
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 13 || !connection.Session.AccountId.HasValue)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
		bool replay = connection.LastReturnSelectionSequence == sequence;
		if ((connection.Session.State == SessionState.CharacterSelected || ((connection.Session.State == SessionState.RosterReady) & replay)) && (!replay || connection.Session.State != SessionState.CharacterSelected))
		{
			if (!replay && BeforeReturnSelection != null)
			{
				await BeforeReturnSelection(connection, sequence, ct);
			}
			// Invalidate old title work before S7 joins the serialized transport queue.
			if (!replay) Cn115TitleSync.BeginReturnSelection(connection);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 7, Cn115PacketCipher.Transform(keys, 7, reply, encrypt: true)), "CN115 return-selection acknowledgement", ct);
			if (!replay)
			{
				connection.ResetCharacterState();
				connection.Session.TryAdvance(SessionState.RosterReady);
				Cn115TitleSync.CompleteReturnSelection(connection);
				connection.LastReturnSelectionSequence = sequence;
				connection.ReturnRosterPending = true;
				log.Write(ProtocolLogLevel.Info, "SELECT", "Returned to roster; previous character scene state cleared", connection.ConnectionId);
			}
		}
	}
}
