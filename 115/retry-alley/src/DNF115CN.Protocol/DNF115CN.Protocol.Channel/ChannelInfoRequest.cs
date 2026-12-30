using System;
using System.Buffers.Binary;
using System.Text;

namespace DNF115CN.Protocol.Channel;

public sealed record ChannelInfoRequest(string ServerName, uint ServerNo, byte[] NameField)
{
	public const int NameFieldWidth = 20;

	public const int Size = 24;

	public static ChannelInfoRequest? TryParse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 24)
		{
			return null;
		}
		byte[] array = body.Slice(0, 20).ToArray();
		int num = Array.IndexOf(array, (byte)0);
		int count = ((num < 0) ? 20 : num);
		return new ChannelInfoRequest(Encoding.ASCII.GetString(array, 0, count), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20)), array);
	}

	public override string ToString()
	{
		return $"server='{ServerName}' no={ServerNo}";
	}
}
