using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfEquipmentUpgradeCatalog
{
	public sealed record Group(uint Mode, IReadOnlyDictionary<uint, uint> Upgrades, ulong RequiredExperience, int RequiredOptionLevel, IReadOnlyList<(uint Item, uint Count)> Costs);

	public const string Path = "etc/newrandomoption/equipmentupgrade.cos";

	public const string LimitPath = "etc/sacrosanctupgradelimitcount.cos";

	public IReadOnlyDictionary<uint, Group> Groups { get; }

	public int AccountLimit { get; }

	public IReadOnlySet<uint> Limited { get; }

	public PvfEquipmentUpgradeCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		IReadOnlyList<PvfToken> tokens = read("etc/newrandomoption/equipmentupgrade.cos");
		Groups = new Dictionary<uint, Group>
		{
			[1u] = Read(1u, "equipment upgrade group"),
			[2u] = Read(2u, "sacrosanct upgrade group")
		}.ToFrozenDictionary();
		IReadOnlyList<PvfToken> tokens2 = read("etc/sacrosanctupgradelimitcount.cos");
		AccountLimit = PvfSpecialFields.Integer(tokens2, "account limit count");
		int[] source = Integers(PvfSpecialFields.Blocks(tokens2, "limit item list").Single());
		if (AccountLimit <= 0 || source.Any((int i) => i <= 0))
		{
			throw new InvalidDataException("Invalid sacrosanct upgrade limit");
		}
		Limited = source.Select((int i) => (uint)i).ToFrozenSet();
		Group Read(uint mode, string name)
		{
			IReadOnlyList<PvfToken> tokens3 = PvfSpecialFields.Blocks(tokens, name).Single();
			int[] array = Integers(PvfSpecialFields.Blocks(tokens3, "upgrade list").Single());
			if (array.Length == 0 || array.Length % 2 != 0)
			{
				throw new InvalidDataException("Malformed " + name + " upgrade list");
			}
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			foreach (int[] item in array.Chunk(2))
			{
				if (item[0] <= 0 || item[1] <= 0 || item[0] == item[1] || !dictionary.TryAdd((uint)item[0], (uint)item[1]))
				{
					throw new InvalidDataException($"Invalid or repeated {name} upgrade pair {item[0]}");
				}
			}
			int[] array2 = Integers(PvfSpecialFields.Blocks(tokens3, "required item").Single());
			if (array2.Length == 0 || array2.Length % 2 != 0 || array2.Chunk(2).Any((int[] r) => r[0] < 0 || r[1] <= 0))
			{
				throw new InvalidDataException("Malformed " + name + " required items");
			}
			int valueOrDefault = PvfSpecialFields.OptionalInteger(tokens3, "required option exp").GetValueOrDefault();
			int valueOrDefault2 = PvfSpecialFields.OptionalInteger(tokens3, "required option level").GetValueOrDefault();
			if (valueOrDefault < 0 || valueOrDefault2 < 0)
			{
				throw new InvalidDataException("Invalid " + name + " option requirement");
			}
			return new Group(mode, dictionary.ToFrozenDictionary(), (ulong)valueOrDefault, valueOrDefault2, (from r in array2.Chunk(2)
				select ((uint)r[0], (uint)r[1])).ToArray());
		}
	}

	private static int[] Integers(IReadOnlyList<PvfToken> block)
	{
		if (!block.All((PvfToken t) => t.IsInteger))
		{
			throw new InvalidDataException("Non-numeric upgrade field");
		}
		return block.Select((PvfToken t) => t.Bits).ToArray();
	}
}
