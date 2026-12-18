using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Serve100.GameWorld.NativePvf100.NativePvf100;

internal static class LocalizedStrings
{
	private sealed class Cache
	{
		internal readonly object Sync = new object();

		internal readonly Dictionary<int, string> Paths = new Dictionary<int, string>();

		internal readonly Dictionary<int, Dictionary<string, string>> Tables = new Dictionary<int, Dictionary<string, string>>();
	}

	private static readonly ConditionalWeakTable<PvfArchive, Cache> Caches = new ConditionalWeakTable<PvfArchive, Cache>();

	private static readonly Regex Reference = new Regex("^<(?<id>\\d+)::(?<key>[^>]+)>$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	internal static string Resolve(PvfArchive archive, string value)
	{
		Match match = Reference.Match(value.Trim());
		if (!match.Success)
		{
			return value;
		}
		int num = int.Parse(match.Groups["id"].Value, CultureInfo.InvariantCulture);
		string value2 = match.Groups["key"].Value;
		Cache orCreateValue = Caches.GetOrCreateValue(archive);
		lock (orCreateValue.Sync)
		{
			if (!orCreateValue.Tables.TryGetValue(num, out var value3))
			{
				string text = ResolveTablePath(archive, num, orCreateValue);
				if (text.Length == 0)
				{
					orCreateValue.Tables[num] = new Dictionary<string, string>(StringComparer.Ordinal);
					return value;
				}
				int num2 = archive.Find(text);
				string text2 = archive.DecodeText(archive.ReadRaw(num2), archive.Items[num2].DataType).Replace("\r\n", "\n").Replace('\r', '\n');
				if (string.IsNullOrEmpty(text2))
				{
					throw new InvalidDataException("PVF localization table is unreadable: " + text);
				}
				value3 = new Dictionary<string, string>(StringComparer.Ordinal);
				string[] array = text2.Split('\n');
				foreach (string text3 in array)
				{
					if (text3.StartsWith("//", StringComparison.Ordinal))
					{
						continue;
					}
					int num3 = text3.IndexOf('>');
					if (num3 > 0)
					{
						string text4 = text3.Substring(0, num3).Trim().Trim('\ufeff');
						string text5 = text3;
						int num4 = num3 + 1;
						string text6 = text5.Substring(num4, text5.Length - num4).TrimEnd('\0').Replace("\\n", "\n");
						if (!value3.TryAdd(text4, text6) && value3[text4] != text6)
						{
							throw new InvalidDataException("Conflicting localization key " + text4 + ": " + text);
						}
					}
				}
				orCreateValue.Tables[num] = value3;
			}
			string value4;
			return value3.TryGetValue(value2, out value4) ? value4 : value;
		}
	}

	private static string ResolveTablePath(PvfArchive archive, int id, Cache cache)
	{
		if (cache.Paths.TryGetValue(id, out var value))
		{
			return value;
		}
		string[] array = new string[5] { "list/n_string.lst", "n_string.lst", "string/string.lst", "string.lst", "strings.lst" };
		foreach (string text in array)
		{
			int num = archive.Find(text);
			if (num < 0 || archive.Items[num].DataType != 1)
			{
				continue;
			}
			byte[] array2 = archive.ReadRaw(num);
			for (int j = 0; j + 5 < array2.Length; j += 5)
			{
				bool flag = array2[j] != 0 || Value(array2, j) != id;
				if (!flag)
				{
					byte b = array2[j + 5];
					bool flag2 = ((b == 6 || b == 8) ? true : false);
					flag = !flag2;
				}
				if (!flag)
				{
					string text2 = archive.ResolveString(Value(array2, j + 5)).Replace('\\', '/');
					if (archive.Find(text2) < 0)
					{
						int num2 = text.LastIndexOf('/');
						text2 = ((num2 < 0) ? "" : text.Substring(0, num2 + 1)) + text2;
					}
					text2 = text2.TrimStart('/');
					if (archive.Find(text2) >= 0)
					{
						cache.Paths[id] = text2;
						return text2;
					}
				}
			}
		}
		cache.Paths[id] = "";
		return "";
	}

	private static int Value(byte[] raw, int p)
	{
		return BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p + 1, 4));
	}
}
