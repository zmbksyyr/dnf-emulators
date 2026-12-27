using System;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentSlotLocksCn115
{
	public const byte Support = 1;

	public const byte MagicStone = 2;

	public const byte Earring = 16;

	public const byte AuraAppearance = 8;

	public const byte CreatureAppearance = 32;

	public const byte Known = 19;

	public const int EarringStateOffset = 15;

	public static byte Bit(int expansion)
	{
		return expansion switch
		{
			0 => (byte)1, 
			1 => (byte)2, 
			2 => (byte)16, 
			_ => throw new ArgumentOutOfRangeException("expansion"), 
		};
	}

	public static byte ExtraEquipment(byte flags)
	{
		return (byte)(flags & 3);
	}

	public static byte[] Stats(byte[] state, byte flags)
	{
		if (state.Length != 252)
		{
			throw new ArgumentException("Invalid CN115 state size", "state");
		}
		byte[] array = state.ToArray();
		array[14] = (((flags & 8) != 0) ? ((byte)1) : ((byte)0));
		array[15] = (((flags & 0x10) != 0) ? ((byte)1) : ((byte)0));
		array[16] = (((flags & 0x20) != 0) ? ((byte)1) : ((byte)0));
		return array;
	}
}
