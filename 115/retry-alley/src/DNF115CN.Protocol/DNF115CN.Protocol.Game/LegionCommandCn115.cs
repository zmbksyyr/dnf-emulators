using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class LegionCommandCn115
{
	public sealed record Request(byte NativePrefix, int First, int? Second, byte? NativeFlag);

	public sealed record OperationRequest(byte NativePrefix, int Action, byte Auxiliary, uint Content);

	public sealed record RoleRequest(byte NativePrefix, uint Role, uint Content);

	public const ushort Start = 2043;

	public const ushort Abandon = 2044;

	public const ushort Enter = 2045;

	public const ushort Reward = 2046;

	public const ushort IspinsSelection = 2047;

	public const ushort ForestSelection = 2227;

	public const ushort VenusOperationSelect = 2291;

	public const ushort VenusRelic = 2292;

	public const ushort VenusEndAtPhase4 = 2294;

	public const ushort OperationSelect = 2355;

	public const ushort RoleSelect = 2356;

	public const ushort CloisterSelection = 2080;

	public const ushort DuskySelection = 2143;

	public const ushort SeamlessLoading = 2568;

	public static bool IsSelection(ushort opcode)
	{
		switch (opcode)
		{
		case 2047:
		case 2080:
		case 2143:
		case 2227:
		case 2291:
		case 2355:
			return true;
		default:
			return false;
		}
	}

	public static bool IsModernAuxiliary(ushort opcode)
	{
		if (opcode == 2292 || opcode == 2294 || opcode == 2356)
		{
			return true;
		}
		return false;
	}

	public static int RequestLength(ushort opcode)
	{
		switch (opcode)
		{
		case 2043:
		case 2044:
			return 5;
		case 2045:
			return 9;
		case 2046:
			return 10;
		case 2047:
		case 2080:
		case 2143:
		case 2227:
		case 2291:
			return 7;
		case 2292:
			return 6;
		case 2294:
			return 0;
		case 2355:
			return 10;
		case 2356:
			return 9;
		default:
			throw new ArgumentOutOfRangeException("opcode");
		}
	}

	public static int BlockSize(ushort opcode)
	{
		switch (opcode)
		{
		case 2043:
		case 2044:
		case 2045:
		case 2080:
		case 2143:
		case 2227:
			return 8;
		case 2046:
		case 2047:
		case 2291:
			return 16;
		case 2292:
			return 4;
		case 2294:
		case 2355:
		case 2356:
			return 16;
		default:
			throw new ArgumentOutOfRangeException("opcode");
		}
	}

	public static Request Parse(ushort opcode, ReadOnlySpan<byte> decrypted)
	{
		int num = RequestLength(opcode);
		int num2 = BlockSize(opcode);
		if (decrypted.Length != (num + num2 - 1) / num2 * num2)
		{
			throw new InvalidDataException("Invalid CN legion request extent");
		}
		if (opcode == 2294)
		{
			return new Request(0, 0, null, null);
		}
		int first = BinaryPrimitives.ReadInt32LittleEndian(decrypted.Slice(1));
		int? num3;
		switch (opcode)
		{
		case 2045:
		case 2046:
			num3 = BinaryPrimitives.ReadInt32LittleEndian(decrypted.Slice(5));
			break;
		case 2047:
		case 2080:
		case 2143:
		case 2227:
			num3 = BinaryPrimitives.ReadInt16LittleEndian(decrypted.Slice(5));
			break;
		case 2291:
			num3 = ((decrypted[5] == byte.MaxValue) ? (-1) : decrypted[5]);
			break;
		default:
			num3 = null;
			break;
		}
		int? second = num3;
		return new Request(decrypted[0], first, second, opcode switch
		{
			2292 => decrypted[5], 
			2291 => decrypted[6], 
			2046 => decrypted[9], 
			_ => null, 
		});
	}

	public static OperationRequest ParseOperation(ReadOnlySpan<byte> decrypted)
	{
		if (decrypted.Length != 16)
		{
			throw new InvalidDataException("Invalid CN legion operation request extent");
		}
		return new OperationRequest(decrypted[0], BinaryPrimitives.ReadInt32LittleEndian(decrypted.Slice(1)), decrypted[5], BinaryPrimitives.ReadUInt32LittleEndian(decrypted.Slice(6)));
	}

	public static RoleRequest ParseRole(ReadOnlySpan<byte> decrypted)
	{
		if (decrypted.Length != 16)
		{
			throw new InvalidDataException("Invalid CN apocalypse role request extent");
		}
		return new RoleRequest(decrypted[0], BinaryPrimitives.ReadUInt32LittleEndian(decrypted.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(decrypted.Slice(5)));
	}

	public static byte[] StartResponse(int error)
	{
		byte[] obj = new byte[5] { 1, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), error);
		return obj;
	}

	public static byte[] SeamlessLoadingNotice(int type, int seconds, int passiveObject)
	{
		if (type != 1 || seconds <= 0 || passiveObject <= 0)
		{
			throw new ArgumentOutOfRangeException("type");
		}
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), type);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), seconds);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), passiveObject);
		return array;
	}

	public static byte[] AbandonResponse(int nativeStatus, int nativeValue)
	{
		byte[] obj = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), nativeStatus);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(5), nativeValue);
		return obj;
	}

	public static byte[] StageResponse(ushort opcode, int error, int contents, int phase, byte nativeFlag)
	{
		if ((uint)(opcode - 2045) > 1u)
		{
			throw new ArgumentOutOfRangeException("opcode");
		}
		byte[] obj = new byte[14]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), error);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(5), contents);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(9), phase);
		obj[13] = nativeFlag;
		return obj;
	}

	public static byte[] SelectionResponse(int operation, short card, byte nativeStatus, uint nativeValue, int deadline, uint nativeTail)
	{
		byte[] obj = new byte[20]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), operation);
		BinaryPrimitives.WriteInt16LittleEndian(obj.AsSpan(5), card);
		obj[7] = nativeStatus;
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(8), nativeValue);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(12), deadline);
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(16), nativeTail);
		return obj;
	}

	public static byte[] VenusSelectionResponse(int action, byte choice, bool close, int deadline, byte submode)
	{
		byte[] obj = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), action);
		obj[5] = choice;
		obj[6] = ((action != 2 && close) ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(7), deadline);
		obj[15] = submode;
		return obj;
	}

	public static byte[] OperationResponse(ushort content, int action, int deadline = 0, byte choice = byte.MaxValue, bool close = false)
	{
		byte[] obj = new byte[17]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(1), content);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(3), action);
		obj[7] = choice;
		obj[8] = (close ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(9), deadline);
		return obj;
	}

	public static byte[] RoleResponse()
	{
		return new byte[1] { 1 };
	}

	public static byte[] Failure(ushort error)
	{
		return new byte[3]
		{
			0,
			(byte)error,
			(byte)(error >> 8)
		};
	}
}
