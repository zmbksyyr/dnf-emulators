using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEmblemListCatalog
{
	private sealed record Group(string? Job, int Growth, uint[] Items);

	public const string IndexPath = "etc/emblem/emblemlist_chn.lst";

	private readonly Dictionary<int, Lazy<Group[]>> lists = new Dictionary<int, Lazy<Group[]>>();

	private readonly PvfSkillCatalog? skills;

	public PvfEmblemListCatalog(JsonElement source, PvfSkillCatalog? skills = null)
	{
		this.skills = skills;
		JsonElement property = source.GetProperty("scripts");
		JsonElement[] array = property.GetProperty("etc/emblem/emblemlist_chn.lst").GetProperty("tokens").EnumerateArray()
			.ToArray();
		if (array.Length % 2 != 0)
		{
			throw new InvalidDataException("Unpaired emblem list index");
		}
		for (int i = 0; i < array.Length; i += 2)
		{
			int @int = array[i][1].GetInt32();
			string text = "etc/emblem/" + array[i + 1][1].GetString().ToLowerInvariant();
			if (@int <= 0 || text.Contains("..", StringComparison.Ordinal) || lists.ContainsKey(@int))
			{
				throw new InvalidDataException("Invalid emblem list index");
			}
			JsonElement tokens = property.GetProperty(text).GetProperty("tokens").Clone();
			lists.Add(@int, new Lazy<Group[]>(() => Parse(tokens)));
		}
	}

	public IReadOnlyList<uint> Resolve(int list, int job, int growth)
	{
		if (!lists.TryGetValue(list, out Lazy<Group[]> value) || job < -1 || job > 255 || growth < 0)
		{
			throw new InvalidDataException("Unknown emblem list or profession");
		}
		Group[] value2 = value.Value;
		string label = null;
		if (value2.Any((Group g) => g.Job != null))
		{
			label = ((job == -1) ? "common" : (skills?.For(checked((byte)job)).JobToken.Trim(new char[2] { '[', ']' }) ?? throw new InvalidDataException("Emblem profession catalog is unavailable")));
		}
		uint[] array = value2.Where(delegate(Group g)
		{
			if (g.Job != null)
			{
				if (g.Job == label)
				{
					return g.Growth == growth;
				}
				return false;
			}
			return job == 0 && growth == 0;
		}).SelectMany((Group g) => g.Items).Distinct()
			.ToArray();
		if (array.Length == 0)
		{
			throw new InvalidDataException("Emblem list has no matching profession group");
		}
		return array;
	}

	public IReadOnlyList<uint> ResolveCommon(int list)
	{
		if (!lists.TryGetValue(list, out Lazy<Group[]> value))
		{
			throw new InvalidDataException("Unknown emblem list");
		}
		uint[] array = value.Value.Where(delegate(Group g)
		{
			bool flag = g.Growth == 0;
			if (flag)
			{
				string job = g.Job;
				bool flag2 = ((job == null || job == "common") ? true : false);
				flag = flag2;
			}
			return flag;
		}).SelectMany((Group g) => g.Items).Distinct()
			.ToArray();
		if (array.Length == 0)
		{
			throw new InvalidDataException("Missing common emblem outputs");
		}
		return array;
	}

	private static Group[] Parse(JsonElement source)
	{
		List<Group> list = new List<Group>();
		JsonElement[] array = source.EnumerateArray().ToArray();
		bool flag = false;
		string text = null;
		int num = 0;
		List<uint> list2 = new List<uint>();
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() != 3)
			{
				throw new InvalidDataException("Unexpected emblem list data");
			}
			string text2 = array[i][1].GetString();
			if (text2 == "[group]")
			{
				if (flag)
				{
					throw new InvalidDataException("Nested emblem group");
				}
				flag = true;
				text = null;
				num = 0;
				list2.Clear();
				continue;
			}
			if (text2 == "[/group]")
			{
				if (!flag || list2.Count == 0)
				{
					throw new InvalidDataException("Empty emblem group");
				}
				list.Add(new Group(text, num, list2.ToArray()));
				flag = false;
				continue;
			}
			if (flag && text2 == "[grow type]")
			{
				if (text != null || i + 2 >= array.Length)
				{
					throw new InvalidDataException("Invalid emblem profession");
				}
				text = array[++i][1].GetString();
				num = array[++i][1].GetInt32();
				if (string.IsNullOrWhiteSpace(text) || num < 0)
				{
					throw new InvalidDataException("Invalid emblem profession");
				}
				continue;
			}
			bool flag2 = flag;
			if (flag2)
			{
				bool flag3 = ((text2 == "[item list]" || text2 == "[input item list]") ? true : false);
				flag2 = flag3;
			}
			if (flag2)
			{
				bool flag4 = text2 == "[item list]";
				while (i + 1 < array.Length && array[i + 1][0].GetInt32() == 0)
				{
					uint uInt = array[++i][1].GetUInt32();
					flag2 = ((uInt == 0 || uInt == uint.MaxValue) ? true : false);
					if (flag2 || (flag4 && list2.Contains(uInt)))
					{
						throw new InvalidDataException("Invalid emblem item");
					}
					if (flag4)
					{
						list2.Add(uInt);
					}
				}
				if (++i >= array.Length || array[i][1].GetString() != "[/" + text2.Substring(1))
				{
					throw new InvalidDataException("Unclosed emblem item list");
				}
				continue;
			}
			throw new InvalidDataException("Unsupported emblem list field: " + text2);
		}
		if (flag || list.Count == 0)
		{
			throw new InvalidDataException("Incomplete emblem lists");
		}
		return list.ToArray();
	}
}
