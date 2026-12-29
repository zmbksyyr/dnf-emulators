using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfPackageResultFlags(bool ZeroPrice, bool BanTradableSoul)
{
	public bool Any
	{
		get
		{
			if (!ZeroPrice)
			{
				return BanTradableSoul;
			}
			return true;
		}
	}

	public static bool Handles(string section)
	{
		if (section == "[zero price]" || section == "[ban tradable soul by disjoint]")
		{
			return true;
		}
		return false;
	}

	public static PvfPackageResultFlags Read(PvfContentRecord source)
	{
		return new PvfPackageResultFlags(Flag(source, "[zero price]"), Flag(source, "[ban tradable soul by disjoint]"));
	}

	public byte[] Apply(byte[] state, bool ordinaryEquipment)
	{
		if (!Any)
		{
			return state;
		}
		if (state.Length != 212)
		{
			throw new InvalidDataException("Package result flags need a complete item instance");
		}
		byte[] array = state.ToArray();
		if (ZeroPrice)
		{
			array[187] |= 2;
		}
		if (BanTradableSoul & ordinaryEquipment)
		{
			array[123] |= 128;
		}
		return array;
	}

	public static bool BansTradableSoul(ReadOnlySpan<byte> state)
	{
		if (state.Length == 212)
		{
			return (state[123] & 0x80) != 0;
		}
		return false;
	}

	private static bool Flag(PvfContentRecord source, string section)
	{
		if (!source.Sections.TryGetProperty(section, out var value))
		{
			return false;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 0)
		{
			throw new InvalidDataException("Invalid package result flag: " + section);
		}
		return true;
	}
}
