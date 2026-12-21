using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// 赛丽亚每日任务（20702 赛丽亚·克鲁敏的每日关照）：每天可接取一次，通关 10 次推荐地下城后领取 1000 万金币。
// PVF 侧：grade [daily mission]，[type] [condition under clear]，[sub type] 17，[int data] -1 -1 10（原生“通关推荐地下城 N 次”写法）。
// 完成日期按中国时间 06:00 日切记录在 daily_quest_days 里，通关计数记录在 daily_quest_progress 里，次日自动重新开放。
public static class SeriaDailyQuest
{
    public const uint QuestId = 20702u;
    public const int Gold = 10_000_000;
    public const int RequiredClears = 10;
    // 通用主线终点：100 级全职业共用的最后一段 [epic] 主线（12301→…→12422），之后只剩 [side]/[special] 支线。
    // 注意必须读仓库里真实完成的 completed_quests；QuestCatalog.EffectiveCompleted 在 100 级会虚拟补上 12422 给客户端解锁频道，不能用于判定。
    public const uint FinalMainStoryQuest = 12422u;
    public static bool Handles(uint quest) => quest == QuestId;
    // 20702 领取资格：100 级且已完成通用主线终点，满足后才出现在可接列表、允许 op31 接取。
    public static bool Eligible(CharRow? row) =>
        row != null && row.Level >= 100 && CharStore.GetCompletedQuests(row).Contains(FinalMainStoryQuest);
    // 推荐地下城：普通地下城；排除教学图、修炼道场、特殊/团本/活动图（刃影、流浪者、黑鸦、安东等）。
    public static bool IsRecommendedDungeon(uint dungeonId) =>
        !TutorialCatalog.IsTutorial(dungeonId) && !Packets.IsTrainingRoom(dungeonId) &&
        SpecialDungeons.Find(dungeonId) == null && !ExileRun.IsExileDungeon(dungeonId) &&
        !BlackCrowRun.IsBlackCrowDungeon(dungeonId) && !BlackCrowRun.IsChargedDungeon(dungeonId) &&
        !AntonRaidCatalog.IsAntonRaidDungeon((int)dungeonId) &&
        !BladeSongDungeons.IsBladeSongDungeon(dungeonId) &&
        !CosmoFiendWarRun.IsCosmoFiendDungeon(dungeonId) &&
        dungeonId is not (100000151u or 100002511u or 100002512u);
    public static string Today(DateTimeOffset now) => CharStore.FatigueDay(now);
    public static bool CompletedToday(CharRow row, DateTimeOffset now)
    {
        try
        {
            return JsonNode.Parse(row.StateJson)?["daily_quest_days"]?[QuestId.ToString()]?.ToString() == Today(now);
        }
        catch
        {
            return false;
        }
    }
    public static (string Day, int Count) Progress(CharRow row)
    {
        try
        {
            var entry = JsonNode.Parse(row.StateJson)?["daily_quest_progress"]?[QuestId.ToString()];
            return (entry?["day"]?.ToString() ?? "", entry?["count"]?.GetValue<int>() ?? 0);
        }
        catch
        {
            return ("", 0);
        }
    }
    public static bool Ready(CharRow? row, DateTimeOffset now)
    {
        if (row == null) return false;
        var (day, count) = Progress(row);
        return day == Today(now) && count >= RequiredClears;
    }
    // 561/33 里的剩余次数字段：原生 ClearCondition 用“剩余次数”驱动追踪界面的 n/10 显示。
    public static uint Remaining(CharRow? row, DateTimeOffset now)
    {
        if (row == null || CompletedToday(row, now)) return 0;
        var (day, count) = Progress(row);
        return (uint)(day == Today(now) ? Math.Max(0, RequiredClears - count) : RequiredClears);
    }
}

public sealed partial class CharStore
{
    private static string WithSeriaDailyProgress(string stateJson, string day, int count)
    {
        try
        {
            var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            var map = root["daily_quest_progress"] as JsonObject ?? new JsonObject();
            map[SeriaDailyQuest.QuestId.ToString()] = new JsonObject { ["day"] = day, ["count"] = count };
            root["daily_quest_progress"] = map;
            return root.ToJsonString();
        }
        catch
        {
            return stateJson;
        }
    }

    // 每日重置：昨天（或更早）完成过的 20702 从 completed_quests 移除、进度清零，使它今天重新出现在可接列表。
    public CharRow NormalizeSeriaDailyQuest(CharRow expected)
    {
        if (expected == null) return expected;
        var now = DateTimeOffset.UtcNow;
        if (SeriaDailyQuest.CompletedToday(expected, now)) return expected;
        string today = SeriaDailyQuest.Today(now);
        var completed = GetCompletedQuests(expected);
        var accepted = GetAcceptedQuests(expected);
        bool changed = completed.Remove(SeriaDailyQuest.QuestId);
        var (day, count) = SeriaDailyQuest.Progress(expected);
        bool staleProgress = day != today && (day.Length > 0 || count > 0);
        if (!changed && !staleProgress) return expected;
        string state = changed ? WithCompletedQuests(WithAcceptedQuests(expected.StateJson, accepted), completed) : expected.StateJson;
        if (staleProgress) state = WithSeriaDailyProgress(state, today, 0);
        return CommitCharacterState(expected, state) ?? expected;
    }

    // 通关一次地下城（op46 结算）时给已接取的 20702 记一次进度；客户端只允许 10 次推荐地下城后交付。
    public CharRow RecordSeriaDailyClear(CharRow expected, DateTimeOffset now)
    {
        if (expected == null) return expected;
        if (!GetAcceptedQuests(expected).Contains(SeriaDailyQuest.QuestId) || SeriaDailyQuest.CompletedToday(expected, now)) return expected;
        var (day, count) = SeriaDailyQuest.Progress(expected);
        string today = SeriaDailyQuest.Today(now);
        if (day != today) { day = today; count = 0; }
        if (count >= SeriaDailyQuest.RequiredClears) return expected;
        string state = WithSeriaDailyProgress(expected.StateJson, day, count + 1);
        return CommitCharacterState(expected, state) ?? expected;
    }

    public (CharRow? Row, int Gold) FinishSeriaDailyQuest(CharRow expected, DateTimeOffset now)
    {
        if (expected == null || !GetAcceptedQuests(expected).Contains(SeriaDailyQuest.QuestId) ||
            SeriaDailyQuest.CompletedToday(expected, now)) return (null, 0);
        string today = SeriaDailyQuest.Today(now);
        var (day, count) = SeriaDailyQuest.Progress(expected);
        if (day != today || count < SeriaDailyQuest.RequiredClears) return (null, 0);
        long nextGold = (long)GetGold(expected) + SeriaDailyQuest.Gold;
        if (nextGold > int.MaxValue) return (null, 0);

        var accepted = GetAcceptedQuests(expected);
        accepted.Remove(SeriaDailyQuest.QuestId);
        var completed = GetCompletedQuests(expected);
        if (!completed.Contains(SeriaDailyQuest.QuestId)) completed.Add(SeriaDailyQuest.QuestId);
        string state = WithGold(WithCompletedQuests(WithAcceptedQuests(expected.StateJson, accepted), completed), (int)nextGold);
        var root = JsonNode.Parse(state)!.AsObject();
        var days = root["daily_quest_days"] as JsonObject ?? new JsonObject();
        days[SeriaDailyQuest.QuestId.ToString()] = today;
        root["daily_quest_days"] = days;
        var progress = root["daily_quest_progress"] as JsonObject ?? new JsonObject();
        progress[SeriaDailyQuest.QuestId.ToString()] = new JsonObject { ["day"] = today, ["count"] = 0 };
        root["daily_quest_progress"] = progress;
        var saved = CommitCharacterState(expected, root.ToJsonString());
        return (saved, saved == null ? 0 : SeriaDailyQuest.Gold);
    }
}

public sealed partial class GameServer
{
    private async Task TriggerSeriaDailyQuestAsync(Stream stream, GameSession s, ushort quest, byte[] body)
    {
        if (body.Length is not (6 or 7) || body[0] != 33 || body[1] != 0 || s.Selected == null ||
            s.Account != s.Selected.AccountId || !s.AcceptedQuests.Contains(quest) ||
            SeriaDailyQuest.CompletedToday(s.Selected, DateTimeOffset.UtcNow))
        {
            await SendAsync(stream, s, 1, 33, Packets.Fail(7), "seria-daily33-rejected");
            return;
        }
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, quest);
        Wire.PutU32(ack, SeriaDailyQuest.Remaining(s.Selected, DateTimeOffset.UtcNow));
        await SendAsync(stream, s, 1, 33, ack.ToArray(), "seria-daily33");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "seria-daily561");
    }

    private async Task FinishSeriaDailyQuestAsync(Stream stream, GameSession s, ushort quest)
    {
        if (s.Selected == null || s.Account != s.Selected.AccountId || !s.AcceptedQuests.Contains(quest))
        {
            await SendAsync(stream, s, 1, 34, Packets.Fail(7), "seria-daily34-rejected");
            return;
        }
        var (row, gold) = _store.FinishSeriaDailyQuest(s.Selected, DateTimeOffset.UtcNow);
        if (row == null)
        {
            await SendAsync(stream, s, 1, 34, Packets.Fail(7), "seria-daily34-failed");
            return;
        }
        ApplyTicketRow(s, row);
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)CharStore.GetGold(row)), "seria-daily-gold14");
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack, quest);
        ack.Add(0);
        Wire.PutU32(ack, 0);
        ack.AddRange(new byte[3]);
        await SendAsync(stream, s, 1, 34, ack.ToArray(), "seria-daily34");
        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "seria-daily-finish561");
        await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(row), "seria-daily-finish342", compressed: true);
        await SendAsync(stream, s, 0, 21, Packets.QuestList(row.Level, QuestCatalog.Available(row)), "seria-daily-finish21");
        _log.Write($"DIAG seria-daily-reward id={row.Id} quest={quest} gold={gold} total={CharStore.GetGold(row)}");
    }
}
