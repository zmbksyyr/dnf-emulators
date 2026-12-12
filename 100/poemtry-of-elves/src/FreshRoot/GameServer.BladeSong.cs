using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 刃影之歌核心协议（活动编号候选 2107，默认关，用户审核后开）。
//
// 证据（protocol-evidence.md §2/§3、protocol/FINDINGS.md）：
// - noti1588 选角 9B、noti1589 进城 43B、noti2085 任务 808B、
//   cmd680 EVENT_REWARD / cmd681 EVENT_REQUEST 的包体形状来自 S100 参考
//   的 368/851 线。368/851 是升级加速作战（用户定：先不要开），这里只借
//   形状，活动号字段填 2107。官方线活动号字段是否填 2107 未证实，待实测；
//   所以每条 cmd680/681 都打 DIAG blade-song 记录原始字段，实测时看日志
//   就知道客户端实际填的活动号。活动号不是 2107 的包只记日志、不回包
//   （可能是别的活动的流量，不能乱回）。
// - 2107 本身是 PVF control panel 原文 `event_2107_song_of_blade` 的候选，
//   未实测证实。opcode 编号随客户端版本漂移，1588/1589/2085/680/681 在
//   当前客户端是否同号未证实，待实测。
// - noti2111 CHARAC_GROWTH_PASS_INFO、noti806/807：只有枚举名、无字节
//   证据（S4 表里 806/807 是别的含义），不发、不猜。缺口，见 FINDINGS §2。
// - 首奖物品、等级奖励表、修炼表、徽记兑换表：PVF 原文没查到，不编，
//   对应路径回失败或不发并打 DIAG，见 BladeSongCatalog 缺口注释。
// - 2085 行号 = PVF 任务 index（1..57），0 与 58..99 恒 0。行号映射
//   （index 本身还是 index-1）无直接证据，待实测。
public sealed partial class GameServer
{
    private const ushort BladeSongActivityId = BladeSongCatalog.ActivityId;
    // 女鬼剑 job：QuestCatalog/PastQuests 的 Jobs 表下标 11 = "at swordman"
    //（CharStore.Level100Gear.cs 注释确认 Job 是该表下标）。
    private const int BladeSongJob = 11;
    // 刃影 grow 分支：任务 12443-12446 目录 Grow=5，PVF vendetta 任务
    // 原文 `[at swordman] 5`。grow_type 低 4 位是分支、高 4 位是觉醒阶。
    private const int BladeSongBranch = 5;

    // 领奖串行化：同一进程内并发领奖排队，配合已领标记和邮件标题去重
    // 做到幂等（见 HandleBladeSongRewardAsync）。
    private readonly SemaphoreSlim _bladeSongClaimGate = new(1, 1);

    private bool BladeSongOpen()
    {
        var snapshot = Activities.Read();
        var e = snapshot.Events.FirstOrDefault(e => e.Id == BladeSongActivityId);
        var now = DateTimeOffset.UtcNow;
        return snapshot.MasterEnabled && e != null && e.Enabled
            && (e.StartUtc == null || now >= e.StartUtc)
            && (e.EndUtc == null || now < e.EndUtc);
    }

    private static bool IsBladeSongChar(CharRow row)
        => row != null && row.Job == BladeSongJob
            && (CharStore.GetGrowType(row) & 15) == BladeSongBranch;

    // ---- noti1588 选角（9B）----
    // U8 首奖已发 + U8 已指定 + U32 角色下标（未参加 0xFFFFFFFF）
    // + U16 指定时初始等级 + U8 0。
    // 活动关着时发旧的未参加空包（与改动前一致，不惊动客户端）；
    // 开着时填真实状态，下标按 CharId 在当前名单里重算。
    private byte[] BladeSongRosterBody(GameSession s)
    {
        var body = new byte[9];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(body, 2);
        if (string.IsNullOrEmpty(s.Account) || !BladeSongOpen())
        {
            _log.Write($"DIAG blade-song roster1588 account={s.Account ?? "-"} open={BladeSongOpen()} state=hidden");
            return body;
        }
        var state = _store.GetBladeSong(s.Account);
        int index = state.CharId == 0 ? -1 : s.Roster.FindIndex(c => c.Id == state.CharId);
        body[0] = (byte)(state.FirstRewardSent ? 1 : 0);
        if (index >= 0)
        {
            body[1] = 1;
            BitConverter.GetBytes((uint)index).CopyTo(body, 2);
            BitConverter.GetBytes((ushort)state.InitialLevel).CopyTo(body, 6);
        }
        _log.Write($"DIAG blade-song roster1588 account={s.Account} open=True char={state.CharId} index={index} initialLevel={state.InitialLevel} firstReward={state.FirstRewardSent}");
        return body;
    }

    // ---- noti1589 进城（43B）+ noti2085 任务（808B）成对发 ----
    // 1589：U8 当前角色是否参加 + U16 已领等级奖励等级（不参加=0）
    // + U8 0 + U8 非首次=1/刚指定后首次=0 + 5B 0 + U8 引导偏好 + 32B 0。
    // 2085：U32 0 + U32 0 + 100×(U32 进度 + U8 已领 + 3B 0)，
    // 不参加时 100 行全 0。
    private async Task SendBladeSongInfoAsync(Stream stream, GameSession s, CharStore.BladeSongState state)
    {
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        var info = new byte[43];
        info[0] = (byte)(participating ? 1 : 0);
        BitConverter.GetBytes((ushort)(participating ? state.ClaimedLevelReward : 0)).CopyTo(info, 1);
        info[4] = (byte)(participating && state.InfoFirstPending ? 0 : 1);
        info[10] = (byte)(state.GuidePreference ? 1 : 0);
        await SendAsync(stream, s, 0, 1589, info, "blade-song-info1589");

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
        await SendAsync(stream, s, 0, 2085, missions, "blade-song-missions2085");
        _log.Write($"DIAG blade-song publish1589-2085 account={s.Account} char={s.Selected?.Id} participating={participating} first={info[4] == 0} claimedLevel={(participating ? state.ClaimedLevelReward : 0)} guide={state.GuidePreference}");
    }

    // 进城发布（TownBurstAsync 末尾调用，仿 PublishBattlePassAsync 的门控：
    // 活动关着或不是当前在线角色就不发新包）。
    private async Task PublishBladeSongAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || !BladeSongOpen()) return;
        var state = _store.GetBladeSong(s.Account);
        if (s.Selected.Id == state.CharId && state.CharId != 0)
        {
            RefreshBladeSongProgress(state, s.Selected);
            if (state.InfoFirstPending)
            {
                // 首次标志在本次下发里用掉（字节 4=0），发完清掉并存。
                await SendBladeSongInfoAsync(stream, s, state);
                state.InfoFirstPending = false;
                if (!_store.SaveBladeSong(state))
                    _log.Write($"DIAG blade-song publish-save-failed account={s.Account} char={s.Selected.Id}");
                return;
            }
            _store.SaveBladeSong(state);
        }
        await SendBladeSongInfoAsync(stream, s, state);
    }

    // 只从角色现有状态推导语义明确的进度，只增不减：
    // - character levelup（任务 17）：进度 = 角色等级；
    // - character awakening：条件是觉醒阶（1/2/3），grow 高 4 位达到即 1；
    // - clear quest：条件是任务 id，已完成列表里有即 1；
    // - clear mission：条件是子任务 index，进度 = 已达标子任务数。
    // 其余类型（dungeon clear / clear raid / daily login / equip item /
    // use awakening skill / set switching skill / clear proper dungeon）
    // 需要打本/登录/操作事件钩子，本线不做，进度保持存档值（缺口，
    // 等地下城线和事件钩子接进来时由它们增进度）。每日/每周重置
    // （reset type 1/2）的日界线原文没写，当前不重置（缺口）。
    private static void RefreshBladeSongProgress(CharStore.BladeSongState state, CharRow row)
    {
        if (row == null) return;
        int stage = CharStore.GetGrowType(row) >> 4;
        var completed = CharStore.GetCompletedQuests(row).ToHashSet();
        foreach (var mission in BladeSongCatalog.Missions)
        {
            var stored = state.Mission(mission.Id);
            int derived = mission.Type switch
            {
                "character levelup" => row.Level,
                "character awakening" => mission.Conditions.Length > 0 && stage >= mission.Conditions[0] ? 1 : 0,
                "clear quest" => mission.Conditions.Any(c => completed.Contains((uint)c)) ? 1 : 0,
                _ => stored.Progress,
            };
            if (derived > stored.Progress) stored.Progress = derived;
        }
        // clear mission 聚合在子任务进度更新后再算一遍（聚合套聚合时
        // 目录里没有这种嵌套，一遍够；只增不减所以重复调用安全）。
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

    // ---- cmd680/681 应答 ----
    // 成功 45B：U8 1 + U32 活动号 + U32（偏好动作=1 否则 0）
    // + U32 偏好值 + 32B 0。
    // 失败：U8 0 + U16 19 + U32 活动号；cmd681 共 47B（再加 40B 0），
    // cmd680 共 7B。
    private async Task SendBladeSongReplyAsync(Stream stream, GameSession s, ushort op, bool ok,
        bool preferenceAction = false, uint preferenceValue = 0)
    {
        byte[] body;
        if (ok)
        {
            body = new byte[45];
            body[0] = 1;
            BitConverter.GetBytes((uint)BladeSongActivityId).CopyTo(body, 1);
            BitConverter.GetBytes(preferenceAction ? 1u : 0u).CopyTo(body, 5);
            BitConverter.GetBytes(preferenceValue).CopyTo(body, 9);
        }
        else
        {
            body = new byte[op == 681 ? 47 : 7];
            body[0] = 0;
            BitConverter.GetBytes((ushort)19).CopyTo(body, 1);
            BitConverter.GetBytes((uint)BladeSongActivityId).CopyTo(body, 3);
        }
        await SendAsync(stream, s, 1, op, body, ok ? $"blade-song-reply{op}" : $"blade-song-reject{op}");
    }

    private static uint[] BladeSongFields(byte[] body)
    {
        var fields = new uint[body.Length / 4];
        for (int i = 0; i < fields.Length; i++) fields[i] = BitConverter.ToUInt32(body, i * 4);
        return fields;
    }

    // ---- cmd681 EVENT_REQUEST ----
    // [2107,1,角色下标,0] 16B 指定参加角色；[2107,2,0/1] 12B 引导偏好；
    // [2107,0,16] 12B 查询任务（回 1589+2085）。形状按 protocol-evidence
    // §3，活动号字段待实测（见文件头）。
    private async Task HandleBladeSongRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        _log.Write($"DIAG blade-song cmd681 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (!BladeSongOpen() || f.Length == 0 || f[0] != BladeSongActivityId) return;
        if (!s.Authed || string.IsNullOrEmpty(s.Account))
        {
            await SendBladeSongReplyAsync(stream, s, 681, false);
            return;
        }

        if (body.Length == 16 && f[1] == 1 && f[3] == 0)
        {
            // 指定参加角色：女鬼剑（job 11）+ 刃影分支（grow 低 4 位 = 5），
            // 每账号 1 个（characgrowth etc [max creation count] 1）。
            // 已指定同一角色重复请求按成功回（幂等）；指定别的角色拒绝。
            if (s.Roster.Count == 0) s.Roster = _store.ListCharacters(s.Account);
            int index = f[2] <= int.MaxValue ? (int)f[2] : -1;
            var target = index >= 0 && index < s.Roster.Count ? s.Roster[index] : null;
            var state = _store.GetBladeSong(s.Account);
            bool wasRegistered = state.CharId != 0;
            bool ok = target != null && IsBladeSongChar(target)
                && (state.CharId == 0 || state.CharId == target.Id);
            if (ok && state.CharId == 0)
            {
                state.CharId = target.Id;
                state.RosterIndex = index;
                state.InitialLevel = target.Level;
                state.RegisteredAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                state.InfoFirstPending = true;
                ok = _store.SaveBladeSong(state);
                if (ok)
                {
                    // 同步写角色级 blade_song 标记（限制/兑换线契约）。
                    // 标记写失败不回滚账号指定（账号状态是参加判定的主存），
                    // 打 DIAG，下次指定同一角色时会重试补写。
                    var marked = _store.MarkBladeSongChar(target);
                    if (marked == null)
                        _log.Write($"DIAG blade-song mark-failed account={s.Account} char={target.Id}");
                    else if (index < s.Roster.Count) s.Roster[index] = marked;
                }
                if (!ok) state = _store.GetBladeSong(s.Account);
            }
            if (ok && wasRegistered && target != null)
            {
                var marked = _store.MarkBladeSongChar(target);
                if (marked != null && index >= 0 && index < s.Roster.Count) s.Roster[index] = marked;
            }
            _log.Write($"DIAG blade-song register account={s.Account} index={index} char={target?.Id} job={target?.Job} grow={(target == null ? -1 : CharStore.GetGrowType(target))} existing={state.CharId} ok={ok}");
            if (ok)
            {
                // 顺序按证据：先发 noti1588 更新，再回 cmd681 应答。
                // 首奖物品原文没查到，不发邮件，FirstRewardSent 保持 false。
                await SendAsync(stream, s, 0, 1588, BladeSongRosterBody(s), "blade-song-register1588");
            }
            await SendBladeSongReplyAsync(stream, s, 681, ok);
            return;
        }

        if (body.Length == 12 && f[1] == 2 && f[2] <= 1)
        {
            var state = _store.GetBladeSong(s.Account);
            state.GuidePreference = f[2] == 1;
            bool ok = _store.SaveBladeSong(state);
            _log.Write($"DIAG blade-song preference account={s.Account} value={f[2]} ok={ok}");
            await SendBladeSongReplyAsync(stream, s, 681, ok, preferenceAction: true, preferenceValue: f[2]);
            return;
        }

        if (body.Length == 12 && f[1] == 0 && f[2] == 16)
        {
            var state = _store.GetBladeSong(s.Account);
            if (s.Selected != null && s.Selected.Id == state.CharId && state.CharId != 0)
                RefreshBladeSongProgress(state, s.Selected);
            await SendBladeSongInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 681, true);
            return;
        }

        _log.Write($"DIAG blade-song cmd681-unmatched account={s.Account} len={body.Length} fields=[{string.Join(",", f)}]");
        await SendBladeSongReplyAsync(stream, s, 681, false);
    }

    // ---- cmd680 EVENT_REWARD ----
    // [2107,1] 8B 领等级奖励；[2107,任务index] 8B 领任务奖励。
    // 注意字段 1 与任务 index 1（每日登录）重叠：S100 线里 [368,1] 是
    // 等级奖励、[851,id] 是任务奖励，靠活动号区分。官方线只剩一个
    // 活动号 2107 时 [2107,1] 到底是哪种没证据——当前按等级奖励读
    // （等级表为空所以回失败），任务 1 的奖励因此领不到，待实测确认
    // 客户端实际发的字段再定。DIAG 会记录原始字段。
    private async Task HandleBladeSongRewardAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        _log.Write($"DIAG blade-song cmd680 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (!BladeSongOpen() || f.Length == 0 || f[0] != BladeSongActivityId) return;
        if (body.Length != 8 || !CurrentPlayer(s))
        {
            await SendBladeSongReplyAsync(stream, s, 680, false);
            return;
        }

        if (f[1] == 1)
        {
            // 等级奖励表原文没查到（BladeSongCatalog.LevelRewards 为空），
            // 不编奖励，回失败。表填上后在这里按 ClaimedLevelReward 推进。
            _log.Write($"DIAG blade-song level-reward-unavailable account={s.Account} char={s.Selected.Id} reason=no-level-reward-table");
            await SendBladeSongReplyAsync(stream, s, 680, false);
            return;
        }

        int missionId = f[1] <= int.MaxValue ? (int)f[1] : -1;
        var mission = BladeSongCatalog.MissionById(missionId);
        if (mission == null)
        {
            await SendBladeSongReplyAsync(stream, s, 680, false);
            return;
        }

        await _bladeSongClaimGate.WaitAsync();
        try
        {
            var state = _store.GetBladeSong(s.Account);
            bool participating = state.CharId != 0 && s.Selected.Id == state.CharId;
            if (participating) RefreshBladeSongProgress(state, s.Selected);
            var row = state.Mission(missionId);
            // [enable mission reward] 前置：按前置任务已达标（完成）读，
            // 还是要前置已领才解锁，原文没写，待实测。
            bool prerequisiteOk = mission.EnableMissionReward < 0
                || (BladeSongCatalog.MissionById(mission.EnableMissionReward) is { } pre
                    && state.Mission(pre.Id).Progress >= pre.Target);
            bool ok = participating && !row.Claimed && row.Progress >= mission.Target
                && mission.RewardItem > 0 && mission.RewardCount > 0 && prerequisiteOk;
            _log.Write($"DIAG blade-song claim account={s.Account} char={s.Selected.Id} mission={missionId} participating={participating} progress={row.Progress}/{mission.Target} claimed={row.Claimed} prerequisite={mission.EnableMissionReward}/{prerequisiteOk} item={mission.RewardItem}x{mission.RewardCount} ok={ok}");
            if (!ok)
            {
                _store.SaveBladeSong(state);
                await SendBladeSongReplyAsync(stream, s, 680, false);
                return;
            }

            // 领奖走邮件（仿满级邮件先例：AppendAuctionMail + noti99 提醒）。
            // 幂等三层：进程内领奖锁串行化；已领标记；邮件按确定性标题
            // 去重——发信后存标记失败/崩溃时，重复领奖查到同标题邮件就
            // 不再发第二封，只补标记。
            string title = $"刃影之歌任务奖励（任务{missionId}）";
            var auction = await EnsureAuctionStateAsync();
            bool mailExists;
            await _auctionLock.WaitAsync();
            try
            {
                mailExists = auction.Mails.Any(m => m.ToCharId == s.Selected.Id && m.Title == title);
                if (!mailExists)
                {
                    AppendAuctionMail(auction, s.Selected.Id, s.Account, "刃影之歌", title,
                        $"恭喜完成刃影之歌任务「{(string.IsNullOrEmpty(mission.Text) ? missionId.ToString() : mission.Text)}」，奖励已通过邮件发放，请在邮箱领取。",
                        0, 0, new List<(long, long)> { (mission.RewardItem, mission.RewardCount) });
                }
            }
            finally { _auctionLock.Release(); }
            if (mailExists)
                _log.Write($"DIAG blade-song claim-mail-dedup account={s.Account} char={s.Selected.Id} mission={missionId}");

            row.Claimed = true;
            if (!_store.SaveBladeSong(state))
                _log.Write($"DIAG blade-song claim-mark-failed account={s.Account} char={s.Selected.Id} mission={missionId} mailAlreadySent=True");

            // 顺序按证据：邮件提醒 -> 1589+2085 -> cmd680 应答。
            // （证据里的“邮件列表 noti”在本服没有对应下发包，只有
            // noti99 邮箱提醒，缺口待实测。）
            await AlarmMailboxAsync(s.Selected.Id);
            await SendBladeSongInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 680, true);
        }
        finally { _bladeSongClaimGate.Release(); }
    }
}
