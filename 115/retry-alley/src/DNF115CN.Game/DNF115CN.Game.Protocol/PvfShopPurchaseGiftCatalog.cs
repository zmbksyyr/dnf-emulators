using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfShopPurchaseGiftCatalog
{
	public sealed record Tier(uint Purchases, uint Item, uint Quantity, int UnverifiedField);

	public const string ScriptPath = "event/chn_event/chn_buycountgiftsecond.evt";

	public IReadOnlySet<uint> Commodities { get; }

	public IReadOnlyList<Tier> Tiers { get; }

	public string SourceSha256 { get; }

	public string EventKey => "event/chn_event/chn_buycountgiftsecond.evt:" + SourceSha256;

	public int UnverifiedGiftType { get; }

	public IReadOnlyList<string> MailInfo { get; }

	public PvfShopPurchaseGiftCatalog(JsonElement script)
	{
		SourceSha256 = script.GetProperty("sha256").GetString() ?? throw new InvalidDataException("Missing purchase-count gift source hash");
		Dictionary<string, List<JsonElement>> sections = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
		string text = null;
		foreach (JsonElement item2 in script.GetProperty("tokens").EnumerateArray())
		{
			if (item2.GetArrayLength() != 2)
			{
				throw new InvalidDataException("Invalid purchase-count gift token");
			}
			if (item2[0].GetInt32() == 3)
			{
				string text2 = item2[1].GetString() ?? throw new InvalidDataException("Invalid gift section");
				if (!text2.StartsWith("[/", StringComparison.Ordinal))
				{
					if (text == null && text2.Length >= 3 && text2[0] == '[')
					{
						if (text2[text2.Length - 1] == ']')
						{
							string text3 = text2;
							text = text3.Substring(1, text3.Length - 1 - 1);
							if (!sections.TryAdd(text, new List<JsonElement>()))
							{
								throw new InvalidDataException("Duplicate gift section");
							}
							continue;
						}
					}
					throw new InvalidDataException("Invalid gift section");
				}
				if (text == null || text2 != "[/" + text + "]")
				{
					throw new InvalidDataException("Unbalanced gift section");
				}
				text = null;
			}
			else
			{
				if (text == null)
				{
					throw new InvalidDataException("Gift value outside a section");
				}
				sections[text].Add(item2[1].Clone());
			}
		}
		if (text != null && !(text == "mail info"))
		{
			throw new InvalidDataException("Incomplete gift script");
		}
		uint[] array = (from v in Require("bonus event ipg")
			select v.GetUInt32()).ToArray();
		if (array.Length == 0 || array.Any((uint c) => (c == 0 || c == uint.MaxValue) ? true : false) || array.Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid gift commodities");
		}
		Commodities = new HashSet<uint>(array);
		List<JsonElement> list = Require("bonus item");
		if (list.Count == 0 || list.Count % 4 != 0)
		{
			throw new InvalidDataException("Invalid purchase-count gift rows");
		}
		List<Tier> list2 = new List<Tier>();
		Tier tier;
		for (int num = 0; num < list.Count; list2.Add(tier), num += 4)
		{
			tier = new Tier(list[num].GetUInt32(), list[num + 1].GetUInt32(), list[num + 2].GetUInt32(), list[num + 3].GetInt32());
			bool flag = tier.Purchases == 0;
			if (!flag)
			{
				uint item = tier.Item;
				bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (!flag && tier.Quantity != 0)
			{
				if (list2.Count <= 0)
				{
					continue;
				}
				if (tier.Purchases >= list2[list2.Count - 1].Purchases)
				{
					continue;
				}
			}
			throw new InvalidDataException("Invalid purchase-count gift tier");
		}
		Tiers = list2.AsReadOnly();
		List<JsonElement> list3 = Require("buy count gift type");
		if (list3.Count != 1)
		{
			throw new InvalidDataException("Invalid gift type shape");
		}
		UnverifiedGiftType = list3[0].GetInt32();
		List<JsonElement> list4 = Require("mail info");
		if (list4.Count != 2 || list4.Any((JsonElement v) => v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString())))
		{
			throw new InvalidDataException("Invalid gift mail fields");
		}
		MailInfo = new ReadOnlyCollection<string>(list4.Select((JsonElement v) => v.GetString()).ToArray());
		List<JsonElement> Require(string section)
		{
			if (!sections.TryGetValue(section, out List<JsonElement> value))
			{
				throw new InvalidDataException("Missing gift section " + section);
			}
			return value;
		}
	}

	public IReadOnlyList<CashShopCn115.Bonus> ForPurchase(uint commodity, long alreadyPurchased, uint quantity)
	{
		if (alreadyPurchased < 0 || quantity == 0)
		{
			throw new ArgumentOutOfRangeException("quantity");
		}
		if (!Commodities.Contains(commodity))
		{
			return Array.Empty<CashShopCn115.Bonus>();
		}
		checked
		{
			long after = alreadyPurchased + quantity;
			return (from t in Tiers
				where t.Purchases > alreadyPurchased && t.Purchases <= after
				group t by t.Item into g
				select new CashShopCn115.Bonus(g.Key, (uint)g.Sum((Tier t) => t.Quantity))).ToArray();
		}
	}
}
