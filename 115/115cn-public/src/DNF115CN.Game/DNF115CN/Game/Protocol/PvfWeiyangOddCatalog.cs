using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangOddCatalog
{
	public enum Mount
	{
		Real,
		Red,
		Blue,
		Green
	}

	public sealed record Rule(byte Id, string Name, Mount Color, int Minimum, int Maximum, int MinimumPower, int MaximumPower, int EffectScale, JsonElement[] UnverifiedFields);

	public IReadOnlyDictionary<byte, Rule> Real { get; }

	public IReadOnlyDictionary<byte, Rule> Virtual { get; }

	public int? GradeDivisions { get; }

	public PvfWeiyangOddCatalog(JsonElement tokens)
	{
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		int num = Array.FindIndex(rows, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[odd power separation]");
		if (num >= 0)
		{
			bool flag = num + 1 >= rows.Length || rows[num + 1][0].GetInt32() != 0;
			if (!flag)
			{
				int @int = rows[num + 1][1].GetInt32();
				flag = ((@int < 1 || @int > 256) ? true : false);
			}
			if (flag)
			{
				throw Bad("Invalid grade divisions");
			}
			GradeDivisions = rows[num + 1][1].GetInt32();
		}
		Real = Read("real", real: true);
		Virtual = Read("virtual", real: false);
		IReadOnlyDictionary<byte, Rule> Read(string section, bool real)
		{
			int num2 = Array.FindIndex(rows, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[" + section + " odd data]");
			int num3 = Array.FindIndex(rows, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/" + section + " odd data]");
			if (num2 < 0 || num3 <= num2 || (num3 - num2 - 1) % 10 != 0)
			{
				throw Bad("Incomplete " + section + " table");
			}
			Dictionary<byte, Rule> dictionary = new Dictionary<byte, Rule>();
			int num4 = num2 + 1;
			while (num4 < num3)
			{
				JsonElement[] array = (from t in rows.AsSpan(num4, 10).ToArray()
					select t[1]).ToArray();
				string text = array[0].GetString();
				if (!Cn115WeiyangOptionCodes.ByName.TryGetValue(text, out var value))
				{
					throw Bad("Unverified option name: " + text);
				}
				Mount mount = Mounting(array[1].GetString()) ?? throw Bad("Unknown option color");
				Rule rule = new Rule(value, text, mount, array[2].GetInt32(), array[3].GetInt32(), array[4].GetInt32(), array[5].GetInt32(), array[6].GetInt32(), array[7..].Select((JsonElement v) => v.Clone()).ToArray());
				bool num5;
				if (mount == Mount.Real == real && rule.Minimum <= rule.Maximum && rule.MinimumPower >= 0 && rule.MaximumPower >= 0)
				{
					if (!real)
					{
						if (rule.Minimum >= 0)
						{
							num5 = rule.Maximum > 255;
							goto IL_020d;
						}
					}
					else if (rule.Minimum >= -128)
					{
						num5 = rule.Maximum > 127;
						goto IL_020d;
					}
				}
				goto IL_021b;
				IL_020d:
				if (!num5 && dictionary.TryAdd(value, rule))
				{
					num4 += 10;
					continue;
				}
				goto IL_021b;
				IL_021b:
				throw Bad("Invalid or duplicate odd rule");
			}
			return dictionary;
		}
	}

	public int Power(ReadOnlySpan<byte> core)
	{
		int num = 0;
		WeiyangOddCn115.Option[] array = WeiyangOddCn115.Read(core, real: false);
		foreach (WeiyangOddCn115.Option option in array)
		{
			if (Virtual.TryGetValue(option.Id, out Rule value))
			{
				num = checked(num + Power(value, option.Value));
			}
		}
		return num;
	}

	public static int Power(Rule rule, int value)
	{
		int num = ((value > 0) ? rule.Maximum : Math.Abs(rule.Minimum));
		int num2 = ((value > 0) ? rule.MaximumPower : rule.MinimumPower);
		int num3 = Math.Abs(value);
		int num4 = ((num3 >= num) ? num2 : ((num3 > 0) ? ((int)((float)num2 * (float)num3 / (float)num)) : 0));
		if (num4 != 0)
		{
			return num4;
		}
		return 1;
	}

	public int Grade(byte id, int value, bool real)
	{
		int divisions = GradeDivisions ?? throw Bad("Missing grade divisions");
		if (!(real ? Real : Virtual).TryGetValue(id, out Rule value2))
		{
			return 0;
		}
		return Grade(value2, value, divisions);
	}

	public static int Grade(Rule rule, int value, int divisions)
	{
		if ((divisions < 1 || divisions > 256) ? true : false)
		{
			throw Bad("Invalid grade divisions");
		}
		int result = 0;
		int num = rule.Minimum;
		int num2 = ((rule.Minimum < 0) ? ((rule.Maximum - rule.Minimum) / divisions) : 0);
		if (rule.Minimum < 0 && num2 <= 0)
		{
			throw Bad("Non-progressing native grade ranges");
		}
		for (int i = 1; i <= divisions; i++)
		{
			int num3;
			if (rule.Minimum < 0)
			{
				if (num > rule.Maximum)
				{
					break;
				}
				if (num == 0)
				{
					num = 1;
				}
				num3 = num + num2 - 1;
			}
			else if (rule.Minimum == rule.Maximum)
			{
				num = rule.Minimum;
				num3 = rule.Maximum;
			}
			else
			{
				num = (i - 1) * rule.Maximum / divisions + rule.Minimum;
				num3 = i * rule.Maximum / divisions;
			}
			if (value >= num && value <= num3)
			{
				result = i;
			}
			if (rule.Minimum < 0)
			{
				num += num2;
			}
		}
		return result;
	}

	public static Mount? Mounting(string? name)
	{
		return name switch
		{
			"[real]" => (Mount?)Mount.Real, 
			"[virtual_red]" => Mount.Red, 
			"[virtual_blue]" => Mount.Blue, 
			"[virtual_green]" => Mount.Green, 
			_ => null, 
		};
	}

	public static (short First, short Last) WornRange(Mount type)
	{
		return type switch
		{
			Mount.Real => (First: (short)200, Last: (short)200), 
			Mount.Red => (First: (short)201, Last: (short)203), 
			Mount.Blue => (First: (short)204, Last: (short)206), 
			Mount.Green => (First: (short)207, Last: (short)208), 
			_ => throw new ArgumentOutOfRangeException("type"), 
		};
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang odd: " + message);
	}
}
