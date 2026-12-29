using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115RubyCurseRandomPolicy
{
	public bool Enabled { get; set; }

	public int? HiddenScale { get; set; }

	public int? HiddenTypeScale { get; set; }

	public int? HonorScale { get; set; }

	public bool AccumulateHiddenMisses { get; set; }

	public string? Source { get; set; }

	public void Validate()
	{
		if (new int?[3] { HiddenScale, HiddenTypeScale, HonorScale }.Any(delegate(int? s)
		{
			if (s.HasValue)
			{
				int valueOrDefault = s.GetValueOrDefault();
				if (valueOrDefault < 1 || valueOrDefault > 100000000)
				{
					return true;
				}
			}
			return false;
		}) || (Enabled && (!HiddenScale.HasValue || !HiddenTypeScale.HasValue || !HonorScale.HasValue || string.IsNullOrWhiteSpace(Source))))
		{
			throw new InvalidDataException("Ruby local random policy requires explicit denominators and provenance");
		}
	}

	private static Random Draw(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{scope}"))));
	}

	public int Hidden(PvfRubyCurseCatalog rules, int floor, int previousHidden, uint seed)
	{
		Validate();
		if (!Enabled || floor < rules.HiddenMinimumFloors[0] || (previousHidden > 0 && floor - previousHidden <= rules.HiddenSpacing))
		{
			return 0;
		}
		int[] array = rules.HiddenRates.Single((int[] r) => r[0] == floor);
		Random random = Draw(seed, $"hidden:{floor}:{previousHidden}");
		int num = Math.Max(0, floor - Math.Max(previousHidden + rules.HiddenSpacing + 1, rules.HiddenMinimumFloors[0]));
		long val = array[1] + (AccumulateHiddenMisses ? ((long)num * (long)array[2]) : 0);
		if (random.Next(HiddenScale.Value) >= Math.Min(HiddenScale.Value, val))
		{
			return 0;
		}
		int grade = ((floor >= rules.HiddenMinimumFloors[2] && random.Next(HiddenTypeScale.Value) < rules.HiddenBossRate) ? 2 : ((floor >= rules.HiddenMinimumFloors[1] && random.Next(HiddenTypeScale.Value) < rules.HiddenUpgradeRate) ? 1 : 0));
		PvfRubyCurseCatalog.HiddenRule[] array2 = (from h in rules.HiddenDungeons.Values
			where h.Grade == grade
			orderby h.Dungeon
			select h).ToArray();
		return array2[random.Next(array2.Length)].Dungeon;
	}

	public int Honor(PvfRubyCurseCatalog rules, int floor, byte rank, uint seed, int room, int layer, int slot)
	{
		Validate();
		bool flag = !Enabled;
		if (!flag)
		{
			bool flag2 = ((rank == 0 || (uint)(rank - 2) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return 0;
		}
		int[] array = rules.HonorRewards.SingleOrDefault((int[] r) => r[0] == floor);
		if (array == null)
		{
			return 0;
		}
		int num = rank switch
		{
			2 => 3, 
			3 => 4, 
			_ => 2, 
		};
		if (Draw(seed, $"honor:{floor}:{room}:{layer}:{slot}").Next(HonorScale.Value) >= array[num])
		{
			return 0;
		}
		return array[1];
	}
}
