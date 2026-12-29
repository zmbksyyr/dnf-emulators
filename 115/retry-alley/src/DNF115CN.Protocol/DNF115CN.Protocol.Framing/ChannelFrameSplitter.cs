using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Protocol.Framing;

public sealed class ChannelFrameSplitter
{
	public const int MaxFrameSize = 4194304;

	public const int UnknownFlushThreshold = 256;

	private byte[] _buffer = new byte[4096];

	private int _length;

	public int PendingBytes => _length;

	public byte[] TakePending()
	{
		byte[] result = _buffer.AsSpan(0, _length).ToArray();
		_length = 0;
		return result;
	}

	public IReadOnlyList<ChannelFrame> Feed(ReadOnlySpan<byte> data)
	{
		Append(data);
		List<ChannelFrame> list = new List<ChannelFrame>();
		int i;
		int total;
		for (i = 0; _length - i >= 4; i += total)
		{
			Span<byte> span = _buffer.AsSpan(i, _length - i);
			ChannelDialect channelDialect = Detect(span, out total, out var msg);
			if (channelDialect == ChannelDialect.Unknown)
			{
				if (span.Length >= 256)
				{
					list.Add(new ChannelFrame(ChannelDialect.Unknown, -1, span.ToArray(), Array.Empty<byte>()));
					i = _length;
				}
				break;
			}
			if (total > 4194304)
			{
				list.Add(new ChannelFrame(ChannelDialect.Unknown, -1, span.ToArray(), Array.Empty<byte>()));
				i = _length;
				break;
			}
			if (span.Length < total)
			{
				break;
			}
			byte[] array = span.Slice(0, total).ToArray();
			byte[] body = channelDialect switch
			{
				ChannelDialect.Legacy11 => array[11..], 
				ChannelDialect.Upper13 => array[13..], 
				ChannelDialect.Mixed4 => array[4..], 
				_ => Array.Empty<byte>(), 
			};
			list.Add(new ChannelFrame(channelDialect, msg, array, body));
		}
		Consume(i);
		return list;
	}

	public static ChannelDialect Detect(ReadOnlySpan<byte> head, out int total, out int msg)
	{
		total = 0;
		msg = -1;
		if (head.Length >= 6 && head[0] == 0 && ChannelHeader11.TryReadLength(head, out var length) && length >= 11 && length <= 4194304)
		{
			total = length;
			msg = head[1];
			return ChannelDialect.Legacy11;
		}
		if (head.Length >= 7 && head[0] == 1 && ChannelHeader13.TryReadLength(head, out var length2) && length2 >= 13 && length2 <= 4194304)
		{
			total = length2;
			msg = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(1, 2));
			return ChannelDialect.Upper13;
		}
		if (head.Length >= 4)
		{
			ushort num = BinaryPrimitives.ReadUInt16BigEndian(head.Slice(0, 2));
			ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(head.Slice(2, 2));
			bool flag = ((num2 == 11 || num2 == 17) ? true : false);
			if (flag && num <= 4096)
			{
				total = 4 + num;
				msg = num2;
				return ChannelDialect.Mixed4;
			}
		}
		return ChannelDialect.Unknown;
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
