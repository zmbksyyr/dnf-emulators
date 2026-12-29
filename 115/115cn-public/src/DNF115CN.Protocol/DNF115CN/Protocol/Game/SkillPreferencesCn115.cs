using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SkillPreferencesCn115
{
	public static Dictionary<ushort, byte[]> Commands(ReadOnlySpan<byte> body)
	{
		if (body.Length == 0)
		{
			throw new InvalidDataException("Missing command snapshot");
		}
		Dictionary<ushort, byte[]> dictionary = new Dictionary<ushort, byte[]>();
		int num = 1;
		for (int i = 0; i < body[0]; i++)
		{
			if (num + 3 > body.Length)
			{
				throw new InvalidDataException("Truncated skill command");
			}
			ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num));
			int num3 = body[num + 2];
			num += 3;
			if (num2 == 0 || num + num3 > body.Length || !dictionary.TryAdd(num2, body.Slice(num, num3).ToArray()))
			{
				throw new InvalidDataException("Invalid or duplicate command skill");
			}
			num += num3;
		}
		if (body.Slice(num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unexpected command payload");
		}
		return dictionary;
	}

	public static byte[] Preset(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Expected 16-byte Rijndael12-padded CN C2347 payload");
		}
		return body.Slice(1, 14).ToArray();
	}

	public static byte[] Presets(byte[] first, byte[] second)
	{
		if (first.Length != 14 || second.Length != 14)
		{
			throw new InvalidDataException("Expected two preset contexts");
		}
		int num = 0;
		byte[] array = new byte[first.Length + second.Length];
		ReadOnlySpan<byte> readOnlySpan = new ReadOnlySpan<byte>(first);
		readOnlySpan.CopyTo(new Span<byte>(array).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		ReadOnlySpan<byte> readOnlySpan2 = new ReadOnlySpan<byte>(second);
		readOnlySpan2.CopyTo(new Span<byte>(array).Slice(num, readOnlySpan2.Length));
		num += readOnlySpan2.Length;
		return array;
	}
}
