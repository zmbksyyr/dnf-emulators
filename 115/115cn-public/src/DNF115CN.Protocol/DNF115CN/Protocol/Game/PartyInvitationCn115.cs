using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class PartyInvitationCn115
{
	public sealed record Request(ushort Target, uint DisplayValue, uint DisplayRating, uint NativeValue, byte NativeFlag, byte? SceneExtension);

	public sealed record Reply(ushort Target, uint Decision, byte NativeTail);

	public sealed record PopupQuery(ushort Target, uint Flag);

	public const ushort Invite = 10;

	public const ushort Answer = 11;

	public const ushort Invitation = 7;

	public const ushort Declined = 8;

	public const byte PopupQueryMode = 0x0f;

	public const int ProfileLength = 21;

	public const int InvitationLength = 34;

	public static bool TryParsePopupQuery(ReadOnlySpan<byte> body, out PopupQuery query)
	{
		query = default!;
		if (body.Length < 13 || body[2] != PopupQueryMode)
		{
			return false;
		}
		ushort target = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (target == 0 || target == ushort.MaxValue)
		{
			return false;
		}
		query = new PopupQuery(target, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)));
		return true;
	}

	public static byte[] PopupNotice(ushort target, uint flag, ushort requester, ushort status = ushort.MaxValue)
	{
		ValidateActor(target);
		ValidateActor(requester);
		byte[] array = new byte[11];
		BinaryPrimitives.WriteUInt16LittleEndian(array, target);
		array[2] = PopupQueryMode;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), flag);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(7), status);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(9), requester);
		return array;
	}

	public static Request ParseInvite(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 16 || length == 20) ? true : false);
		if (!flag || body[2] != 0 || (body.Length == 20 && body.Slice(17).IndexOfAnyExcept((byte)0) >= 0))
		{
			throw new InvalidDataException("Invalid CN mode0 invitation");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		ValidateActor(num);
		return new Request(num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11)), body[15], (body.Length == 20) ? new byte?(body[16]) : ((byte?)null));
	}

	public static Reply ParseAnswer(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[2] != 0)
		{
			throw new InvalidDataException("Invalid CN mode0 invitation answer");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		ValidateActor(num);
		return new Reply(num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), body[7]);
	}

	public static byte[] Notice(ushort inviter, uint displayValue, ReadOnlySpan<byte> profile, uint nativeValue, byte nativeFlag, byte scene)
	{
		ValidateActor(inviter);
		if (profile.Length != 21)
		{
			throw new InvalidDataException("Invalid CN invitation profile");
		}
		byte[] array = new byte[34];
		BinaryPrimitives.WriteUInt16LittleEndian(array, inviter);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), displayValue);
		profile.CopyTo(array.AsSpan(7));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(28), nativeValue);
		array[32] = nativeFlag;
		array[33] = scene;
		return array;
	}

	public static byte[] Decline(ushort actor, uint decision)
	{
		ValidateActor(actor);
		byte[] array = new byte[7];
		BinaryPrimitives.WriteUInt16LittleEndian(array, actor);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), decision);
		return array;
	}

	public static byte[] Acknowledge(ushort inviter)
	{
		ValidateActor(inviter);
		byte[] array = new byte[4] { 1, 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), inviter);
		return array;
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	private static void ValidateActor(ushort actor)
	{
		if ((actor == 0 || actor == ushort.MaxValue) ? true : false)
		{
			throw new InvalidDataException("Invalid CN invitation actor");
		}
	}
}
