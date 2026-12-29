using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn115PacketCipher
{
	private sealed class CachedDispatch
	{
		private readonly object gate = new object();

		private byte[]? material;

		private Cn115CipherDispatch? dispatch;

		public byte[] Transform(byte[] keys, ushort op, ReadOnlySpan<byte> bytes, bool encrypt)
		{
			lock (gate)
			{
				if (material == null || !((ReadOnlySpan<byte>)keys.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)material))
				{
					dispatch?.Dispose();
					material = keys.ToArray();
					dispatch = new Cn115CipherDispatch(material);
				}
				return encrypt ? dispatch.Encrypt(op, bytes) : dispatch.Decrypt(op, bytes);
			}
		}
	}

	private static readonly ConditionalWeakTable<byte[], CachedDispatch> Sessions = new ConditionalWeakTable<byte[], CachedDispatch>();

	public static byte[] Transform(byte[] keys, ushort op, ReadOnlySpan<byte> bytes, bool encrypt)
	{
		ArgumentNullException.ThrowIfNull(keys, "keys");
		if (keys.Length != 334)
		{
			throw new ArgumentException("Expected 334 bytes of CN115 session material", "keys");
		}
		return Sessions.GetValue(keys, (byte[] _) => new CachedDispatch()).Transform(keys, op, bytes, encrypt);
	}

	public static byte[] BuildOp2(byte[] keys, ReadOnlySpan<byte> plain, bool compressed)
	{
		if (plain.IsEmpty || plain.Length > 8388608)
		{
			throw new ArgumentException("Invalid OP2 plaintext length", "plain");
		}
		byte[] array;
		if (compressed)
		{
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(plain);
			}
			array = memoryStream.ToArray();
		}
		else
		{
			array = plain.ToArray();
		}
		return GamePacketCn115.Seal(0, 2, Transform(keys, 2, array, encrypt: true), compressed);
	}
}
