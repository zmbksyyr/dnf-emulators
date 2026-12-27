#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // cmd681 EVENT_REQUEST 里的 609 = 成长支援司令部·史诗装备变换（NPC 400001414 司令部晶体）。
    // 请求字段：[609, 3, 未知, 0, 背包槽位]（u32×5）。
    // 应答沿用 681 成功包前缀：U8 1 + U32 eventId(609) + 44B 结果结构
    // [U8 3][U8 数量 1][22B 0][U32 新装备 ID][16B 0]。
    private async Task HandleEpicChangeRequestAsync(Stream stream, GameSession s, byte[] body)
    {
        var f = BladeSongFields(body);
        if (f.Length < 5 || f[1] != 3)
        {
            _log.Write($"DIAG epic-change unmatched account={s.Account ?? "-"} len={body.Length} fields=[{string.Join(",", f)}]");
            return;
        }
        if (!CurrentPlayer(s) || s.Selected is not { } before) return;

        int slot = (int)Math.Min(f[4], int.MaxValue);
        var placed = CharStore.GetInventory(before).FirstOrDefault(i => i.Slot == slot);
        uint input = placed.ItemId > 0 && placed.ItemId <= uint.MaxValue ? (uint)placed.ItemId : 0;
        string reason = "请放入可变换的 Lv100 史诗装备。";
        var outcome = input != 0 ? _store.ConvertEpic(before, slot, input, out reason) : null;
        if (outcome == null)
        {
            _log.Write($"DIAG epic-change reject account={s.Account ?? "-"} slot={slot} item={input} reason={reason}");
            await ActivityFeedbackAsync(stream, s, reason + " 未消耗金光细沙。");
            return;
        }

        ApplyTicketRow(s, outcome.Row);
        await SendCraftChangesAsync(stream, s, before);
        await SyncCommonInventoryAsync(stream, s);

        byte[] reply = new byte[49];
        reply[0] = 1;                                    // 成功
        BitConverter.GetBytes(609u).CopyTo(reply, 1);    // eventId
        reply[5] = 3;                                    // 子类型：变换结果
        reply[6] = 1;                                    // 结果列表数量
        BitConverter.GetBytes(outcome.Output).CopyTo(reply, 5 + 24);
        _log.Write($"DIAG epic-change ok account={s.Account ?? "-"} slot={slot} input={input} output={outcome.Output}");
        await SendAsync(stream, s, 1, 681, reply, "epic-change681");
    }
}
