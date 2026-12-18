using System.Collections.Generic;

using System.Text.RegularExpressions;



namespace PvfLib;



public static class ScriptValueTokenizer

{

	private static readonly Regex TokenPattern = new Regex("`([^`]*)`|\\S+", RegexOptions.Compiled | RegexOptions.CultureInvariant);



	public static List<string> Tokenize(string value)

	{

		List<string> list = new List<string>();

		if (string.IsNullOrWhiteSpace(value))

		{

			return list;

		}

		foreach (Match item in TokenPattern.Matches(value))

		{

			list.Add(item.Groups[1].Success ? item.Groups[1].Value : item.Value);

		}

		return list;

	}

}

