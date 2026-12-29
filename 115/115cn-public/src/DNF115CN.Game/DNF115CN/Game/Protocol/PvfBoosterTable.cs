using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfBoosterTable
{
	public sealed record Candidate(uint Item, int Weight, uint Quantity);

	public sealed record Group(int Draws, Candidate[] Candidates);

	public sealed record Character(string Job, int Level, byte Growth, byte? JobId = null);

	public static byte? ReadCardUpgrade(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[card upgrade]", out var value))
		{
			return null;
		}
		if (value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.Number || !value[0][0].TryGetByte(out var level))
		{
			throw new InvalidDataException("Invalid booster card upgrade");
		}
		return level;
	}

	public static Group[] Read(PvfContentRecord source, Character? character = null, bool allowEmpty = false, PvfEmblemListCatalog? emblems = null)
	{
		bool flag = !source.Sections.TryGetProperty("[stackable type]", out var value) || value.GetArrayLength() != 1;
		if (!flag)
		{
			bool flag2;
			switch (value[0][0].GetString())
			{
			case "[booster]":
			case "[booster item crafting]":
            case "[cera booster]":
			case "[booster random]":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Not a supported numeric booster table");
		}
		List<Group> list = new List<Group>();
		List<int> list2 = new List<int>();
		bool flag3 = false;
		string text = null;
		bool readingCardUpgrade = false;
		bool hasCardUpgrade = false;
		foreach (JsonElement item in ResolveGrowth(source.Tokens, character))
		{
			if (item[0].GetInt32() != 3)
			{
				if (flag3 && readingCardUpgrade)
				{
					if (item[0].GetInt32() != 0 || !item[1].TryGetInt32(out var upgradeLevel) || upgradeLevel < 0 || upgradeLevel > 255)
					{
						throw new InvalidDataException("Invalid booster card upgrade");
					}
					hasCardUpgrade = true;
					readingCardUpgrade = false;
				}
				else if (flag3 && text != null)
				{
					if (item[0].GetInt32() != 0 || !item[1].TryGetInt32(out var value2))
					{
						throw new InvalidDataException("Non-numeric booster candidate");
					}
					list2.Add(value2);
				}
				else if (flag3)
				{
					throw new InvalidDataException("Unexpected booster header data");
				}
				continue;
			}
			string text2 = item[1].GetString();
			if (text2 == "[booster info]")
			{
				if (flag3 || text != null)
				{
					throw new InvalidDataException("Nested booster info");
				}
				flag3 = true;
				readingCardUpgrade = false;
				hasCardUpgrade = false;
			}
			else
			{
				if (!flag3)
				{
					continue;
				}
				if (readingCardUpgrade)
				{
					throw new InvalidDataException("Invalid booster card upgrade");
				}
				if (text2 == "[/booster info]")
				{
					if (text != null)
					{
						throw new InvalidDataException("Unclosed reward group");
					}
					flag3 = false;
					continue;
				}
				if (text == null)
				{
					if (text2 == "[card upgrade]")
					{
						if (hasCardUpgrade)
						{
							throw new InvalidDataException("Duplicate booster card upgrade");
						}
						readingCardUpgrade = true;
						continue;
					}
					switch (text2)
					{
					case "[equipment]":
					case "[stackable]":
					case "[etc]":
					case "[creature]":
					case "[emblem]":
					case "[emblem list]":
					case "[enchant card]":
					case "[cera]":
					case "[booster]":
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (!flag)
					{
						throw new InvalidDataException("Unsupported booster group: " + text2);
					}
					text = text2;
					list2.Clear();
					continue;
				}
				if (text2 != "[/" + text.Substring(1))
				{
					throw new InvalidDataException("Mismatched reward group");
				}
				if (text == "[emblem list]")
				{
					int offset = ((list2.Count % 4 == 1) ? 1 : 0);
					int draws = ((offset != 1) ? 1 : list2[0]);
					if (draws < 1 || draws > 1024 || list2.Count <= offset || (list2.Count - offset) % 4 != 0)
					{
						throw new InvalidDataException("Malformed emblem list entries");
					}
					if (emblems == null)
					{
						throw new InvalidDataException("Emblem list catalog is unavailable");
					}
					List<Candidate> emblemCandidates = new List<Candidate>();
					for (int i = offset; i < list2.Count; i += 4)
					{
						int listId = list2[i];
						int job = list2[i + 1];
						int growth = list2[i + 2];
						int weight = list2[i + 3];
						if (weight < 0)
						{
							throw new InvalidDataException("Invalid emblem list weight");
						}
						if (weight == 0)
						{
							continue;
						}
						IReadOnlyList<uint> resolved = (job == -1 && growth == 0 && character?.JobId is byte charJob)
							? emblems.Resolve(listId, charJob, character.Growth)
							: emblems.Resolve(listId, job, growth);
						foreach (uint emblemId in resolved)
						{
							emblemCandidates.Add(new Candidate(emblemId, weight, 1u));
						}
					}
					if (emblemCandidates.Count == 0)
					{
						throw new InvalidDataException("Empty weighted emblem list group");
					}
					emblemCandidates.Sum((Candidate c) => c.Weight);
					list.Add(new Group(draws, emblemCandidates.ToArray()));
					text = null;
					continue;
				}
				int num = ((list2.Count % 3 == 1) ? 1 : 0);
				int num2 = ((num != 1) ? 1 : list2[0]);
				flag = ((num2 < 1 || num2 > 1024) ? true : false);
				if (flag || list2.Count <= num || (list2.Count - num) % 3 != 0)
				{
					throw new InvalidDataException("Malformed reward triples");
				}
				List<Candidate> list3 = new List<Candidate>();
				for (int i = num; i < list2.Count; i += 3)
				{
					if ((list2[i] <= 0 && (!allowEmpty || list2[i] != -1)) || list2[i + 1] < 0 || list2[i + 2] <= 0)
					{
						throw new InvalidDataException("Invalid reward triple");
					}
					if (list2[i + 1] > 0)
					{
						list3.Add(new Candidate((list2[i] != -1) ? ((uint)list2[i]) : 0u, list2[i + 1], (uint)list2[i + 2]));
					}
				}
				if (list3.Count == 0)
				{
					throw new InvalidDataException("Empty weighted reward group");
				}
				list3.Sum((Candidate c) => c.Weight);
				list.Add(new Group(num2, list3.ToArray()));
				text = null;
			}
		}
		if (flag3 || readingCardUpgrade || list.Count == 0)
		{
			throw new InvalidDataException("Incomplete booster table");
		}
		return list.ToArray();
	}

	private static IEnumerable<JsonElement> ResolveGrowth(JsonElement source, Character? character)
	{
		JsonElement[] tokens = source.EnumerateArray().ToArray();
		for (int i = 0; i < tokens.Length; i++)
		{
			bool flag = tokens[i][0].GetInt32() != 3;
			if (!flag)
			{
				string text = tokens[i][1].GetString();
				bool flag2 = ((text == "[grow type]" || text == "[charactor]") ? true : false);
				flag = !flag2;
			}
			if (flag)
			{
				yield return tokens[i];
				continue;
			}
			bool flag3 = tokens[i][1].GetString() == "[grow type]";
			string close = (flag3 ? "[/grow type]" : "[/charactor]");
			int end = Array.FindIndex(tokens, i + 1, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == close);
			int header = (flag3 ? 5 : 4);
			if (end < i + header + 4 || (object)character == null)
			{
				throw new InvalidDataException("Character booster requires a character and complete PVF group");
			}
			string? text2 = tokens[i + 1][1].GetString();
			int @int = tokens[i + 2][1].GetInt32();
			int int2 = tokens[i + 3][1].GetInt32();
			if (@int < 0 || int2 < @int)
			{
				throw new InvalidDataException("Invalid character booster level range");
			}
			int num = (flag3 ? tokens[i + 4][1].GetInt32() : (-1));
			if (text2 == character.Job && character.Level >= @int && character.Level <= int2 && (!flag3 || num == character.Growth))
			{
				yield return JsonSerializer.SerializeToElement(new object[2] { 3, "[etc]" });
				for (int n = i + header; n < end; n++)
				{
					yield return tokens[n];
				}
				yield return JsonSerializer.SerializeToElement(new object[2] { 3, "[/etc]" });
			}
			i = end;
		}
	}

	public static Candidate[] ReadAlternatives(PvfContentRecord source)
	{
		if (!source.Sections.TryGetProperty("[alternative booster info]", out var value))
		{
			throw new InvalidDataException("Empty oath alternative pool");
		}
		List<int> list = new List<int>();
		foreach (JsonElement group in value.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				throw new InvalidDataException("Malformed oath alternative triples");
			}
			foreach (JsonElement item in group.EnumerateArray())
			{
				if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var value2))
				{
					throw new InvalidDataException("Malformed oath alternative triples");
				}
				list.Add(value2);
			}
		}
		if (list.Count == 0 || list.Count % 3 != 0)
		{
			throw new InvalidDataException("Malformed oath alternative triples");
		}
		List<Candidate> list2 = new List<Candidate>();
		for (int i = 0; i < list.Count; i += 3)
		{
			if (list[i] <= 0 || list[i + 1] <= 0 || list[i + 2] <= 0)
			{
				throw new InvalidDataException("Invalid oath alternative reward");
			}
			list2.Add(new Candidate((uint)list[i], list[i + 1], (uint)list[i + 2]));
		}
		if (list2.Count == 0)
		{
			throw new InvalidDataException("Empty oath alternative pool");
		}
		return list2.ToArray();
	}

	public static Candidate Pick(Group group, int ticket)
	{
		int num = group.Candidates.Sum((Candidate c) => c.Weight);
		if (ticket < 0 || ticket >= num)
		{
			throw new ArgumentOutOfRangeException("ticket");
		}
		Candidate[] candidates = group.Candidates;
		foreach (Candidate candidate in candidates)
		{
			if (ticket < candidate.Weight)
			{
				return candidate;
			}
			ticket -= candidate.Weight;
		}
		throw new InvalidDataException("Invalid weighted reward group");
	}
}
