using System;
using System.Diagnostics;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 死亡路径分段计时。DFO_TRACE_DEATH=1 时输出 DEATH-TRACE 行；关闭时零开销（只读一次环境变量）。
/// 目的：定位死亡回包尾段 800ms 花在哪一步，不改任何行为。
/// </summary>
internal static class OriginDeathTrace
{
    public static readonly bool On =
        string.Equals(Environment.GetEnvironmentVariable("DFO_TRACE_DEATH"), "1", StringComparison.Ordinal);

    public static Stopwatch Start() => Stopwatch.StartNew();

    public static void Mark(IProtocolLog log, string name, Stopwatch sw, long? connectionId)
    {
        if (!On) return;
        log.Write(ProtocolLogLevel.Info, "DEATH-TRACE", name + " " + sw.ElapsedMilliseconds + "ms", connectionId);
    }
}
