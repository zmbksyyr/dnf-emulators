using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangDisjointCatalog
{
	public sealed record Reward(uint Item, uint Count);

	private readonly Dictionary<(bool Real, string Rarity, string Attach), Reward> _rules = new Dictionary<(bool, string, string), Reward>();

	public int RuleCount => _rules.Count;

	public uint[] Materials => _rules.Values.Select((Reward r) => r.Item).Distinct().Order()
		.ToArray();

	public PvfWeiyangDisjointCatalog(PvfWeiyangCatalog catalog)
		: this(catalog.Rule("miangdevilpalacedisjointdata.etc").GetProperty("tokens"))
	{
	}

	public PvfWeiyangDisjointCatalog(JsonElement tokens)
	{
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		int cursor = 0;
		HashSet<bool> hashSet = new HashSet<bool>();
		while (cursor < rows.Length)
		{
			string text = Text(3);
			bool flag;
			if (!(text == "[real odd disjoint result]"))
			{
				if (!(text == "[virtual odd disjoint result]"))
				{
					throw Bad("Unknown disjoint section");
				}
				flag = false;
			}
			else
			{
				flag = true;
			}
			bool flag2 = flag;
			if (!hashSet.Add(flag2))
			{
				throw Bad("Repeated disjoint section");
			}
			string text2 = "[/" + text.Substring(1);
			while (cursor < rows.Length && rows[cursor][0].GetInt32() != 3)
			{
				string text3 = Text(6);
				switch (text3)
				{
				case "rare":
				case "unique":
				case "legendary":
				case "epic":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (!flag)
				{
					throw Bad("Unknown rarity");
				}
				Reward value = new Reward(Positive(), Positive());
				string text4 = (flag2 ? Text(6) : "");
				flag = flag2;
				if (flag)
				{
					bool flag3 = ((text4 == "trade" || text4 == "sealing") ? true : false);
					flag = !flag3;
				}
				if (flag)
				{
					throw Bad("Unknown attachment kind");
				}
				if (!_rules.TryAdd((flag2, text3, text4), value))
				{
					throw Bad("Repeated disjoint rule");
				}
				uint Positive()
				{
					if (cursor >= rows.Length || rows[cursor][0].GetInt32() != 0 || !rows[cursor++][1].TryGetUInt32(out var value2) || value2 == 0)
					{
						throw Bad("Expected positive integer");
					}
					return value2;
				}
			}
			if (Text(3) != text2)
			{
				throw Bad("Unclosed disjoint section");
			}
			string Text(int kind)
			{
				if (cursor >= rows.Length || rows[cursor][0].GetInt32() != kind)
				{
					throw Bad("Expected text token");
				}
				return rows[cursor++][1].GetString() ?? throw Bad("Null token");
			}
		}
		if (hashSet.Count != 2 || _rules.Count == 0)
		{
			throw Bad("Incomplete disjoint catalog");
		}
	}

	public Reward Quote(PvfContentRecord source, byte sealedFlag = 1)
	{
		if (PvfEquipmentRules.Read(source)?.Type != "[odd]")
		{
			throw Bad("Source is not an odd");
		}
		if (source.Sections.TryGetProperty("[impossible contents]", out var value) && value.ToString().Contains("disjoint", StringComparison.Ordinal))
		{
			throw Bad("Disjoint is forbidden by source");
		}
		string[] array = Values("[mounting slot]");
		bool flag = array.Length == 1 && array[0] == "[real]";
		if (!flag && array.Any((string m) =>
		{
			bool flag2;
			switch (m)
			{
			case "[virtual_red]":
			case "[virtual_blue]":
			case "[virtual_green]":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			return !flag2;
		}))
		{
			throw Bad("Unknown odd mounting kind");
		}
		string item = PvfNpcShopCatalog.Scalar(source, "[rarity]") switch
		{
			2u => "rare", 
			3u => "unique", 
			6u => "legendary", 
			4u => "epic", 
			_ => throw Bad("Unsupported odd rarity"), 
		};
		string text = "";
		if (flag)
		{
			string[] array2 = Values("[attach type]");
			string text4;
			if (array2.Length == 1)
			{
				string text2 = array2[0];
				string text3;
				if (text2 == "[trade]")
				{
					text3 = "trade";
				}
				else if (text2 == "[sealing]")
				{
					text3 = sealedFlag == 1 ? "sealing" : "trade";
				}
				else
				{
					text3 = "";
				}
				text4 = text3;
			}
			else
			{
				text4 = "";
			}
			text = text4;
			if (text.Length == 0)
			{
				throw Bad("Unknown odd attachment kind");
			}
		}
		if (!_rules.TryGetValue((flag, item, text), out Reward value2))
		{
			throw Bad("Unquoted source");
		}
		return value2;
		string[] Values(string tag)
		{
			if (!source.Sections.TryGetProperty(tag, out var value3) || value3.GetArrayLength() != 1 || value3[0].GetArrayLength() == 0 || value3[0].EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.String))
			{
				throw Bad("Missing or invalid " + tag);
			}
			return (from v in value3[0].EnumerateArray()
				select v.GetString()).ToArray();
		}
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang disjoint: " + message);
	}
}
