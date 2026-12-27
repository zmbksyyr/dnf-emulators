using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRaidAuctionRules
{
	public sealed record Weight(int Count, int Rate);

	public sealed record Timing(int Wait, int Start, int Bid, int Break, int DecreaseAfter, double Decrease, int Lowest);

	public const string Path = "contents/2021/ozma_raid/etc/biddingsystem.cos";

	public const int MaximumBid = 2000000000;

	public int MaximumItems { get; }

	public int Minimum { get; }

	public double Multiplier { get; }

	public int Increment { get; }

	public string Fingerprint { get; }

	public PvfRaidAuctionRules(string text)
	{
		MaximumItems = I("bidding item max");
		Minimum = I("bidding start min price");
		Multiplier = Value("bidding add gold percent");
		Increment = I("bidding gold default");
		int maximumItems = MaximumItems;
		if (((maximumItems < 1 || maximumItems > 255) ? true : false) || Minimum < 1 || Increment < 1 || !double.IsFinite(Multiplier) || Multiplier <= 1.0)
		{
			throw new InvalidDataException("Invalid shared bidding settings");
		}
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
		int I(string key)
		{
			return checked((int)Value(key));
		}
		double Value(string key)
		{
			Match match = Regex.Match(text, "\\[" + Regex.Escape(key) + "\\]\\s*([0-9.]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			if (!match.Success)
			{
				throw new InvalidDataException("Missing bidding rule: " + key);
			}
			return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
		}
	}

	public long NextPrice(int previous)
	{
		if (previous != 0)
		{
			return Math.Max(checked((long)Math.Ceiling((double)previous * Multiplier)), (long)previous + (long)Increment);
		}
		return Minimum;
	}

	public static (Timing? Clocks, IReadOnlyDictionary<string, Weight[]> Counts) Parse(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken>[] array = PvfSpecialFields.Blocks(tokens, "bidding reward count").ToArray();
		if (array.Length == 0)
		{
			return (Clocks: null, Counts: new Dictionary<string, Weight[]>());
		}
		Dictionary<string, Weight[]> dictionary = new Dictionary<string, Weight[]>();
		IReadOnlyList<PvfToken>[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(array2[i], "hard"))
			{
				bool flag = item.Count == 0 || !item[0].IsInteger;
				if (!flag)
				{
					int bits = item[0].Bits;
					bool flag2 = (uint)bits <= 1u;
					flag = !flag2;
				}
				if (flag)
				{
					throw new InvalidDataException("Unknown auction difficulty");
				}
				int[] array3 = PvfSpecialFields.Integers(item, "rate list");
				if (array3.Length == 0 || array3.Length % 2 != 0)
				{
					throw new InvalidDataException("Invalid auction counts");
				}
				Weight[] array4 = (from r in array3.Chunk(2)
					select new Weight(r[0], r[1])).ToArray();
				if (array4.Any((Weight w) => w.Count < 0 || w.Count > 255 || w.Rate < 0) || ((IEnumerable<Weight>)array4).Sum((Func<Weight, long>)((Weight w) => w.Rate)) == 0L || !dictionary.TryAdd((item[0].Bits == 0) ? "normal" : "hard", array4))
				{
					throw new InvalidDataException("Invalid auction count pool");
				}
			}
		}
		if (dictionary.Count == 0)
		{
			return (Clocks: null, Counts: dictionary);
		}
		return (Clocks: ParseTiming(tokens), Counts: dictionary);
	}

	public static Timing ParseTiming(IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "decrease bidding time per bid");
		double decrease = ((readOnlyList.Count == 0) ? 0f : ((readOnlyList.Count == 1 && readOnlyList[0].Kind == 2) ? BitConverter.Int32BitsToSingle(readOnlyList[0].Bits) : ((float)O("decrease bidding time per bid"))));
		Timing timing = new Timing(I("bidding wait time"), I("bidding start delay time"), I("bidding time"), I("bidding break time"), O("decrease bidding time bid count"), decrease, O("lowest bidding time"));
		if (timing.Wait < 0 || timing.Start < 0 || timing.Bid <= 0 || timing.Break < 0 || timing.Lowest < 0 || timing.Lowest > timing.Bid || timing.DecreaseAfter < 0 || !double.IsFinite(timing.Decrease) || timing.Decrease < 0.0)
		{
			throw new InvalidDataException("Invalid raid auction clocks");
		}
		return timing;
		int I(string key)
		{
			return PvfSpecialFields.Integer(tokens, key);
		}
		int O(string key)
		{
			return PvfSpecialFields.OptionalInteger(tokens, key).GetValueOrDefault();
		}
	}
}
