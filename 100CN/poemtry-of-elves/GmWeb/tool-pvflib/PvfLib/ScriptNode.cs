using System;

using System.Collections.Generic;

using System.Linq;

using System.Text;



namespace PvfLib;



public class ScriptNode

{

	public string Tag { get; set; }



	public int StartIndex { get; set; }



	public int EndIndex { get; set; }



	public int StartLineIndex { get; set; }



	public int EndLineIndex { get; set; }



	public bool HasEndTag { get; set; }



	public List<ScriptNode> Children { get; set; } = new List<ScriptNode>();



	public List<ScriptDataItem> DataItems { get; set; } = new List<ScriptDataItem>();



	public string GetContent(string fullText)

	{

		if (StartIndex < 0 || EndIndex <= StartIndex || EndIndex > fullText.Length)

		{

			return string.Empty;

		}

		return fullText.Substring(StartIndex, EndIndex - StartIndex);

	}



	public ScriptNode GetChild(string tag)

	{

		return Children.FirstOrDefault((ScriptNode P_0) => string.Equals(P_0.Tag, tag, StringComparison.OrdinalIgnoreCase));

	}



	public List<ScriptNode> GetChildren(string tag)

	{

		return Children.Where((ScriptNode P_0) => string.Equals(P_0.Tag, tag, StringComparison.OrdinalIgnoreCase)).ToList();

	}



	public string GetFirstDataContent(string fullText)

	{

		if (DataItems.Count <= 0)

		{

			return string.Empty;

		}

		return DataItems[0].GetContent(fullText).Trim();

	}



	public string FormatTree(string fullText, int indentLevel = 0, bool excludeRoot = false)

	{

		StringBuilder stringBuilder = new StringBuilder();

		if ((Tag == "ROOT") & excludeRoot)

		{

			foreach (ScriptNode child in Children)

			{

				stringBuilder.Append(child.FormatTree(fullText, indentLevel));

			}

			string value = new string(' ', indentLevel * 4);

			foreach (ScriptDataItem dataItem in DataItems)

			{

				string value2 = dataItem.GetContent(fullText).Trim();

				if (!string.IsNullOrWhiteSpace(value2))

				{

					StringBuilder stringBuilder2 = stringBuilder;

					StringBuilder stringBuilder3 = stringBuilder2;

					StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(0, 2, stringBuilder2);

					handler.AppendFormatted(value);

					handler.AppendFormatted(value2);

					stringBuilder3.AppendLine(ref handler);

				}

			}

		}

		else

		{

			string value3 = new string(' ', indentLevel * 4);

			string value4 = new string(' ', (indentLevel + 1) * 4);

			if (Tag != "DATA" && Tag != "ROOT")

			{

				StringBuilder stringBuilder2 = stringBuilder;

				StringBuilder stringBuilder4 = stringBuilder2;

				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(2, 2, stringBuilder2);

				handler.AppendFormatted(value3);

				handler.AppendLiteral("[");

				handler.AppendFormatted(Tag);

				handler.AppendLiteral("]");

				stringBuilder4.AppendLine(ref handler);

			}

			foreach (ScriptDataItem dataItem2 in DataItems)

			{

				string value5 = dataItem2.GetContent(fullText).Trim();

				if (!string.IsNullOrWhiteSpace(value5))

				{

					StringBuilder stringBuilder2 = stringBuilder;

					StringBuilder stringBuilder5 = stringBuilder2;

					StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(0, 2, stringBuilder2);

					handler.AppendFormatted(value4);

					handler.AppendFormatted(value5);

					stringBuilder5.AppendLine(ref handler);

				}

			}

			foreach (ScriptNode child2 in Children)

			{

				stringBuilder.Append(child2.FormatTree(fullText, indentLevel + 1));

			}

			if (HasEndTag && Tag != "DATA" && Tag != "ROOT")

			{

				StringBuilder stringBuilder2 = stringBuilder;

				StringBuilder stringBuilder6 = stringBuilder2;

				StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(3, 2, stringBuilder2);

				handler.AppendFormatted(value3);

				handler.AppendLiteral("[/");

				handler.AppendFormatted(Tag);

				handler.AppendLiteral("]");

				stringBuilder6.AppendLine(ref handler);

			}

		}

		return stringBuilder.ToString();

	}

}

