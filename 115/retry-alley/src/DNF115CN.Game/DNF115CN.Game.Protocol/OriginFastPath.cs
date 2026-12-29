using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 战斗操作快速通道：副本内的攻击/死亡/拾取等高频包不做 GM 额度对账与通知（那两步会写库，
/// 每只怪死亡后会把连接占住 ~800ms，导致死亡/拾取"看起来在延迟"）。
/// 开关 DFO_FAST_COMBAT：默认 "1" 开启；设为 "0" 恢复原版（每包都做对账）。
/// 影响面：仅跳过 GM 额度快照/通知；副本进入、结算、离开等包仍照原逻辑执行。
/// </summary>
internal static class OriginFastPath
{
    private static readonly bool Enabled =
        !string.Equals(Environment.GetEnvironmentVariable("DFO_FAST_COMBAT"), "0", StringComparison.Ordinal);

    public static bool SkipPostDispatch(byte category, ushort opCode)
    {
        if (!Enabled || category != 1) return false;
        switch (opCode)
        {
            case 35:   // 普通攻击/受击上报
            case 38:   // 命中/伤害
            case 39:   // 怪物死亡
            case 43:   // 拾取回执
            case 45:   // 副本内动作
            case 191:  // 拾取
            case 283:  // 副本高频交互
                return true;
            default:
                return false;
        }
    }
}
