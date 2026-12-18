using System;
using System.Collections.Generic;

namespace PvfLib;

public abstract class PvfModelBase
{
	public ScriptNode Root { get; protected set; }

	public string Content { get; protected set; }

	public string GetValue(string tag)
	{
		return Root.GetChild(tag)?.GetFirstDataContent(Content).Trim();
	}

	public int GetIntValue(string tag, int defaultVal = -1)
	{
		string value = GetValue(tag);
		if (value == null || !int.TryParse(value.Trim(), out var result))
		{
			return defaultVal;
		}
		return result;
	}

	public string GetStringValue(string tag)
	{
		return StripBacktick(GetValue(tag));
	}

	public bool HasTag(string tag)
	{
		return Root.GetChild(tag) != null;
	}

	protected static string StripBacktick(string s)
	{
		if (s != null && s.Length >= 2 && s[0] == '`' && s[s.Length - 1] == '`')
		{
			return s.Substring(1, s.Length - 2);
		}
		return s;
	}

	protected static int ParseInt(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return -1;
		}
		string[] array = s.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		if (array.Length == 0 || !int.TryParse(array[0], out var result))
		{
			return -1;
		}
		return result;
	}

	protected static int[] ParseIntPair(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return null;
		}
		string[] array = s.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		if (array.Length >= 2 && int.TryParse(array[0], out var result) && int.TryParse(array[1], out var result2))
		{
			return new int[2] { result, result2 };
		}
		if (array.Length == 1 && int.TryParse(array[0], out var result3))
		{
			return new int[2] { result3, result3 };
		}
		return null;
	}

	protected static int[] ParseIntArray(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return null;
		}
		string[] array = s.Split(new char[2] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
		List<int> list = new List<int>(array.Length);
		string[] array2 = array;
		for (int i = 0; i < array2.Length; i++)
		{
			if (int.TryParse(array2[i], out var result))
			{
				list.Add(result);
			}
		}
		if (list.Count <= 0)
		{
			return null;
		}
		return list.ToArray();
	}
}
