using System;
using System.IO;

namespace DNF115CN.Game.Protocol;

internal static class PvfRaidObjectTypes
{
	public static readonly string[] TypeNames = new string[57]
	{
		"NA", "EL", "MO", "GT", "AN", "MC", "TE", "Da", "KC", "Ba",
		"Bb", "Bc", "Bd", "Be", "Bf", "Bg", "Bh", "Bi", "La", "Lb",
		"Lc", "Ld", "Le", "Lf", "Lg", "Lh", "Sa", "Sb", "Sc", "Ka",
		"Kb", "N1", "N2", "N3", "G2", "M2", "M3", "M4", "Myself", "Party1",
		"Party2", "Party3", "Recent", "omma", "sponger", "scar", "mahnarval", "lundior", "stathmos", "piper",
		"piper summoned mon", "juris", "despair", "deception", "vanity", "plague bluehawk", "kMax"
	};

	public static int TypeOf(string name)
	{
		int num = Array.IndexOf(TypeNames, name);
		if (num >= 0)
		{
			return num + 1;
		}
		throw new InvalidDataException("Unknown raid object " + name);
	}
}
