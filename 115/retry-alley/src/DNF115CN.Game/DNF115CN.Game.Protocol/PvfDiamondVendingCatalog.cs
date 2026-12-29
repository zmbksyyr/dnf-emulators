using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDiamondVendingCatalog
{
	public sealed record Reward(uint Item, int Weight, uint Count, int UnverifiedFlag);

	public sealed record Group(uint Machine, uint Number, uint Coin, uint Cost, Reward[] Rewards)
	{
		public Reward Draw(Func<int, int> random)
		{
			int num = Rewards.Sum((Reward r) => r.Weight);
			int ticket = random(num);
			if (ticket < 0 || ticket >= num)
			{
				throw new ArgumentOutOfRangeException("random");
			}
			return Rewards.First((Reward r) => (ticket -= r.Weight) < 0);
		}
	}

	private readonly Dictionary<(uint, uint), Group> groups = new Dictionary<(uint, uint), Group>();

	public IReadOnlyCollection<Group> Groups => groups.Values;

	public Group Require(uint machine, uint group)
	{
		return groups.GetValueOrDefault((machine, group)) ?? throw new InvalidDataException("Unknown diamond vending machine/group");
	}

	public PvfDiamondVendingCatalog(PvfGameContent live)
		: this(from p in PvfTokens.List(live.Source.Read("etc/vendingmachine.lst"))
			select (checked((uint)p.Key), live.Documents.Tokens("etc/" + p.Value)))
	{
	}

	public PvfDiamondVendingCatalog(IEnumerable<(uint Machine, JsonElement Tokens)> scripts)
	{
		foreach (var script in scripts)
		{
			uint item = script.Machine;
			JsonElement item2 = script.Tokens;
			uint num = 0u;
			uint num2 = 0u;
			uint num3 = 0u;
			List<Reward> list = new List<Reward>();
			JsonElement[] rows = item2.EnumerateArray().ToArray();
			for (int i = 0; i < rows.Length; i++)
			{
				if (rows[i][0].GetInt32() != 3)
				{
					continue;
				}
				switch (rows[i][1].GetString())
				{
				case "[item group]":
					num = (num2 = (num3 = 0u));
					list.Clear();
					break;
				case "[group num]":
					num = UInt(++i);
					break;
				case "[material]":
					num2 = UInt(++i);
					num3 = UInt(++i);
					break;
				case "[output]":
					while (i + 1 < rows.Length && rows[i + 1][0].GetInt32() == 0)
					{
						uint num4 = UInt(++i);
						int weight = checked((int)UInt(++i));
						uint num5 = UInt(++i);
						int unverifiedFlag = checked((int)UInt(++i));
						bool flag = ((num4 == 0 || num4 == uint.MaxValue) ? true : false);
						if (flag || num5 == 0)
						{
							throw new InvalidDataException("Invalid vending reward");
						}
						list.Add(new Reward(num4, weight, num5, unverifiedFlag));
					}
					if (++i >= rows.Length || rows[i][1].GetString() != "[/output]")
					{
						throw new InvalidDataException("Unclosed vending output");
					}
					break;
				case "[/item group]":
					if ((num2 == 7454 || num2 == 2749933) ? true : false)
					{
						if (item == 0 || num == 0 || num3 == 0 || list.Sum((Reward r) => r.Weight) <= 0)
						{
							throw new InvalidDataException("Incomplete diamond vending group");
						}
						groups.Add((item, num), new Group(item, num, num2, num3, list.ToArray()));
					}
					break;
				}
			}
			uint UInt(int num6)
			{
				if (rows[num6][0].GetInt32() != 0)
				{
					throw new InvalidDataException("Invalid vending number");
				}
				return rows[num6][1].GetUInt32();
			}
		}
		if (groups.Count == 0)
		{
			throw new InvalidDataException("Missing diamond vending groups");
		}
	}
}
