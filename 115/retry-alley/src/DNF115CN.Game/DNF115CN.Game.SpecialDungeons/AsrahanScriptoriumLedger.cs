using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AsrahanScriptoriumLedger
{
	public sealed record Source(int Floor, int Wave, int Slot);

	public sealed record Row(int Key, Source Source, Cn115ContentRewards.Draw Reward, bool Returned);

	public sealed record Gate(int Floor, bool Intact, int[] Candidates, int[] System, int Required, int[]? Choices);

	public sealed record Checkpoint(string RulesHash, uint Seed, Source[] Deaths, Row[] Rows, Gate[] Gates);

	private readonly PvfAsrahanScriptoriumCatalog rules;

	private readonly List<Source> deaths = new List<Source>();

	private readonly List<Row> rows = new List<Row>();

	private readonly List<Gate> gates = new List<Gate>();

	public uint Seed { get; }

	public Row[] Rows => Copy(rows.ToArray());

	public Row[] Retained => Copy(rows.Where((Row r) => !r.Returned).ToArray());

	public Source[] Deaths => deaths.ToArray();

	public Gate[] Gates => Copy(gates.ToArray());

	public bool Pending => gates.Any((Gate g) => !g.Intact && g.Choices == null);

	public bool Returnable(Row row)
	{
		return !rules.RewardWhitelist.Contains(checked((int)row.Reward.Item.Item));
	}

	public AsrahanScriptoriumLedger(PvfAsrahanScriptoriumCatalog rules, uint seed)
	{
		this.rules = rules;
		Seed = seed;
	}

	public bool Append(AsrahanScriptoriumWaves encounter, AsrahanScriptoriumWaves.Actor actor, IReadOnlyList<Cn115ContentRewards.Draw> rewards)
	{
		Source source = new Source(encounter.Floor, actor.Wave, actor.Slot);
		if (!actor.Dead || !encounter.History.Contains(actor) || encounter.Capture().RulesHash != rules.Fingerprint || deaths.Contains(source) || gates.Any((Gate g) => g.Floor == source.Floor) || deaths.Any((Source d) => d.Floor > source.Floor) || rows.Count + rewards.Count > 32768)
		{
			return false;
		}
		Cn115ContentRewards.Validate(rewards);
		Row[] collection = rewards.Select((Cn115ContentRewards.Draw d, int i) => new Row(rows.Count + i, source, Copy(d), Returned: false)).ToArray();
		deaths.Add(source);
		rows.AddRange(collection);
		return true;
	}

	public Gate? Open(AsrahanScriptoriumWaves encounter, Cn115AsrahanScriptoriumOptions options)
	{
		options.Validate();
		if (!options.EnableLocalRules || !encounter.Complete || encounter.Floor >= rules.Floors.Length - 1 || encounter.Capture().RulesHash != rules.Fingerprint || !encounter.History.All((AsrahanScriptoriumWaves.Actor a) => deaths.Contains(new Source(encounter.Floor, a.Wave, a.Slot))))
		{
			return null;
		}
		Gate gate = gates.SingleOrDefault((Gate g) => g.Floor == encounter.Floor);
		if ((object)gate != null)
		{
			return Copy(gate);
		}
		if (gates.Any((Gate g) => g.Floor > encounter.Floor || (!g.Intact && g.Choices == null)))
		{
			return null;
		}
		int[] array = (from r in rows
			where !r.Returned && Returnable(r)
			select r.Key).ToArray();
		PvfAsrahanScriptoriumCatalog.Floor floor = rules.Floors[encounter.Floor];
		Random random = Cn115AsrahanScriptoriumOptions.Random(Seed, "gate:" + encounter.Floor);
		Gate gate2;
		if (array.Length == 0 || random.Next(1000000) < floor.FreePassRaw)
		{
			gate2 = new Gate(encounter.Floor, Intact: true, Array.Empty<int>(), Array.Empty<int>(), 0, Array.Empty<int>());
		}
		else
		{
			int num = Pick(floor.Candidates, array.Length, random);
			random.Shuffle(array);
			int[] array2 = array.Take(num).ToArray();
			int count = Pick(floor.SystemBans, num, random);
			int[] array3 = array2.ToArray();
			random.Shuffle(array3);
			int[] array4 = array3.Take(count).ToArray();
			int required = Pick(floor.PlayerBans, num - array4.Length, random);
			gate2 = new Gate(encounter.Floor, Intact: false, array2, array4, required, null);
		}
		gates.Add(gate2);
		return Copy(gate2);
		static int Pick(PvfAsrahanScriptoriumCatalog.Range range, int remaining, Random random2)
		{
			return random2.Next(Math.Min(range.Minimum, remaining), Math.Min(range.Maximum, remaining) + 1);
		}
	}

	public bool Exclude(int floor, IReadOnlyList<int> choices)
	{
		int num = gates.FindIndex((Gate g) => g.Floor == floor);
		if (num < 0)
		{
			return false;
		}
		Gate gate = gates[num];
		if (gate.Intact || gate.Choices != null || choices.Count != gate.Required || choices.Distinct().Count() != choices.Count || choices.Any((int k) => !gate.Candidates.Contains(k) || gate.System.Contains(k)))
		{
			return false;
		}
		int[] array = gate.System.Concat(choices).ToArray();
		if (array.Any((int k) => k < 0 || k >= rows.Count || rows[k].Returned || !Returnable(rows[k])))
		{
			return false;
		}
		int[] array2 = array;
		foreach (int index in array2)
		{
			rows[index] = rows[index]with
			{
				Returned = true
			};
		}
		gates[num] = gate with
		{
			Choices = choices.ToArray()
		};
		return true;
	}

	public bool Resolved(int floor)
	{
		return gates.Any((Gate g) => g.Floor == floor && (g.Intact || g.Choices != null));
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(rules.Fingerprint, Seed, deaths.ToArray(), Rows, Gates);
	}

	public static AsrahanScriptoriumLedger Restore(PvfAsrahanScriptoriumCatalog rules, Checkpoint saved)
	{
		AsrahanScriptoriumLedger result = new AsrahanScriptoriumLedger(rules, saved.Seed);
		if (saved.RulesHash != rules.Fingerprint || saved.Rows.Length > 32768 || saved.Deaths.Distinct().Count() != saved.Deaths.Length || saved.Deaths.Any((Source d) => d.Floor < 0 || d.Floor >= rules.Floors.Length || d.Wave < 0 || d.Slot < 0) || saved.Rows.Where((Row r, int i) => r.Key != i || !saved.Deaths.Contains(r.Source)).Any() || !saved.Gates.Select((Gate g) => g.Floor).SequenceEqual(saved.Gates.Select((Gate g) => g.Floor).Distinct().Order()) || saved.Gates.Count((Gate g) => g.Choices == null) > 1)
		{
			throw Bad();
		}
		Row[] array = saved.Rows;
		for (int num = 0; num < array.Length; num++)
		{
			Cn115ContentRewards.Validate(new global::_003C_003Ez__ReadOnlySingleElementList<Cn115ContentRewards.Draw>(array[num].Reward));
		}
		HashSet<int> returned = new HashSet<int>();
		Gate[] array2 = saved.Gates;
		foreach (Gate gate in array2)
		{
			if (gate.Floor < 0 || gate.Floor >= rules.Floors.Length - 1 || gate.Candidates.Distinct().Count() != gate.Candidates.Length || gate.System.Distinct().Count() != gate.System.Length || gate.Candidates.Any((int k) => k < 0 || k >= saved.Rows.Length || saved.Rows[k].Source.Floor > gate.Floor || returned.Contains(k) || !result.Returnable(saved.Rows[k])) || gate.System.Any((int k) => !gate.Candidates.Contains(k)))
			{
				throw Bad();
			}
			if (gate.Intact)
			{
				if (gate.Candidates.Length == 0 && gate.System.Length == 0 && gate.Required == 0)
				{
					int[] choices = gate.Choices;
					if (choices != null && choices.Length == 0)
					{
						continue;
					}
				}
				throw Bad();
			}
			PvfAsrahanScriptoriumCatalog.Floor floor = rules.Floors[gate.Floor];
			int available = saved.Rows.Count((Row r) => r.Source.Floor <= gate.Floor && !returned.Contains(r.Key) && result.Returnable(r));
			if (gate.Candidates.Length == 0 || !Fits(gate.Candidates.Length, floor.Candidates, available) || !Fits(gate.System.Length, floor.SystemBans, gate.Candidates.Length) || !Fits(gate.Required, floor.PlayerBans, gate.Candidates.Length - gate.System.Length))
			{
				throw Bad();
			}
			if (gate.Choices == null)
			{
				if (gate != saved.Gates[^1] || saved.Deaths.Any((Source d) => d.Floor > gate.Floor))
				{
					throw Bad();
				}
				continue;
			}
			if (gate.Choices.Length != gate.Required || gate.Choices.Distinct().Count() != gate.Choices.Length || gate.Choices.Any((int k) => !gate.Candidates.Contains(k) || gate.System.Contains(k)))
			{
				throw Bad();
			}
			foreach (int item in gate.System.Concat(gate.Choices))
			{
				if (!returned.Add(item))
				{
					throw Bad();
				}
			}
		}
		if (saved.Rows.Any((Row r) => r.Returned != returned.Contains(r.Key)))
		{
			throw Bad();
		}
		result.deaths.AddRange(saved.Deaths);
		result.rows.AddRange(Copy(saved.Rows));
		result.gates.AddRange(Copy(saved.Gates));
		return result;
		static bool Fits(int n, PvfAsrahanScriptoriumCatalog.Range r, int val)
		{
			if (n >= Math.Min(r.Minimum, val))
			{
				return n <= Math.Min(r.Maximum, val);
			}
			return false;
		}
	}

	private static T Copy<T>(T value)
	{
		return JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value));
	}

	private static InvalidDataException Bad()
	{
		return new InvalidDataException("Invalid Scriptorium accumulated ledger checkpoint");
	}
}
