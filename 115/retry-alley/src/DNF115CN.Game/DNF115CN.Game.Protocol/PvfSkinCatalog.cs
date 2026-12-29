using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSkinCatalog
{
	public Cn115LocalActivityCalendar LocalCalendar { get; init; }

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
			0u => Frames.Concat(new uint[] { skins.Values.SingleOrDefault(s => IsImplicitRaidFrameDefault(s.Id))?.Id ?? 0 })
				.Concat(new uint[16]).ToArray(),
			1u => Cutscenes, 
			2u => new uint[1] { NormalFont }, 
			3u => new uint[4],
			4u => new uint[1],
			6u => new uint[1] { CumulativeFont }, 
			7u => new uint[1],
			8u => new uint[1] { Teleport },
			_ => throw new InvalidDataException("Unsupported skin category"), 
		};
	}

	public bool IsDefault(uint id)
	{
		if (IsImplicitRaidFrameDefault(id) || (skins.TryGetValue(id, out PvfSkin skin)
			&& skin.Path.Equals("skin/teleport/default.skn", StringComparison.OrdinalIgnoreCase)))
			return true;
		if (!Frames.Contains(id) && id != NormalFont && id != CumulativeFont && id != firstCutscene)
		{
			return id == secondCutscene;
		}
		return true;
	}

	public bool IsImplicitRaidFrameDefault(uint id) =>
		skins.TryGetValue(id, out PvfSkin skin)
		&& skin.Type == "party frame"
		&& skin.SubType == "raid party list frame"
		&& skin.Path.Equals("skin/partylistframe/default.skn", StringComparison.OrdinalIgnoreCase);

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
				if (((subType != null && subType.Length == 0) || subType == "party request frame" || subType == "character info BG" || subType == "raid party list frame") ? true : false)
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
			case "weapon skin":
				result = (byte)4;
				break;
			case "spray":
				result = (byte)7;
				break;
			case "airship effect":
				result = (byte)8;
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
		if (id == 0 && ((category == 0 && slot is >= 3 and < 20)
			|| (category == 3 && slot is >= 0 and < 4)
			|| (category is 4 or 7 or 8 && slot == 0)))
			return true;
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
			if (slot is >= 3 and < 20)
				return value.Type == "party frame" && value.SubType == "raid party list frame";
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
			return slot is >= 0 and < 4 && value.Type == "instant emoticon";
		case 4u:
			return slot == 0 && value.Type == "weapon skin";
		case 7u:
			return slot == 0 && value.Type == "spray";
		case 8u:
			return slot == 0 && value.Type == "airship effect";
		default:
			return false;
		}
	}

	// [SERVER_POLICY] The pinned catalog misspells the target on these character-only
	// second-awakening tickets. Never infer an account grant, or accept a different pair.
	private bool IsLocalCharacterCutscene(long item, uint[] ids, JsonElement[] expiration) =>
		LocalCalendar != null && ids.Length == 1 && Fits(ids[0], 1, 0) && expiration.Length == 1 &&
		expiration[0].ValueKind == JsonValueKind.String && expiration[0].GetString() == "[unlimit]" &&
		(item, ids[0]) is
			(10358855, 100046u) or (10421147, 100046u) or (10362272, 100047u) or
			(10400363, 100048u) or (10406697, 100049u) or (10409139, 100049u) or
			(10409142, 100049u) or (10406698, 100050u) or (10406699, 100051u) or
			(10408198, 100052u) or (10408197, 100053u) or (10413913, 100056u) or
			(10419669, 100056u) or (10413916, 100057u) or (10419673, 100057u) or
			(10414321, 100058u) or (10422318, 100060u) or (10422319, 100061u) or
			(10422911, 100062u) or (10422910, 100063u) or (490040476, 430000295u) or
			(490040925, 430000313u) or (490042862, 430000343u) or (490043848, 430000360u);

	public SkinUnlock Unlock(PvfContentRecord item, DateTimeOffset? now = null)
	{
		// [SERVER_POLICY] Both older character font tickets use nested index 6.
		// Its paired modern ticket 10164635 links that index to the battleship skin.
		// Keep the explicit date from the machine field, not the differing tooltip.
		if (LocalCalendar != null && item.Id is 490008466 or 490005476)
        {
            bool hiddenQuest = item.Id == 490005476;
            if (hiddenQuest && (item.Path != "stackable/490005001/chn_490005476.stk" || PvfConsumableRules.Read(item).MinimumLevel != 86))
                throw new InvalidDataException("Unexpected battleship quest ticket");
            string expectedEnd = hiddenQuest ? "2018-09-27 06:00:00" : "2018-12-31 06:00:00";
			var action = PvfUpgradeTicket.Values(item, "[action type]");
			var index = PvfUpgradeTicket.Values(item, "[index]");
			var term = PvfUpgradeTicket.Values(item, "[expiration info]");
			if (action.Length != 1 || action[0].ValueKind != JsonValueKind.String || action[0].GetString() != "[add damage font skin]"
				|| !item.Sections.TryGetProperty("[damage font info]", out _)
				|| index.Length != 1 || index[0].ValueKind != JsonValueKind.Number || !index[0].TryGetInt32(out int font) || font != 6
				|| term.Length != 2 || term[0].ValueKind != JsonValueKind.String || term[0].GetString() != "[date]"
				|| term[1].ValueKind != JsonValueKind.String || term[1].GetString() != expectedEnd
				|| item.Sections.TryGetProperty("[action target]", out _) || item.Sections.TryGetProperty("[action expiration info]", out _)
				|| !skins.TryGetValue(7, out var legacy) || legacy.Type != "damage font" || IsDefault(7) || !Fits(7, 2, 0)
				|| legacy.Path != "skin/damagefont/chn_damagefont/battleship_font.skn")
				throw new InvalidDataException("Unrecognized historical character font ticket");
			var use = now ?? DateTimeOffset.UtcNow;
			long authored = new DateTimeOffset(DateTime.ParseExact(expectedEnd, "yyyy-MM-dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture), Cn115LocalActivityCalendar.Zone).ToUnixTimeSeconds();
			long until = LocalCalendar.ResolveAuthorization(authored, use);
			if (until < use.ToUnixTimeSeconds() || until > int.MaxValue) throw new InvalidDataException("Invalid font authorization time");
			return new SkinUnlock(7, false, until, NowSeconds: use.ToUnixTimeSeconds()) { PreserveActiveTerm = until != authored };
		}
		JsonElement[] array = ReadValues(item, "[action type]");
		JsonElement[] array2 = ReadValues(item, "[action target]");
		JsonElement[] array3 = ReadValues(item, "[action expiration info]");
		JsonElement[] source = ReadValues(item, "[action usable place]", combine: true);
		JsonElement[] restrictions = ReadValues(item, "[impossible contents]", combine: true);
		if (restrictions.Any(value => value.ValueKind != JsonValueKind.String || value.GetString() != "gift"))
			throw new InvalidDataException("Unsupported skin consumable content restriction");
		uint[] ids = array.Skip(1).Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out uint id) ? id : 0u).ToArray();
		bool flag = array.Length < 2 || array[0].ValueKind != JsonValueKind.String || array[0].GetString() != "[add skin storage]"
			|| ids.Any(id => id == 0 || !Page(id).HasValue || IsDefault(id))
			|| ids.Distinct().Count() != ids.Length || array2.Length != 1 || array2[0].ValueKind != JsonValueKind.String;
		if (!flag)
		{
			string text = array2[0].GetString();
			bool flag2 = text is "[character]" or "[account]"
				|| (text == "[charcter]" && IsLocalCharacterCutscene(item.Id, ids, array3));
			flag = !flag2;
		}
		if (flag || array3.Length == 0 || array3[0].ValueKind != JsonValueKind.String || source.Any(delegate(JsonElement v)
		{
			if (v.ValueKind != JsonValueKind.String) return true;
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
		DateTimeOffset moment = now ?? DateTimeOffset.UtcNow;
		long nowSeconds = moment.ToUnixTimeSeconds();
		long expiry;
		bool historicalTerm = false;
		switch (array3[0].GetString())
		{
		case "[unlimit]" when array3.Length == 1:
			expiry = 0;
			break;
		case "[period]" when array3.Length == 2 && array3[1].ValueKind == JsonValueKind.Number && array3[1].TryGetInt32(out int days) && days > 0:
			expiry = checked(nowSeconds + days * 86400L);
			break;
		case "[date]" when array3.Length == 2 && array3[1].ValueKind == JsonValueKind.String && DateTime.TryParseExact(array3[1].GetString(), "yyyy-MM-dd HH:mm:ss",
			CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime local):
			expiry = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(8)).ToUnixTimeSeconds();
			if (LocalCalendar != null)
			{
				long effective = LocalCalendar.ResolveAuthorization(expiry, moment);
				historicalTerm = effective != expiry;
				expiry = effective;
			}
			break;
		default:
			throw new InvalidDataException("Unsupported skin authorization duration");
		}
		if (expiry != 0 && (expiry < nowSeconds || expiry > int.MaxValue))
			throw new InvalidDataException("Skin authorization has expired or exceeds client time");
		if (expiry != 0 && array2[0].GetString() == "[character]" && ids.Any(id => Page(id) == 4))
			throw new InvalidDataException("The native character weapon-skin list has no expiry field");
		return new SkinUnlock(ids[0], array2[0].GetString() == "[account]", expiry, ids.Skip(1).ToArray(), nowSeconds)
			{ PreserveActiveTerm = historicalTerm };
	}

	private static JsonElement[] ReadValues(PvfContentRecord item, string section, bool combine = false)
	{
		if (!item.Sections.TryGetProperty(section, out JsonElement groups)) return Array.Empty<JsonElement>();
		if (groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0
			|| groups.EnumerateArray().Any(group => group.ValueKind != JsonValueKind.Array))
			throw new InvalidDataException("Invalid skin section: " + section);
		if (combine) return groups.EnumerateArray().SelectMany(group => group.EnumerateArray()).ToArray();
		if (groups.EnumerateArray().Any(group => !JsonElement.DeepEquals(group, groups[0])))
			throw new InvalidDataException("Ambiguous skin section: " + section);
		return groups[0].EnumerateArray().ToArray();
	}
}
