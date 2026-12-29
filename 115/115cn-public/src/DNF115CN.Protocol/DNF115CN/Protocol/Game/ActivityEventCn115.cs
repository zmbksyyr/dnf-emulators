using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ActivityEventCn115
{
	public sealed record Command(uint Event, uint[] Words)
	{
		public uint Word(int index)
		{
			if (index >= Words.Length)
			{
				return 0u;
			}
			return Words[index];
		}
	}

	public const ushort RewardCommand = 680;

	public const ushort RequestCommand = 681;

	public const int CallbackWords = 10;

	public const ushort SilentError = 8;

	public const ushort SpaceError = 118;

	public static int BlockSize(ushort opcode)
	{
		return opcode switch
		{
			680 => 8, 
			681 => 16, 
			_ => throw new ArgumentOutOfRangeException("opcode"), 
		};
	}

	public static Command Parse(ushort opcode, ReadOnlySpan<byte> body)
	{
		int num = BlockSize(opcode);
		if (body.Length < 8 || body.Length % num != 0 || body.Length > 64)
		{
			throw new InvalidDataException($"Unsupported activity command C{opcode} body length {body.Length}");
		}
		uint[] array = new uint[body.Length / 4 - 1];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4 + 4 * i));
		}
		return new Command(BinaryPrimitives.ReadUInt32LittleEndian(body), array);
	}

	public static byte[] BuildRequest(ushort opcode, uint eventId, params uint[] words)
	{
		int block = BlockSize(opcode);
		byte[] array = new byte[Align(4 + 4 * words.Length, block)];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		for (int i = 0; i < words.Length; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + 4 * i), words[i]);
		}
		return array;
	}

	public static byte[] Success(ushort opcode, uint eventId, ReadOnlySpan<uint> words)
	{
		if (words.Length > 10)
		{
			throw new ArgumentException("Activity callbacks carry at most ten words");
		}
		byte[] array = new byte[Align(45, BlockSize(opcode))];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), eventId);
		for (int i = 0; i < words.Length; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5 + 4 * i), words[i]);
		}
		return array;
	}

	public static byte[] Failure(ushort opcode, ushort error, uint eventId)
	{
		return Failure(opcode, error, eventId, default);
	}

	public static byte[] Failure(ushort opcode, ushort error, uint eventId, ReadOnlySpan<uint> words)
	{
		if (words.Length > ((opcode == 681) ? 10 : 0))
		{
			throw new ArgumentException("Failure words exceed the reader");
		}
		byte[] array = new byte[Align((opcode == 681) ? 47 : 7, BlockSize(opcode))];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), eventId);
		for (int i = 0; i < words.Length; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7 + 4 * i), words[i]);
		}
		return array;
	}

	internal static int Align(int length, int block)
	{
		return (length + block - 1) / block * block;
	}
}
