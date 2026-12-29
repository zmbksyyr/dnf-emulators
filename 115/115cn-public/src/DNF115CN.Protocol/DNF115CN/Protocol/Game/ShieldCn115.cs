using System;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public static class ShieldCn115
{
	public const ushort StateOpcode = 567;

	public const ushort FavoritesOpcode = 649;

	public const byte SelectionSpace = 33;

	public const byte CatalogueSpace = 34;

	public const short EquipmentSlot = 24;

	public const int SlotCount = 5;

	public static bool Involves(ItemMoveCn115.Request move)
	{
		byte bag = move.Bag;
		bool flag = (uint)(bag - 33) <= 1u;
		bool flag2 = flag;
		if (!flag2)
		{
			byte otherBag = move.OtherBag;
			bool flag3 = (uint)(otherBag - 33) <= 1u;
			flag2 = flag3;
		}
		return flag2;
	}

	public static byte[] State(IReadOnlyList<uint> ids)
	{
		return KnightShieldsCn115.State(ids, success: false, 0)[..20];
	}

	public static byte[] Acknowledgement(IReadOnlyList<uint> ids)
	{
		return KnightShieldsCn115.State(ids, success: true, 0)[..22];
	}

	public static uint[] ParseFavorites(ReadOnlySpan<byte> plain)
	{
		return KnightShieldsCn115.Parse(plain);
	}
}
