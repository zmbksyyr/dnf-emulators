using System;
using System.Collections.Generic;
using System.Globalization;

namespace PvfLib;

internal static class PvfScriptValueReader
{
	internal static int A(ScriptNode P_0, string P_1)
	{
		List<int> list = a(P_0, P_1);
		if (list.Count <= 0)
		{
			return -1;
		}
		return list[0];
	}

	internal static List<int> a(ScriptNode P_0, string P_1)
	{
		List<int> list = new List<int>();
		if (P_0?.DataItems == null || string.IsNullOrWhiteSpace(P_1))
		{
			return list;
		}
		foreach (ScriptDataItem dataItem in P_0.DataItems)
		{
			string[] array = dataItem.GetContent(P_1).Split(new char[4] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
			for (int i = 0; i < array.Length; i++)
			{
				if (int.TryParse(array[i].Trim('`'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
				{
					list.Add(result);
				}
			}
		}
		return list;
	}
}
