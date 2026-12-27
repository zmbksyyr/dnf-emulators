using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;

namespace DNF115CN.Pvf;

public static class PvfTokens
{
	public static PvfToken[] ParseText(string text)
	{
		List<PvfToken> list = new List<PvfToken>();
		int i = 0;
		while (i < text.Length)
		{
			bool flag = char.IsWhiteSpace(text[i]);
			if (!flag)
			{
				char c = text[i];
				bool flag2 = ((c == '\0' || c == ',' || c == '\ufeff') ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				i++;
				continue;
			}
			if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '/')
			{
				for (; i < text.Length && text[i] != '\n'; i++)
				{
				}
				continue;
			}
			char c2 = text[i];
			int num2;
			if ((c2 == '"' || c2 == '[' || c2 == '`') ? true : false)
			{
				char c3 = ((c2 == '[') ? ']' : c2);
				int num = ++i;
				for (; i < text.Length && text[i] != c3; i++)
				{
				}
				if (i == text.Length)
				{
					throw new PvfFormatException("Unterminated PVF text token.");
				}
				num2 = num;
				string text2 = text.Substring(num2, i++ - num2);
				list.Add((c2 == '[') ? new PvfToken(3, 0, "[" + text2 + "]") : new PvfToken(6, 0, text2));
				continue;
			}
			int num3 = i;
			for (; i < text.Length && !char.IsWhiteSpace(text[i]); i++)
			{
				char c = text[i];
				if (c == '[' || c == '`' || c == ',' || c == '\0')
				{
					break;
				}
			}
			num2 = num3;
			string text3 = text.Substring(num2, i - num2);
			float result2;
			if (int.TryParse(text3, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				list.Add(new PvfToken(0, result));
			}
			else if (float.TryParse(text3, NumberStyles.Float, CultureInfo.InvariantCulture, out result2))
			{
				list.Add(new PvfToken(2, BitConverter.SingleToInt32Bits(result2)));
			}
			else
			{
				list.Add(new PvfToken(6, 0, text3));
			}
		}
		return list.ToArray();
	}

	public static PvfToken[] Decode(ReadOnlySpan<byte> payload, PvfStringPool strings)
	{
		if (payload.Length % 5 != 0)
		{
			throw new PvfFormatException("Truncated PVF token payload.");
		}
		PvfToken[] array = new PvfToken[payload.Length / 5];
		for (int i = 0; i < array.Length; i++)
		{
			byte b = payload[i * 5];
			int num = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(i * 5 + 1, 4));
			PvfToken[] array2 = array;
			int num2 = i;
			byte kind = b;
			int bits = num;
			bool flag;
			switch (b)
			{
			case 3:
			case 6:
			case 8:
			case 10:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			array2[num2] = new PvfToken(kind, bits, flag ? strings.Resolve(num) : null);
		}
		return array;
	}

	public static IReadOnlyList<PvfSection> Sections(IEnumerable<PvfToken> tokens, bool quotedLabels = true)
	{
		List<PvfSection> list = new List<PvfSection>();
		List<PvfToken> list2 = null;
		foreach (PvfToken token in tokens)
		{
			if (quotedLabels || token.Kind == 3)
			{
				string label = token.Label;
				if (label != null)
				{
					list2 = new List<PvfToken>();
					list.Add(new PvfSection(label, list2));
					continue;
				}
			}
			list2?.Add(token);
		}
		return list;
	}

	public static IReadOnlyDictionary<int, string> List(IReadOnlyList<PvfToken> tokens)
	{
		Dictionary<int, string> dictionary = new Dictionary<int, string>();
		int? num = null;
		foreach (PvfToken token in tokens)
		{
			if (token.IsInteger)
			{
				num = token.Bits;
				continue;
			}
			byte kind = token.Kind;
			if ((kind != 3 && kind != 6) || 1 == 0)
			{
				continue;
			}
			string text = token.Text;
			if (text != null && num.HasValue)
			{
				int valueOrDefault = num.GetValueOrDefault();
				string text2 = text.Replace('\\', '/').ToLowerInvariant();
				if (!dictionary.TryAdd(valueOrDefault, text2) && dictionary[valueOrDefault] != text2)
				{
					throw new PvfFormatException($"Conflicting list id {valueOrDefault}.");
				}
				num = null;
			}
		}
		return dictionary;
	}
}
