using System;

namespace DNF115CN.Protocol.Integrity;

public sealed class PacketIntegritySender
{
	public const byte InitialKey = 39;

	private readonly Random _random;

	private byte _currentKey = 39;

	public byte CurrentKey => _currentKey;

	public PacketIntegritySender()
		: this(Random.Shared)
	{
	}

	public PacketIntegritySender(Random random)
	{
		_random = random;
	}

	public uint MakeHashForSending(ReadOnlySpan<byte> body, bool isFirst)
	{
		if (isFirst)
		{
			_currentKey = 39;
		}
		byte currentKey = _currentKey;
		return ((PackBitPairs(key: _currentKey = (byte)_random.Next(256), hash: body.IsEmpty ? ((byte)_random.Next(256)) : DfoChecksums.MakeHash(body, currentKey)) << 8) | (uint)_random.Next(256)) & 0xFFFFFF;
	}

	private static uint PackBitPairs(byte hash, byte key)
	{
		return (uint)((0 | ((hash & 3) << 6) | ((hash & 0xC) << 12) | ((hash & 0x30) >>> 2) | ((hash & 0xC0) << 4) | ((key & 3) << 12) | ((key & 0xC) << 2) | ((key & 0x30) << 4) | ((key & 0xC0) >>> 6)) & 0xFFFF);
	}
}
