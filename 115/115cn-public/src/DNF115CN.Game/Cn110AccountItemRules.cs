using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public static class Cn110AccountItemRules
{
	public sealed record Toy(byte Kind, uint Form, int Seconds);

	public sealed record Scale(int Percent, int Milliseconds, bool Unlimited);

	public static JsonElement[] Values(PvfContentRecord item, string name)
	{
		if (!item.Sections.TryGetProperty(name, out var value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("Ambiguous item field " + name);
		}
		return value[0].EnumerateArray().ToArray();
	}

	public static string[] Strings(PvfContentRecord item, string name)
	{
		JsonElement[] source = Values(item, name);
		if (source.Any((JsonElement c) => c.ValueKind != JsonValueKind.String))
		{
			throw new InvalidDataException("Non-text item restriction " + name);
		}
		return source.Select((JsonElement c) => c.GetString()).ToArray();
	}

	public static string[] AllStrings(PvfContentRecord item, string name)
	{
		if (!item.Sections.TryGetProperty(name, out var value))
		{
			return Array.Empty<string>();
		}
		if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
		{
			throw new InvalidDataException("Ambiguous item field " + name);
		}
		List<string> list = new List<string>();
		foreach (JsonElement item2 in value.EnumerateArray())
		{
			if (item2.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Ambiguous item field " + name);
			}
			foreach (JsonElement item3 in item2.EnumerateArray())
			{
				if (item3.ValueKind != JsonValueKind.String)
				{
					throw new InvalidDataException("Non-text item restriction " + name);
				}
				list.Add(item3.GetString());
			}
		}
		return list.ToArray();
	}

	public static int Number(JsonElement cell)
	{
		if (cell.ValueKind != JsonValueKind.Number || !cell.TryGetInt32(out var value))
		{
			throw new InvalidDataException("Invalid integer item field");
		}
		return value;
	}

	public static ushort Mood(PvfContentRecord item, bool permanent = false)
	{
		JsonElement[] array = Values(item, "[action type]");
		if (array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[use emotion expression]")
		{
			throw new InvalidDataException("Not a mood unlock item");
		}
		int num = Number(array[1]);
		JsonElement[] array2 = Values(item, "[action expiration info]");
		bool flag = array2.Length == 0 || (array2.Length == 1 && array2[0].ValueKind == JsonValueKind.String && array2[0].GetString() == "[unlimit]");
		bool flag2;
		if ((!flag & permanent) && array2.Length == 2 && array2[0].ValueKind == JsonValueKind.String)
		{
			string text = array2[0].GetString();
			flag2 = ((text == "[period]") ? (array2[1].ValueKind == JsonValueKind.Number && array2[1].TryGetInt32(out var value) && value > 0) : (text == "[date]" && array2[1].ValueKind == JsonValueKind.String && DateTime.TryParseExact(array2[1].GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _)));
			flag = flag2;
		}
		flag2 = ((num < 1 || num > 65535) ? true : false);
		if (flag2 || Strings(item, "[action target]").Any((string v) => v != "[account]") || !flag)
		{
			throw new InvalidDataException("Unsupported mood ownership or duration");
		}
		return (ushort)num;
	}

	public static Toy[] Toys(PvfContentRecord item)
	{
		if (!Strings(item, "[action type]").SequenceEqual(new ReadOnlySpan<string>(new string[1] { "[disguise skin]" })))
		{
			throw new InvalidDataException("Not a collectible disguise toy");
		}
		string type = PvfStackableInventoryRules.Read(item).Type;
		string[] array = Strings(item, "[string data]");
		JsonElement[] array2 = Values(item, "[int data]");
		bool flag = ((type == "[disguise]" || type == "[random disguise]") ? true : false);
		if (!flag || array.Length == 0 || array2.Length == 0 || array2.Length % 2 != 0 || (array.Length > 1 && array2.Length != array.Length * 2) || (type == "[disguise]" && array.Length != 1))
		{
			throw new InvalidDataException("Invalid disguise toy forms");
		}
		int num = array2.Length / 2;
		Toy[] array3 = new Toy[num];
		for (int i = 0; i < num; i++)
		{
			string text = ((array.Length == 1) ? array[0] : array[i]);
			int num2 = Number(array2[i * 2]);
			int num3 = Number(array2[i * 2 + 1]);
			byte kind = text switch
			{
				"npc" => (byte)1, 
				"monster" => (byte)2, 
				"creature" => (byte)3, 
				_ => throw new InvalidDataException("Invalid disguise toy kind '" + text + "'"), 
			};
			flag = num2 <= 0;
			if (!flag)
			{
				bool flag2 = ((num3 < 1 || num3 > 2147483) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid disguise toy identity or lifetime");
			}
			array3[i] = new Toy(kind, (uint)num2, num3);
		}
		return array3;
	}

	public static Scale? CharacterScale(PvfContentRecord item)
	{
		if (PvfStackableInventoryRules.Read(item).Type != "[scale effect]")
		{
			return null;
		}
		JsonElement[] array = Values(item, "[int data]");
		JsonElement[] array2 = Values(item, "[unlimited waste]");
		if (array.Length != 2 || array2.Length > 1)
		{
			throw new InvalidDataException("Invalid scale-effect parameters");
		}
		int num = Number(array[0]);
		int num2 = Number(array[1]);
		int num3 = ((array2.Length != 0) ? Number(array2[0]) : 0);
		bool flag = num <= 0;
		if (!flag)
		{
			bool flag2 = ((num2 < 1 || num2 > 2147483) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((num3 < 0 || num3 > 1) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new InvalidDataException("Invalid scale-effect size, duration or unlimited marker");
		}
		return new Scale(num, checked(num2 * 1000), num3 == 1);
	}

	public static void CreatureScale(PvfContentRecord item)
	{
		JsonElement[] array = Values(item, "[action type]");
		if (array.Length != 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[creature effect]" || Number(array[1]) <= 0)
		{
			throw new InvalidDataException("Unsupported creature-scale effect");
		}
	}

	public static DisguiseCn115.Request ParseDisguise(ReadOnlySpan<byte> body)
	{
		bool flag = body.Length != 16;
		bool flag2;
		if (!flag)
		{
			byte b = body[0];
			flag2 = (uint)(b - 1) <= 2u;
			flag = !flag2;
		}
		if (flag || body.Slice(9).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid disguise activation");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5));
		flag = ((num == 0 || num == uint.MaxValue) ? true : false);
		flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((num2 == 0 || num2 == uint.MaxValue) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Empty disguise identity");
		}
		return new DisguiseCn115.Request(body[0], num, num2);
	}

	public static byte[] DisguiseTail(byte[] tail, byte kind, uint form)
	{
		int num = 68 + CreatureWorldCn115.VariableOffset(tail);
		byte[] array = tail.ToArray();
		array[num] = (byte)((form != 0) ? kind : 0);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 1), form);
		return array;
	}

	public static byte[] MoodTail(byte[] tail, ushort mood)
	{
		int start = 103 + CreatureWorldCn115.VariableOffset(tail);
		if (BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(start)) == mood)
		{
			return tail;
		}
		byte[] array = tail.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(start), mood);
		return array;
	}

	public static byte[] Owned(byte page, uint[] character, uint[] account, byte[] trailer)
	{
		bool flag = ((page == 5 || page == 9) ? true : false);
		if (!flag || trailer.Length != 5 || character.Length > 65535 || account.Length > 65535 || (page == 5 && character.Length != 0))
		{
			throw new InvalidDataException("Invalid cosmetic collection");
		}
		byte[] array = new byte[(5 + 8 * (character.Length + account.Length) + trailer.Length + 7) & -8];
		array[0] = page;
		int num = 1;
		uint[][] array2 = new uint[2][] { character, account };
		foreach (uint[] array3 in array2)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), (ushort)array3.Length);
			num += 2;
			uint[] array4 = array3;
			foreach (uint value in array4)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), value);
				num += 8;
			}
		}
		trailer.CopyTo(array, num);
		return array;
	}
}
