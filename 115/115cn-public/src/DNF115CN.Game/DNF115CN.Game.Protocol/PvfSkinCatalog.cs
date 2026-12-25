using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSkinCatalog
{
	private readonly Dictionary<uint, PvfSkin> skins;

	private readonly uint? firstCutscene;

	private readonly uint? secondCutscene;

	public bool SupportsCutscenes
	{
		get
		{
			uint? num = firstCutscene;
			if (num.HasValue)
			{
				num = secondCutscene;
				return num.HasValue;
			}
			return false;
		}
	}

	public uint[] Cutscenes
	{
		get
		{
			if (!SupportsCutscenes)
			{
				throw new InvalidDataException("Missing current PVF awakening defaults");
			}
			return new uint[20]
			{
				secondCutscene.Value, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u,
				firstCutscene.Value, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u, 0u
			};
		}
	}

	public uint[] Frames { get; }

	public uint NormalFont { get; }

	public uint CumulativeFont { get; }

	public uint Teleport => Default("skin/teleport/default.skn");

	public IReadOnlyCollection<PvfSkin> Entries => skins.Values;

	public PvfSkinCatalog(JsonElement source)
	{
		if (source.GetProperty("schema").GetInt32() != 1)
		{
			throw new InvalidDataException("Invalid skin catalog schema");
		}
		PvfSkin[] source2 = source.GetProperty("skins").Deserialize<PvfSkin[]>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing skin catalog");
		skins = source2.ToDictionary((PvfSkin s) => s.Id);
		firstCutscene = source2.SingleOrDefault((PvfSkin s) => s.Path.Equals("skin/skillcutscene/default.skn", StringComparison.OrdinalIgnoreCase))?.Id;
		secondCutscene = source2.SingleOrDefault((PvfSkin s) => s.Path.Equals("skin/secondawakeningcutscene/default.skn", StringComparison.OrdinalIgnoreCase))?.Id;
		if (skins.Keys.Any((uint id) => (id == 0 || id == uint.MaxValue) ? true : false))
		{
			throw new InvalidDataException("Invalid skin identity");
		}
		Frames = new uint[3]
		{
			Default("skin/partyframe/default.skn"),
			Default("skin/partyrequestframe/default.skn"),
			Default("skin/characterinfobg/default.skn")
		};
		NormalFont = Default("skin/damagefont/default.skn");
		CumulativeFont = Default("skin/damagefont/default_sum.skn");
		for (int num = 0; num < Frames.Length; num++)
		{
			if (!Fits(Frames[num], 0u, num))
			{
				throw new InvalidDataException("Invalid default frame family");
			}
		}
		if (!Fits(NormalFont, 2u, 0) || !Fits(CumulativeFont, 6u, 0))
		{
			throw new InvalidDataException("Invalid default font family");
		}
		if (SupportsCutscenes && (!Fits(secondCutscene.Value, 1u, 0) || !Fits(firstCutscene.Value, 1u, 10)))
		{
			throw new InvalidDataException("Invalid default awakening family");
		}
	}

	private uint Default(string path)
	{
		return skins.Values.Single((PvfSkin s) => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase)).Id;
	}

	public uint[] Defaults(uint category)
	{
		return category switch
		{
			0u => Frames.ToArray(),
			1u => Cutscenes,
			2u => new uint[1] { NormalFont },
			6u => new uint[1] { CumulativeFont },
			_ => throw new InvalidDataException("Unsupported skin category"),
		};
	}

	public bool IsDefault(uint id)
	{
		if (!Frames.Contains(id) && id != NormalFont && id != CumulativeFont && id != firstCutscene)
		{
			return id == secondCutscene;
		}
		return true;
	}

	public byte? Page(uint id)
	{
		if (skins.TryGetValue(id, out PvfSkin value))
		{
			byte? result;
			switch (value.Type)
			{
			case "party frame":
			{
				string subType = value.SubType;
				if (((subType != null && subType.Length == 0) || subType == "party request frame" || subType == "character info BG") ? true : false)
				{
					result = 0;
					break;
				}
				goto default;
			}
			case "skill cutscene":
			{
				bool flag = SupportsCutscenes;
				if (flag)
				{
					string subType = value.SubType;
					bool flag2 = (((subType != null && subType.Length == 0) || subType == "second awakening cutscene") ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					result = (byte)1;
					break;
				}
				goto default;
			}
			case "damage font":
				result = (byte)2;
				break;
			default:
				result = null;
				break;
			}
			return result;
		}
		return null;
	}

	public bool Fits(uint id, uint category, int slot)
	{
		if (category == 1 && SupportsCutscenes && slot >= 0 && slot < 20 && id == 0)
		{
			return true;
		}
		if (!skins.TryGetValue(id, out PvfSkin value))
		{
			return false;
		}
		switch (category)
		{
		case 0u:
		{
			bool flag = value.Type == "party frame";
			if (flag)
			{
				string subType = value.SubType;
				flag = subType == slot switch
				{
					0 => "",
					1 => "party request frame",
					2 => "character info BG",
					_ => "unsupported",
				};
			}
			return flag;
		}
		case 1u:
			return SupportsCutscenes && slot >= 0 && slot < 20 && value.Type == "skill cutscene" && value.SubType == ((slot < 10) ? "second awakening cutscene" : "");
		case 2u:
		case 6u:
			return slot == 0 && value.Type == "damage font";
		default:
			return false;
		}
	}

	public SkinUnlock Unlock(PvfContentRecord item)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[action type]");
		JsonElement[] array2 = PvfUpgradeTicket.Values(item, "[action target]");
		JsonElement[] array3 = PvfUpgradeTicket.Values(item, "[action expiration info]");
		JsonElement[] source = PvfUpgradeTicket.Values(item, "[action usable place]");
		uint value = default;
		bool flag = array.Length != 2 || array[0].GetString() != "[add skin storage]" || !array[1].TryGetUInt32(out value) || !Page(value).HasValue || IsDefault(value) || array2.Length != 1;
		if (!flag)
		{
			string text = array2[0].GetString();
			bool flag2 = ((text == "[character]" || text == "[account]") ? true : false);
			flag = !flag2;
		}
		if (flag || array3.Length != 1 || array3[0].GetString() != "[unlimit]" || source.Any((JsonElement v) =>
		{
			bool flag3;
			switch (v.GetString())
			{
			case "[village]":
			case "[seria room]":
			case "[dont use assult]":
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			return !flag3;
		}))
		{
			throw new InvalidDataException("Unsupported skin family, ownership scope, duration or use location");
		}
		return new SkinUnlock(value, array2[0].GetString() == "[account]");
	}
}
