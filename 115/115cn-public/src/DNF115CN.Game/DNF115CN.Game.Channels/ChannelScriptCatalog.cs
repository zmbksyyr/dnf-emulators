using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.RegularExpressions.Generated;

namespace DNF115CN.Game.Channels;

public sealed class ChannelScriptCatalog
{
	public sealed record Entry(int Type, string Dungeon);

	private readonly Dictionary<(int Server, int Channel), Entry> entries = new Dictionary<(int, int), Entry>();

	private readonly Dictionary<int, int> twins = new Dictionary<int, int>();

	public ChannelScriptCatalog(string script)
	{
		int? num = null;
		string[] array = script.Replace("\r\n", "\n").Split('\n');
		foreach (string text in array)
		{
			Match match = ServerLine().Match(text);
			if (match.Success)
			{
				num = Number(match, 1);
				continue;
			}
			if (text.Trim() == "[/server]")
			{
				num = null;
				continue;
			}
			Match match2 = TwinLine().Match(text);
			if (match2.Success)
			{
				if (!twins.TryAdd(Number(match2, 1), Number(match2, 2)))
				{
					throw new InvalidDataException("Duplicate channel alias");
				}
			}
			else
			{
				if (!num.HasValue)
				{
					continue;
				}
				int valueOrDefault = num.GetValueOrDefault();
				Match match3 = ChannelLine().Match(text);
				if (!match3.Success)
				{
					if (text.Trim().Length != 0 && !text.TrimStart().StartsWith("//", StringComparison.Ordinal))
					{
						throw new InvalidDataException("Unrecognized CN channel row");
					}
				}
				else if (!entries.TryAdd((valueOrDefault, Number(match3, 1)), new Entry(Number(match3, 2), match3.Groups[3].Value)))
				{
					throw new InvalidDataException("Duplicate channel identity");
				}
			}
		}
		foreach (int key in twins.Keys)
		{
			Resolve(key);
		}
	}

	public Entry? Find(int server, int channel)
	{
		return entries.GetValueOrDefault((Resolve(server), channel));
	}

	private int Resolve(int server)
	{
		HashSet<int> hashSet = new HashSet<int>();
		int value;
		while (twins.TryGetValue(server, out value))
		{
			if (!hashSet.Add(server) || entries.Keys.Any(((int Server, int Channel) k) => k.Server == server))
			{
				throw new InvalidDataException("Ambiguous or cyclic channel alias");
			}
			server = value;
		}
		return server;
	}

	private static int Number(Match row, int group)
	{
		return int.Parse(row.Groups[group].Value, CultureInfo.InvariantCulture);
	}

	[GeneratedRegex("^\\s*\\[server\\]\\s+(\\d+)\\s*$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex ServerLine()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ServerLine_0.Instance;
	}

	[GeneratedRegex("^\\s*\\[twins\\]\\s+(\\d+)\\s+(\\d+)\\s*$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex TwinLine()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__TwinLine_1.Instance;
	}

	[GeneratedRegex("^\\s*(\\d+)\\s+`[^`]*`\\s+(\\d+)\\s+`(\\[[^`]+\\])`(?:\\s|$)")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex ChannelLine()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__ChannelLine_2.Instance;
	}
}
