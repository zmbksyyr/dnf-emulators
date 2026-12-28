namespace Citris60.Server;

/// <summary>
/// s201：GM 活动 13「点券狂欢活动」（原「继续投币」改名 + 完全替换效果）。
/// 活动期间，每天每个在角色选择界面点了「游戏开始」进入赛丽亚房间（登录进城镇）的角色，
/// 由 GM 邮件发放一次 GM 设定的点券（默认 1000，1~65535 可调）；没进游戏的角色不发，同一角色同一天只发一次。
/// 邮件附件用 PVF 7749「点券」做占位显示（「点券 ×N」）；玩家点领取时服务端按 mail.cera 直接充入账号点券并下发 NOTI 53(CERA)，
/// 该占位道具不会进背包（不改客户端）。
/// </summary>
public static class EventCeraPartyRules
{
    /// <summary>活动 13 邮件发件人。</summary>
    public const string MailSender = "GM";

    /// <summary>活动 13 邮件标题。</summary>
    public const string MailSubject = "点券狂欢活动";

    /// <summary>活动 13 邮件正文（用户指定固定文案）。</summary>
    public const string MailBody = "感谢勇士们的热爱与支持，欢迎参与点券狂欢活动，这是你的奖励，请查收！";

    /// <summary>邮件附件占位道具：PVF stackable 7749「点券」（仅用于邮箱列表显示「点券 ×N」，领取时按 mail.cera 直充账号点券）。</summary>
    public const uint MailCeraItemId = 7749u;

    /// <summary>每日点券默认值。</summary>
    public const ushort DefaultDailyCera = 1000;

    /// <summary>s202：每日点券上限 —— 65535 → 9,999,999（活动参数按 int 存取，不再受 ushort 限制）。</summary>
    public const int MaxDailyCera = 9_999_999;

    /// <summary>每日去重 sourceKey（同一角色同一天只发一封）。</summary>
    public static string SourceKey(long characterId, long gameDay) => $"ev13cera:{characterId}:{gameDay}";
}