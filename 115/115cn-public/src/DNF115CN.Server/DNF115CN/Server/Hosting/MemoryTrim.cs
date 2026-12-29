using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace DNF115CN.Server.Diagnostics;

public static class MemoryTrim
{
	[DllImport("psapi.dll", SetLastError = true)]
	private static extern bool EmptyWorkingSet(IntPtr process);

	[DllImport("kernel32.dll")]
	private static extern IntPtr GetCurrentProcess();

	/// <summary>
	/// 启动装载完成后整理一次：压缩 LOH、回收 gen2，并把已用物理页还给系统。
	/// PVF 名称块、字符串池解压等一次性大块在此时释放，避免常驻进任务管理器的“内存”。
	/// 不周期性守护（不在运行期反复 GC/EmptyWorkingSet），避免游戏内拾取/放技能卡顿。
	/// </summary>
	public static (long Before, long After) Run()
	{
		long before = Environment.WorkingSet / 1048576;
		try
		{
			GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
			GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
			GC.WaitForPendingFinalizers();
			GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
			if (OperatingSystem.IsWindows())
			{
				EmptyWorkingSet(GetCurrentProcess());
			}
		}
		catch (Exception)
		{
		}
		return (before, Environment.WorkingSet / 1048576);
	}
}
