using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class LoginReplyCn115
{
	public sealed record Body(byte[] Prefix, byte[] RelayAddress, uint Port1, uint Port2, byte[] AvatarEndpoint, byte[] UnknownMiddle, byte[] OpaqueString, byte[] UnknownTail);

	public static Body Parse(byte[] plain)
	{
		ArgumentNullException.ThrowIfNull(plain, "plain");
		int offset = 0;
		byte[] array = Take(13);
		if (array[0] != 1)
		{
			throw new InvalidDataException("Only observed successful login layout is supported");
		}
		byte[] relayAddress = String();
		uint port = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		uint port2 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		byte[] avatarEndpoint = String();
		byte[] unknownMiddle = Take(6);
		byte[] opaqueString = String();
		byte[] unknownTail = Take(21);
		if (offset != plain.Length)
		{
			throw new InvalidDataException("Unexpected login trailing bytes");
		}
		return new Body(array, relayAddress, port, port2, avatarEndpoint, unknownMiddle, opaqueString, unknownTail);
		byte[] String()
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			if (num > 65536)
			{
				throw new InvalidDataException("Excessive login string length");
			}
			return Take((int)num);
		}
		byte[] Take(int count)
		{
			if (count < 0 || count > plain.Length - offset)
			{
				throw new InvalidDataException("Truncated login reply");
			}
			byte[] result = plain.AsSpan(offset, count).ToArray();
			offset += count;
			return result;
		}
	}

	public static byte[] Build(Body body)
	{
		ArgumentNullException.ThrowIfNull(body, "body");
		if (body.Prefix.Length != 13 || body.Prefix[0] != 1 || body.UnknownMiddle.Length != 6 || body.UnknownTail.Length != 21)
		{
			throw new ArgumentException("Invalid login fixed-field widths");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			writer.Write(body.Prefix);
			String(body.RelayAddress);
			writer.Write(body.Port1);
			writer.Write(body.Port2);
			String(body.AvatarEndpoint);
			writer.Write(body.UnknownMiddle);
			String(body.OpaqueString);
			writer.Write(body.UnknownTail);
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void String(byte[] value)
		{
			if (value.Length > 65536)
			{
				throw new ArgumentException("Excessive login string length");
			}
			writer.Write((uint)value.Length);
			writer.Write(value);
		}
	}
}
