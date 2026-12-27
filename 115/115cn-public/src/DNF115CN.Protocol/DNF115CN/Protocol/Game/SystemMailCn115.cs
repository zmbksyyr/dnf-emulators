using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DNF115CN.Protocol.Game;

public static class SystemMailCn115
{
	private static readonly Encoding SenderEncoding = CodePagesEncodingProvider.Instance.GetEncoding(
        936, new EncoderReplacementFallback("?"), DecoderFallback.ExceptionFallback)!;

    public static long[] ReadClaim(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16 || body[0] != 0)
		{
			throw new InvalidDataException("Unsupported mail action");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		bool flag = ((num < 1 || num > 100) ? true : false);
		if (flag || body.Length != 8 + num * 8 || body.Slice((int)(5 + num * 8)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid mail claim length");
		}
		long[] array = new long[num];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadInt64LittleEndian(body.Slice(5 + i * 8));
		}
		if (array.Any((long id) => id <= 0) || array.Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid mail IDs");
		}
		return array;
	}

	public static byte[] Open() => Open(0);

    public static byte[] Open(byte mailbox)
    {
        if (mailbox > 1) throw new ArgumentOutOfRangeException(nameof(mailbox));
		return new byte[16]
		{
			1, mailbox, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
	}

	public static byte[] Failure(ushort code)
	{
		if ((code != 4 && code != 19 && code != 21) || 1 == 0)
		{
			throw new ArgumentOutOfRangeException("code");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	public static byte[] Claim(IReadOnlyList<long> ids)
	{
		int count = ids.Count;
		bool flag = ((count < 1 || count > 100) ? true : false);
		if (flag || ids.Any((long id) => id <= 0))
		{
			throw new ArgumentException("Invalid mail IDs");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)0);
		binaryWriter.Write((uint)ids.Count);
		foreach (long id in ids)
		{
			binaryWriter.Write(0L);
			binaryWriter.Write(id);
			binaryWriter.Write(0u);
		}
		return Pad(memoryStream.ToArray(), 8);
	}

	public static byte[] Remove(IReadOnlyList<long> ids)
	{
		int count = ids.Count;
		bool flag = ((count < 1 || count > 100) ? true : false);
		if (flag || ids.Any((long id) => id <= 0))
		{
			throw new ArgumentException("Invalid mail IDs");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((uint)ids.Count);
		foreach (long id in ids)
		{
			binaryWriter.Write(id);
		}
		return Pad(memoryStream.ToArray(), 8);
	}

	public static byte[] List(IReadOnlyList<WireMailCn115> mails)
	{
		if (mails.Count > 100)
		{
			throw new ArgumentException("Mailbox is full");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)mails.Count);
		binaryWriter.Write((byte)0);
		foreach (WireMailCn115 mail in mails)
		{
			byte[] bytes = SenderEncoding.GetBytes(mail.Sender);
			bool flag = mail.Id <= 0 || (mail.Item == 0 && (mail.Gold == 0 || mail.Avatar || mail.Creature)) || (mail.Item != 0 && mail.Quantity == 0) || mail.State.Length != 212;
			if (!flag)
			{
				int num = bytes.Length;
				bool flag2 = ((num < 1 || num > 29) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new ArgumentException("Invalid mail attachment");
			}
			binaryWriter.Write(mail.Id);
			binaryWriter.Write(0u);
			binaryWriter.Write((uint)bytes.Length);
			binaryWriter.Write(bytes);
			binaryWriter.Write(mail.Gold);
			binaryWriter.Write(mail.Item);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(BinaryPrimitives.ReadUInt32LittleEndian(mail.State.AsSpan(6)));
			binaryWriter.Write(BinaryPrimitives.ReadUInt16LittleEndian(mail.State.AsSpan(11)));
			binaryWriter.Write((byte)0);
			binaryWriter.Write(0u);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((byte)0);
			binaryWriter.Write((ushort)0);
			if (mail.Creature)
			{
				binaryWriter.Write(0u);
				binaryWriter.Write((byte)0);
				binaryWriter.Write((byte)0);
			}
			binaryWriter.Write(mail.State);
			if (mail.Avatar)
			{
				if (mail.Sockets.Length > 65536 || mail.Auxiliary.Length > 65536)
				{
					throw new ArgumentException("Oversized avatar attachment");
				}
				binaryWriter.Write((uint)mail.Sockets.Length);
				binaryWriter.Write(mail.Sockets);
				binaryWriter.Write((uint)mail.Auxiliary.Length);
				binaryWriter.Write(mail.Auxiliary);
				binaryWriter.Write(mail.AvatarSuffix);
			}
			binaryWriter.Write(mail.Lifetime);
			binaryWriter.Write(0L);
			binaryWriter.Write((byte)0);
		}
		binaryWriter.Write((ushort)0);
		binaryWriter.Write((ushort)0);
		return Pad(memoryStream.ToArray(), 8);
	}

	private static byte[] Pad(byte[] bytes, int size)
	{
		Array.Resize(ref bytes, (bytes.Length + size - 1) / size * size);
		return bytes;
	}
}
