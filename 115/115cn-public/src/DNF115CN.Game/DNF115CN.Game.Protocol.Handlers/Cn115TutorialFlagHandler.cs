using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115TutorialFlagHandler(ITutorialFlagStore characters, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 143;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || !connection.Session.AccountId.HasValue || !connection.Session.SelectedCharacterId.HasValue)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length != 29)
		{
			return;
		}
		byte[] body;
		try
		{
			body = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "C143 decode rejected: " + ex.Message, connection.ConnectionId);
			return;
		}
		if (body.Length != 16 || body[0] > 1 || BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1)) > 101 || body[5] > 1 || ((ReadOnlySpan<byte>)body.AsSpan(6)).IndexOfAnyExcept((byte)0) >= 0)
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "C143 invalid body=" + Convert.ToHexString(body), connection.ConnectionId);
			return;
		}
		long value = connection.Session.AccountId.Value;
		long value2 = connection.Session.SelectedCharacterId.Value;
		byte b = (byte)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1));
		if (!characters.AddTutorialFlag(value, value2, b) && !characters.TutorialFlags(value, value2).Contains(b))
		{
			log.Write(ProtocolLogLevel.Warn, "TUTORIAL", "Guide was not saved for the selected owner; no acknowledgement", connection.ConnectionId);
			return;
		}
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		await connection.Sink.SendAsync(GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 tutorial guide acknowledged", ct);
		log.Write(ProtocolLogLevel.Info, "TUTORIAL", $"C143 guide={BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1))} prefix={body[0]} reward={body[5]}", connection.ConnectionId);
	}
}
