namespace Citris60.Server;

/// <summary>
/// 60ACT8 客户端在登录/选角阶段发送的两个未命名命令（181 / 233）：
/// 服务端无需动作、也不回包（2026-12-16 直连实测：不回包不影响 登录→选角→进城镇 全链路）。
/// 这里显式承接，消除 default 分支的 "Citris unhandled command" WARN。
///  - 181: 登录响应后立刻发出，48B；body 开头 80 00 04 00 0C 00 00 00 03 00 00 00 01 86 80 00 ...
///  - 233: 角色列表下发后、SET_IP 之前发出，112B；body 开头 58 00 00 00 (88) + 88B 混淆数据
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_CITRIS_COMMAND_181(WireFrame frame)
    {
        DnfLog.Info("server",
            $"Citris command 181 received (known no-op) account={accountId} character={character.selectedCharacter.CharacterId} bytes={frame.Body.Length}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_CITRIS_COMMAND_233(WireFrame frame)
    {
        DnfLog.Info("server",
            $"Citris command 233 received (known no-op) account={accountId} character={character.selectedCharacter.CharacterId} bytes={frame.Body.Length}");
        return DispatchResult.Continue;
    }

    /// <summary>
    /// 60ACT8 客户端在收到部分服务端通知后会回一条 CMD 234，固定 16 字节：前 2 字节 = (标志, 被确认的通知号)，
    /// 其余 14 字节全 0。实测已见三种（n30~n43 + n80 + n157）：
    ///  - 切区域（SET_USER_AREA 38）之后：01 26 00 00 ... → 标志 1 + 通知号 0x26(38)
    ///  - 通关结算奖励（CLEAR_REWARD 35）之后：00 23 00 00 ... → 标志 0 + 通知号 0x23(35)
    ///  - 点券商城购买回执（CASH_SHOP 67）之后：01 43 00 00 ... → 标志 1 + 通知号 0x43(67)
    /// 在 CitrisCore 枚举里 234 = USE_VENDING_MACHINE，会被误判成"投币摇奖"并回失败包 00 11（error=17）。
    /// 客户端把 error 17 显示成「物品栏空间不足」弹窗 —— 每次商城购买后都会弹（n157：goods 100149 鬼剑士礼包
    /// 22:11:24 购买后紧接 `vending machine=17153 … error=17`，用户截图即此弹窗）。
    /// ⇒ 凡 16 字节、b[0]∈{0x00,0x01}、b[3..]全 0、且 u16@1（通知号）≠0 一律按 ACT8 回执 no-op；
    /// 仅 u16@1==0（形如 01 00 00 00 … = machine 1）才留给 CitrisCore 真正的售货机请求（机器号=1）。
    /// 2026-12-19 05:13 实测补充（n178 邮箱发送页）：被确认的号是 u16 LE —— 打开「发送邮件」页签时客户端发 288
    /// 请求、服务端回 type=1 id=288 的失败包（00 15）后，客户端回 `01 20 01 00 …` = 标志1 + 0x0120(288) + 全零。
    /// 旧判据要求 b[2..] 全 0，把 288 这种 >255 的号漏给了售货机 handler → 又回一个 00 11 失败包。
    /// </summary>
    internal static bool IsAct8Ack234(WireFrame frame)
    {
        byte[] b = frame.Body;
        if (frame.Type != 1 || b is null || b.Length != 16)
            return false;
        if (b[0] != 0x00 && b[0] != 0x01)
            return false;
        if (BinaryHelpers.RdU16(b.AsSpan(1, 2)) == 0)
            return false;
        for (int i = 3; i < b.Length; i++)
            if (b[i] != 0)
                return false;
        return true;
    }

    internal DispatchResult Handle_CITRIS_COMMAND_234_ACT8(WireFrame frame)
    {
        DnfLog.Info("server",
            $"Citris command 234 received (ACT8 notification ack flag={(byte)(frame.Body.Length > 0 ? frame.Body[0] : 0)} id={BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2))}) account={accountId} character={character.selectedCharacter.CharacterId} bytes={frame.Body.Length}");
        return DispatchResult.Continue;
    }

    /// <summary>
    /// 60ACT8 客户端「魔盒 + 魔锤」开启确认框（公告：需要携带 1 个魔锤才能开启…确认开启？）点「确认」后
    /// 发 CMD 223，16 字节定长 = u16 boxSlot + u16 keySlot + 12 字节零（与 221 MULTI_BOX_LOTTERY 的 ACT8 布局一致；
    /// 实测 n158 2026-12-18 22:34:53：plain=42 00 5F 00 00… → boxSlot=66 魔盒、keySlot=95 魔锤）。
    /// 同号的「遗忘之契约洗点」只有 u8(1)（或 16B 仅 b[0]=1）—— 两者按包体形状区分：
    /// 洗点包 b[1..] 全 0；开盒包 b[0..3] 是两个非零且互不相同的 u16 槽位。
    /// </summary>
    internal static bool IsAct8BoxOpen223(WireFrame frame)
    {
        byte[] b = frame.Body;
        if (frame.Type != 1 || b is null || b.Length != 16)
            return false;
        for (int i = 4; i < b.Length; i++)
            if (b[i] != 0)
                return false;
        ushort boxSlot = BinaryHelpers.RdU16(b.AsSpan(0, 2));
        ushort keySlot = BinaryHelpers.RdU16(b.AsSpan(2, 2));
        return boxSlot != 0 && keySlot != 0 && boxSlot != keySlot;
    }
}
