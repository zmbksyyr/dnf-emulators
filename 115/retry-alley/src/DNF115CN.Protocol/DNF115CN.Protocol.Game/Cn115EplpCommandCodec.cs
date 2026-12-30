using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// Current CN115 generic EPLP command payload boundaries.
/// Evidence: current pinned-image sender 0x1436e26c0 writes three byte scalars
/// to command 0x48; the success branch of the registered client callback consumes
/// two payload bytes. These bytes exclude the outer result/envelope fields.
/// Fields intentionally remain raw: this codec assigns no gameplay meaning and
/// does not claim that command 0x48 is owned by Endkeeper.
/// </summary>
public static class Cn115EplpCommandCodec
{
	public const byte Category = 1;
	public const ushort OpCode = 72;
	public const int RequestLength = 3;
	public const int SuccessfulCallbackPayloadLength = 2;

	public readonly record struct Request(byte Raw0, byte Raw1);

	public readonly record struct SuccessfulCallbackPayload(byte Raw0, byte Raw1);

	public static Request ParseRequest(byte category, ushort opCode, ReadOnlySpan<byte> body)
	{
		if (category != Category || opCode != OpCode)
		{
			throw new InvalidDataException("Not a current CN115 EPLP command");
		}
		if (body.Length != RequestLength)
		{
			throw new InvalidDataException($"Expected {RequestLength} raw command bytes, got {body.Length}");
		}
		if (body[2] != 1)
		{
			throw new InvalidDataException("Current measured sender writes a literal one at byte offset 2");
		}
		return new Request(body[0], body[1]);
	}

	public static byte[] BuildRequest(Request request) => new[] { request.Raw0, request.Raw1, (byte)1 };

	/// <summary>
	/// Parse only the two bytes consumed after the outer command-result success gate.
	/// The caller must establish that gate and remove transport/cipher padding.
	/// This method is not a parser for the complete response packet.
	/// </summary>
	public static SuccessfulCallbackPayload ParseSuccessfulCallbackPayload(ReadOnlySpan<byte> data)
	{
		if (data.Length != SuccessfulCallbackPayloadLength)
		{
			throw new InvalidDataException($"Expected {SuccessfulCallbackPayloadLength} raw callback bytes, got {data.Length}");
		}
		return new SuccessfulCallbackPayload(data[0], data[1]);
	}

	public static byte[] BuildSuccessfulCallbackPayload(SuccessfulCallbackPayload payload) => new[] { payload.Raw0, payload.Raw1 };
}
