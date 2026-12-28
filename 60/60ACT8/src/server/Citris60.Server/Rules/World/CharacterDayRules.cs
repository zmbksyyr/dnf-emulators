namespace Citris60.Server;

/// <summary>
/// id=41「角色活动」原版 1:1 规则（对应原版 CCharacterDayEvent / CUser::_processCharacterDayEvent /
/// CUserEventUtil::updateCharacterDayEvent / DB_UpdateCharacterDay）。
/// <para>
/// 触发条件（原版 FatigueUp.inc L116-133）：repeat 事件 0x29（=41）IsEventing 且
/// get_charac_job() == (short)GetEventJob()，随后 _processCharacterDayEvent(prevFatigue, v)：
/// prevFatigue = 扣前当日已用疲劳，v = 本次新增疲劳，total = prevFatigue + v。
/// </para>
/// <para>
/// 发奖表（原版 _processCharacterDayEvent.inc）：old 为扣前已用疲劳、old/30.0f 与 total/30.0f 取整为 dayA/dayB；
/// dayA==dayB 且跨 156 周界 → 7518×1（msg_75）；dayA→dayB = 0→1 → 7516×2（msg_71）；1→2 → 7516×4（msg_72）；
/// 2→3 → 7516×6（msg_73）；3→4 → 7517×1（msg_74）并 updateCharacterDayEvent(+1)；其余不发信。
/// </para>
/// </summary>
public static class CharacterDayRules
{
    /// <summary>parameter1 缺省 0xFFFF（-1）：s332 起「当日职业」= 位图集合，缺省/65535/bit6 均视为全职业生效。</summary>
    public const ushort JobUnspecified = 0xFFFF;

    /// <summary>ACT8 可用职业编号上限（0 鬼剑士 1 格斗家 2 神枪手 3 魔法师 4 圣职者 5 暗夜使者）；6 = 全职业输入码（位图 bit6）。含转职及一次觉醒职业（如剑魂、剑圣均属鬼剑士）。</summary>
    public const ushort MaxJob = 5;

    /// <summary>s332：当日职业集合位图 —— bit0..bit5 ↔ 职业 0..5，bit6（64）= 全职业；0..127 合法，65535/-1 也按全职业。GM 输入 "1/2" 由前端编码为 2|4=6。</summary>
    public const int JobBitAll = 1 << 6;
    public const int JobMaskMax = 0x7F;

    /// <summary>s332：参数（职业位图或 -1/65535）是否命中该角色职业（job = 角色基础职业 0..5）。</summary>
    public static bool JobMatches(int parameter, int job)
    {
        if (parameter < 0 || parameter == JobUnspecified || parameter > JobMaskMax)
            return true;
        if ((parameter & JobBitAll) != 0)
            return true;
        if (job < 0 || job > MaxJob)
            return false;
        return (parameter & (1 << job)) != 0;
    }

    /// <summary>7516 精力充沛饮料（stackable/event/characterday/drink_bursting.stk）。</summary>
    public const ushort ItemEnergizingDrink = 7516;

    /// <summary>7517 无限挑战活动抽奖券（stackable/event/characterday/ticket_event.stk）。</summary>
    public const ushort ItemLadderTicket = 7517;

    /// <summary>7518 无限挑战 - 疲劳恢复剂（stackable/event/characterday/recovery_fatigue.stk）。</summary>
    public const ushort ItemFatigueRecovery = 7518;

    /// <summary>系统邮件发件人。</summary>
    public const string MailSender = "活动奖励";

    // 原版 strings：etc/etc.kor.str game_server_msg_70..75（国服 etc.chn.str 70-75 全为占位符，中文为按韩文原文意译）。
    public const string MailSubject = "角色日"; // game_server_msg_70：캐릭터데이
    public const string BodyDrink30 = "您已消耗 30 点疲劳值。来一瓶精力充沛饮料，继续加油吧！"; // msg_71
    public const string BodyDrink60 = "您已消耗 60 点疲劳值。来一瓶精力充沛饮料，继续加油吧！"; // msg_72
    public const string BodyDrink90 = "您已消耗 90 点疲劳值。来一瓶精力充沛饮料，继续加油吧！"; // msg_73
    public const string BodyTicket120 = "您已消耗 120 点疲劳值。收下无限挑战活动抽奖券，参加抽奖吧！！"; // msg_74
    public const string BodyRecovery156 = "您已消耗 156 点疲劳值。还没结束呢，使用疲劳恢复剂再战地下城吧！！"; // msg_75

    public readonly record struct Reward(ushort ItemKey, ushort Count, string Subject, string Body, bool CountsTicketEntry);

    /// <summary>
    /// 原版 _processCharacterDayEvent 判定（不含职业匹配与事件开关判断，由调用方完成）。
    /// </summary>
    public static bool TryEvaluate(int oldUsedFatigue, int totalUsedFatigue, out Reward reward)
    {
        reward = default;
        // 原版：if (!(oldFatigue != 0 && total != 0 && oldFatigue < 0x9du)) return;
        if (oldUsedFatigue <= 0 || totalUsedFatigue <= 0 || oldUsedFatigue >= 0x9d)
            return false;

        // 原版：int dayA = (int)(oldFatigue / 30.0f); int dayB = (int)(total / 30.0f);（单精度浮点 + 截断）
        int dayA = (int)(oldUsedFatigue / 30.0f);
        int dayB = (int)(totalUsedFatigue / 30.0f);
        if (dayA == dayB)
        {
            // 同日跨周：int weekA = (int)(old / 156.0f); int weekB = (int)(total / 156.0f);
            int weekA = (int)(oldUsedFatigue / 156.0f);
            int weekB = (int)(totalUsedFatigue / 156.0f);
            if (weekA == weekB)
                return false;
            reward = new Reward(ItemFatigueRecovery, 1, MailSubject, BodyRecovery156, false);
            return true;
        }
        if (dayA == 0 && dayB == 1)
        {
            reward = new Reward(ItemEnergizingDrink, 2, MailSubject, BodyDrink30, false);
            return true;
        }
        if (dayA == 1 && dayB == 2)
        {
            reward = new Reward(ItemEnergizingDrink, 4, MailSubject, BodyDrink60, false);
            return true;
        }
        if (dayA == 2 && dayB == 3)
        {
            reward = new Reward(ItemEnergizingDrink, 6, MailSubject, BodyDrink90, false);
            return true;
        }
        if (dayA == 3 && dayB == 4)
        {
            reward = new Reward(ItemLadderTicket, 1, MailSubject, BodyTicket120, true);
            return true;
        }
        // 原版无 else return：itemId 保持 0，find_item(0) 为空 → 不发信。
        return false;
    }
}