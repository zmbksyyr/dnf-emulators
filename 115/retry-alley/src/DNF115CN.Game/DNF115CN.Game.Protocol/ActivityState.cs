using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record ActivityState(Guid Revision, ActivitySetting[] Activities)
{
	public static readonly string[] Modes = new string[4] { "default", "on", "off", "scheduled" };

	public void Validate()
	{
		if (Activities == null || Activities.Select((ActivitySetting a) => a.Id).Distinct().Count() != Activities.Length)
		{
			throw new InvalidDataException("活动配置重复或为空。");
		}
		ActivitySetting[] activities = Activities;
		ActivitySetting activitySetting;
		for (int num = 0; num < activities.Length; Cn115Activities.ValidateTitle(activitySetting.Title), num++)
		{
			activitySetting = activities[num];
			int id = activitySetting.Id;
			bool flag = ((id <= 0 || id > 10999) ? true : false);
			if (flag || !Modes.Contains(activitySetting.Mode) || activitySetting.Revision < 1)
			{
				throw new InvalidDataException($"活动 {activitySetting.Id} 配置无效。");
			}
			long? startsAt;
			if (activitySetting.Mode == "scheduled")
			{
				startsAt = activitySetting.StartsAt;
				if (startsAt.HasValue)
				{
					long valueOrDefault = startsAt.GetValueOrDefault();
					startsAt = activitySetting.EndsAt;
					if (startsAt.HasValue)
					{
						long valueOrDefault2 = startsAt.GetValueOrDefault();
						if (valueOrDefault >= 0 && valueOrDefault2 > valueOrDefault && valueOrDefault2 <= uint.MaxValue)
						{
							goto IL_0172;
						}
					}
				}
				throw new InvalidDataException($"活动 {activitySetting.Id} 的定时区间无效。");
			}
			goto IL_0172;
			IL_0172:
			if (!(activitySetting.Mode == "on"))
			{
				continue;
			}
			startsAt = activitySetting.StartsAt;
			if (startsAt.HasValue)
			{
				long valueOrDefault3 = startsAt.GetValueOrDefault();
				if (valueOrDefault3 >= 0 && valueOrDefault3 <= uint.MaxValue)
				{
					continue;
				}
			}
			throw new InvalidDataException($"活动 {activitySetting.Id} 缺少开启时间。");
		}
	}
}
