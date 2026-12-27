using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipmentOptions
{
	public sealed record CreationSlot(int Position, int Group, ushort Fixed, int[][] Choices);

	private readonly Dictionary<uint, int[][]> designs;

	private readonly Dictionary<int, int[][]> groups;

	private static readonly Lazy<PvfEquipmentOptions> Fixture = new Lazy<PvfEquipmentOptions>(() =>
	{
		using Stream stream = PvfAuditFixtures.Open("equipment-options.json");
		return new PvfEquipmentOptions(stream);
	}, System.Threading.LazyThreadSafetyMode.PublicationOnly);

	private readonly PvfContentStore? runtimeItems;

	public static PvfEquipmentOptions Default
	{
		get
		{
			PvfGameContent current = PvfGameContent.Current;
			if (current == null)
			{
				return Fixture.Value;
			}
			return current.GetPvfEquipmentOptions();
		}
	}

	public PvfEquipmentOptions(Stream stream)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(stream);
		designs = jsonDocument.RootElement.GetProperty("designs").EnumerateObject().ToDictionary((JsonProperty p) => uint.Parse(p.Name), (JsonProperty p) => Rows(p.Value));
		groups = jsonDocument.RootElement.GetProperty("groups").EnumerateObject().ToDictionary((JsonProperty p) => int.Parse(p.Name), (JsonProperty p) => Rows(p.Value));
		foreach (int[][] value in groups.Values)
		{
			if (value.Length == 0 || value.Any((int[] r) =>
			{
				bool flag = r.Length != 2;
				if (!flag)
				{
					int num = r[0];
					bool flag2 = ((num <= 0 || num > 65535) ? true : false);
					flag = flag2;
				}
				return flag || r[1] <= 0;
			}) || value.Select((int[] r) => r[0]).Distinct().Count() != value.Length)
			{
				throw new InvalidDataException("Invalid equipment option pool");
			}
		}
		foreach (int[][] value2 in designs.Values)
		{
			if (value2.Any((int[] r) =>
			{
				bool flag = r.Length != 3;
				if (!flag)
				{
					int num = r[0];
					bool flag2 = ((num < 1 || num > 4) ? true : false);
					flag = flag2;
				}
				bool flag3 = flag;
				if (!flag3)
				{
					bool flag2;
					if (r[1] > 0)
					{
						flag2 = !groups.ContainsKey(r[1]);
					}
					else
					{
						int num = r[2];
						bool flag4 = ((num <= 0 || num > 65535) ? true : false);
						flag2 = flag4;
					}
					flag3 = flag2;
				}
				return flag3;
			}) || value2.Select((int[] r) => r[0]).Distinct().Count() != value2.Length)
			{
				throw new InvalidDataException("Invalid equipment option design");
			}
		}
		static int[][] Rows(JsonElement rows)
		{
			return (from r in rows.EnumerateArray()
				select (from v in r.EnumerateArray()
					select v.GetInt32()).ToArray()).ToArray();
		}
	}

	public PvfEquipmentOptions(PvfGameContent content)
		: this(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(content.EquipmentOptionPools)))
	{
		runtimeItems = content.Items;
	}

	private int[][]? Design(uint item)
	{
		if (runtimeItems == null)
		{
			return designs.GetValueOrDefault(item);
		}
		PvfContentRecord pvfContentRecord = AbilitySource(item, new HashSet<uint>());
		if ((object)pvfContentRecord == null || !pvfContentRecord.Sections.TryGetProperty("[create random option]", out var value))
		{
			return null;
		}
		int[][] array = (from r in value.EnumerateArray()
			select (from v in r.EnumerateArray()
				select v.GetInt32()).ToArray()).ToArray();
		if (array.Any((int[] r) =>
		{
			bool flag = r.Length != 3;
			if (!flag)
			{
				int num = r[0];
				bool flag2 = ((num < 1 || num > 4) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2;
				if (r[1] > 0)
				{
					flag2 = !groups.ContainsKey(r[1]);
				}
				else
				{
					int num = r[2];
					bool flag4 = ((num <= 0 || num > 65535) ? true : false);
					flag2 = flag4;
				}
				flag3 = flag2;
			}
			return flag3;
		}) || array.Select((int[] r) => r[0]).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid equipment option design");
		}
		return array;
	}

	private PvfContentRecord? AbilitySource(uint item, HashSet<uint> visited)
	{
		if (visited.Count >= 16 || !visited.Add(item))
		{
			throw new InvalidDataException("Cyclic equipment ability inheritance");
		}
		PvfContentRecord pvfContentRecord = runtimeItems.FindEquipment(item);
		if ((object)pvfContentRecord == null || pvfContentRecord.Sections.TryGetProperty("[create random option]", out var _))
		{
			return pvfContentRecord;
		}
		if (!pvfContentRecord.Sections.TryGetProperty("[import ability script]", out var value2))
		{
			return pvfContentRecord;
		}
		if (value2.GetArrayLength() != 1 || value2[0].GetArrayLength() != 2)
		{
			throw new InvalidDataException("Ambiguous equipment ability inheritance");
		}
		uint uInt = value2[0][0].GetUInt32();
		PvfContentRecord pvfContentRecord2 = runtimeItems.FindEquipment(uInt) ?? throw new InvalidDataException("Missing imported equipment ability script");
		string text = value2[0][1].GetString();
		string? normalizedImportPath = text?.Replace('\\', '/').TrimStart('/');
		if (string.IsNullOrEmpty(normalizedImportPath) || !string.Equals(pvfContentRecord2.Path, "equipment/" + normalizedImportPath, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException("Imported equipment identity and path disagree");
		}
		return AbilitySource(uInt, visited);
	}

	public bool HasOptions(uint item)
	{
		int[][] array = Design(item);
		if (array != null)
		{
			return array.Length > 0;
		}
		return false;
	}

	public CreationSlot[] CreationSlots(uint item)
	{
		return (from r in Design(item) ?? Array.Empty<int[]>()
			orderby r[0]
			select new CreationSlot(r[0], r[1], (ushort)((r[1] <= 0) ? checked((ushort)r[2]) : 0), (r[1] > 0) ? groups[r[1]].Select((int[] c) => c.ToArray()).ToArray() : Array.Empty<int[]>())).ToArray();
	}

	public uint Canonical(uint item)
	{
		if (runtimeItems != null)
		{
			return checked((uint)(AbilitySource(item, new HashSet<uint>())?.Id ?? item));
		}
		return item;
	}

	public void ValidateSaved(uint item, byte[] core)
	{
		ushort[][] array = Choices(item);
		if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != item || array.Length != 4)
		{
			throw new InvalidDataException("Invalid saved custom equipment");
		}
		byte b = core[166];
		if (b > 8 || (b != 0 && (b & (b - 1)) != 0))
		{
			throw new InvalidDataException("Invalid transfer position");
		}
		ushort[] array2 = (from i in Enumerable.Range(0, 4)
			select BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(154 + i * 2))).ToArray();
		if (array2.Distinct().Count() != 4)
		{
			throw new InvalidDataException("Duplicate custom options");
		}
		for (int num = 0; num < 4; num++)
		{
			if (!array[num].Contains(array2[num]))
			{
				PvfOptionCollectionCatalog collection = PvfOptionSystemsCatalog.Default.Collection;
				if ((b & (1 << num)) == 0 || !collection.Allows(collection.Part(Canonical(item)), array2[num]))
				{
					throw new InvalidDataException("Invalid saved custom option");
				}
			}
		}
	}

	public bool IsCustom(uint item)
	{
		int[][] array = Design(item);
		if (array != null && array.Length == 4)
		{
			return array.All((int[] r) => r[1] > 0);
		}
		return false;
	}

	public ushort[][] Choices(uint item)
	{
		int[][] array = Design(item);
		if (array == null || array.Length != 4 || array.Any((int[] r) => r[1] <= 0))
		{
			return Array.Empty<ushort[]>();
		}
		return (from r in array
			orderby r[0]
			select groups[r[1]].Select((int[] v) => checked((ushort)v[0])).Order().ToArray()).ToArray();
	}

	public byte[] Select(uint item, byte[] core, IReadOnlyList<ushort> choices)
	{
		ushort[][] pools = Choices(item);
		if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != item || pools.Length != 4 || choices.Count != 4 || choices.Distinct().Count() != 4 || choices.Where((ushort id, int index) => !pools[index].Contains(id)).Any())
		{
			throw new InvalidDataException("Invalid custom equipment choices");
		}
		byte[] array = core.ToArray();
		for (int num = 0; num < 4; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(154 + num * 2), choices[num]);
		}
		return array;
	}

	public byte[] Replace(uint item, byte[] core, byte index, ushort option)
	{
		if (core.Length != 212 || index > 3)
		{
			throw new InvalidDataException("Invalid custom option selection");
		}
		ushort[] array = (from i in Enumerable.Range(0, 4)
			select BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(154 + i * 2))).ToArray();
		ValidateSaved(item, core);
		if (!Choices(item)[index].Contains(option) || array.Contains(option))
		{
			throw new InvalidDataException("Invalid or duplicate replacement option");
		}
		byte[] array2 = core.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(154 + index * 2), option);
		ValidateSaved(item, array2);
		return array2;
	}

	public byte[] Reroll(uint item, byte[] core, byte locks, Random? random = null)
	{
		if (core.Length != 212)
		{
			Array.Empty<ushort>();
		}
		else
		{
			(from i in Enumerable.Range(0, 4)
				select BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(154 + i * 2))).ToArray();
		}
		if (locks > 15 || !IsCustom(item))
		{
			throw new InvalidDataException("Invalid custom equipment locks");
		}
		ValidateSaved(item, core);
		byte[] array = core.ToArray();
		array[166] &= locks;
		for (int num = 0; num < 4; num++)
		{
			if ((locks & (1 << num)) == 0)
			{
				array.AsSpan(154 + num * 2, 2).Clear();
			}
		}
		return FillMissing(item, array, random);
	}

	public byte[] FillMissing(uint item, byte[] core, Random? random = null)
	{
		if (core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2)) != item)
		{
			throw new InvalidDataException("Equipment option identity mismatch");
		}
		byte[] array = core.ToArray();
		int[][] array2 = Design(item);
		if (array2 == null)
		{
			return array;
		}
		HashSet<int> used = (from id in Enumerable.Range(0, 4).Select((Func<int, int>)((int i) => BinaryPrimitives.ReadUInt16LittleEndian(core.AsSpan(154 + i * 2))))
			where id != 0
			select id).ToHashSet();
		foreach (int[] item2 in array2.OrderBy((int[] r) => r[0]))
		{
			int start = 154 + (item2[0] - 1) * 2;
			if (BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(start)) != 0)
			{
				continue;
			}
			int num = item2[2];
			if (item2[1] > 0)
			{
				int[][] array3 = groups[item2[1]].Where((int[] r) => !used.Contains(r[0])).ToArray();
				long num2 = ((IEnumerable<int[]>)array3).Sum((Func<int[], long>)((int[] r) => r[1]));
				if (num2 == 0L)
				{
					throw new InvalidDataException("Exhausted equipment option pool");
				}
				long num3 = (random ?? Random.Shared).NextInt64(num2);
				int[][] array4 = array3;
				foreach (int[] array5 in array4)
				{
					if (num3 < array5[1])
					{
						num = array5[0];
						break;
					}
					num3 -= array5[1];
				}
			}
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(start), checked((ushort)num));
			used.Add(num);
		}
		return array;
	}
}
