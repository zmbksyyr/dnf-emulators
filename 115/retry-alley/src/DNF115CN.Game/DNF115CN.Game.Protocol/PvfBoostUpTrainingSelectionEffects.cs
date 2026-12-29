using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class PvfBoostUpTrainingSelectionEffects
{
	public const uint GradeFiveSeed = 29296u;

	public static bool Applies(PvfContentRecord source)
	{
		switch (source.Id)
		{
		case 490043250L:
		case 490043254L:
		case 490043285L:
		case 490043290L:
			return true;
		default:
			return false;
		}
	}

	public static void Validate(PvfContentRecord source, IReadOnlyList<PvfSelectionTable.Candidate> rows)
	{
		if (!Applies(source) || !source.Sections.TryGetProperty("[booster result period restrict item]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || value[0][0].GetInt32() != 207)
		{
			throw new InvalidDataException("Unverified training equipment selection");
		}
		if (source.Id == 490043290)
		{
			PvfSelectionTable.Candidate[][] source2 = LegendarySets(source);
			if (rows.Count != 11 || rows.Any((PvfSelectionTable.Candidate r) => !LegendaryCandidate(r) || r.Count == 0 || r.Count != rows[0].Count) || rows.Select((PvfSelectionTable.Candidate r) => r.Item).Distinct().Count() != 11 || !source2.Any((PvfSelectionTable.Candidate[] set) => rows.All((PvfSelectionTable.Candidate r) => set.Contains(r with
			{
				Count = 1u
			}))))
			{
				throw new InvalidDataException("Legendary training selection is not one complete authored set");
			}
			return;
		}
		if (rows.Count != 1 || rows[0].Avatar || rows[0].EquipmentGrade != 5)
		{
			throw new InvalidDataException("Unverified training equipment selection");
		}
		PvfSelectionTable.Candidate candidate = rows[0];
		if ((source.Id != 490043250 || (candidate.Reinforcement == 12 && candidate.Refinement == 8 && candidate.Count == 1)) && (source.Id != 490043254 || (!candidate.Reinforcement.HasValue && candidate.Refinement == 8 && candidate.Count == 1)) && (source.Id != 490043285 || (!candidate.Reinforcement.HasValue && !candidate.Refinement.HasValue && candidate.Count == 11)))
		{
			return;
		}
		throw new InvalidDataException("Training equipment selection effects changed");
	}

	private static bool LegendaryCandidate(PvfSelectionTable.Candidate row)
	{
		if (!row.Avatar && row.EquipmentGrade == 5 && !row.Reinforcement.HasValue && !row.Refinement.HasValue && row.Option == 0)
		{
			return row.AvatarType == 0;
		}
		return false;
	}

	private static PvfSelectionTable.Candidate[][] LegendarySets(PvfContentRecord source)
	{
		PvfSelectionTable table = new PvfSelectionTable(source);
		if (table.SelectionCount != 0 || table.Categories.Length != 12 || !table.Categories.OrderBy(((byte First, byte Second) c) => c.First).SequenceEqual<(byte, byte)>(from i in Enumerable.Range(0, 12)
			select ((byte, byte))((byte)i, 0)))
		{
			throw new InvalidDataException("Legendary training set categories changed");
		}
		PvfSelectionTable.Candidate[][] array = table.Categories.Select(((byte First, byte Second) c) => table.Candidates(c.First, c.Second)).ToArray();
		if (array.Any((PvfSelectionTable.Candidate[] set) => set.Length != 11 || set.Any((PvfSelectionTable.Candidate r) => r.Count != 1 || !LegendaryCandidate(r)) || set.Select((PvfSelectionTable.Candidate r) => r.Item).Distinct().Count() != 11))
		{
			throw new InvalidDataException("Legendary training set rewards changed");
		}
		return array;
	}

	public static bool Handles(PvfContentRecord source, string field)
	{
		bool flag = source.Id == 490043260;
		if (flag)
		{
			bool flag2;
			switch (field)
			{
			case "[booster recommend type]":
			case "[string data]":
			case "[int data]":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (flag)
		{
			JsonElement[] array = Values("[booster recommend type]");
			JsonElement[] source2 = Values("[string data]");
			JsonElement[] source3 = Values("[int data]");
			if (array.Length != 1 || array[0].GetString() != "element" || !source2.Select((JsonElement v) => v.GetString()).SequenceEqual<string>(new string[4] { "[fire element]", "[water element]", "[light element]", "[dark element]" }) || !source3.Select((JsonElement v) => v.GetUInt32()).SequenceEqual(from c in new PvfSelectionTable(source).Candidates(0, 0)
				select c.Item))
			{
				throw new InvalidDataException("Element recommendation is inconsistent with the selected rewards");
			}
			return true;
		}
		if (!Applies(source))
		{
			return false;
		}
		if ((field == "[booster equipment upgrade]" || field == "[booster equipment separate]") ? true : false)
		{
			long id = source.Id;
			if (id == 490043250 || id == 490043254)
			{
				return true;
			}
			return false;
		}
		if ((!(field == "[force disable combobox]") && !(field == "[ignore exist item check]")) || 1 == 0)
		{
			return false;
		}
		if (!source.Sections.TryGetProperty(field, out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 0)
		{
			throw new InvalidDataException("Invalid training selection UI/check flag");
		}
		return true;
		JsonElement[] Values(string name)
		{
			if (!source.Sections.TryGetProperty(name, out var value2) || value2.GetArrayLength() != 1)
			{
				throw new InvalidDataException("Missing element recommendation metadata");
			}
			return value2[0].EnumerateArray().ToArray();
		}
	}

	public static byte[] Apply(PvfContentRecord source, PvfSelectionTable.Candidate row, byte[] core, string? type)
	{
		if (source.Id == 490043290)
		{
			PvfSelectionTable.Candidate[] array = LegendarySets(source).FirstOrDefault((PvfSelectionTable.Candidate[] set) => set.Contains(row with
			{
				Count = 1u
			}));
			bool flag = row.Count == 0 || array == null;
			if (!flag)
			{
				bool flag2;
				switch (type)
				{
				case "[coat]":
				case "[ring]":
				case "[pants]":
				case "[shoes]":
				case "[waist]":
				case "[wrist]":
				case "[earring]":
				case "[support]":
				case "[shoulder]":
				case "[amulet]":
				case "[magic stone]":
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
				throw new InvalidDataException("Legendary training equipment shape changed");
			}
			Validate(source, array);
		}
		else
		{
			Validate(source, new global::_003C_003Ez__ReadOnlySingleElementList<PvfSelectionTable.Candidate>(row));
			if (type != ((source.Id == 490043285) ? "[primer]" : "[weapon]"))
			{
				throw new InvalidDataException("Training selection equipment shape changed");
			}
		}
		if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != row.Item)
		{
			throw new InvalidDataException("Training selection equipment identity changed");
		}
		core = core.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6), 29296u);
		byte? reinforcement = row.Reinforcement;
		if (reinforcement.HasValue)
		{
			byte valueOrDefault = reinforcement.GetValueOrDefault();
			core[10] = (byte)((core[10] & 0xE0) | valueOrDefault);
		}
		reinforcement = row.Refinement;
		if (reinforcement.HasValue)
		{
			byte valueOrDefault2 = reinforcement.GetValueOrDefault();
			core[87] = valueOrDefault2;
		}
		return core;
	}
}
