using System;
using System.Runtime.InteropServices;

namespace DNF115CN.Server.Diagnostics;

/// <summary>
/// 把系统定时器精度抬到 1ms。默认 15.6ms 的粒度会让 5ms 的发送节流实际睡 15ms 以上，
/// 一次背包快照 7~8 个包就会多花 70~100ms。只影响本进程的定时器精度，退出时恢复。
/// </summary>
public static class TimerResolution
{
	[DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
	private static extern uint TimeBeginPeriod(uint period);

	[DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
	private static extern uint TimeEndPeriod(uint period);

	private static bool _raised;

	public static void Raise(uint milliseconds = 1)
	{
		if (_raised || !OperatingSystem.IsWindows())
		{
			return;
		}
		if (TimeBeginPeriod(milliseconds) == 0)
		{
			_raised = true;
		}
	}

	public static void Restore(uint milliseconds = 1)
	{
		if (!_raised || !OperatingSystem.IsWindows())
		{
			return;
		}
		TimeEndPeriod(milliseconds);
		_raised = false;
	}
}
