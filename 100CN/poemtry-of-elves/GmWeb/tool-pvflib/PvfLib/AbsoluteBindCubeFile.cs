using System.Collections.Generic;

using System.Text.RegularExpressions;



namespace PvfLib;



public sealed class AbsoluteBindCubeFile

{

	public Dictionary<int, Dictionary<string, Dictionary<string, int>>> Cubes { get; } = new Dictionary<int, Dictionary<string, Dictionary<string, int>>>();



	public static AbsoluteBindCubeFile Parse(string content)

	{

		AbsoluteBindCubeFile absoluteBindCubeFile = new AbsoluteBindCubeFile();

		if (string.IsNullOrEmpty(content))

		{

			return absoluteBindCubeFile;

		}

		foreach (Match item in Regex.Matches(content, "\\[absolute bind cube\\]\\s*(\\d+)\\s*\\[absolute bind plus rare\\](.*?)\\[/absolute bind plus rare\\]", RegexOptions.Singleline))

		{

			if (int.TryParse(item.Groups[1].Value, out var result))

			{

				absoluteBindCubeFile.Cubes[result] = A(item.Groups[2].Value);

			}

		}

		return absoluteBindCubeFile;

	}



	private static Dictionary<string, Dictionary<string, int>> A(string P_0)

	{

		Dictionary<string, Dictionary<string, int>> dictionary = new Dictionary<string, Dictionary<string, int>>();

		Dictionary<string, int> dictionary2 = null;

		string text = null;

		foreach (Match item in Regex.Matches(P_0, "`([^`]*)`|(\\d+)"))

		{

			if (item.Groups[1].Success)

			{

				string text2 = item.Groups[1].Value.Trim();

				if (text2.StartsWith("[") && text2.EndsWith("]"))

				{

					dictionary2 = (dictionary[text2] = new Dictionary<string, int>());

					text = null;

				}

				else

				{

					text = text2;

				}

			}

			else if (item.Groups[2].Success && dictionary2 != null && text != null)

			{

				if (int.TryParse(item.Groups[2].Value, out var result))

				{

					dictionary2[text] = result;

				}

				text = null;

			}

		}

		return dictionary;

	}

}

