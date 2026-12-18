using System.Text;

using System.Text.RegularExpressions;



namespace PvfLib;



public static class LstFormatter

{

	private static readonly Regex Pattern = new Regex("(\\d+)\\s+(`[^`]+`)", RegexOptions.Compiled);



	public static string Format(string input, int indentLevel = 0, int itemsPerLine = 1)

	{

		if (string.IsNullOrWhiteSpace(input))

		{

			return string.Empty;

		}

		input = input.Trim();

		MatchCollection matchCollection = Pattern.Matches(input);

		if (matchCollection.Count == 0)

		{

			return new string(' ', indentLevel * 4) + input;

		}

		string value = new string(' ', indentLevel * 4);

		int num = ((itemsPerLine > 0) ? itemsPerLine : ((matchCollection.Count <= 5) ? 1 : ((matchCollection.Count <= 15) ? 2 : 3)));

		StringBuilder stringBuilder = new StringBuilder();

		for (int i = 0; i < matchCollection.Count; i++)

		{

			if (i % num == 0)

			{

				if (i > 0)

				{

					stringBuilder.AppendLine();

				}

				stringBuilder.Append(value);

			}

			else

			{

				stringBuilder.Append("   ");

			}

			StringBuilder stringBuilder2 = stringBuilder;

			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(1, 2, stringBuilder2);

			handler.AppendFormatted(matchCollection[i].Groups[1].Value);

			handler.AppendLiteral(" ");

			handler.AppendFormatted(matchCollection[i].Groups[2].Value);

			stringBuilder2.Append(ref handler);

		}

		return stringBuilder.ToString();

	}

}

