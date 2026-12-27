using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfRosterBackgroundCatalog
{
	public const string Path = "etc/selectcharacterver2/selectcharacterver2.etc";

	public IReadOnlySet<RosterBackgroundRecord> Backgrounds { get; }

	public PvfRosterBackgroundCatalog(JsonElement tokens)
	{
		JsonElement[] array = tokens.EnumerateArray().ToArray();
		HashSet<RosterBackgroundRecord> hashSet = new HashSet<RosterBackgroundRecord>();
		bool flag = false;
		bool flag2 = false;
		int num = -1;
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() != 3)
			{
				continue;
			}
			string text = array[i][1].GetString();
			if (text == "[background image]" && !flag)
			{
				flag = true;
			}
			else
			{
				if (!flag)
				{
					continue;
				}
				switch (text)
				{
				case "[group]":
					if (num >= 0 || i + 1 == array.Length)
					{
						throw new InvalidDataException("Invalid background group");
					}
					num = array[++i][1].GetInt32();
					break;
				case "[image]":
				{
					bool flag3 = ((num < 0 || num > 1) ? true : false);
					if ((flag3 | flag2) || i + 1 == array.Length || !array[i + 1][1].TryGetUInt16(out var value) || value > 32767 || !hashSet.Add(new RosterBackgroundRecord((byte)num, value)))
					{
						throw new InvalidDataException("Invalid background image");
					}
					i++;
					flag2 = true;
					break;
				}
				case "[/image]":
					if (!flag2)
					{
						throw new InvalidDataException("Unmatched background image");
					}
					flag2 = false;
					break;
				case "[/group]":
					if ((num < 0) | flag2)
					{
						throw new InvalidDataException("Unclosed background image");
					}
					num = -1;
					break;
				case "[/background image]":
					if ((num >= 0) | flag2)
					{
						throw new InvalidDataException("Unclosed background group");
					}
					flag = false;
					break;
				}
			}
		}
		if ((flag | flag2) || num >= 0 || !hashSet.Contains(new RosterBackgroundRecord(0, 0)))
		{
			throw new InvalidDataException("Incomplete background catalog");
		}
		Backgrounds = hashSet;
	}

	public RosterBackgroundUnlock Ticket(PvfContentRecord item, DateTimeOffset now, bool permanent = false)
	{
		JsonElement[] array = PvfUpgradeTicket.Values(item, "[action type]");
		JsonElement[] array2 = PvfUpgradeTicket.Values(item, "[action expiration info]");
		bool validPlaces = !item.Sections.TryGetProperty("[action usable place]", out var places) ||
			(places.ValueKind == JsonValueKind.Array && places.GetArrayLength() != 0 &&
			 places.EnumerateArray().All((JsonElement row) => row.ValueKind == JsonValueKind.Array && row.GetArrayLength() != 0 &&
				 row.EnumerateArray().All((JsonElement v) => v.ValueKind == JsonValueKind.String &&
					 v.GetString() is "[village]" or "[seria room]" or "[dont use assult]")));
		if (array.Length != 3 || array[0].GetString() != "[change bg select character]" || array[1].GetInt32() != 1 || !array[2].TryGetUInt16(out var value) || !Backgrounds.Contains(new RosterBackgroundRecord(1, value)) || array2.Length == 0 || !validPlaces)
		{
			throw new InvalidDataException("Unsupported current background ticket");
		}
		checked
		{
			long num;
			switch (array2[0].GetString())
			{
			case "[unlimit]":
				if (array2.Length == 1)
				{
					num = 0L;
					break;
				}
				goto default;
			case "[period]":
			{
				if (array2.Length == 2 && array2[1].TryGetInt32(out var value2) && value2 > 0)
				{
					num = permanent ? 0L : now.ToUnixTimeSeconds() + unchecked((long)value2) * 86400L;
					break;
				}
				goto default;
			}
			case "[date]":
			{
				if (array2.Length == 2 && DateTime.TryParseExact(array2[1].GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
				{
					num = permanent ? 0L : new DateTimeOffset(DateTime.SpecifyKind(result, DateTimeKind.Unspecified), TimeSpan.FromHours(8)).ToUnixTimeSeconds();
					break;
				}
				goto default;
			}
			default:
				throw new InvalidDataException("Unsupported background authorization duration");
			}
			long num2 = num;
			if (num2 != 0L && (num2 <= now.ToUnixTimeSeconds() || num2 > int.MaxValue))
			{
				throw new InvalidDataException("Background authorization has expired or overflows client time");
			}
			return new RosterBackgroundUnlock(new RosterBackgroundRecord(1, value), num2, now.ToUnixTimeSeconds());
		}
	}
}
