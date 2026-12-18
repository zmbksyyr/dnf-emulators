using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 升级加速作战（活动 368）与任务奖励（活动 851）。
// 选角界面点击“指定活动角色”时客户端发送 C2S 681 [368,1,角色下标,0]；
// 成功回执 45B 与刃影之歌共用 EVENT_REPLY 结构，但活动/状态独立存储（settings kind=-368）。
public sealed partial class GameServer
{
    private const ushort GrowthBoosterActivityId = 368;

    private bool GrowthBoosterOpen()
    {
        var snapshot = Activities.Read();
        var e = snapshot.Events.FirstOrDefault(x => x.Id == GrowthBoosterActivityId);
        var now = DateTimeOffset.UtcNow;
        return snapshot.MasterEnabled && e != null && e.Enabled
            && (e.StartUtc == null || now >= e.StartUtc)
            && (e.EndUtc == null || now < e.EndUtc);
    }

    private bool GrowthBoosterActive => GrowthBoosterOpen() && !BladeSongOpen();

    // noti1588 选角状态 9B：U8 首奖已发 + U8 已指定 + U32 角色下标 + U16 指定时等级 + U8 0。
    private byte[] GrowthBoosterRosterBody(GameSession s)
    {
        var body = new byte[9];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(body, 2);
        if (string.IsNullOrEmpty(s.Account) || !GrowthBoosterOpen()) return body;
        var state = _store.GetGrowthBooster(s.Account);
        int index = state.CharId == 0 ? -1 : s.Roster.FindIndex(c => c.Id == state.CharId);
        if (index >= 0)
        {
            body[1] = 1;
            BitConverter.GetBytes((uint)index).CopyTo(body, 2);
            BitConverter.GetBytes((ushort)state.InitialLevel).CopyTo(body, 6);
        }
        _log.Write($"DIAG growth-booster roster1588 account={s.Account} open=True char={state.CharId} index={index} initialLevel={state.InitialLevel} mode={state.SupportMode}");
        return body;
    }

    // 进城/查询时下发活动状态：沿用 1589（43B）+ 2085（808B）结构，
    // 任务进度表在升级加速作战侧尚未接表，先下发全 0 保持界面稳定。
    private async Task SendGrowthBoosterInfoAsync(Stream stream, GameSession s, CharStore.GrowthBoosterState state)
    {
        bool participating = s.Selected != null && state.CharId != 0 && s.Selected.Id == state.CharId;
        var info = new byte[43];
        info[0] = (byte)(participating ? 1 : 0);
        info[4] = (byte)(participating && state.InfoFirstPending ? 0 : 1);
        info[10] = (byte)(state.SupportMode == 1 ? 1 : 0);
        await SendAsync(stream, s, 0, 1589, info, "growth-booster-info1589");
        var missions = new byte[808];
        await SendAsync(stream, s, 0, 2085, missions, "growth-booster-missions2085");
        _log.Write($"DIAG growth-booster publish1589-2085 account={s.Account} char={s.Selected?.Id} participating={participating} first={info[4] == 0} mode={state.SupportMode}");
    }

    private async Task PublishGrowthBoosterAsync(Stream stream, GameSession s)
    {
        if (!CurrentPlayer(s) || !GrowthBoosterActive) return;
        var state = _store.GetGrowthBooster(s.Account);
        await SendGrowthBoosterInfoAsync(stream, s, state);
        if (state.InfoFirstPending)
        {
            state.InfoFirstPending = false;
            if (!_store.SaveGrowthBooster(state))
                _log.Write($"DIAG growth-booster publish-save-failed account={s.Account} char={s.Selected.Id}");
        }
    }

    // C2S 681 活动请求：仅接管活动号 368 且当前不是刃影之歌模式。
    // 返回 true 表示已处理（已回执），false 交回刃影之歌/旧逻辑。
    private async Task<bool> TryHandleGrowthBoosterRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        if (f.Length == 0 || f[0] != GrowthBoosterActivityId) return false;
        if (BladeSongOpen()) return false;
        _log.Write($"DIAG growth-booster cmd681 account={s.Account ?? "-"} phase={s.Phase} len={body.Length} fields=[{string.Join(",", f)}] hex={Convert.ToHexString(body)}");
        if (!GrowthBoosterOpen())
        {
            _log.Write($"DIAG growth-booster closed account={s.Account ?? "-"} phase={s.Phase}");
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: GrowthBoosterActivityId);
            return true;
        }
        if (!s.Authed || string.IsNullOrEmpty(s.Account))
        {
            await SendBladeSongReplyAsync(stream, s, 681, false, eventId: GrowthBoosterActivityId);
            return true;
        }

        if (body.Length == 16 && f[1] == 1 && f[3] == 0)
        {
            // 指定活动角色：每账号 1 个；已有指定只允许重复指定同一角色（幂等）。
            if (s.Roster.Count == 0) s.Roster = _store.ListCharacters(s.Account);
            int index = f[2] <= int.MaxValue ? (int)f[2] : -1;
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
            _log.Write($"DIAG growth-booster register account={s.Account} index={index} char={target?.Id} level={target?.Level} existing={state.CharId} ok={ok}");
            if (ok)
                await SendAsync(stream, s, 0, 1588, GrowthBoosterRosterBody(s), "growth-booster-register1588");
            await SendBladeSongReplyAsync(stream, s, 681, ok, eventId: GrowthBoosterActivityId);
            return true;
        }

        if (body.Length == 12 && f[1] == 2 && f[2] <= 1)
        {
            // 支援方向切换：0=升级支援，1=收集支援。
            var state = _store.GetGrowthBooster(s.Account);
            state.SupportMode = (int)f[2];
            bool ok = _store.SaveGrowthBooster(state);
            _log.Write($"DIAG growth-booster mode account={s.Account} value={f[2]} ok={ok}");
            await SendBladeSongReplyAsync(stream, s, 681, ok, preferenceAction: true, preferenceValue: f[2], eventId: GrowthBoosterActivityId);
            return true;
        }

        if (body.Length == 12 && f[1] == 0 && f[2] == 16)
        {
            var state = _store.GetGrowthBooster(s.Account);
            await SendGrowthBoosterInfoAsync(stream, s, state);
            await SendBladeSongReplyAsync(stream, s, 681, true, eventId: GrowthBoosterActivityId);
            return true;
        }

        _log.Write($"DIAG growth-booster cmd681-unmatched account={s.Account} len={body.Length} fields=[{string.Join(",", f)}]");
        await SendBladeSongReplyAsync(stream, s, 681, false, eventId: GrowthBoosterActivityId);
        return true;
    }
}
