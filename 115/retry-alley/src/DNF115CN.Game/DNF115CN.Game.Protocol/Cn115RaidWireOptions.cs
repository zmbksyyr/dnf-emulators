using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RaidWireOptions
{
	public string InaeSpawnNativeTailHex { get; set; } = "FFFFFFFF00000000";

	public byte InaeObjectNativeFlag { get; set; }

	public byte InaeResultNativeFlag { get; set; } = 1;

	public uint FiendEnemyNativeValue { get; init; } = 2u;

	public byte FiendWarningNativeValue { get; init; }

	public string RecordMetadataHex { get; set; } = "0000000000000007000000000000000000000000000000000000";

	public uint RecordNative38 { get; set; }

	public string DirectoryFieldsHex { get; set; } = "000000";

	public byte DirectoryMemberRole { get; set; }

	public uint DirectoryMemberValue { get; set; }

	public int ApplicationSeconds { get; set; } = 60;

	public string ApplicantProfileHex { get; set; } = DefaultApplicant();

	public string MemberPrefixHex { get; set; } = "000000000000FF00";

	public string MemberAffiliationHex { get; set; } = new string('0', 20);

	public string MemberTailHex { get; set; } = DefaultTail();

	public byte MemberNative68 { get; set; }

	public uint MemberRetryNativeValue { get; set; }

	public int LegacyPhaseClockNativeValue { get; set; }

	public ushort ResultNativeWord { get; set; }

	public byte ResultNativeByte { get; set; }

	public byte ResultNativeFlag { get; set; }

	public ushort MistResultNativeWord { get; set; }

	public byte MistResultNativeByte { get; set; }

	public byte MistResultNativeFlag { get; set; } = 1;

	public int CardNativeValue { get; set; } = -1;

	public byte CardMemberFlag { get; set; }

	public byte CardNativeIndex { get; set; }

	public int CardUpgrade { get; set; }

	public byte AuctionItemType { get; set; }

	public byte AuctionItemFlag { get; set; }

	public byte AuctionItemIndex { get; set; }

	public byte AuctionItemTail { get; set; }

	public bool AuctionMemberFlag { get; set; }

	public byte AuctionMemberIndex { get; set; }

	public int AuctionStartValue { get; set; }

	public int AuctionUpdateA { get; set; }

	public int AuctionUpdateB { get; set; }

	public ushort AuctionRejectCode { get; set; } = 18;

	private static string DefaultTail()
	{
		byte[] array = new byte[45];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(32), 80000u);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(37), -1);
		return Convert.ToHexString(array);
	}

	private static string DefaultApplicant()
	{
		byte[] array = new byte[103];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(64), 50000u);
		return Convert.ToHexString(array);
	}
}
