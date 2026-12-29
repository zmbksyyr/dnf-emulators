using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WatcherRandomPolicy
{
	public int? BreakInScale { get; set; }

	public decimal? EpicPercent { get; set; }

	public decimal? MythicPercent { get; set; }

	public string? Source { get; set; }

	public void Validate()
	{
		int? breakInScale = BreakInScale;
		bool flag;
		if (breakInScale.HasValue)
		{
			int valueOrDefault = breakInScale.GetValueOrDefault();
			if (valueOrDefault < 1 || valueOrDefault > 100000000)
			{
				flag = true;
				goto IL_002a;
			}
		}
		flag = false;
		goto IL_002a;
		IL_0072:
		bool flag3;
		bool flag2 = flag3;
		bool flag4;
		if (!flag2)
		{
			decimal? mythicPercent = MythicPercent;
			if (mythicPercent.HasValue)
			{
				decimal valueOrDefault2 = mythicPercent.GetValueOrDefault();
				if (valueOrDefault2 < 0m || valueOrDefault2 > 100m)
				{
					flag4 = true;
					goto IL_00b9;
				}
			}
			flag4 = false;
			goto IL_00b9;
		}
		goto IL_00bd;
		IL_006f:
		flag3 = flag4;
		goto IL_0072;
		IL_00bd:
		if (flag2 || EpicPercent.GetValueOrDefault() + MythicPercent.GetValueOrDefault() > 100m || ((BreakInScale.HasValue || EpicPercent.HasValue || MythicPercent.HasValue) && string.IsNullOrWhiteSpace(Source)))
		{
			throw new InvalidDataException("Watcher local random overrides require bounded rates and provenance");
		}
		return;
		IL_00b9:
		flag2 = flag4;
		goto IL_00bd;
		IL_002a:
		flag3 = flag;
		if (!flag3)
		{
			decimal? mythicPercent = EpicPercent;
			if (mythicPercent.HasValue)
			{
				decimal valueOrDefault2 = mythicPercent.GetValueOrDefault();
				if (valueOrDefault2 < 0m || valueOrDefault2 > 100m)
				{
					flag4 = true;
					goto IL_006f;
				}
			}
			flag4 = false;
			goto IL_006f;
		}
		goto IL_0072;
	}

	internal static Random Draw(uint seed, string scope)
	{
		return new Random(BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:watcher:{scope}"))));
	}

	public int? Intruder(PvfWatcherCatalog rules, int dungeon, uint seed)
	{
		Validate();
		int? breakInScale = BreakInScale;
		if (breakInScale.HasValue)
		{
			int valueOrDefault = breakInScale.GetValueOrDefault();
			object obj;
			if (dungeon == rules.BasicDungeon)
			{
				obj = rules.BasicChances;
			}
			else
			{
				obj = ((dungeon == rules.RewardDungeon) ? rules.RewardChances : Array.Empty<PvfWatcherCatalog.Chance>());
			}
			if (((IEnumerable<PvfWatcherCatalog.Chance>)obj).Sum((Func<PvfWatcherCatalog.Chance, long>)((PvfWatcherCatalog.Chance p) => p.Weight)) > valueOrDefault)
			{
				throw new InvalidDataException("Watcher local intruder scale is smaller than authored weights");
			}
			long num = Draw(seed, "intruder").Next(valueOrDefault);
			PvfWatcherCatalog.Chance[] array = (PvfWatcherCatalog.Chance[])obj;
			foreach (PvfWatcherCatalog.Chance chance in array)
			{
				if ((num -= chance.Weight) < 0)
				{
					return chance.Monster;
				}
			}
			return null;
		}
		return null;
	}

	public int EquipmentTier(uint seed, bool guaranteed)
	{
		Validate();
		long num = Draw(seed, "equipment").NextInt64(100000000L);
		long num2 = decimal.ToInt64(MythicPercent.GetValueOrDefault() * 1000000m);
		long num3 = decimal.ToInt64(EpicPercent.GetValueOrDefault() * 1000000m);
		if (num >= num2)
		{
			if (!guaranteed && num >= num2 + num3)
			{
				return 0;
			}
			return 4;
		}
		return 7;
	}
}
