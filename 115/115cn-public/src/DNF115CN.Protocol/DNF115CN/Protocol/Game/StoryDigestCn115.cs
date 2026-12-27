using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class StoryDigestCn115
{
	public const ushort Command = 1438;

	public const ushort Notification = 1370;

	public static byte[] Snapshot(uint level)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt32LittleEndian(array, level);
		return array;
	}
}
