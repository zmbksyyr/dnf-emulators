using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentInheritanceStateCn115
{
	public static byte[] Exchange(byte[] target, byte[] other)
	{
		if (target.Length != 212 || other.Length != 212 || target[60] > 2 || other[60] > 2)
		{
			throw new InvalidDataException("Invalid inheritance equipment or embedded emblem extent");
		}
		byte[] array = EquipmentForgingCn115.Apply(EquipmentEnhancementCn115.Apply(target, EquipmentEnhancementCn115.Read(other)), EquipmentForgingCn115.Read(other));
		other.AsSpan(60, 9).CopyTo(array.AsSpan(60));
		other.AsSpan(121, 2).CopyTo(array.AsSpan(121));
		other.AsSpan(175, 10).CopyTo(array.AsSpan(175));
		array[123] |= 2;
		return array;
	}
}
