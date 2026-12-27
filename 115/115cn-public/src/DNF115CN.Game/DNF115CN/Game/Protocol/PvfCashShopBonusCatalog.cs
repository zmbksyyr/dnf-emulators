using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCashShopBonusCatalog
{
	private const string Section = "one plus one bonus item info ipg";

	public IReadOnlyDictionary<uint, IReadOnlyList<CashShopCn115.Bonus>> Rules { get; }

	public PvfCashShopBonusCatalog(JsonElement tokens)
	{
		Dictionary<uint, IReadOnlyList<CashShopCn115.Bonus>> dictionary = new Dictionary<uint, IReadOnlyList<CashShopCn115.Bonus>>();
		Stack<string> stack = new Stack<string>();
		List<uint> list = null;
		bool flag = false;
		bool flag2 = false;
		if (tokens.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Invalid shop bonus tokens");
		}
		foreach (JsonElement item in tokens.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 2 || item[0].ValueKind != JsonValueKind.Number || !item[0].TryGetInt32(out var value))
			{
				throw new InvalidDataException("Invalid shop bonus token");
			}
			if (value == 3)
			{
				string text = ((item[1].ValueKind == JsonValueKind.String) ? item[1].GetString() : null);
				if (text != null && text.Length >= 3 && text[0] == '[')
				{
					if (text[text.Length - 1] == ']')
					{
						bool flag3 = text[1] == '/';
						string text2 = text;
						int num = ((!flag3) ? 1 : 2);
						string text3 = text2.Substring(num, text2.Length - 1 - num);
						if (flag3)
						{
							if (!stack.TryPop(out var result) || result != text3)
							{
								throw new InvalidDataException("Unbalanced shop bonus section " + text);
							}
							if (flag && text3 == "bonus item")
							{
								if (list == null || list.Count < 3 || list.Count % 2 != 1 || list[0] == uint.MaxValue)
								{
									throw new InvalidDataException("Invalid commodity bonus row");
								}
								List<CashShopCn115.Bonus> list2 = new List<CashShopCn115.Bonus>();
								for (int i = 1; i < list.Count; i += 2)
								{
									if (list[i] == uint.MaxValue)
									{
										throw new InvalidDataException("Invalid bonus item ID");
									}
									list2.Add(new CashShopCn115.Bonus(list[i], list[i + 1]));
								}
								if (!dictionary.TryAdd(list[0], list2.AsReadOnly()))
								{
									throw new InvalidDataException($"Duplicate commodity bonus {list[0]}");
								}
								list = null;
							}
							else if (flag && text3 == "one plus one bonus item info ipg")
							{
								flag = false;
							}
							continue;
						}
						if (text3 == "one plus one bonus item info ipg")
						{
							if (flag2 || stack.Count != 0)
							{
								throw new InvalidDataException("Ambiguous shop bonus section");
							}
							flag2 = (flag = true);
						}
						else if (flag)
						{
							if (text3 != "bonus item" || list != null)
							{
								throw new InvalidDataException("Unsupported commodity bonus section " + text);
							}
							list = new List<uint>();
						}
						stack.Push(text3);
						continue;
					}
				}
				throw new InvalidDataException("Invalid shop bonus section");
			}
			if (flag)
			{
				if (list == null || value != 0 || item[1].ValueKind != JsonValueKind.Number || !item[1].TryGetUInt32(out var value2) || value2 == 0 || list.Count >= 2049)
				{
					throw new InvalidDataException("Invalid commodity bonus value");
				}
				list.Add(value2);
			}
		}
		if (!flag2 || stack.Count != 0)
		{
			throw new InvalidDataException("Missing or incomplete commodity bonus section");
		}
		Rules = new ReadOnlyDictionary<uint, IReadOnlyList<CashShopCn115.Bonus>>(dictionary);
	}

	public IReadOnlyList<CashShopCn115.Bonus> ForPurchase(uint commodity, uint quantity)
	{
		if (quantity == 0)
		{
			throw new InvalidDataException("Empty bonus purchase");
		}
		if (!Rules.TryGetValue(commodity, out IReadOnlyList<CashShopCn115.Bonus> value))
		{
			return Array.Empty<CashShopCn115.Bonus>();
		}
		return Array.AsReadOnly(value.Select((CashShopCn115.Bonus b) => b with
		{
			Quantity = checked(b.Quantity * quantity)
		}).ToArray());
	}
}
