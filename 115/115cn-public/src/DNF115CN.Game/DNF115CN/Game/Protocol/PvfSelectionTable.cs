using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSelectionTable
{
	public sealed record Candidate(uint Item, uint Count, bool Avatar = false, byte Option = 0, byte AvatarType = 0, byte? EquipmentGrade = null, byte? Reinforcement = null, byte? Refinement = null);

	private readonly Dictionary<(byte, byte), List<Candidate>> categories = new Dictionary<(byte, byte), List<Candidate>>();

	private static readonly HashSet<string> Rewards = new HashSet<string>(StringComparer.Ordinal) { "[etc]", "[stackable]", "[equipment]", "[creature]", "[emblem]", "[enchant card]", "[cera]" };

	public int SelectionCount { get; }

	public (byte First, byte Second)[] Categories => categories.Keys.ToArray();

	public Candidate[] Candidates(byte first, byte second)
	{
		if (!categories.TryGetValue((first, second), out List<Candidate> value))
		{
			throw new InvalidDataException("Unknown selection category");
		}
		return value.ToArray();
	}

	public PvfSelectionTable(PvfContentRecord source, PvfEmblemListCatalog? emblems = null)
	{
		PvfEmblemListCatalog emblems2 = emblems;
		PvfSelectionTable pvfSelectionTable = this;
		int value2 = default;
		bool flag = !source.Sections.TryGetProperty("[booster selection num]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.Number || !value[0][0].TryGetInt32(out value2);
		if (!flag)
		{
			flag = ((value2 < 0 || value2 > 255) ? true : false);
		}
		bool implicitAvatarSet = !source.Sections.TryGetProperty("[booster selection num]", out _);
		if (flag && !implicitAvatarSet)
		{
			throw new InvalidDataException("Invalid selection count");
		}
		SelectionCount = value2;
		bool hasCategoryCheck = false;
		if (source.Sections.TryGetProperty("[booster category check]", out var categoryCheck))
		{
			if (categoryCheck.GetArrayLength() != 1 || categoryCheck[0].GetArrayLength() != 0)
			{
				throw new InvalidDataException("Invalid booster category check flag");
			}
			hasCategoryCheck = true;
		}
		string tag = null;
		List<JsonElement> values = new List<JsonElement>();
		List<Candidate> active = null;
		(byte, byte) activeKey = default;
		byte? equipmentGrade = null;
		byte? reinforcement = null;
		byte? refinement = null;
		foreach (JsonElement item in source.Tokens.EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				Flush();
				tag = item[1].GetString();
				values.Clear();
			}
			else
			{
				values.Add(item[1]);
			}
		}
		Flush();
		Close();
		if (categories.Count == 0 || (implicitAvatarSet && categories.Values.Any(rows => rows.Count == 0 || rows.Any(row => !row.Avatar))))
		{
			throw new InvalidDataException("Incomplete selection categories");
		}
		void Close()
		{
			if (active != null && categories[activeKey] != active && !categories[activeKey].SequenceEqual(active))
			{
				throw new InvalidDataException("Conflicting repeated selection category");
			}
			active = null;
		}
		void Flush()
		{
			if (tag == "[booster select category]")
			{
				Close();
				if (values.Count != 2 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetByte(out var value3) || values[1].ValueKind != JsonValueKind.Number || !values[1].TryGetByte(out var value4))
				{
					throw new InvalidDataException("Invalid selection category");
				}
				active = new List<Candidate>();
				activeKey = (value3, value4);
				equipmentGrade = (reinforcement = (refinement = null));
				categories.TryAdd(activeKey, active);
			}
			else if (tag == "[/booster select category]")
			{
				if (active == null || values.Count != 0)
				{
					throw new InvalidDataException("Unmatched category close");
				}
				Close();
			}
			else if (active == null && tag == "[booster category check]")
			{
				if (values.Count != 0)
				{
					throw new InvalidDataException("Invalid booster category check flag");
				}
				hasCategoryCheck = true;
			}
			else if (active != null && tag != null && !tag.StartsWith("[/", StringComparison.Ordinal))
			{
				bool flag2;
				switch (tag)
				{
				case "[default select]":
				case "[recommend]":
				case "[booster category name]":
				case "[hide booster info]":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				if (!flag2)
				{
					if (tag == "[booster equipment grade]")
					{
						if (values.Count != 1 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetByte(out var value5) || value5 > 6 || equipmentGrade.HasValue)
						{
							throw new InvalidDataException("Invalid selection equipment grade");
						}
						equipmentGrade = value5;
					}
					else
					{
						string text = tag;
						if ((text == "[booster equipment upgrade]" || text == "[booster equipment separate]") ? true : false)
						{
							ref byte? reference = ref tag == "[booster equipment upgrade]" ? ref reinforcement : ref refinement;
							if (values.Count == 1 && values[0].ValueKind == JsonValueKind.Number && values[0].TryGetByte(out var value6) && value6 <= ((tag == "[booster equipment upgrade]") ? 31 : 8))
							{
								byte? b = reference;
								if (!b.HasValue)
								{
									reference = value6;
									return;
								}
							}
							throw new InvalidDataException("Invalid selection equipment enhancement");
						}
						if (tag == "[emblem list]")
						{
							if (emblems2 == null || values.Count != 4 || values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetUInt32(out var copies) || copies == 0)
							{
								throw new InvalidDataException("Invalid or unavailable emblem selection list");
							}
							active.AddRange(from id in emblems2.Resolve(values[1].GetInt32(), values[2].GetInt32(), values[3].GetInt32())
								select new Candidate(id, copies, Avatar: false, 0, 0));
						}
						else
						{
							text = tag;
							flag2 = ((text == "[avatar]" || text == "[special avatar]") ? true : false);
							bool flag3 = flag2;
							bool isCategoryCheckStackable = hasCategoryCheck && tag == "[stackable]";
							int num = (flag3 ? 4 : (isCategoryCheckStackable ? 5 : 2));
							if ((!flag3 && !Rewards.Contains(tag)) || values.Count % num != 0)
							{
								throw new InvalidDataException("Unsupported selection reward group: " + tag);
							}
							for (int num2 = 0; num2 < values.Count; num2 += num)
							{
								uint value7 = default;
								flag2 = values[num2].ValueKind != JsonValueKind.Number || !values[num2].TryGetUInt32(out value7);
								if (!flag2)
								{
									bool flag4 = ((value7 == 0 || value7 == uint.MaxValue) ? true : false);
									flag2 = flag4;
								}
								if (flag2 || values[num2 + 1].ValueKind != JsonValueKind.Number || !values[num2 + 1].TryGetUInt32(out var value8) || value8 == 0)
								{
									throw new InvalidDataException("Invalid selected reward");
								}
								if (flag3 && (values[num2 + 2].ValueKind != JsonValueKind.Number || !values[num2 + 2].TryGetByte(out var value9) || value9 == 0 || values[num2 + 3].ValueKind != JsonValueKind.Number || !values[num2 + 3].TryGetByte(out var _)))
								{
									throw new InvalidDataException("Invalid avatar duration selection or option");
								}
								if (isCategoryCheckStackable && (values[num2 + 2].ValueKind != JsonValueKind.Number || !values[num2 + 2].TryGetInt32(out var checkCount) || checkCount < 0 || values[num2 + 3].ValueKind != JsonValueKind.Number || !values[num2 + 3].TryGetInt32(out var _) || values[num2 + 4].ValueKind != JsonValueKind.Number || !values[num2 + 4].TryGetInt32(out var _)))
								{
									throw new InvalidDataException("Invalid category-check selected reward");
								}
								active.Add(new Candidate(value7, value8, flag3, (byte)(flag3 ? values[num2 + 3].GetByte() : 0), (byte)(flag3 ? values[num2 + 2].GetByte() : 0), (tag == "[equipment]") ? equipmentGrade : ((byte?)null), (tag == "[equipment]") ? reinforcement : ((byte?)null), (tag == "[equipment]") ? refinement : ((byte?)null)));
							}
						}
					}
				}
			}
		}
	}

	public int RequiredCount(byte a, byte b)
	{
		if (!categories.TryGetValue((a, b), out List<Candidate> value) || value.Count == 0)
		{
			throw new InvalidDataException("Unknown or empty selection category");
		}
		int num = ((SelectionCount == 0) ? value.Count : SelectionCount);
		if (num > value.Count || num > 255)
		{
			throw new InvalidDataException("Selection exceeds category size or request count");
		}
		return num;
	}

	public Candidate[] Resolve(byte a, byte b, IReadOnlyList<uint> selected, uint amount)
	{
		if (selected.Count != RequiredCount(a, b) || amount == 0)
		{
			throw new InvalidDataException("Incorrect number of selected items");
		}
		List<Candidate> list = categories[(a, b)].ToList();
		List<Candidate> list2 = new List<Candidate>();
		foreach (uint item in selected)
		{
			int num = list.FindIndex((Candidate c) => c.Item == item);
			if (num < 0)
			{
				throw new InvalidDataException("Selected item is not in the category or was repeated");
			}
			Candidate candidate = list[num];
			list.RemoveAt(num);
			list2.Add(candidate with
			{
				Count = checked(candidate.Count * amount)
			});
		}
		return list2.ToArray();
	}
}
