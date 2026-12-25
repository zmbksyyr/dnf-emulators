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
		public int? EnterQuestBitPosition { get; init; }
	}

	public const string EntryPath = "etc/enterablespecialchannel.cos";

	public const string TownPath = "etc/channeltownlist.cos";

	public const string WeeklyPath = "etc/weeklydungeon.etc";

	public IReadOnlyDictionary<int, Entry> Entries { get; }

	public IReadOnlyDictionary<int, int> Towns { get; }

	public DayOfWeek WeeklyResetDay { get; }

	public PvfSpecialChannelCatalog(Func<string, IReadOnlyList<PvfToken>> read)
	{
		Dictionary<int, Entry> dictionary = new Dictionary<int, Entry>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(read("etc/enterablespecialchannel.cos"), "entarable quest by channel").Single(), "channel"))
		{
			int num = PvfSpecialFields.Integer(item, "type");
			int? num2 = PvfSpecialFields.OptionalInteger(item, "quest index");
			int? num3 = PvfSpecialFields.OptionalInteger(item, "limit level");
			int? num4 = PvfSpecialFields.OptionalInteger(item, "limit grow");
			Entry value = new Entry(num, (num2.HasValue && num2.GetValueOrDefault() > 0) ? num2 : ((int?)null), num3, PvfSpecialFields.OptionalInteger(item, "open event"), num4)
			{
				EnterQuestBitPosition = PvfSpecialFields.OptionalInteger(item, "enter quest bit position")
			};
			if (num < 0 || num3 < 1 || num2 < -1 || num4 < 0 || !dictionary.TryAdd(num, value))
			{
				throw new InvalidDataException("Invalid special-channel admission");
			}
		}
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
}
