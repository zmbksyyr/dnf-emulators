using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSpecialChannelCatalog
{
	public sealed record Entry(int Channel, int? UnlockQuest, int? MinimumLevel, int? OpenEvent, int? MinimumGrowth)
	{
		public int? EnterQuestBitPosition { get; set; }

		public int? AccountEnterQuestBitPosition { get; set; }

		public bool OpenByQuestAccept { get; set; }
	}

	public const string EntryPath = "etc/enterablespecialchannel.cos";

	public const string CsDetailsPath = "etc/cs_channeldetails.cos";

	public const string TownPath = "etc/channeltownlist.cos";

	public const string WeeklyPath = "etc/weeklydungeon.etc";

	public IReadOnlyDictionary<int, Entry> Entries { get; }

	public IReadOnlyDictionary<int, int> Towns { get; }

	public DayOfWeek WeeklyResetDay { get; }
    private readonly Lazy<IReadOnlyDictionary<int, ushort>> csRaidEvents;
    public ushort RaidOpenEvent(int type) => csRaidEvents.Value.TryGetValue(type, out ushort id) ? id :
        throw new InvalidDataException($"Missing CS channel open event for {type}");

	public PvfSpecialChannelCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		csRaidEvents = new(() => Cn110RaidChannelEvents.Read(read));
        Dictionary<int, Entry> dictionary = new Dictionary<int, Entry>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(read("etc/enterablespecialchannel.cos"), "entarable quest by channel").Single(), "channel"))
		{
			int num = PvfSpecialFields.Integer(item, "type");
			int? num2 = PvfSpecialFields.OptionalInteger(item, "quest index");
			int? num3 = PvfSpecialFields.OptionalInteger(item, "limit level");
			int? num4 = PvfSpecialFields.OptionalInteger(item, "limit grow");
			int? num5 = PvfSpecialFields.OptionalInteger(item, "account enter quest bit position");
			bool openByQuestAccept = item.Any((PvfToken t) => t.Kind == 3 && t.Label == "open by quest accept");
			Entry value = new Entry(num, (num2.HasValue && num2.GetValueOrDefault() > 0) ? num2 : ((int?)null), num3, PvfSpecialFields.OptionalInteger(item, "open event"), num4)
			{
				EnterQuestBitPosition = PvfSpecialFields.OptionalInteger(item, "enter quest bit position"),
				AccountEnterQuestBitPosition = num5,
				OpenByQuestAccept = openByQuestAccept
			};
			if (num < 0 || num3 < 1 || num2 < -1 || num4 < 0 || (num5.HasValue && (num5.GetValueOrDefault() < 0 || num5.GetValueOrDefault() > 31)) || !dictionary.TryAdd(num, value))
			{
				throw new InvalidDataException("Invalid special-channel admission");
			}
		}
		SupplementMissingMinimumLevelsFromCsDetails(read, dictionary);
		Entries = dictionary;
		Dictionary<int, int> dictionary2 = new Dictionary<int, int>();
		foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(read("etc/channeltownlist.cos"), "channel info"))
		{
			int num5 = PvfSpecialFields.Integer(item2, "channel index");
			int num6 = PvfSpecialFields.Integer(item2, "town index");
			if (num5 < 0 || num6 <= 0 || !dictionary2.TryAdd(num5, num6))
			{
				throw new InvalidDataException("Invalid special-channel town");
			}
		}
		Towns = dictionary2;
		int num7 = PvfSpecialFields.Integer(read("etc/weeklydungeon.etc"), "reset day index");
		if ((num7 < 0 || num7 > 6) ? true : false)
		{
			throw new InvalidDataException("Invalid weekly dungeon reset day");
		}
		WeeklyResetDay = (DayOfWeek)num7;
	}

	public string Week(DateTimeOffset now, TimeSpan utcOffset, TimeSpan resetClock, int? resetDay = null)
	{
		bool flag = resetClock < TimeSpan.Zero || resetClock >= TimeSpan.FromDays(1);
		if (!flag)
		{
			bool flag2;
			switch (resetDay)
			{
			default:
				flag2 = true;
				break;
			case null:
			case 0:
			case 1:
			case 2:
			case 3:
			case 4:
			case 5:
			case 6:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("resetClock");
		}
		DateTime dateTime = now.ToOffset(utcOffset).DateTime - resetClock;
		int num = resetDay ?? ((int)WeeklyResetDay);
		return dateTime.Date.AddDays(-((int)(dateTime.DayOfWeek - num + 7) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	private static void SupplementMissingMinimumLevelsFromCsDetails(Func<string, IReadOnlyList<PvfToken>> read, Dictionary<int, Entry> entries)
	{
		IReadOnlyList<PvfToken> details;
		try
		{
			details = read(CsDetailsPath);
		}
		catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or KeyNotFoundException or NotSupportedException or InvalidOperationException or InvalidDataException)
		{
			return;
		}
		if (details == null || details.Count == 0)
		{
			return;
		}
		try
		{
			foreach (IReadOnlyList<PvfToken> row in PvfSpecialFields.Blocks(details, "channel info"))
			{
				int? type = PvfSpecialFields.OptionalInteger(row, "type");
				if (!type.HasValue || type.Value < 0 || entries.ContainsKey(type.Value))
				{
					continue;
				}
				IReadOnlyList<PvfToken>? condition = PvfSpecialFields.Blocks(row, "enterable condition").FirstOrDefault();
				if (condition == null)
				{
					continue;
				}
				int? level = PvfSpecialFields.OptionalInteger(condition, "level") ?? PvfSpecialFields.OptionalInteger(condition, "limit level");
				if (level is >= 1)
				{
					entries.TryAdd(type.Value, new Entry(type.Value, null, level.Value, null, null));
				}
			}
		}
		catch (InvalidDataException)
		{
		}
	}
}
