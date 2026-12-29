using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GraveOptions
{
	public int DisconnectSeconds { get; set; } = 300;

	public int? BonusScale { get; set; }

	public int? BonusItemScale { get; set; }

	public string? Source { get; set; }

	public byte RosterReservedState { get; set; }

	public void Validate()
	{
		bool flag = DisconnectSeconds <= 0;
		bool flag2;
		if (!flag)
		{
			int? bonusScale = BonusScale;
			if (bonusScale.HasValue)
			{
				int valueOrDefault = bonusScale.GetValueOrDefault();
				if (valueOrDefault < 1 || valueOrDefault > 100000000)
				{
					flag2 = true;
					goto IL_003c;
				}
			}
			flag2 = false;
			goto IL_003c;
		}
		goto IL_003f;
		IL_0073:
		bool flag3;
		if (flag3 || ((BonusScale.HasValue || BonusItemScale.HasValue) && string.IsNullOrWhiteSpace(Source)))
		{
			throw new InvalidDataException("Grave optional local probabilities require denominators and provenance");
		}
		return;
		IL_003f:
		flag3 = flag;
		if (!flag3)
		{
			int? bonusScale = BonusItemScale;
			if (bonusScale.HasValue)
			{
				int valueOrDefault = bonusScale.GetValueOrDefault();
				if (valueOrDefault < 1 || valueOrDefault > 100000000)
				{
					flag2 = true;
					goto IL_0070;
				}
			}
			flag2 = false;
			goto IL_0070;
		}
		goto IL_0073;
		IL_0070:
		flag3 = flag2;
		goto IL_0073;
		IL_003c:
		flag = flag2;
		goto IL_003f;
	}

	public static Random Random(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"grave:{seed}:{scope}"))));
	}

	public bool[] BonusStages(PvfGraveCatalog rules, uint seed)
	{
		Validate();
		bool[] array = new bool[rules.MaxStage + 1];
		int num = 0;
		for (int i = 1; i <= rules.MaxStage; i++)
		{
			if (!BonusScale.HasValue)
			{
				break;
			}
			if (num >= rules.BonusChances)
			{
				break;
			}
			if (Random(seed, "bonus:" + i).Next(BonusScale.Value) < rules.BonusProbability)
			{
				array[i] = true;
				num++;
			}
		}
		return array;
	}
}
