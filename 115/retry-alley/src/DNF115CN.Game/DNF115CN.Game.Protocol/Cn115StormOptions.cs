using System;
using System.Globalization;
using System.IO;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StormOptions
{
	public int DisconnectSeconds { get; set; } = 300;

	public int LocalResetDay { get; set; } = 4;

	public string PolicySource { get; set; } = "Local Storm week, Thursday at the configured fatigue reset clock; official reset not established";

	public void Validate()
	{
		int localResetDay = LocalResetDay;
		bool flag = ((localResetDay < 0 || localResetDay > 6) ? true : false);
		if (flag || DisconnectSeconds <= 0 || string.IsNullOrWhiteSpace(PolicySource))
		{
			throw new InvalidDataException("Invalid explicit local Storm policy");
		}
	}

	public string Week(DateTimeOffset now, Cn115FatigueOptions clock)
	{
		Validate();
		int utcOffsetMinutes = clock.UtcOffsetMinutes;
		bool flag = ((utcOffsetMinutes < -840 || utcOffsetMinutes > 840) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int resetHour = clock.ResetHour;
			bool flag3 = ((resetHour < 0 || resetHour > 23) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid local clock");
		}
		DateTime date = now.ToOffset(TimeSpan.FromMinutes(clock.UtcOffsetMinutes)).AddHours(-clock.ResetHour).Date;
		return date.AddDays(-((int)(date.DayOfWeek - LocalResetDay + 7) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}
}
