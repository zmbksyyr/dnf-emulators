using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Framing;

public sealed class GameFrameSplitter
{
	public const int MaxFrameSize = 33554432;

	private byte[] _buffer = new byte[8192];

	private int _length;

	public int PendingBytes => _length;

	public byte[] TakePending()
	{
		byte[] result = _buffer.AsSpan(0, _length).ToArray();
		_length = 0;
		return result;
	}

	public IReadOnlyList<byte[]> Feed(ReadOnlySpan<byte> data)
	{
		Append(data);
		List<byte[]> list = new List<byte[]>();
		int i;
		int num;
		for (i = 0; _length - i >= 13; i += num)
		{
			num = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(_buffer.AsSpan(i + 3, 4)), 2147483647u);
			if (num < 13 || num > 33554432)
			{
				byte[] raw = _buffer.AsSpan(i, _length - i).ToArray();
				_length = 0;
				throw new FrameDecodeException($"游戏帧长度字段不可信 {num}", raw);
			}
			if (_length - i < num)
			{
				break;
			}
			list.Add(_buffer.AsSpan(i, num).ToArray());
		}
		Consume(i);
		return list;
	}

	private void Append(ReadOnlySpan<byte> data)
	{
		if (data.IsEmpty)
		{
			return;
		}
		int num = _length + data.Length;
		if (num > _buffer.Length)
		{
			int num2;
			for (num2 = _buffer.Length; num2 < num; num2 *= 2)
			{
			}
			Array.Resize(ref _buffer, num2);
		}
		data.CopyTo(_buffer.AsSpan(_length));
		_length = num;
	}

	private void Consume(int count)
	{
		if (count != 0)
		{
			int num = _length - count;
			if (num > 0)
			{
				_buffer.AsSpan(count, num).CopyTo(_buffer);
			}
			_length = num;
		}
	}
}
