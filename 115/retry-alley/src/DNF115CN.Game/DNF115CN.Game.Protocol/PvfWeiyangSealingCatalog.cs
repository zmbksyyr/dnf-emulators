using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangSealingCatalog
{
	public sealed record Cost(uint Item, int Count);

	private readonly PvfWeiyangOddCatalog _odd;

	private readonly Dictionary<(bool Real, int Grade), Cost> _grades = new Dictionary<(bool, int), Cost>();

	private readonly Dictionary<(bool Real, byte Option), Cost> _exceptions = new Dictionary<(bool, byte), Cost>();

	public int GradeRuleCount => _grades.Count;

	public int ExceptionRuleCount => _exceptions.Count;

	public uint[] Materials => _grades.Values.Select((Cost c) => c.Item).Distinct().Order()
		.ToArray();

	public PvfWeiyangSealingCatalog(PvfWeiyangCatalog catalog)
		: this(catalog.Rule("miangdevilpalacesealingdata.etc").GetProperty("tokens"), new PvfWeiyangOddCatalog(catalog.Rule("odddata.etc").GetProperty("tokens")))
	{
	}

	public PvfWeiyangSealingCatalog(JsonElement tokens, PvfWeiyangOddCatalog odd)
	{
		_odd = odd;
		int num = odd.GradeDivisions ?? throw Bad("Missing odd grade divisions");
		JsonElement[] rows = tokens.EnumerateArray().ToArray();
		int cursor = 0;
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		for (; cursor < rows.Length; cursor++)
		{
			string text = Text(3);
			bool flag = text == "[odd sealing exception cost info]";
			if ((!flag && text != "[odd sealing cost info]") || !hashSet.Add(text))
			{
				throw Bad("Invalid sealing section");
			}
			string text2 = (flag ? "cost by option type" : "cost by grade");
			string tag = "[/" + text.Substring(1);
			while (!Is(tag))
			{
				if (Text(3) != "[" + text2 + "]")
				{
					throw Bad("Invalid cost group");
				}
				string text3 = Text(6);
				bool flag2;
				if (!(text3 == "odd real"))
				{
					if (!(text3 == "odd virtual"))
					{
						throw Bad("Invalid odd kind");
					}
					flag2 = false;
				}
				else
				{
					flag2 = true;
				}
				bool item = flag2;
				int num2 = Number();
				if (num2 <= 0)
				{
					throw Bad("Invalid material");
				}
				while (!Is("[/" + text2 + "]"))
				{
					byte value = 0;
					int num3 = 0;
					if (flag)
					{
						string key = Text(6);
						if (!Cn115WeiyangOptionCodes.ByName.TryGetValue(key, out value))
						{
							throw Bad("Unknown exception option");
						}
					}
					else
					{
						num3 = Number();
						if (num3 < 1 || num3 > num)
						{
							throw Bad("Invalid cost grade");
						}
					}
					int num4 = Number();
					if (num4 < 0)
					{
						throw Bad("Negative material cost");
					}
					Cost value2 = new Cost((uint)num2, num4);
					if (flag ? (!_exceptions.TryAdd((item, value), value2)) : (!_grades.TryAdd((item, num3), value2)))
					{
						throw Bad("Repeated cost rule");
					}
				}
				cursor++;
			}
		}
		bool[] array = new bool[2] { true, false };
		foreach (bool real in array)
		{
			for (int j = 1; j <= num; j++)
			{
				if (!_grades.ContainsKey((real, j)))
				{
					throw Bad("Incomplete grade costs");
				}
			}
			if ((from p in _grades
				where p.Key.Real == real
				select p.Value.Item).Concat(from p in _exceptions
				where p.Key.Real == real
				select p.Value.Item).Distinct().Count() != 1)
			{
				throw Bad("Inconsistent sealing material");
			}
		}
		bool Is(string text4)
		{
			if (cursor < rows.Length && rows[cursor][0].GetInt32() == 3)
			{
				return rows[cursor][1].GetString() == text4;
			}
			return false;
		}
		int Number()
		{
			if (cursor >= rows.Length || rows[cursor][0].GetInt32() != 0 || !rows[cursor++][1].TryGetInt32(out var value3))
			{
				throw Bad("Expected integer token");
			}
			return value3;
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

	public Cost Quote(ReadOnlySpan<byte> core, bool real)
	{
		uint num = 0u;
		int num2 = 0;
		WeiyangOddCn115.Option[] array = WeiyangOddCn115.Read(core, real);
		foreach (WeiyangOddCn115.Option option in array)
		{
			if (option.Id != 0)
			{
				if (!(real ? _odd.Real : _odd.Virtual).ContainsKey(option.Id))
				{
					throw Bad("Unknown instance option");
				}
				if (!_exceptions.TryGetValue((real, option.Id), out Cost value) && !_grades.TryGetValue((real, _odd.Grade(option.Id, option.Value, real)), out value))
				{
					throw Bad("Unquoted instance value");
				}
				num = value.Item;
				num2 = checked(num2 + value.Count);
			}
		}
		if (num == 0)
		{
			throw Bad("Empty instance has no sealing quote");
		}
		return new Cost(num, num2);
	}

	private static InvalidDataException Bad(string message)
	{
		return new InvalidDataException("Weiyang sealing: " + message);
	}
}
