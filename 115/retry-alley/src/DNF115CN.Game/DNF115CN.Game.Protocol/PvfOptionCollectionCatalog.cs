using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOptionCollectionCatalog
{
	private readonly Dictionary<int, HashSet<ushort>> choices = new Dictionary<int, HashSet<ushort>>();

	private readonly Dictionary<uint, int> equipmentParts = new Dictionary<uint, int>();

	public uint Maximum { get; }

	public uint ExchangeCost { get; }

	public uint Reward { get; }

	public uint RewardCount { get; }

	public int Part(uint item)
	{
		return equipmentParts.GetValueOrDefault(item);
	}

	public PvfOptionCollectionCatalog(JsonElement tokens)
	{
		int? num = null;
		foreach (var (text, array) in PvfOptionSystemsCatalog.Blocks(tokens))
		{
			if (text == "[type]")
			{
				num = array.Single()[1].GetString() switch
				{
					"jacket" => 14, 
					"shoulder" => 15, 
					"pants" => 16, 
					"shoes" => 17, 
					"belt" => 18, 
					"amulet" => 19, 
					"wrist" => 20, 
					"ring" => 21, 
					"support" => 22, 
					"magicstone" => 23, 
					"earring" => 25, 
					_ => throw new InvalidDataException("Unknown collection equipment part"), 
				};
				choices.Add(num.Value, new HashSet<ushort>());
			}
			if (text == "[/type]")
			{
				num = null;
			}
			if (text == "[option]")
			{
				if (!num.HasValue || array.Length % 6 != 0)
				{
					throw new InvalidDataException("Invalid collection options");
				}
				foreach (JsonElement[] item in array.Chunk(6))
				{
					if (item.Take(5).Any((JsonElement t) => t[0].GetInt32() != 0) || !choices[num.Value].Add(item[0][1].GetUInt16()))
					{
						throw new InvalidDataException("Invalid or duplicate collection option");
					}
					foreach (int item2 in from t in item.Skip(1).Take(4)
						select t[1].GetInt32() into id
						where id > 0
						select id)
					{
						if (equipmentParts.TryGetValue((uint)item2, out var value) && value != num)
						{
							throw new InvalidDataException("Equipment is registered under multiple collection parts");
						}
						equipmentParts[(uint)item2] = num.Value;
					}
				}
			}
			if (text == "[max option count]")
			{
				Maximum = array.Single()[1].GetUInt32();
			}
			if (text == "[reward option count]")
			{
				ExchangeCost = array.Single()[1].GetUInt32();
			}
			if (text == "[change reward]")
			{
				if (array.Length != 2)
				{
					throw new InvalidDataException("Invalid collection reward");
				}
				Reward = array[0][1].GetUInt32();
				RewardCount = array[1][1].GetUInt32();
			}
		}
		bool flag = choices.Count != 11;
		if (!flag)
		{
			uint maximum = Maximum;
			flag = ((maximum > int.MaxValue || maximum == 0) ? true : false);
		}
		if (flag || ExchangeCost == 0 || Reward == 0 || RewardCount == 0)
		{
			throw new InvalidDataException("Incomplete CN option collection catalog");
		}
	}

	public bool Allows(int part, ushort option)
	{
		if (choices.TryGetValue(part, out HashSet<ushort> value))
		{
			return value.Contains(option);
		}
		return false;
	}

	public static int Part(PvfContentRecord equipment)
	{
		string type = PvfEquipmentRules.Read(equipment)?.Type;
		return (from n in Enumerable.Range(14, 12)
			where n != 24
			select n).SingleOrDefault((int n) => Cn115EquipmentSlots.Type((short)n) == type);
	}
}
