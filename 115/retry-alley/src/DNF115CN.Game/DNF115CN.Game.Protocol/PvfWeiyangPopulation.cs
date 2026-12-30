using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfWeiyangPopulation(int CommonCount, int FollowerCount, int[] Common, int[] Followers, (int X, int Y)[] Altars, bool UseCharacterLevel)
{
	public int CommonCountFor(ReadOnlySpan<byte> compass)
	{
		if (CommonCount != 0)
		{
			if (compass.Length != 212)
			{
				throw Bad("Incomplete compass");
			}
			return Math.Max(CommonCount, compass[137]);
		}
		return 0;
	}

	public static PvfWeiyangPopulation Read(JsonElement document)
	{
		JsonElement[] tokens = document.EnumerateArray().ToArray();
		JsonElement[] array = Block(tokens, "[miang devil palace monster count]");
		JsonElement[] array2 = Block(tokens, "[miang devil palace monster list]");
		if (array == null != (array2 == null))
		{
			throw Bad("Population count/list must be authored together");
		}
		JsonElement[] array3 = Block(tokens, "[miang devil palace alter map list]") ?? Array.Empty<JsonElement>();
		if (array3.Length % 2 != 0 || array3.Any((JsonElement t) => t[0].GetInt32() != 0))
		{
			throw Bad("Incomplete altar coordinates");
		}
		(int, int)[] array4 = (from p in array3.Chunk(2)
			select (p[0][1].GetInt32(), p[1][1].GetInt32())).ToArray();
		if (array4.Any(delegate((int, int) p)
		{
			int item = p.Item1;
			bool flag4 = ((item < 0 || item > 255) ? true : false);
			bool flag5 = flag4;
			if (!flag5)
			{
				int item2 = p.Item2;
				bool flag6 = ((item2 < 0 || item2 > 255) ? true : false);
				flag5 = flag6;
			}
			return flag5;
		}) || array4.Distinct().Count() != array4.Length)
		{
			throw Bad("Invalid or duplicate altar cell");
		}
		int num = Scalar(PvfDocuments.Sections(document), "[mob level charac level replace flag]", 0);
		if ((uint)num > 1u)
		{
			throw Bad("Unknown monster-level replacement rule");
		}
		if (array == null)
		{
			return new PvfWeiyangPopulation(0, 0, Array.Empty<int>(), Array.Empty<int>(), array4, num == 1);
		}
		JsonElement fields = PvfDocuments.Sections(JsonSerializer.SerializeToElement(array));
		JsonElement listFields = PvfDocuments.Sections(JsonSerializer.SerializeToElement(array2));
		int num2 = ((array.Length != 0) ? Scalar(fields, "[common]") : 0);
		int num3 = ((array.Length != 0) ? Scalar(fields, "[follower]") : 0);
		int[] array5 = Codes("[common]");
		int[] array6 = Codes("[follower]");
		bool flag = ((num2 < 0 || num2 > 255) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((num3 < 0 || num3 > 255) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || (num2 > 0 && array5.Length == 0) || (num3 > 0 && array6.Length == 0) || array5.Distinct().Count() != array5.Length || array6.Distinct().Count() != array6.Length)
		{
			throw Bad("Invalid monster population");
		}
		return new PvfWeiyangPopulation(num2, num3, array5, array6, array4, num == 1);
		int[] Codes(string tag)
		{
			if (!listFields.TryGetProperty(tag, out var value))
			{
				return Array.Empty<int>();
			}
			return value.EnumerateArray().Select(delegate(JsonElement row)
			{
				if (row.GetArrayLength() != 1 || row[0].GetInt32() <= 0)
				{
					throw Bad("Invalid monster identifier");
				}
				return row[0].GetInt32();
			}).ToArray();
		}
	}

	public int MonsterLevel(int characterLevel, int basisLevel)
	{
		int num = (UseCharacterLevel ? characterLevel : basisLevel);
		if (num < 1 || num > 255)
		{
			throw Bad("Monster level exceeds CN115 field");
		}
		return num;
	}

	private static JsonElement[]? Block(JsonElement[] tokens, string tag)
	{
		int num = -1;
		int num2 = -1;
		string text = "[/" + tag.Substring(1);
		for (int i = 0; i < tokens.Length; i++)
		{
			if (tokens[i][0].GetInt32() != 3)
			{
				continue;
			}
			string? text2 = tokens[i][1].GetString();
			if (text2 == tag)
			{
				if (num >= 0)
				{
					throw Bad("Repeated population block");
				}
				num = i;
			}
			if (text2 == text)
			{
				if (num < 0 || num2 >= 0)
				{
					throw Bad("Unmatched population close");
				}
				num2 = i;
			}
		}
		if (num < 0)
		{
			return null;
		}
		if (num2 <= num)
		{
			throw Bad("Unclosed population block");
		}
		return tokens[(num + 1)..num2];
	}

	private static int Scalar(JsonElement fields, string tag, int? absent = null)
	{
		if (!fields.TryGetProperty(tag, out var value))
		{
			return absent ?? throw Bad("Missing " + tag);
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1)
		{
			throw Bad("Ambiguous " + tag);
		}
		return value[0][0].GetInt32();
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang population: " + message);
	}
}
