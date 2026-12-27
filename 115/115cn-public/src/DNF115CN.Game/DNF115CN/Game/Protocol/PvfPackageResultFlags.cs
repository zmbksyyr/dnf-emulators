using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record PvfPackageResultFlags(bool ZeroPrice, bool BanTradableSoul, bool DisjointOnlyEquipmentJournal = false)
{
	public bool Any => ZeroPrice || BanTradableSoul || DisjointOnlyEquipmentJournal;

	public static bool Handles(string section)
	{
		return section is "[zero price]" or "[ban tradable soul by disjoint]" or "[set disjoint only equipment journal]";
	}

	public static PvfPackageResultFlags Read(PvfContentRecord source)
	{
		return new PvfPackageResultFlags(
			Flag(source, "[zero price]"),
			Flag(source, "[ban tradable soul by disjoint]"),
			Flag(source, "[set disjoint only equipment journal]"));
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
		if (DisjointOnlyEquipmentJournal && ordinaryEquipment)
		{
			array[123] |= 16;
		}
		if (BanTradableSoul && ordinaryEquipment)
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

	public static bool DisjointsOnlyEquipmentJournal(ReadOnlySpan<byte> state)
	{
		if (state.Length == 212)
		{
			return (state[123] & 0x10) != 0;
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
