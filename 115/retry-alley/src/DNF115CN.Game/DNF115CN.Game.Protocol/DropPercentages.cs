using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record DropPercentages(decimal? Equipment = null, decimal? Material = null, decimal? Card = null)
{
	public decimal? Common { get; init; }

	public decimal? Uncommon { get; init; }

	public decimal? Rare { get; init; }

	public decimal? Unique { get; init; }

	public decimal? Epic { get; init; }

	public decimal? Chronicle { get; init; }

	public decimal? Legendary { get; init; }

	public decimal? Mythic { get; init; }

	public decimal? Primeval { get; init; }

	public decimal? Quality(int rarity)
	{
		return rarity switch
		{
			0 => Common, 
			1 => Uncommon, 
			2 => Rare, 
			3 => Unique, 
			4 => Epic, 
			5 => Chronicle, 
			6 => Legendary, 
			7 => Mythic, 
			8 => Primeval, 
			_ => null, 
		};
	}

	public static void ValidateTotal(Func<int, decimal?> value)
	{
		decimal?[] source = Enumerable.Range(0, 9).Select(value).ToArray();
		if (source.Sum((decimal? x) => x.GetValueOrDefault()) > 100m || (source.All((decimal? x) => x.HasValue) && source.Sum((decimal? x) => x.GetValueOrDefault()) != 100m))
		{
			throw new ArgumentException("品阶概率合计不能超过100%；全部填写时必须合计100%。");
		}
	}

	public void Validate()
	{
		if (Enumerable.Range(0, 9).Any(delegate(int r)
		{
			decimal? num = Quality(r);
			if (num.HasValue)
			{
				decimal valueOrDefault3 = num.GetValueOrDefault();
				if (valueOrDefault3 < 0m || valueOrDefault3 > 100m)
				{
					return true;
				}
			}
			return false;
		}))
		{
			throw new ArgumentException("装备品质掉率必须在0到100之间。");
		}
		ValidateTotal(Quality);
		decimal? equipment = Equipment;
		bool flag;
		if (equipment.HasValue)
		{
			decimal valueOrDefault = equipment.GetValueOrDefault();
			if (valueOrDefault < 0m || valueOrDefault > 100m)
			{
				flag = true;
				goto IL_0071;
			}
		}
		flag = false;
		goto IL_0071;
		IL_00b6:
		bool flag3;
		bool flag2 = flag3;
		goto IL_00b9;
		IL_0071:
		flag2 = flag;
		if (!flag2)
		{
			decimal? material = Material;
			if (material.HasValue)
			{
				decimal valueOrDefault2 = material.GetValueOrDefault();
				if (valueOrDefault2 < 0m || valueOrDefault2 > 100m)
				{
					flag3 = true;
					goto IL_00b6;
				}
			}
			flag3 = false;
			goto IL_00b6;
		}
		goto IL_00b9;
		IL_0100:
		bool flag4 = flag3;
		goto IL_0104;
		IL_0104:
		if (flag4)
		{
			throw new ArgumentException("掉落概率必须在0到100之间，空值表示沿用PVF。");
		}
		return;
		IL_00b9:
		flag4 = flag2;
		if (!flag4)
		{
			decimal? material = Card;
			if (material.HasValue)
			{
				decimal valueOrDefault2 = material.GetValueOrDefault();
				if (valueOrDefault2 < 0m || valueOrDefault2 > 100m)
				{
					flag3 = true;
					goto IL_0100;
				}
			}
			flag3 = false;
			goto IL_0100;
		}
		goto IL_0104;
	}
}
