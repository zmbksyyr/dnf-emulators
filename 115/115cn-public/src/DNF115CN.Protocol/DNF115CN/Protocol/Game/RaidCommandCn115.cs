using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RaidCommandCn115
{
	public sealed record CreateRequest(byte Raid, byte[] Title, byte[] NativeOptions, uint NativeFilter, byte NativeTail);

	public sealed record StartRequest(byte NativePrefix, byte NativeFlag, int Action, byte NativeMode);

	public sealed record FormationRequest(uint Action, uint Actor, uint Party);

	public sealed record SearchRequest(uint Offset, byte[] NativeFilter, byte[] Text);

	public sealed record InspectRequest(byte Mode, uint Key);

	public const ushort Query = 650;

	public const ushort Create = 656;

	public const ushort Leave = 657;

	public const ushort LegacyStart = 658;

	public const ushort Formation = 661;

	public const ushort Start = 2089;

	public const ushort State = 574;

	public const ushort Roster = 578;

	public const ushort Countdown = 581;

	public const ushort Search = 825;

	public const ushort SearchResult = 743;

	public const ushort Inspect = 1353;

	public static int BlockSize(ushort opcode)
	{
		switch (opcode)
		{
		case 650:
		case 657:
		case 658:
		case 825:
			return 8;
		case 656:
		case 661:
		case 1353:
		case 2089:
			return 16;
		default:
			throw new ArgumentOutOfRangeException("opcode");
		}
	}

	private static void Extent(ReadOnlySpan<byte> body, int length, int block)
	{
		checked
		{
			if (body.Length != unchecked(checked(length + block - 1) / block) * block)
			{
				throw new InvalidDataException("Invalid CN raid command extent");
			}
		}
	}

	public static CreateRequest ParseCreate(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16)
		{
			throw new InvalidDataException("Truncated raid creation");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		if (num > body.Length - 16)
		{
			throw new InvalidDataException("Invalid raid title extent");
		}
		Extent(body, checked(16 + (int)num), BlockSize(656));
		int num2 = (int)(5 + num);
		return new CreateRequest(body[0], body.Slice(5, (int)num).ToArray(), body.Slice(num2, 6).ToArray(), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num2 + 6)), body[num2 + 10]);
	}

	public static byte[] EncodeCreate(CreateRequest request)
	{
		if (request.NativeOptions.Length != 6)
		{
			throw new ArgumentException("Six native raid options required");
		}
		byte[] array;
		checked
		{
			array = new byte[unchecked(checked(16 + request.Title.Length + 15) / 16) * 16];
			array[0] = request.Raid;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), request.Title.Length);
			request.Title.CopyTo(array, 5);
		}
		int num = 5 + request.Title.Length;
		request.NativeOptions.CopyTo(array, num);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 6), request.NativeFilter);
		array[num + 10] = request.NativeTail;
		return array;
	}

	public static StartRequest ParseStart(ReadOnlySpan<byte> body)
	{
		Extent(body, 7, BlockSize(2089));
		return new StartRequest(body[0], body[1], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)), body[6]);
	}

	public static byte ParseQuery(ReadOnlySpan<byte> body)
	{
		Extent(body, 1, BlockSize(650));
		return body[0];
	}

	public static ushort ParseLeave(ReadOnlySpan<byte> body)
	{
		Extent(body, 2, BlockSize(657));
		return BinaryPrimitives.ReadUInt16LittleEndian(body);
	}

	public static void ParseLegacyStart(ReadOnlySpan<byte> body)
	{
		Extent(body, 0, BlockSize(658));
	}

	public static byte[] LegacyStartResponse()
	{
		return new byte[1] { 1 };
	}

	public static FormationRequest ParsePreyFormation(ReadOnlySpan<byte> body)
	{
		Extent(body, 12, BlockSize(661));
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num != 2)
		{
			throw new InvalidDataException("Not a Prey formation operation");
		}
		return new FormationRequest(num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8)));
	}

	public static SearchRequest ParseSearch(ReadOnlySpan<byte> body)
	{
		if (body.Length < 24 || body[0] != 0)
		{
			throw new InvalidDataException("Unmapped CN raid search mode");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17));
		if (num > body.Length - 21)
		{
			throw new InvalidDataException("Invalid raid search extent");
		}
		Extent(body, checked(21 + (int)num), BlockSize(825));
		return new SearchRequest(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), body.Slice(5, 12).ToArray(), body.Slice(21, (int)num).ToArray());
	}

	public static InspectRequest ParseInspect(ReadOnlySpan<byte> body)
	{
		Extent(body, 5, BlockSize(1353));
		if (body[0] > 2)
		{
			throw new InvalidDataException("Unmapped raid inspection mode");
		}
		return new InspectRequest(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)));
	}

	public static FormationRequest ParseFormation(ReadOnlySpan<byte> body)
	{
		FormationRequest request = ParseFormationAny(body);
		if (request.Action != 0)
		{
			throw new InvalidDataException("Unmapped CN raid formation action");
		}
		return request;
	}

	public static FormationRequest ParseFormationAny(ReadOnlySpan<byte> body)
	{
		Extent(body, 12, BlockSize(661));
		return new FormationRequest(
			BinaryPrimitives.ReadUInt32LittleEndian(body),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8)));
	}

	public static byte[] EncodeFormation(uint actor, uint party)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), actor);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), party);
		return array;
	}

	public static byte[] FormationResponse()
	{
		return new byte[1] { 1 };
	}

	public static byte[] FormationFailure()
	{
		return new byte[1] { 0 };
	}

	public static byte[] CreateResponse(uint raidKey)
	{
		byte[] array = new byte[5] { 1, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), raidKey);
		return array;
	}

	public static byte[] LeaveResponse(byte nativeReason)
	{
		return new byte[2] { 1, nativeReason };
	}

	public static byte[] EncodeState(byte state, sbyte phase)
	{
		return new byte[2]
		{
			state,
			(byte)phase
		};
	}

	/// <summary>1.1.0 狄瑞吉(14)/米歇尔(15) 8 字节 S574 格式，phase 使用 32 位有符号整数避免 -1 截断为 255。</summary>
	public static byte[] EncodeState8(byte state, int phase)
	{
		byte[] body = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(0), state);
		BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), phase);
		return body;
	}

	public static byte[] Remove(uint raidKey)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(array, raidKey);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), 1u);
		return array;
	}
}
