using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed class PvfPremiumEffects
{
	private readonly Dictionary<(byte Type, int Rarity), int> equipment = new Dictionary<(byte, int), int>();

	private readonly Dictionary<byte, int> skills = new Dictionary<byte, int>();

	private readonly Dictionary<byte, int> experience = new Dictionary<byte, int>();

	





	private readonly Dictionary<byte, int> blackDiamondExperience = new Dictionary<byte, int>();

	public int SkillLevelBonus(byte type)
	{
		return skills.GetValueOrDefault(type);
	}

	public int ExperienceBonusPercent(byte type)
	{
		return experience.GetValueOrDefault(type);
	}

	/// <summary>PVF <c>[exp]</c>（黑钻额外经验加成率）按 type 的百分比；无该段 ⇒ 0。</summary>
	public int BlackDiamondExperienceBonusPercent(byte type)
	{
		return blackDiamondExperience.GetValueOrDefault(type);
	}

	public int EquipmentLevelBonus(byte type, int rarity)
	{
		return equipment.GetValueOrDefault((type, rarity));
	}

	public PvfPremiumEffects(JsonElement tokens)
	{
		JsonElement[] array = tokens.EnumerateArray().ToArray();
		byte b = 0;
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() != 3)
			{
				continue;
			}
			string? text = array[i][1].GetString();
			if (text == "[/type]")
			{
				b = 0;
			}
			if (text == "[type]")
			{
				long @int = array[++i][1].GetInt64();
				b = (byte)((@int > 0 && @int <= 255) ? ((byte)@int) : 0);
			}
			if (text == "[over skill]" && b != 0)
			{
				skills.Add(b, array[++i][1].GetInt32());
			}
			if (text == "[exp]" && b != 0 && (++i >= array.Length || array[i][0].GetInt32() != 0 || !array[i][1].TryGetInt32(out var diamondValue) || diamondValue < 0 || !blackDiamondExperience.TryAdd(b, diamondValue)))
			{
				throw new InvalidDataException("Invalid premium black diamond experience effect");
			}
			if (text == "[bonus exp]" && b != 0 && (++i >= array.Length || array[i][0].GetInt32() != 0 || !array[i][1].TryGetInt32(out var value) || value < 0 || !experience.TryAdd(b, value)))
			{
				throw new InvalidDataException("Invalid premium experience effect");
			}
			if (text != "[over equipinfo]" || b == 0)
			{
				continue;
			}
			int int2 = array[++i][1].GetInt32();
			if (int2 < 0 || int2 > 256 || i + 2 * int2 >= array.Length)
			{
				throw new InvalidDataException("Invalid premium equipment effect count");
			}
			for (int j = 0; j < int2; j++)
			{
				int int3 = array[++i][1].GetInt32();
				int int4 = array[++i][1].GetInt32();
				if (int3 < 0 || int4 < 0 || !equipment.TryAdd((b, int3), int4))
				{
					throw new InvalidDataException("Invalid premium equipment effect");
				}
			}
		}
	}
}
