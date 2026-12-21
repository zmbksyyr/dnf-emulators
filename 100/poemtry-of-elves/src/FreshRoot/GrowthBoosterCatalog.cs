using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace FreshRoot;

// 升级加速作战（活动 368 / 任务奖励 851）目录数据，直接从 Script.pvf 的
// event/levelupandspecevent.evt 解析：首登奖励与 Lv10..Lv100 达成奖励（含邮件模板 key），
// 经 PvfModuleCache 按指纹缓存；PVF 不可用且无缓存时回退内置当前版本快照。
public static class GrowthBoosterCatalog
{
    public const int CacheSchemaVersion = 1;
    public const ushort ActivityId = 368;
    public const ushort ConnectEventId = 851;

    public sealed record LevelReward(int Level, long Item, int Count, string MailTitle, string MailBody);

    public sealed record Data(
        long FirstLoginItem,
        int FirstLoginCount,
        string FirstLoginMailTitle,
        string FirstLoginMailBody,
        LevelReward[] LevelRewards,
        int ConnectEventIndex);

    private static readonly object PayloadGate = new();
    private static Data? _payload;
    private static string _lastBuildReport = "";

    public static string BuildReport => string.IsNullOrEmpty(_lastBuildReport) ? "pvf unavailable" : _lastBuildReport;

    public static Data Current
    {
        get
        {
            lock (PayloadGate)
            {
                if (_payload != null) return _payload;
                Data? cached = PvfModuleCache.LoadOrBuild<Data>("growth-booster", CacheSchemaVersion, BuildFromPvf);
                _payload = cached ?? Legacy();
                return _payload;
            }
        }
    }

    public static int Warmup() => Current.LevelRewards.Length;

    public static void ResetForTests()
    {
        lock (PayloadGate) _payload = null;
        _lastBuildReport = "";
    }

    public static LevelReward? NextReward(int claimedLevel)
        => Current.LevelRewards.Where(r => r.Level > claimedLevel).OrderBy(r => r.Level).FirstOrDefault();

    public static LevelReward? RewardForLevel(int level)
        => Current.LevelRewards.FirstOrDefault(r => r.Level == level);

    private static Data Legacy()
    {
        _lastBuildReport = "legacy-embedded";
        return new Data(
            490025807, 1,
            "event_368_mail_title_01", "event_368_mail_msg_01",
            new[]
            {
                new LevelReward(10, 490025811, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(20, 490025814, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(30, 490025816, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(40, 490025818, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(50, 490025820, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(60, 490025822, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(70, 490025825, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(80, 490025827, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(90, 490025828, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(95, 490025831, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
                new LevelReward(100, 490025832, 1, "event_368_mail_title_03", "event_368_mail_msg_01"),
            },
            ConnectEventId);
    }

    private static Data? BuildFromPvf()
    {
        if (!PvfResources.Available) { _lastBuildReport = "pvf unavailable"; return null; }
        if (!PvfResources.TryRead("event/levelupandspecevent.evt", out string text))
        {
            _lastBuildReport = "event/levelupandspecevent.evt missing";
            return null;
        }

        string firstSection = Section(text, "first login reward");
        var firstTokens = Tokens(firstSection);
        long firstItem = 0;
        int firstCount = 0;
        string firstTitle = "", firstBody = "";
        if (firstTokens.Count >= 4
            && long.TryParse(firstTokens[0], out firstItem)
            && int.TryParse(firstTokens[1], out firstCount))
        {
            firstTitle = firstTokens[2];
            firstBody = firstTokens[3];
        }

        var rewards = new List<LevelReward>();
        var levelTokens = Tokens(Section(text, "levelup reward"));
        for (int i = 0; i + 4 < levelTokens.Count; i += 5)
        {
            if (!int.TryParse(levelTokens[i], out int level)
                || !long.TryParse(levelTokens[i + 1], out long item)
                || !int.TryParse(levelTokens[i + 2], out int count)
                || level <= 0 || item <= 0 || count <= 0) continue;
            rewards.Add(new LevelReward(level, item, count, levelTokens[i + 3], levelTokens[i + 4]));
        }

        int connectEvent = ConnectEventId;
        string connectRaw = Section(text, "connect event index").Trim();
        if (int.TryParse(connectRaw, out int parsedConnect) && parsedConnect > 0) connectEvent = parsedConnect;

        _lastBuildReport = $"levels={rewards.Count} first={firstItem} connect={connectEvent}";
        if (rewards.Count == 0) return null;
        return new Data(
            firstItem > 0 ? firstItem : 490025807,
            firstCount > 0 ? firstCount : 1,
            firstTitle, firstBody,
            rewards.OrderBy(r => r.Level).ToArray(),
            connectEvent);
    }

    private static string Section(string text, string tag)
    {
        var m = Regex.Match(text, @"(?ms)^\[" + Regex.Escape(tag) + @"\]\s*\r?\n(.*?)^\[/" + Regex.Escape(tag) + @"\]");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static List<string> Tokens(string text)
    {
        var list = new List<string>();
        foreach (Match m in Regex.Matches(text, "`([^`]*)`|([^\\s]+)"))
            list.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        return list;
    }
}
