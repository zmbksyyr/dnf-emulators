using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBuffSwapCatalog
{
	public sealed record Branch(string Job, byte Growth, ushort[] Skills);

	public sealed record Target(string Job, int Growth, int Awakening, int Skill);

	public sealed record Lock(Target[] Targets, string[] Types);

	public IReadOnlyList<Branch> Branches { get; }

	public IReadOnlyList<Lock> Locks { get; }

	public PvfBuffSwapCatalog(PvfContentSource source)
	{
		PvfDocuments pvfDocuments = new PvfDocuments(source);
		JsonElement[] t = pvfDocuments.Tokens("skill/switchingsupportskill.etc").EnumerateArray().ToArray();
		List<Branch> list = new List<Branch>();
		int i;
		for (i = 0; i < t.Length; i++)
		{
			if (Tag(t[i], "[character type]"))
			{
				string job = "[" + t[++i][1].GetString() + "]";
				byte growth = checked((byte)t[++i][1].GetInt32());
				if (!Tag(t[++i], "[skill]"))
				{
					throw new InvalidDataException("Missing buff support skill list");
				}
				int num = Array.FindIndex(t, i + 1, (JsonElement n) => Tag(n, "[/skill]"));
				if (num < 0 || (num - i - 1) % 2 != 0)
				{
					throw new InvalidDataException("Invalid buff support skill pairs");
				}
				ushort[] array = (from n in Enumerable.Range(0, (num - i - 1) / 2)
					select checked((ushort)t[i + 1 + n * 2][1].GetInt32())).ToArray();
				if (array.Length == 0 || array.Any((ushort s) => s == 0))
				{
					throw new InvalidDataException("Empty buff branch");
				}
				list.Add(new Branch(job, growth, array));
				i = num;
			}
		}
		if (list.Count == 0 || list.Select((Branch b) => (Job: b.Job, Growth: b.Growth)).Distinct().Count() != list.Count)
		{
			throw new InvalidDataException("Missing or duplicate buff branches");
		}
		Branches = list;
		List<Lock> list2 = new List<Lock>();
		t = pvfDocuments.Tokens("etc/buffswitchinglocklist.cos").EnumerateArray().ToArray();
		for (int num2 = 0; num2 < t.Length; num2++)
		{
			if (Tag(t[num2], "[info]"))
			{
				int num3 = Array.FindIndex(t, num2 + 1, (JsonElement n) => Tag(n, "[/info]"));
				if (num3 < 0)
				{
					throw new InvalidDataException("Unclosed buff lock");
				}
				JsonElement jsonElement = PvfDocuments.Sections(JsonSerializer.SerializeToElement(t[num2..num3]));
				num2 = num3;
				JsonElement targets = jsonElement.GetProperty("[target]")[0];
				JsonElement jsonElement2 = jsonElement.GetProperty("[lock parts type]")[0];
				if (targets.GetArrayLength() % 4 != 0)
				{
					throw new InvalidDataException("Invalid buff lock targets");
				}
				list2.Add(new Lock((from n in Enumerable.Range(0, targets.GetArrayLength() / 4)
					select new Target(targets[n * 4].GetString(), targets[n * 4 + 1].GetInt32(), targets[n * 4 + 2].GetInt32(), targets[n * 4 + 3].GetInt32())).ToArray(), (from n in jsonElement2.EnumerateArray()
					select n.GetString()).ToArray()));
			}
		}
		if (list2.Count == 0)
		{
			throw new InvalidDataException("Missing buff lock rules");
		}
		Locks = list2;
		static bool Tag(JsonElement jsonElement3, string name)
		{
			if (jsonElement3[0].GetInt32() == 3)
			{
				return jsonElement3[1].GetString() == name;
			}
			return false;
		}
	}

	public bool Supports(string job, int growth, ushort skill)
	{
		if (skill != 0)
		{
			return Branches.Any((Branch b) => b.Job == job && b.Growth == growth && b.Skills.Contains(skill));
		}
		return true;
	}

	public bool Locked(string job, int growth, int awakening, ushort skill, string type)
	{
		return Locks.Any((Lock l) => l.Types.Contains(type) && l.Targets.Any((Target t) => (t.Job == "[all]" || t.Job == job) && (t.Growth == -1 || t.Growth == growth) && (t.Awakening == -1 || t.Awakening == awakening) && (t.Skill == 0 || t.Skill == skill || (skill == 0 && Supports(job, growth, checked((ushort)t.Skill))))));
	}
}
