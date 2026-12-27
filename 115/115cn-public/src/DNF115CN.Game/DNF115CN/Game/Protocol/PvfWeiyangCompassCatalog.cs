using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangCompassCatalog
{
	public sealed record Effect(string Kind, int Value, int Parameter);

	public sealed record Rule(byte Id, Effect[] Effects, int Tooltip);

	public IReadOnlyDictionary<byte, Rule> Rules { get; }

	public PvfWeiyangCompassCatalog(JsonElement tokens)
	{
		JsonElement[] values = (from t in tokens.EnumerateArray()
			select t[1]).ToArray();
		int i = 0;
		Dictionary<byte, Rule> dictionary = new Dictionary<byte, Rule>();
		while (i < values.Length)
		{
			byte b = checked((byte)Number());
			string text = Text();
			List<Effect> list = new List<Effect>();
			if (text == "Multi")
			{
				int num = Number();
				if ((num < 1 || num > 32) ? true : false)
				{
					throw Bad("Invalid composite effect count");
				}
				for (int num2 = 0; num2 < num; num2++)
				{
					list.Add(new Effect(Text(), Number(), Number()));
				}
			}
			else
			{
				list.Add(new Effect(text, Number(), Number()));
			}
			if (!dictionary.TryAdd(b, new Rule(b, list.ToArray(), Number())))
			{
				throw Bad("Duplicate effect ID");
			}
			int Number()
			{
				if (i >= values.Length)
				{
					throw Bad("Truncated effect");
				}
				return values[i++].GetInt32();
			}
			string Text()
			{
				if (i >= values.Length)
				{
					throw Bad("Truncated effect name");
				}
				return values[i++].GetString();
			}
		}
		Rules = dictionary;
	}

	public Effect[] Effects(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw Bad("Expected complete compass instance");
		}
		List<Effect> list = new List<Effect>();
		ReadOnlySpan<byte> readOnlySpan = core.Slice(128, 8);
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			if (b != 0 && Rules.TryGetValue(b, out Rule value))
			{
				list.AddRange(value.Effects);
			}
		}
		return list.ToArray();
	}

	public static string? VillainPath(string kind)
	{
		return kind switch
		{
			"AddVillainFirst" => "villainfirst/villainfirst.mob", 
			"AddVillainSecond" => "villainsecond/villainsecond.mob", 
			"AddVillainThrid" => "villainthird/villainthird.mob", 
			"AddVillainFourth" => "villainfourth/villainfourth.mob", 
			_ => null, 
		};
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Weiyang compass: " + reason);
	}
}
