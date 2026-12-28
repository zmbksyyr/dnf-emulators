using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 升级加速作战（活动 368）与任务奖励（活动 851）。
// 选角界面点击“指定活动角色”时客户端发送 C2S 681 [368,1,角色下标,0]；
// 成功回执 45B 与刃影之歌共用 EVENT_REPLY 结构，但活动/状态独立存储（settings kind=-368）。
public sealed partial class GameServer
{
    private const ushort GrowthBoosterActivityId = GrowthBoosterCatalog.ActivityId;
    private readonly SemaphoreSlim _growthBoosterClaimGate = new(1, 1);

    private bool GrowthBoosterOpen()
    {
        var snapshot = Activities.Read();
        var e = snapshot.Events.FirstOrDefault(x => x.Id == GrowthBoosterActivityId);
        var now = DateTimeOffset.UtcNow;
        return _store.PostgresUp && snapshot.MasterEnabled && e != null && e.Enabled
            && (e.StartUtc == null || now >= e.StartUtc)
            && (e.EndUtc == null || now < e.EndUtc);
    }

    private enum LevelupActivity { None, GrowthBooster, BladeSong }

    // 368(升级加速作战) 与 2107(刃影之歌) 可能同时开启，但选角 1588/进城 1589/2085
    // 共用同一套协议：优先已指定的升级加速角色，其次已指定的刃影角色；都未指定时
    // 优先升级加速作战（客户端 368 活动窗口）。
    private LevelupActivity PrimaryLevelupActivity(GameSession s)
    {
        bool gb = GrowthBoosterOpen(), bs = BladeSongOpen();
        if (!gb && !bs) return LevelupActivity.None;
        if (gb && bs && !string.IsNullOrEmpty(s.Account))
        {
            if (_store.GetGrowthBooster(s.Account).CharId != 0) return LevelupActivity.GrowthBooster;
            if (_store.GetBladeSong(s.Account).CharId != 0) return LevelupActivity.BladeSong;
        }
        return gb ? LevelupActivity.GrowthBooster : LevelupActivity.BladeSong;
    }

    // noti1588 选角状态 9B：U8 首奖已发 + U8 已指定 + U32 角色下标 + U16 指定时等级 + U8 0。
    private byte[] GrowthBoosterRosterBody(GameSession s)
    {
        var body = new byte[9];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(body, 2);
        if (string.IsNullOrEmpty(s.Account) || !GrowthBoosterOpen()) return body;
        var state = _store.GetGrowthBooster(s.Account);
        body[0] = (byte)(state.FirstLoginRewardSent ? 1 : 0);
        int index = state.CharId == 0 ? -1 : s.Roster.FindIndex(c => c.Id == state.CharId);
        if (index >= 0)
        {
            body[1] = 1;
            BitConverter.GetBytes((uint)index).CopyTo(body, 2);
            BitConverter.GetBytes((ushort)state.InitialLevel).CopyTo(body, 6);
        }
        _log.Write($"DIAG growth-booster roster1588 account={s.Account} open=True char={state.CharId} index={index} initialLevel={state.InitialLevel} mode={state.SupportMode} firstLoginReward={state.FirstLoginRewardSent}");
        return body;
    }

    // 进城/查询时下发活动状态：沿用 1589（43B）+ 2085（808B）结构，
    // 任务进度表在升级加速作战侧尚未接表，先下发全 0 保持界面稳定。
    private async Task SendGrowthBoosterInfoAsync(Stream stream, GameSession s, CharStore.GrowthBoosterState state)
    {
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        var info = new byte[43];
        info[0] = (byte)(participating ? 1 : 0);
        BitConverter.GetBytes((ushort)(participating ? state.ClaimedLevelReward : 0)).CopyTo(info, 1);
        info[4] = (byte)(participating && state.InfoFirstPending ? 0 : 1);
        info[10] = (byte)(state.SupportMode == 1 ? 1 : 0);
        await SendAsync(stream, s, 0, 1589, info, "growth-booster-info1589");
        var missions = new byte[808];
        if (participating)
        {
            foreach (var row in state.Missions)
            {
                int at = 8 + row.Id * 8;
                BitConverter.GetBytes((uint)Math.Max(0, row.Progress)).CopyTo(missions, at);
                missions[at + 4] = (byte)(row.Claimed ? 1 : 0);
            }
        }
        await SendAsync(stream, s, 0, 2085, missions, "growth-booster-missions2085");
        _log.Write($"DIAG growth-booster publish1589-2085 account={s.Account} char={s.Selected?.Id} participating={participating} first={info[4] == 0} mode={state.SupportMode} claimedLevel={(participating ? state.ClaimedLevelReward : 0)}");
    }

    // 活动 851 训练任务进度（任务目录与刃影之歌共用 songofbladespeceventscript.evt）：
    // 每日/周常按 FatigueDay/DungeonCountsWeek 重置，其余按角色状态派生；聚合作务在子任务之后重算。
    internal static void RefreshGrowthBoosterProgress(CharStore.GrowthBoosterState state, CharRow row,
        DateTimeOffset? clock = null, uint dungeon = 0, int raid = 0, int cast = 0)
    {
        if (row == null || row.Id != state.CharId || row.AccountId != state.AccountId) return;
        var now = clock ?? DateTimeOffset.UtcNow;
        var day = CharStore.FatigueDay(now);
        var week = CharStore.DungeonCountsWeek(now);
        int stage = CharStore.GetGrowType(row) >> 4;
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        foreach (var mission in BladeSongCatalog.Missions)
        {
            var stored = state.Mission(mission.Id);
            if ((mission.ResetType == 1 && state.Day.Length != 0 && state.Day != day) ||
                (mission.ResetType == 2 && state.Week.Length != 0 && state.Week != week))
            {
                stored.Claimed = false;
                stored.Progress = 0;
            }
            int derived = mission.Type switch
            {
                "daily login" => 1,
                "character levelup" => row.Level,
                "character awakening" when mission.Conditions.Length > 0 && stage >= mission.Conditions[0] => 1,
                "clear quest" when mission.Conditions.Any(c => completed.Contains((uint)c)) => 1,
                "equip item" when mission.Conditions.Length > 0 && CharStore.GetEquipment(row).Any(i => i.EquipSlot == mission.Conditions[0] && i.ItemId > 0) => 1,
                "set switching skill" when CharStore.ProjectSkillSwitch(row).Skill > 0 => 1,
                "use awakening skill" when mission.Conditions.Length > 0 && cast != 0 && SkillBranches.AwakeningStage(row.Job, cast) == mission.Conditions[0] => 1,
                "dungeon clear" when dungeon != 0 && mission.Conditions.Contains((int)dungeon) => stored.Progress + 1,
                "clear proper dungeon" when Packets.SeasonRecommended(row, dungeon) => stored.Progress + 1,
                "clear raid" when raid != 0 && mission.Conditions.Contains(raid) => stored.Progress + 1,
                _ => stored.Progress,
            };
            stored.Progress = Math.Clamp(Math.Max(stored.Progress, derived), 0, mission.Target);
        }
        state.Day = day;
        state.Week = week;
        foreach (var mission in BladeSongCatalog.Missions.Where(m => m.Type == "clear mission"))
        {
            var stored = state.Mission(mission.Id);
            int derived = mission.Conditions.Count(id =>
            {
                var sub = BladeSongCatalog.MissionById(id);
                return sub != null && state.Mission(id).Progress >= sub.Target;
            });
            if (derived > stored.Progress) stored.Progress = derived;
        }
    }

    private async Task GrowthBoosterFactAsync(Stream stream, GameSession s, uint dungeon = 0, int raid = 0, int cast = 0)
    {
        if (s.Selected == null || !CurrentPlayer(s) || !GrowthBoosterOpen() ||
            PrimaryLevelupActivity(s) != LevelupActivity.GrowthBooster) return;
        for (int retry = 0; retry < 2; retry++)
        {
            var state = _store.GetGrowthBooster(s.Account);
            if (state.CharId == 0 || state.CharId != s.Selected.Id) return;
            var before = state.Missions.Select(r => (r.Progress, r.Claimed)).ToArray();
            RefreshGrowthBoosterProgress(state, s.Selected, dungeon: dungeon, raid: raid, cast: cast);
            if (before.SequenceEqual(state.Missions.Select(r => (r.Progress, r.Claimed)))) return;
            if (!_store.SaveGrowthBooster(state)) continue;
            await SendGrowthBoosterInfoAsync(stream, s, state);
            return;
        }
        _log.Write($"DIAG growth-booster progress conflict char={s.Selected.Id} dungeon={dungeon} raid={raid}");
    }

    private async Task PublishGrowthBoosterAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || PrimaryLevelupActivity(s) != LevelupActivity.GrowthBooster) return;
        var state = _store.GetGrowthBooster(s.Account);
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        if (!participating) return;
        if (!state.FirstLoginRewardSent)
        {
            await _growthBoosterClaimGate.WaitAsync();
            try
            {
                state = _store.GetGrowthBooster(s.Account);
                participating = state.CharId != 0 && s.Selected != null && s.Selected.Id == state.CharId;
                if (participating && !state.FirstLoginRewardSent)
                {
                    var cat = GrowthBoosterCatalog.Current;
                    if (cat.FirstLoginItem > 0 && cat.FirstLoginCount > 0)
                    {
                        string title = "升级加速作战角色专享礼盒";
                        string body = "欢迎参加升级加速作战，活动角色专享礼盒已通过邮件发放，请在邮箱领取。";
                        if (!await GrantGrowthBoosterMailAsync(s, s.Selected.Id, title, body, cat.FirstLoginItem, cat.FirstLoginCount)) return;
                        state.FirstLoginRewardSent = true;
                        bool saved = _store.SaveGrowthBooster(state);
                        _log.Write($"DIAG growth-booster first-login-reward account={s.Account} char={s.Selected.Id} item={cat.FirstLoginItem}x{cat.FirstLoginCount} saved={saved}");
                        if (!saved)
                        {
                            state = _store.GetGrowthBooster(s.Account);
                        }
                        await AlarmMailboxAsync(s.Selected.Id);
                    }
                }
            }
            finally { _growthBoosterClaimGate.Release(); }
        }
        if (state.CharId != 0 && s.Selected != null && s.Selected.Id == state.CharId)
        {
            var before = state.Missions.Select(r => (r.Progress, r.Claimed)).ToArray();
            RefreshGrowthBoosterProgress(state, s.Selected);
            if (!before.SequenceEqual(state.Missions.Select(r => (r.Progress, r.Claimed))))
                _store.SaveGrowthBooster(state);
        }
        await SendGrowthBoosterInfoAsync(stream, s, state);
        if (state.InfoFirstPending)
        {
            state.InfoFirstPending = false;
            if (!_store.SaveGrowthBooster(state))
                _log.Write($"DIAG growth-booster publish-save-failed account={s.Account} char={s.Selected.Id}");
        }
    }

    // 升级加速作战奖励走邮件（PVF [levelup reward] 自带 event_368_mail_* 模板）：
    // 按收件角色 + 确定性标题去重，发信后由调用方推进账号状态；进程内索引用
    // _growthBoosterClaimGate 串行化。
    private async Task<bool> GrantGrowthBoosterMailAsync(GameSession s, int charId, string title, string body, long item, int count)
    {
        var auction = await EnsureAuctionStateAsync();
        bool mailExists;
        await _auctionLock.WaitAsync();
        try
        {
            if(!CurrentPlayer(s) || s.Selected.Id!=charId || !MailboxAvailable())return false;
            mailExists = auction.Mails.Any(m => m.ToCharId == charId && m.ToAccount==s.Account && m.Sender=="升级加速作战" && m.Title == title);
            if (!mailExists)
                AppendAuctionMail(auction, charId, s.Account!, "升级加速作战", title, body, 0, 0,
                    new List<(long, long)> { (item, count) });
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {return false;}
        finally { _auctionLock.Release(); }
        if (mailExists)
            _log.Write($"DIAG growth-booster mail-dedup account={s.Account} char={charId} title={title}");
        return true;
    }

    // C2S 680 活动奖励：升级加速作战(368) [368,1] 领取下一个已达成的等级里程碑奖励。
    // 每次点击按 ClaimedLevelReward 顺序推进一档（Lv10→Lv20→…→Lv100），
    // 未达成或已领完时回失败；成功时邮件发放奖励、更新 1589/2085 后回 680 成功。
    private async Task<bool> TryHandleGrowthBoosterRewardAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        if (f.Length == 0 || (f[0] != 368u && f[0] != 851u) || PrimaryLevelupActivity(s) == LevelupActivity.BladeSong) return false;
        uint replyEvent = f[0] == 368u ? 368u : 851u;
        _log.Write($"DIAG growth-booster cmd680 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (!GrowthBoosterOpen())
        {
            _log.Write($"DIAG growth-booster cmd680-closed account={s.Account ?? "-"} phase={s.Phase}");
            await SendBladeSongReplyAsync(stream, s, 680, false, eventId: replyEvent);
            return true;
        }
        if (body.Length != 8 || !CurrentPlayer(s) || string.IsNullOrEmpty(s.Account) || (f[0] == 368u && f[1] != 1))
        {
            await SendBladeSongReplyAsync(stream, s, 680, false, eventId: replyEvent);
            return true;
        }

        await _growthBoosterClaimGate.WaitAsync();
        try
        {
            var state = _store.GetGrowthBooster(s.Account);
            bool participating = state.CharId != 0 && s.Selected != null && s.Selected.Id == state.CharId;
            if (replyEvent == 851u)
            {
                int missionId = f[1] <= int.MaxValue ? (int)f[1] : -1;
                var mission = BladeSongCatalog.MissionById(missionId);
                if (mission == null)
                {
                    await SendBladeSongReplyAsync(stream, s, 680, false, eventId: replyEvent);
                    return true;
                }
                if (participating) RefreshGrowthBoosterProgress(state, s.Selected!);
                var row = state.Mission(missionId);
                bool prerequisiteOk = mission.EnableMissionReward < 0
                    || (BladeSongCatalog.MissionById(mission.EnableMissionReward) is { } pre && state.Mission(pre.Id).Claimed);
                bool ok = participating && !row.Claimed && row.Progress >= mission.Target
                    && mission.RewardItem > 0 && mission.RewardCount > 0 && prerequisiteOk;
                _log.Write($"DIAG growth-booster claim-mission account={s.Account} char={s.Selected?.Id} mission={missionId} participating={participating} progress={row.Progress}/{mission.Target} claimed={row.Claimed} prerequisite={mission.EnableMissionReward}/{prerequisiteOk} item={mission.RewardItem}x{mission.RewardCount} ok={ok}");
                if (!ok)
                {
                    if (participating) _store.SaveGrowthBooster(state);
                    await SendBladeSongReplyAsync(stream, s, 680, false, eventId: replyEvent);
                    return true;
                }
                string period = mission.ResetType switch { 1 => state.Day, 2 => state.Week, _ => "" };
                string title = $"升级加速作战任务奖励（任务{missionId}）{period}";
                string bodyText = $"恭喜完成升级加速作战任务「{(string.IsNullOrEmpty(mission.Text) ? missionId.ToString() : mission.Text)}」，奖励已通过邮件发放，请在邮箱领取。";
                if(!await GrantGrowthBoosterMailAsync(s, s.Selected!.Id, title, bodyText, mission.RewardItem, mission.RewardCount)) { await SendBladeSongReplyAsync(stream,s,680,false,eventId:replyEvent);return true; }
                row.Claimed = true;
                bool saved = _store.SaveGrowthBooster(state);
                if (!saved) _log.Write($"DIAG growth-booster claim-mark-failed account={s.Account} char={s.Selected.Id} mission={missionId}");
                await AlarmMailboxAsync(s.Selected.Id);
                await SendGrowthBoosterInfoAsync(stream, s, saved ? state : _store.GetGrowthBooster(s.Account));
                await SendBladeSongReplyAsync(stream, s, 680, saved, eventId: replyEvent);
                return true;
            }

            int charLevel = s.Selected?.Level ?? 0;
            var eligible = GrowthBoosterCatalog.Current.LevelRewards
                .Where(r => r.Level > state.ClaimedLevelReward && r.Level <= charLevel && r.Item > 0 && r.Count > 0)
                .OrderBy(r => r.Level)
                .ToArray();
            bool levelOk = participating && eligible.Length > 0;
            var reward = eligible.LastOrDefault();
            _log.Write($"DIAG growth-booster claim-level account={s.Account} char={s.Selected?.Id} level={charLevel} participating={participating} claimed={state.ClaimedLevelReward} eligible={eligible.Length} upto={(reward == null ? -1 : reward.Level)} ok={levelOk}");
            if (!levelOk)
            {
                await SendBladeSongReplyAsync(stream, s, 680, false, eventId: replyEvent);
                return true;
            }

            foreach (var item in eligible)
            {
                string title = $"升级加速作战达成Lv{item.Level}奖励";
                string bodyText = $"恭喜活动角色达成Lv{item.Level}，达成奖励已通过邮件发放，请在邮箱领取。";
                if(!await GrantGrowthBoosterMailAsync(s, s.Selected!.Id, title, bodyText, item.Item, item.Count)) { await SendBladeSongReplyAsync(stream,s,680,false,eventId:replyEvent);return true; }
            }
            state.ClaimedLevelReward = reward!.Level;
            if (participating) RefreshGrowthBoosterProgress(state, s.Selected!);
            if (!_store.SaveGrowthBooster(state))
                _log.Write($"DIAG growth-booster claim-mark-failed account={s.Account} char={s.Selected.Id} level={reward.Level}");
            await AlarmMailboxAsync(s.Selected.Id);
            await SendGrowthBoosterInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 680, true, eventId: replyEvent);
            return true;
        }
        finally { _growthBoosterClaimGate.Release(); }
    }

    // C2S 681 活动请求：仅接管活动号 368 且当前不是刃影之歌模式。
    // 返回 true 表示已处理（已回执），false 交回刃影之歌/旧逻辑。
    private async Task<bool> TryHandleGrowthBoosterRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        if (f.Length == 0 || (f[0] != 368u && f[0] != 851u) || PrimaryLevelupActivity(s) == LevelupActivity.BladeSong) return false;
        uint replyEvent = f[0] == 368u ? 368u : 851u;
        if (s.Authed && !string.IsNullOrEmpty(s.Account) && body.Length==16 && f[1]==1 && f[3]==0 && BladeSongOpen() && f[2]<s.Roster.Count
            && IsBladeSongChar(s.Roster[(int)f[2]]) && _store.GetGrowthBooster(s.Account).CharId==0) return false;
        _log.Write($"DIAG growth-booster cmd681 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (!GrowthBoosterOpen())
        {
            _log.Write($"DIAG growth-booster closed account={s.Account ?? "-"} phase={s.Phase}");
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
            return true;
        }
        if (!s.Authed || string.IsNullOrEmpty(s.Account))
        {
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
            return true;
        }

        if (f[0] == 368u && body.Length == 16 && f[1] == 1 && f[3] == 0)
        {
            // 指定活动角色：每账号 1 个；已有指定只允许重复指定同一角色（幂等）。
            if (s.Roster.Count == 0) s.Roster = _store.ListCharacters(s.Account);
            int raw = f[2] <= int.MaxValue ? (int)f[2] : -1;
            int index = raw >= 0 && raw < s.Roster.Count ? raw : s.Roster.FindIndex(c => c.Id == raw);
            var target = index >= 0 && index < s.Roster.Count ? s.Roster[index] : null;
            var state = _store.GetGrowthBooster(s.Account);
            bool ok = false;
            if (state.CharId != 0)
            {
                ok = target != null && target.Id == state.CharId;
            }
            else if (target != null && target.Level < 100)
            {
                state.CharId = target.Id;
                state.RosterIndex = index;
                state.InitialLevel = target.Level;
                state.RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                state.InfoFirstPending = true;
                ok = _store.SaveGrowthBooster(state);
                if (!ok) state = _store.GetGrowthBooster(s.Account);
            }
            _log.Write($"DIAG growth-booster register account={s.Account} raw={raw} index={index} char={target?.Id} level={target?.Level} existing={state.CharId} ok={ok}");
            if (ok)
                await SendAsync(stream, s, 0, 1588, GrowthBoosterRosterBody(s), "growth-booster-register1588");
            await SendBladeSongReplyAsync(stream, s, 681, ok, eventId: replyEvent);
            return true;
        }

        if (body.Length == 12 && f[1] == 2 && f[2] <= 1)
        {
            // 支援方向切换：0=升级支援，1=收集支援。
            var state = _store.GetGrowthBooster(s.Account);
            state.SupportMode = (int)f[2];
            bool ok = _store.SaveGrowthBooster(state);
            _log.Write($"DIAG growth-booster mode account={s.Account} value={f[2]} ok={ok}");
            await SendBladeSongReplyAsync(stream, s, 681, ok, preferenceAction: true, preferenceValue: f[2], eventId: replyEvent);
            return true;
        }

        if (body.Length == 12 && f[1] == 0 && f[2] == 16)
        {
            var state = _store.GetGrowthBooster(s.Account);
            if (state.CharId != 0 && s.Selected != null && s.Selected.Id == state.CharId)
            {
                var before = state.Missions.Select(r => (r.Progress, r.Claimed)).ToArray();
                RefreshGrowthBoosterProgress(state, s.Selected);
                if (!before.SequenceEqual(state.Missions.Select(r => (r.Progress, r.Claimed))))
                    _store.SaveGrowthBooster(state);
            }
            await SendGrowthBoosterInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 681, true, eventId: replyEvent);
            return true;
        }

        _log.Write($"DIAG growth-booster cmd681-unmatched account={s.Account} len={body.Length} fields=[{string.Join(",", f)}]");
        await SendBladeSongReplyAsync(stream, s, 681, false, eventId: replyEvent);
        return true;
    }
}
