namespace Citris60.Server;

/// <summary>
/// s201：GM 活动 13「点券狂欢活动」—— 角色在角色选择界面点「游戏开始」进入赛丽亚房间（登录进城镇 SET_USER_POSITION 首次 town init）
/// 时，按当天（ExperienceAndFatigueRules.CurrentGameDay）给该角色发一封 GM 邮件：标题「点券狂欢活动」、正文固定、
/// 附件为 参数 点券（character_mail.cera = 活动参数，默认 1000；item = PVF 7749「点券」仅用于邮箱列表显示「点券 ×N」）。
/// 同一角色同一天只发一次（CreateSystemMail 的 source_key 幂等）；没进游戏的角色当天不会收到。
/// 玩家在邮箱点领取时，由 ServerSession.Mail 的 ClaimMailCeraAttachment 把 mail.cera 直接充入账号点券并下发 NOTI 53(CERA)。
/// </summary>
public sealed partial class ServerSession
{
    internal void GrantDailyCeraMailIfDue()
    {
        if (!character.selectedCharacterValid)
            return;
        if (!services.ActiveEventEffects(out EventEffects effects) || effects.DailyCeraReward == 0)
            return;

        long characterId = character.selectedCharacter.CharacterId;
        long day = ExperienceAndFatigueRules.CurrentGameDay();
        uint amount = (uint)effects.DailyCeraReward;
        var mail = new MailAttachment
        {
            Sender = EventCeraPartyRules.MailSender,
            Subject = EventCeraPartyRules.MailSubject,
            Body = EventCeraPartyRules.MailBody,
            Cera = amount,
            Item = new CharacterItem
            {
                ItemKey = EventCeraPartyRules.MailCeraItemId,
                ItemCount = amount,
                Space = 0,
                SlotIndex = ushort.MaxValue,
            },
        };
        string sourceKey = EventCeraPartyRules.SourceKey(characterId, day);
        bool mailed = services.Characters.CreateSystemMail(characterId, sourceKey, mail);
        DnfLog.Info(
            "event",
            $"daily cera mail character={characterId} day={day} cera={amount} mailed={(mailed ? 1u : 0u)} source_key={sourceKey}");
    }
}