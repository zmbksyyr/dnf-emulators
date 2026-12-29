using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangFusionCatalog
{
	public int[] TradeRawWeights { get; }

	public byte[] SingleAdditionalOptions { get; }

	public byte[] PartyAdditionalOptions { get; }

	public IReadOnlyDictionary<string, int> RarityRawWeights { get; }

	public uint[] MaterialItems { get; }

	public PvfWeiyangFusionCatalog(PvfWeiyangCatalog catalog)
		: this(catalog.Rule("miangdevilpalacecompounddata.etc").GetProperty("tokens"))
	{
	}

	public PvfWeiyangFusionCatalog(JsonElement tokens)
	{
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		JsonElement[] rows2 = Section(rows, "[compass trade type fusion]", "[/compass trade type fusion]");
		TradeRawWeights = Numbers(Section(rows2, "[rate info]", "[/rate info]"));
		if (TradeRawWeights.Length != 3 || TradeRawWeights.Any((int n) => n < 0))
		{
			throw Bad("Invalid trade weights");
		}
		JsonElement[] real = Section(rows, "[compass real odd fusion info]", "[/compass real odd fusion info]");
		SingleAdditionalOptions = Options("single additional option list");
		PartyAdditionalOptions = Options("party additional option list");
		JsonElement[] array = Section(real, "[fusion rate info]", "[/fusion rate info]", allowRepeatedClosing: true);
		if (array.Length % 2 != 0)
		{
			throw Bad("Incomplete rarity weights");
		}
		Dictionary<string, int> dictionary = new Dictionary<string, int>(StringComparer.Ordinal);
		for (int num = 0; num < array.Length; num += 2)
		{
			if (array[num][0].GetInt32() != 6 || array[num + 1][0].GetInt32() != 0)
			{
				throw Bad("Invalid rarity token");
			}
			string text = array[num][1].GetString() ?? throw Bad("Missing rarity");
			int @int = array[num + 1][1].GetInt32();
			bool flag;
			switch (text)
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
			if (!flag || @int < 0 || !dictionary.TryAdd(text, @int))
			{
				throw Bad("Invalid or repeated rarity weight");
			}
		}
		if (dictionary.Count != 4)
		{
			throw Bad("Incomplete rarity table");
		}
		RarityRawWeights = dictionary;
		int[] array2 = Numbers(Section(real, "[fusion material index]", "[/fusion material index]"));
		if (array2.Length == 0 || array2.Any((int n) => n <= 0) || array2.Distinct().Count() != array2.Length)
		{
			throw Bad("Invalid fusion materials");
		}
		MaterialItems = array2.Select((int n) => (uint)n).ToArray();
		byte[] Options(string tag)
		{
			int[] array3 = Numbers(Section(real, "[" + tag + "]", "[/" + tag + "]"));
			if (array3.Length == 0 || array3.Any((int n) => (n < 1 || n > 255) ? true : false) || array3.Distinct().Count() != array3.Length)
			{
				throw Bad("Invalid additional option list");
			}
			return array3.Select((int n) => (byte)n).ToArray();
		}
	}

	public void ValidateNormalOptionMutation(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
	{
		if (before.Length != 8 || after.Length != 8)
		{
			throw Bad("Fusion requires two complete eight-option lists");
		}
		HashSet<byte> hashSet = SingleAdditionalOptions.Concat(PartyAdditionalOptions).ToHashSet();
		int[] oldCounts = new int[256];
		int[] newCounts = new int[256];
		ReadOnlySpan<byte> readOnlySpan = before;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			if (b != 0 && !hashSet.Contains(b))
			{
				oldCounts[b]++;
			}
		}
		ReadOnlySpan<byte> readOnlySpan2 = after;
		for (int i = 0; i < readOnlySpan2.Length; i++)
		{
			byte b2 = readOnlySpan2[i];
			if (b2 != 0 && !hashSet.Contains(b2))
			{
				newCounts[b2]++;
			}
		}
		if (oldCounts.Sum() != newCounts.Sum() || Enumerable.Range(1, 255).Sum((int id) => Math.Max(0, oldCounts[id] - newCounts[id])) > 1)
		{
			throw Bad("Fragment fusion must preserve the normal option count and reroll at most one property");
		}
	}

	private static JsonElement[] Section(JsonElement[] rows, string start, string end, bool allowRepeatedClosing = false)
	{
		int[] array = (from i in Enumerable.Range(0, rows.Length)
			where Tag(rows[i], start)
			select i).ToArray();
		int num = array.FirstOrDefault(-1);
		int num2 = Array.FindIndex(rows, Math.Max(0, num + 1), (JsonElement row) => Tag(row, end));
		if (((num2 < 0) & allowRepeatedClosing) && array.Length == 2)
		{
			num2 = array[1];
		}
		else if (array.Length != 1)
		{
			throw Bad("Repeated section: " + start);
		}
		if (num < 0 || num2 <= num)
		{
			throw Bad("Missing section: " + start);
		}
		return rows[(num + 1)..num2];
		static bool Tag(JsonElement row, string name)
		{
			if (row[0].GetInt32() == 3)
			{
				return row[1].GetString() == name;
			}
			return false;
		}
	}

	private static int[] Numbers(JsonElement[] rows)
	{
		if (rows.Any((JsonElement row) => row[0].GetInt32() != 0))
		{
			throw Bad("Expected integer token");
		}
		return rows.Select((JsonElement row) => row[1].GetInt32()).ToArray();
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang fusion: " + message);
	}
}
