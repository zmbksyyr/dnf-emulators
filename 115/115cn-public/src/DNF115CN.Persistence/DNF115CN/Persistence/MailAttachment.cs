using System;
using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record MailAttachment(uint Item, uint Quantity, byte[] State, byte[] Sockets, byte[] Auxiliary)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public byte[]? Fusion { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public uint AvatarSuffix { get; set; }

	public static MailAttachment Gold(uint amount)
	{
		if ((amount > int.MaxValue || amount == 0) ? true : false)
		{
			throw new ArgumentOutOfRangeException("amount");
		}
		byte[] array = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), 1u);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), amount);
		return new MailAttachment(1u, amount, array, Array.Empty<byte>(), Array.Empty<byte>());
	}
}
