using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidApplicationCn115
{
	public sealed record Target(byte Channel, ushort Key, byte Server, byte NativeRoute);

	public sealed record Request(Target[] Targets, uint DisplayValue, uint DisplayFame, byte[] NativeFlags);

	public sealed record Reply(ushort Actor, uint Decision, byte NativeTail);

	public sealed record PeerRequest(ushort Target, uint DisplayValue, uint DisplayRating, uint NativeValue);

	public sealed record Applicant(ushort Actor, byte Server, byte Channel, uint DisplayValue, uint Fame, ushort Level, sbyte Job, byte Growth, byte[] Name, byte[] NativeProfile);

	public const ushort PeerRequestOpcode = 10;

	public const ushort PeerNoticeOpcode = 7;

	public const ushort Apply = 814;

	public const ushort Notice = 745;

	public const ushort Answer = 11;

	public const byte Mode = 10;

	public const int ProfileLength = 103;

	public static Request ParseApply(ReadOnlySpan<byte> body)
	{
		bool flag = body.Length < 16;
		if (!flag)
		{
			byte b = body[0];
			bool flag2 = ((b < 1 || b > 20) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid CN raid application count");
		}
		int num = 12 + 5 * body[0];
		if (body.Length != (num + 15) / 16 * 16)
		{
			throw new InvalidDataException("Invalid CN raid application extent");
		}
		Target[] array = new Target[body[0]];
		for (int i = 0; i < array.Length; i++)
		{
			int num2 = 1 + i * 5;
			ushort num3 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num2 + 1));
			if ((num3 == 0 || num3 == ushort.MaxValue) ? true : false)
			{
				throw new InvalidDataException("Invalid raid application target");
			}
			array[i] = new Target(body[num2], num3, body[num2 + 3], body[num2 + 4]);
		}
		if (array.Select((Target t) => (Server: t.Server, Channel: t.Channel, Key: t.Key)).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Duplicate raid application target");
		}
		int num4 = 1 + array.Length * 5;
		return new Request(array, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num4 + 4)), body.Slice(num4 + 8, 3).ToArray());
	}

	public static Reply ParseAnswer(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[2] != 10)
		{
			throw new InvalidDataException("Invalid CN raid application answer");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if ((num == 0 || num == ushort.MaxValue) ? true : false)
		{
			throw new InvalidDataException("Invalid applicant actor");
		}
		return new Reply(num, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), body[7]);
	}

	public static PeerRequest ParsePeerRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length < 15 || body[2] != Mode)
		{
			throw new InvalidDataException("Invalid CN raid peer request");
		}
		ushort target = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (target == 0 || target == ushort.MaxValue)
		{
			throw new InvalidDataException("Invalid raid peer target");
		}
		return new PeerRequest(
			target,
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)),
			BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11)));
	}

	public static byte[] EncodePeerNotice(ushort sender, uint displayValue, uint fame, int? channelType = null)
	{
		if (sender == 0 || sender == ushort.MaxValue)
		{
			throw new ArgumentOutOfRangeException(nameof(sender));
		}
		int extra = (channelType is 64 or 65 ? 2 : 0) + (channelType is 76 or 78 ? 3 : 0);
		byte[] body = new byte[25 + extra];
		BinaryPrimitives.WriteUInt16LittleEndian(body, sender);
		body[2] = Mode;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(3), displayValue);
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(17), fame);
		return body;
	}

	public static byte[] PeerResponse()
	{
		return new byte[1] { 1 };
	}

	public static byte[] PeerFailure(ushort code = 0)
	{
		return new byte[4]
		{
			0,
			(byte)code,
			(byte)(code >> 8),
			Mode
		};
	}

	public static byte[] EncodeNotice(Applicant applicant, bool remove = false)
	{
		ushort actor = applicant.Actor;
		bool flag = ((actor == 0 || actor == ushort.MaxValue) ? true : false);
		bool flag2 = flag || applicant.NativeProfile.Length != 103;
		if (!flag2)
		{
			int num = applicant.Name.Length;
			bool flag3 = ((num < 1 || num >= 30) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || ((ReadOnlySpan<byte>)applicant.Name).Contains((byte)0))
		{
			throw new ArgumentException("Invalid CN applicant profile");
		}
		byte[] array = applicant.NativeProfile.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array, applicant.Actor);
		array[4] = applicant.Channel;
		array[5] = applicant.Server;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), applicant.DisplayValue);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(20), applicant.Fame);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(24), applicant.Level);
		array[26] = (byte)applicant.Job;
		array[27] = applicant.Growth;
		array.AsSpan(28, 30).Clear();
		applicant.Name.CopyTo(array, 28);
		array[58] = (remove ? ((byte)1) : ((byte)0));
		return array;
	}

	public static byte[] ApplyResponse()
	{
		return new byte[1] { 1 };
	}

	public static byte[] AnswerResponse(ushort actor)
	{
		return new byte[4]
		{
			1,
			(byte)actor,
			(byte)(actor >> 8),
			10
		};
	}
}
