using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class MagicSealCn115
{
	public sealed record Request(short Slot, ushort ManagerState);

	public sealed record Option(byte Type, byte Value1, byte Value2);

	public static Request ParseRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid C393 CAST body length");
		}
		short num = BinaryPrimitives.ReadInt16LittleEndian(body);
		if (num < 0)
		{
			throw new InvalidDataException("Invalid unseal slot");
		}
		return new Request(num, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)));
	}

	public static Option[] Read(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212 || core[71] > 3)
		{
			throw new InvalidDataException("Invalid magic option state");
		}
		List<Option> list = new List<Option>();
		for (int i = 0; i < 3; i++)
		{
			if (core[72 + i] != 0)
			{
				list.Add(new Option(core[72 + i], core[75 + i], core[78 + i]));
			}
		}
		return list.ToArray();
	}

	public static byte[] Apply(byte[] original, Option[] options)
	{
		Validate(options);
		if (original.Length != 212 || options.Length == 0)
		{
			throw new ArgumentException("Invalid unseal state");
		}
		byte[] array = original.ToArray();
		array.AsSpan(71, 16).Clear();
		array[71] = (byte)options.Length;
		for (int i = 0; i < options.Length; i++)
		{
			array[72 + i] = options[i].Type;
			array[75 + i] = options[i].Value1;
			array[78 + i] = options[i].Value2;
		}
		array[82] = byte.MaxValue;
		return array;
	}

	public static void Validate(Option[] options)
	{
		if (options.Length > 3 || options.Any((Option o) => o.Type == 0) || options.Select((Option o) => o.Type).Distinct().Count() != options.Length)
		{
			throw new ArgumentException("Invalid or duplicate magic options");
		}
	}

	public static byte[] BagUpdate(short slot, byte[] core)
	{
		if (slot < 9 || core.Length != 212)
		{
			throw new ArgumentException("Invalid unseal update");
		}
		byte[] array = new byte[216];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 1);
		core.CopyTo(array, 3);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(3), slot);
		return array;
	}
}
