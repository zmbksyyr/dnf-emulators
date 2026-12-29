using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangRewardCatalog
{
	public sealed record Drop(uint Item, int RawWeight);

	public sealed record DropGroup(string Kind, Drop[] Entries);

	public sealed record OddBand(byte Option, string Name, int Minimum, int Maximum, int RawWeight);

	public sealed record OddPool(string Kind, int[] UnverifiedPrefix, OddBand[] Bands);

	public sealed record CompassChoice(byte Option, int RawWeight);

	public sealed record CompassGroup(int RawWeight, CompassChoice[] Choices);

	public sealed record Floor(int Number, IReadOnlyDictionary<string, DropGroup[]> Drops, IReadOnlyDictionary<string, OddPool> Odds, CompassGroup[] Compasses);

	private sealed class Reader(JsonElement tokens)
	{
		private readonly JsonElement[] rows = tokens.EnumerateArray().ToArray();

		private int index;

		public bool End => index == rows.Length;

		public bool IsInteger
		{
			get
			{
				if (!End)
				{
					return Kind(rows[index]) == 0;
				}
				return false;
			}
		}

		public bool Is(string tag)
		{
			if (!End && Kind(rows[index]) == 3 && rows[index][1].ValueKind == JsonValueKind.String)
			{
				return rows[index][1].GetString() == tag;
			}
			return false;
		}

		public void Expect(string tag)
		{
			if (!Is(tag))
			{
				throw Bad("Expected " + tag);
			}
			index++;
		}

		public string Tag()
		{
			return Text(3);
		}

		public string Name()
		{
			return Text(6);
		}

		private string Text(int kind)
		{
			if (End || Kind(rows[index]) != kind || rows[index][1].ValueKind != JsonValueKind.String)
			{
				throw Bad("Missing or invalid text token");
			}
			return rows[index++][1].GetString();
		}

		public int Integer()
		{
			if (!IsInteger || rows[index][1].ValueKind != JsonValueKind.Number || !rows[index][1].TryGetInt32(out var value))
			{
				throw Bad("Missing or invalid integer token");
			}
			index++;
			return value;
		}

		public int Weight()
		{
			int num = Integer();
			if (num < 0)
			{
				throw Bad("Negative raw weight");
			}
			return num;
		}

		private static int Kind(JsonElement row)
		{
			if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 2 || row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetInt32(out var value))
			{
				throw Bad("Invalid token row");
			}
			return value;
		}
	}

	public IReadOnlyDictionary<int, Floor> Floors { get; }

	public PvfWeiyangRewardCatalog(PvfWeiyangCatalog catalog)
	{
		PvfWeiyangOddCatalog odd = new PvfWeiyangOddCatalog(catalog.Rule("odddata.etc").GetProperty("tokens"));
		PvfWeiyangCompassCatalog compass = new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));
		Dictionary<int, Floor> dictionary = new Dictionary<int, Floor>();
		foreach (int item in catalog.Floors.Keys.Order())
		{
			Floor floor = Read(item, catalog.Rule($"droptable/floor_{item}.etc").GetProperty("tokens"), catalog.Rule($"optiondata/floor_{item}.etc").GetProperty("tokens"));
			ValidateOptions(floor, odd, compass);
			dictionary.Add(item, floor);
		}
		Floors = dictionary;
	}

	public static Floor Read(int number, JsonElement dropTokens, JsonElement optionTokens)
	{
		if (number < 1)
		{
			throw Bad("Invalid floor");
		}
		Dictionary<string, DropGroup[]> dictionary = new Dictionary<string, DropGroup[]>(StringComparer.Ordinal);
		Reader reader = new Reader(dropTokens);
		while (!reader.End)
		{
			string text = reader.Tag();
			bool flag;
			switch (text)
			{
			case "[common]":
			case "[follower]":
			case "[villain]":
			case "[boss]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw Bad("Unknown actor section: " + text);
			}
			List<DropGroup> list = new List<DropGroup>();
			while (!reader.Is(Close(text)))
			{
				string text2 = reader.Tag();
				if ((!(text2 == "[group]") && !(text2 == "[group single play]")) || 1 == 0)
				{
					throw Bad("Unknown drop group: " + text2);
				}
				List<Drop> list2 = new List<Drop>();
				while (!reader.Is(Close(text2)))
				{
					int num = reader.Integer();
					if (num <= 0)
					{
						throw Bad("Invalid drop item");
					}
					list2.Add(new Drop(checked((uint)num), reader.Weight()));
				}
				reader.Expect(Close(text2));
				list.Add(new DropGroup(text2, list2.ToArray()));
			}
			reader.Expect(Close(text));
			if (!dictionary.TryAdd(text, list.ToArray()))
			{
				throw Bad("Repeated actor section");
			}
		}
		Dictionary<string, OddPool> dictionary2 = new Dictionary<string, OddPool>(StringComparer.Ordinal);
		List<CompassGroup> list3 = new List<CompassGroup>();
		bool flag2 = false;
		reader = new Reader(optionTokens);
		while (!reader.End)
		{
			string text3 = reader.Tag();
			bool flag;
			switch (text3)
			{
			case "[compass]":
				if (flag2)
				{
					throw Bad("Repeated compass section");
				}
				flag2 = true;
				while (!reader.Is("[/compass]"))
				{
					reader.Expect("[group]");
					int rawWeight = reader.Weight();
					List<CompassChoice> list4 = new List<CompassChoice>();
					while (!reader.Is("[/group]"))
					{
						int num2 = reader.Integer();
						if ((num2 < 1 || num2 > 255) ? true : false)
						{
							throw Bad("Invalid compass option byte");
						}
						list4.Add(new CompassChoice((byte)num2, reader.Weight()));
					}
					reader.Expect("[/group]");
					list3.Add(new CompassGroup(rawWeight, list4.ToArray()));
				}
				reader.Expect("[/compass]");
				continue;
			case "[real]":
			case "[virtual red]":
			case "[virtual blue]":
			case "[virtual green]":
			case "[special virtual red]":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw Bad("Unknown odd section: " + text3);
			}
			List<int> list5 = new List<int>();
			if (text3 == "[special virtual red]")
			{
				while (reader.IsInteger)
				{
					list5.Add(reader.Integer());
				}
			}
			List<OddBand> list6 = new List<OddBand>();
			while (!reader.Is(Close(text3)))
			{
				string text4 = reader.Name();
				if (!Cn115WeiyangOptionCodes.ByName.TryGetValue(text4, out var value))
				{
					throw Bad("Unverified odd option: " + text4);
				}
				int num3 = reader.Integer();
				int num4 = reader.Integer();
				int rawWeight2 = reader.Weight();
				int num5 = ((text3 == "[real]") ? (-128) : 0);
				int num6 = ((text3 == "[real]") ? 127 : 255);
				if (num3 > num4 || num3 < num5 || num4 > num6)
				{
					throw Bad("Invalid odd value band");
				}
				list6.Add(new OddBand(value, text4, num3, num4, rawWeight2));
			}
			reader.Expect(Close(text3));
			if (!dictionary2.TryAdd(text3, new OddPool(text3, list5.ToArray(), list6.ToArray())))
			{
				throw Bad("Repeated odd section");
			}
		}
		string[] array = new string[4] { "[common]", "[follower]", "[villain]", "[boss]" };
		foreach (string text5 in array)
		{
			if (!dictionary.ContainsKey(text5))
			{
				throw Bad("Missing actor section: " + text5);
			}
		}
		array = new string[4] { "[real]", "[virtual red]", "[virtual blue]", "[virtual green]" };
		foreach (string text6 in array)
		{
			if (!dictionary2.ContainsKey(text6))
			{
				throw Bad("Missing odd section: " + text6);
			}
		}
		if (!flag2)
		{
			throw Bad("Missing compass section");
		}
		return new Floor(number, dictionary, dictionary2, list3.ToArray());
	}

	public static void ValidateOptions(Floor floor, PvfWeiyangOddCatalog odd, PvfWeiyangCompassCatalog compass)
	{
		foreach (OddPool value2 in floor.Odds.Values)
		{
			OddBand[] bands = value2.Bands;
			foreach (OddBand oddBand in bands)
			{
				IReadOnlyDictionary<byte, PvfWeiyangOddCatalog.Rule> readOnlyDictionary = ((value2.Kind == "[real]") ? odd.Real : odd.Virtual);
				PvfWeiyangOddCatalog.Mount mount = value2.Kind switch
				{
					"[real]" => PvfWeiyangOddCatalog.Mount.Real, 
					"[virtual blue]" => PvfWeiyangOddCatalog.Mount.Blue, 
					"[virtual green]" => PvfWeiyangOddCatalog.Mount.Green, 
					_ => PvfWeiyangOddCatalog.Mount.Red, 
				};
				if (!readOnlyDictionary.TryGetValue(oddBand.Option, out var value) || value.Name != oddBand.Name || value.Color != mount || oddBand.Minimum < value.Minimum || oddBand.Maximum > value.Maximum)
				{
					throw Bad($"Floor {floor.Number}: odd option {oddBand.Name} disagrees with odddata");
				}
			}
		}
		foreach (CompassChoice item in floor.Compasses.SelectMany((CompassGroup g) => g.Choices))
		{
			if (!compass.Rules.ContainsKey(item.Option))
			{
				throw Bad($"Floor {floor.Number}: unknown compass option {item.Option}");
			}
		}
	}

	private static string Close(string tag)
	{
		return "[/" + tag.Substring(1);
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Weiyang rewards: " + reason);
	}
}
