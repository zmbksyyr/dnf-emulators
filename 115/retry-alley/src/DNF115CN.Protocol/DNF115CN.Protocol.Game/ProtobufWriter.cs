using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public sealed class ProtobufWriter
{
	private readonly MemoryStream _stream = new MemoryStream();

	public ProtobufWriter WriteVarint(int field, ulong value)
	{
		WriteRawVarint((ulong)(((long)field << 3) | 0));
		WriteRawVarint(value);
		return this;
	}

	public ProtobufWriter WriteBytes(int field, ReadOnlySpan<byte> value)
	{
		WriteRawVarint((ulong)(((long)field << 3) | 2));
		WriteRawVarint((ulong)value.Length);
		_stream.Write(value);
		return this;
	}

	public byte[] ToArray()
	{
		return _stream.ToArray();
	}

	public ProtobufWriter WritePackedVarints(int field, IEnumerable<ulong> values)
	{
		ProtobufWriter protobufWriter = new ProtobufWriter();
		foreach (ulong value in values)
		{
			protobufWriter.WriteRawVarint(value);
		}
		return WriteBytes(field, protobufWriter.ToArray());
	}

	public byte[] ToLengthPrefixedArray()
	{
		byte[] array = _stream.ToArray();
		byte[] array2 = new byte[4 + array.Length];
		BinaryPrimitives.WriteUInt32LittleEndian(array2, (uint)array.Length);
		array.CopyTo(array2, 4);
		return array2;
	}

	private void WriteRawVarint(ulong value)
	{
		while (value >= 128)
		{
			_stream.WriteByte((byte)(value | 0x80));
			value >>= 7;
		}
		_stream.WriteByte((byte)value);
	}
}
