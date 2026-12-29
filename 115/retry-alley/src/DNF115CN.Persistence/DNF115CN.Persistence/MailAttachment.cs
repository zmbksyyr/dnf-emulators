using System;
using System.Buffers.Binary;
using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record MailAttachment(uint Item, uint Quantity, byte[] State, byte[] Sockets, byte[] Auxiliary)
{
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public byte[]? Fusion { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public uint AvatarSuffix { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public uint TokenAmount { get; init; }

	/// <summary>Account token currency, credited only when this mail is claimed.</summary>
	public static MailAttachment Token(uint amount)
	{
		if (amount == 0 || amount > int.MaxValue)
			throw new ArgumentOutOfRangeException(nameof(amount));
		return new MailAttachment(0, 1, new byte[212], Array.Empty<byte>(), Array.Empty<byte>())
		{
			TokenAmount = amount
		};
	}

	public static bool IsValidToken(MailAttachment attachment)
		=> attachment.TokenAmount is > 0 and <= int.MaxValue
			&& attachment.Item == 0 && attachment.Quantity == 1
			&& attachment.State.Length == 212 && attachment.State.AsSpan().IndexOfAnyExcept((byte)0) < 0
			&& attachment.Sockets.Length == 0 && attachment.Auxiliary.Length == 0
			&& (attachment.Fusion is null || attachment.Fusion.Length == 0)
			&& attachment.AvatarSuffix == 0;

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
