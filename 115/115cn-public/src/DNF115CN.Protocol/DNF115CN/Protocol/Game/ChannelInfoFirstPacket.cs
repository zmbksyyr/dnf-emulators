using System;
using System.Text;

namespace DNF115CN.Protocol.Game;

public static class ChannelInfoFirstPacket
{
	public const int KeyBlobLength = 334;

	public static byte[] BuildUs110Plaintext(ReadOnlySpan<byte> keyBlob, string advertiseHost, string channelName, uint serverNo, uint channelNo, long unixSeconds)
	{
		if (keyBlob.Length != 334)
		{
			throw new ArgumentException($"密钥材料必须是 {334} 字节，实际 {keyBlob.Length}", "keyBlob");
		}
		byte[] bytes = Encoding.ASCII.GetBytes(advertiseHost);
		int num = bytes.Length;
		if ((num > 128 || num == 0) ? true : false)
		{
			throw new ArgumentException("端点必须是 1..128 字节 ASCII", "advertiseHost");
		}
		byte[] array = new byte[128];
		bytes.CopyTo(array, 0);
		byte[] bytes2 = Encoding.ASCII.GetBytes(channelName);
		return new ProtobufWriter().WriteVarint(2, 1uL).WriteBytes(3, keyBlob).WriteBytes(4, bytes2)
			.WriteVarint(5, 46115uL)
			.WriteVarint(6, 1044386311uL)
			.WriteVarint(7, serverNo)
			.WriteVarint(8, channelNo)
			.WriteVarint(9, 0uL)
			.WriteVarint(10, 0uL)
			.WriteVarint(11, (ulong)unixSeconds)
			.WriteBytes(12, array)
			.WriteVarint(13, 2311uL)
			.WriteVarint(14, 2312uL)
			.ToLengthPrefixedArray();
	}
}
