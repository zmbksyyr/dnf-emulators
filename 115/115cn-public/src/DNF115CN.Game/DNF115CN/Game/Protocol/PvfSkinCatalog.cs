using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSkinCatalog
{
	private readonly Dictionary<uint, PvfSkin> skins;

	private readonly uint? firstCutscene;

	private readonly uint? secondCutscene;

	private readonly uint? raidPartyListFrame;

	private readonly uint? defaultSpray;

	private readonly uint? defaultAirship;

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

	public bool SupportsEmoticons { get; }

	public bool SupportsRaidPartyListFrames => raidPartyListFrame.HasValue;

	public bool SupportsSprays => defaultSpray.HasValue;

	public bool SupportsAirshipEffects => defaultAirship.HasValue;

	public uint? RaidPartyListFrame => raidPartyListFrame;

	public uint? DefaultSpray => defaultSpray;

	public uint? DefaultAirship => defaultAirship;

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

	public uint Teleport => defaultAirship ?? Default("skin/teleport/default.skn");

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
		raidPartyListFrame = source2.SingleOrDefault((PvfSkin s) => s.Path.Equals("skin/partylistframe/default.skn", StringComparison.OrdinalIgnoreCase))?.Id;
		defaultSpray = source2.SingleOrDefault((PvfSkin s) => s.Path.Equals("skin/spray/default_spray.skn", StringComparison.OrdinalIgnoreCase))?.Id;
		defaultAirship = source2.SingleOrDefault((PvfSkin s) => s.Path.Equals("skin/teleport/default.skn", StringComparison.OrdinalIgnoreCase))?.Id;
		SupportsEmoticons = source2.Any((PvfSkin s) => s.Type == "instant emoticon");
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
		if (SupportsSprays && !Fits(defaultSpray.Value, 7u, 0))
		{
			throw new InvalidDataException("Invalid default spray family");
		}
		if (SupportsAirshipEffects && !Fits(defaultAirship.Value, 8u, 0))
		{
			throw new InvalidDataException("Invalid default airship effect family");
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
			3u => new uint[4], 
			6u => new uint[1] { CumulativeFont }, 
			7u => SupportsSprays ? new uint[1] { defaultSpray.Value } : throw new InvalidDataException("Missing default spray skin"), 
			8u => SupportsAirshipEffects ? new uint[1] { defaultAirship.Value } : throw new InvalidDataException("Missing default airship skin"), 
			_ => throw new InvalidDataException("Unsupported skin category"), 
		};
	}

	public bool IsDefault(uint id)
	{
		if (!Frames.Contains(id) && id != NormalFont && id != CumulativeFont && id != firstCutscene && id != secondCutscene && id != raidPartyListFrame && id != defaultSpray)
		{
			return id == defaultAirship;
		}
		return true;
	}

	public bool IsRaidPartyListFrame(uint id)
	{
		return SupportsRaidPartyListFrames && skins.TryGetValue(id, out PvfSkin? value) && value.Type == "party frame" && value.SubType == "raid party list frame";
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
				if (((subType != null && subType.Length == 0) || subType == "party request frame" || subType == "character info BG" || (SupportsRaidPartyListFrames && subType == "raid party list frame")) ? true : false)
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
			case "instant emoticon":
				result = (byte)3;
				break;
			case "spray":
				result = SupportsSprays ? (byte?)7 : null;
				break;
			case "airship effect":
				result = SupportsAirshipEffects ? (byte?)8 : null;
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
		if (category == 3 && SupportsEmoticons && slot >= 0 && slot < 4 && id == 0)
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
		case 3u:
			return SupportsEmoticons && slot >= 0 && slot < 4 && value.Type == "instant emoticon";
		case 7u:
			return SupportsSprays && slot == 0 && value.Type == "spray";
		case 8u:
			return SupportsAirshipEffects && slot == 0 && value.Type == "airship effect";
		default:
			return false;
		}
	}

	public SkinUnlock Unlock(PvfContentRecord item, bool permanent = false, uint? weapon = null)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[action type]");
		JsonElement[] array2 = PvfUpgradeTicket.Values(item, "[action target]");
		JsonElement[] array3 = PvfUpgradeTicket.Values(item, "[action expiration info]");
		bool validPlaces = !item.Sections.TryGetProperty("[action usable place]", out var places) ||
            places.ValueKind == JsonValueKind.Array && places.GetArrayLength() != 0 &&
            places.EnumerateArray().All(row => row.ValueKind == JsonValueKind.Array && row.GetArrayLength() != 0 &&
                row.EnumerateArray().All(v => v.ValueKind == JsonValueKind.String &&
                    v.GetString() is "[village]" or "[seria room]" or "[dont use assult]"));
		if (array.Length < 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[add skin storage]")
		{
			throw new InvalidDataException($"Unsupported skin registration action for item {item.Id}");
		}
		uint[] skinIds = new uint[array.Length - 1];
		for (int i = 0; i < skinIds.Length; i++)
		{
			if (!array[i + 1].TryGetUInt32(out uint value))
			{
				throw new InvalidDataException($"Unsupported skin registration action for item {item.Id}");
			}
			if (weapon is uint source)
			{
				if (item.Id is not (10308800 or 490012391) || source is 0 or uint.MaxValue || skins.ContainsKey(source) ||
				    skinIds.Length != 1 || value != 40000 || !skins.TryGetValue(value, out var template) || template.Type != "weapon skin" ||
				    array2.Length != 1 || array2[0].ToString() != "[character]" || array3.Length != 1 || array3[0].ToString() != "[unlimit]")
					throw new InvalidDataException("Weapon appearance template mismatch");
				skinIds[i] = source;
				continue;
			}
			if (!Page(value).HasValue)
			{
				string family = skins.TryGetValue(value, out PvfSkin? skin)
					? (string.IsNullOrEmpty(skin.SubType) ? skin.Type : skin.Type + "/" + skin.SubType)
					: "missing-in-skin-lst";
				throw new InvalidDataException($"Unsupported skin family '{family}' (skin={value}) for item {item.Id}");
			}
			if (IsDefault(value))
			{
				throw new InvalidDataException($"Cannot register default skin {value} for item {item.Id}");
			}
			skinIds[i] = value;
		}
		bool accountWide;
		if (array2.Length == 0)
		{
			accountWide = false;
		}
		else
		{
			if (array2.Length != 1 || array2[0].ValueKind != JsonValueKind.String)
			{
				throw new InvalidDataException($"Unsupported skin ownership scope shape for item {item.Id}");
			}
			string? target = array2[0].GetString();
			accountWide = target switch
			{
				"[account]" => true,
				"[character]" or "[charcter]" or "[trade]" => false,
				_ => throw new InvalidDataException($"Unsupported skin ownership scope '{target}' for item {item.Id}")
			};
		}
		bool durationAllowed = array3.Length == 1 && array3[0].ValueKind == JsonValueKind.String && array3[0].GetString() == "[unlimit]";
		if (permanent && array3.Length >= 1 && array3[0].ValueKind == JsonValueKind.String)
		{
			durationAllowed = array3[0].GetString() switch
			{
				"[unlimit]" => array3.Length == 1,
				"[fatigue time monthly]" => array3.Length == 1,
				"[period]" => array3.Length == 2 && array3[1].ValueKind == JsonValueKind.Number && array3[1].TryGetInt32(out int days) && days > 0,
				"[date]" => array3.Length == 2 && array3[1].ValueKind == JsonValueKind.String && DateTime.TryParseExact(array3[1].GetString(),
					"yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
				_ => false
			};
		}
		if (!durationAllowed || !validPlaces)
		{
			throw new InvalidDataException($"Unsupported skin duration or use location for item {item.Id}");
		}
		return new SkinUnlock(skinIds[0], accountWide, skinIds.Length > 1 ? skinIds[1..] : null);
	}
}
