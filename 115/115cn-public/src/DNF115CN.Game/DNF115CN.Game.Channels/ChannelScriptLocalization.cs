using System;
using System.CodeDom.Compiler;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Text.RegularExpressions.Generated;

namespace DNF115CN.Game.Channels;

public static class ChannelScriptLocalization
{
	public static string Resolve(string script, Func<int, string, string?> lookup)
	{
		return Quoted().Replace(script, (Match match) =>
		{
			string value = match.Groups[1].Value;
			Match match2 = Reference().Match(value);
			string text = (match2.Success ? lookup(int.Parse(match2.Groups[1].Value, CultureInfo.InvariantCulture), Key(match2.Groups[2].Value)) : lookup(4, Key(value)));
			if (text == null)
			{
				return match.Value;
			}
			if (text.IndexOfAny(new char[4] { '`', '\r', '\n', '\0' }) >= 0)
			{
				throw new InvalidDataException("Invalid localized channel label");
			}
			return "`" + text + "`";
		});
		static string Key(string key)
		{
			if ((!(key == "chn_channel_info_92") && !(key == "chn_channel_info_93")) || 1 == 0)
			{
				return key;
			}
			return key.Replace("info_9", "info_09", StringComparison.Ordinal);
		}
	}

	[GeneratedRegex("`([^`]*)`")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex Quoted()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Quoted_3.Instance;
	}

	[GeneratedRegex("^<(\\d{1,4})::([^<>]+)>$")]
	[GeneratedCode("System.Text.RegularExpressions.Generator", "10.0.14.42308")]
	private static Regex Reference()
	{
		return _003CRegexGenerator_g_003EF93C81205327EEC2D7C0E433CA74A1C01C4BE022621FCF131B72E05783A35068E__Reference_4.Instance;
	}
}
