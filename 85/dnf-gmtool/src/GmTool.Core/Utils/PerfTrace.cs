using System;
using System.Diagnostics;

namespace GmTool.Core.Utils
{
    /// <summary>
    /// 开发用分段计时：只有环境变量 GMTOOL_TRACE=1 时才记录（平时 On=false，几乎零开销）。
    /// 结果经 Sink 写进 EXE 同级 log\白屏诊断.log（[TRACE] 开头），由 GmApiDispatcher 接好 Sink。
    ///
    ///   long t = PerfTrace.Start();
    ///   ...
    ///   PerfTrace.Lap(ref t, "背包", "读库");   // 记下这一段耗时并重新起表
    /// </summary>
    public static class PerfTrace
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("GMTOOL_TRACE") == "1";

        /// <summary>写日志的出口（宿主设置）。</summary>
        public static Action<string> Sink;

        public static long Start()
        {
            return On ? Stopwatch.GetTimestamp() : 0;
        }

        public static double Ms(long fromTicks)
        {
            return (Stopwatch.GetTimestamp() - fromTicks) * 1000.0 / Stopwatch.Frequency;
        }

        public static void Lap(ref long t, string scope, string step)
        {
            if (!On) return;
            long now = Stopwatch.GetTimestamp();
            Write(string.Format("[TRACE] {0} · {1} {2:0.0}ms", scope, step, (now - t) * 1000.0 / Stopwatch.Frequency));
            t = now;
        }

        // 本线程累计的数据库往返次数（每条 SQL / SET NAMES / 切库都算一次）。
        // 局域网里一次往返不到 1ms，看不出差别；数据库在外网时每次往返要几十 ms，这个数直接决定快慢。
        [ThreadStatic] private static int _roundTrips;

        public static void AddRoundTrips(int n)
        {
            if (On) _roundTrips += n;
        }

        /// <summary>取出并清零本线程的往返次数（接口开始前清一次、结束后取一次）。</summary>
        public static int TakeRoundTrips()
        {
            int n = _roundTrips;
            _roundTrips = 0;
            return n;
        }

        public static void Write(string line)
        {
            if (!On) return;
            var sink = Sink;
            if (sink != null)
            {
                try { sink(line); } catch { }
            }
        }
    }
}
