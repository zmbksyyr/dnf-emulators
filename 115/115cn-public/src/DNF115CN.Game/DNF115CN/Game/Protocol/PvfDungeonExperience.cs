using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDungeonExperience
{
	public IReadOnlyList<decimal> BaseExperience { get; }

	public IReadOnlyList<decimal> DifficultyRates { get; }

	public decimal ClearRate { get; }

	public PvfDungeonExperience(IReadOnlyList<PvfToken> quest, IReadOnlyList<PvfToken> server)
	{
		IReadOnlyList<PvfToken> readOnlyList = Field(quest, "exp reward table");
		if (readOnlyList.Count == 0 || readOnlyList.Count % 2 != 0 || readOnlyList.Where((PvfToken _, int i) => i % 2 == 1).Any((PvfToken t) => !t.IsInteger || t.Bits != -1))
		{
			throw new InvalidDataException("Invalid clear experience table");
		}
		BaseExperience = readOnlyList.Where((PvfToken _, int i) => i % 2 == 0).Select(Number).ToArray();
		DifficultyRates = Field(server, "dungeon difficulty exp bonusrate").Select(Number).ToArray();
		ClearRate = Number(Field(server, "clear exp bonusrate").Single());
		if (DifficultyRates.Count != 5)
		{
			throw new InvalidDataException("Invalid dungeon experience difficulties");
		}
	}

	public (uint Base, uint Bonus) Calculate(int basis, byte difficulty, decimal weight, decimal percent)
	{
		if (basis < 1 || basis > BaseExperience.Count || difficulty >= DifficultyRates.Count || weight < 0m || percent < 0m)
		{
			throw new ArgumentOutOfRangeException("basis", "Unresolved dungeon experience inputs");
		}
		uint num = (uint)decimal.Floor(BaseExperience[checked(basis - 1)] * weight * DifficultyRates[difficulty] * ClearRate);
		return (Base: num, Bonus: (uint)decimal.Floor((decimal)num * percent / 100m));
	}

	public uint Monster(uint basis, byte difficulty, decimal weight)
	{
		if (difficulty >= DifficultyRates.Count || weight < 0m)
		{
			throw new ArgumentOutOfRangeException("difficulty", "Unresolved monster experience inputs");
		}
		return (uint)decimal.Floor(decimal.Floor((decimal)basis * weight) * DifficultyRates[difficulty]);
	}

	internal static IReadOnlyList<PvfToken> Field(IReadOnlyList<PvfToken> tokens, string name)
	{
		return PvfTokens.Sections(tokens, quotedLabels: false).Single((PvfSection s) => s.Name == name).Values;
	}

	internal static decimal Number(PvfToken t)
	{
		if (!t.IsInteger || t.Bits < 0)
		{
			if (t.Kind != 2 || !float.IsFinite(t.Single) || !(t.Single >= 0f))
			{
				throw new InvalidDataException("Expected nonnegative PVF amount");
			}
			return (decimal)t.Single;
		}
		return t.Bits;
	}
}
