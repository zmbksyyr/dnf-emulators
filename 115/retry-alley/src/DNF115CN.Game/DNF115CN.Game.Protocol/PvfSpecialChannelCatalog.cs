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

	public const string DetailsPath = "etc/cs_channeldetails.cos";

	public const string TownPath = "etc/channeltownlist.cos";

	public const string WeeklyPath = "etc/weeklydungeon.etc";

	public const string FamePath = "etc/dungeonetc/antievilinfo.etc";

	public IReadOnlyDictionary<int, Entry> Entries { get; }

	public IReadOnlyDictionary<int, uint> ChannelMinimumFame { get; }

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
		// 旧表 etc/enterablespecialchannel.cos 完全没有 115 级攻坚战的条目
		// （type 112/120/121/126 不在旧表里），现代表 etc/cs_channeldetails.cos 才有，
		// 且带 [open event]：112/120→899（德莱泽）、121/126→689（崩溃之圣者米歇尔）。
		// 这里按现代表补建 Entry；解析不到时用实测值兜底。
		Dictionary<int, (int? Level, int? Event)> details = new Dictionary<int, (int?, int?)>();
		try
		{
			foreach (IReadOnlyList<PvfToken> block in PvfSpecialFields.Blocks(read(DetailsPath), "Channel Info"))
			{
				int? detailType = PvfSpecialFields.OptionalInteger(block, "type");
				if (!detailType.HasValue)
				{
					continue;
				}
				details[detailType.GetValueOrDefault()] = (PvfSpecialFields.OptionalInteger(block, "level"), PvfSpecialFields.OptionalInteger(block, "open event"));
			}
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"[channel-details] read failed: {ex.GetType().Name}: {ex.Message}");
		}
		Console.Error.WriteLine($"[channel-details] parsed types={details.Count} events={details.Count(static d => d.Value.Event.HasValue)}");
		(int Type, int Level, int Event)[] knownRaids = new[] { (112, 115, 899), (120, 115, 899), (121, 115, 689), (126, 115, 689) };
		foreach ((int Type, int Level, int Event) raid in knownRaids)
		{
			int? raidEvent = raid.Event;
			int? raidLevel = raid.Level;
			if (details.TryGetValue(raid.Type, out (int? Level, int? Event) parsed))
			{
				raidEvent = parsed.Event ?? raidEvent;
				raidLevel = parsed.Level ?? raidLevel;
			}
			if (dictionary.TryGetValue(raid.Type, out Entry? existing))
			{
				if (!existing.OpenEvent.HasValue && raidEvent.HasValue)
				{
					dictionary[raid.Type] = existing with { OpenEvent = raidEvent };
				}
			}
			else
			{
				dictionary[raid.Type] = new Entry(raid.Type, null, raidLevel, raidEvent, null);
			}
		}
		foreach (KeyValuePair<int, (int? Level, int? Event)> detail in details)
		{
			if (detail.Value.Event.HasValue && dictionary.TryGetValue(detail.Key, out Entry? parsedEntry) && !parsedEntry.OpenEvent.HasValue)
			{
				dictionary[detail.Key] = parsedEntry with { OpenEvent = detail.Value.Event };
			}
		}
		Entries = dictionary;
		Dictionary<int, uint> channelMinimumFame = new Dictionary<int, uint>();
		foreach (IReadOnlyList<PvfToken> block in PvfSpecialFields.Blocks(read(FamePath), "specific info"))
		{
			int? channelKind = PvfSpecialFields.OptionalInteger(block, "channel kind");
			int? minimumFame = PvfSpecialFields.OptionalInteger(block, "channel enter min fame");
			if (channelKind.HasValue && minimumFame.HasValue)
			{
				int type = channelKind.GetValueOrDefault();
				int fame = minimumFame.GetValueOrDefault();
				if (type < 0 || fame < 0)
				{
					throw new InvalidDataException("Invalid special-channel fame admission");
				}
				uint value = checked((uint)fame);
				if (channelMinimumFame.TryGetValue(type, out uint prior))
				{
					if (prior != value)
					{
						throw new InvalidDataException("Conflicting special-channel fame admission");
					}
				}
				else
				{
					channelMinimumFame.Add(type, value);
				}
			}
		}
		ChannelMinimumFame = channelMinimumFame;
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
