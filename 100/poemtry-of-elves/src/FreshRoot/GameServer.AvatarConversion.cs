using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 稀有克隆装扮升级券等 [change avatar] 道具：
    // 客户端在 op507 body[7..11] 发送 action=65/66，body[11..15]=目标列表(1=装扮栏)，
    // body[15..19]=目标装扮槽位；这里把背包中指定槽位的稀有装扮替换为对应克隆装扮。
    private async Task HandleAvatarConversionAsync(Stream stream, GameSession s, ushort sourceSlot,
        byte list, uint reserved, uint action, uint argument0, uint argument1)
    {
        if (!CurrentPlayer(s) || action is not (65 or 66) || list != 0 || reserved != 0
            || argument0 != 1 || argument1 > ushort.MaxValue || !StandardEquipmentTown(s))
        {
            _log.Write($"DIAG avatar-convert-rejected char={s.Selected?.Id} slot={sourceSlot} list={list} reserved={reserved} action={action} targetList={argument0} target={argument1} reason=request");
            await SendTicket507FailAsync(stream, s, sourceSlot, action);
            return;
        }
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null)
        {
            await SendTicket507FailAsync(stream, s, sourceSlot, action);
            return;
        }
        var item = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == sourceSlot);
        if (item.ItemId <= 0)
        {
            _log.Write($"DIAG avatar-convert-rejected char={row.Id} slot={sourceSlot} action={action} reason=no-ticket");
            await SendTicket507FailAsync(stream, s, sourceSlot, action);
            return;
        }
        var before = s.Selected;
        var result = _store.ConvertAvatar(before, sourceSlot, item.ItemId, (int)argument1, out string reason);
        if (result == null)
        {
            _log.Write($"DIAG avatar-convert-rejected char={row.Id} slot={sourceSlot} ticket={item.ItemId} target={argument1} action={action} reason={reason}");
            await SendTicket507FailAsync(stream, s, sourceSlot, action);
            return;
        }
        ApplyTicketRow(s, result.Row);
        // op507 ACK 8B: [1][U16 slot][0][U32 action]，与客户端请求的 action(65/66) 一致。
        byte[] ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(sourceSlot).CopyTo(ack, 1);
        BitConverter.GetBytes(action).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "ack-ticket507-avatar-convert");
        await SendCraftChangesAsync(stream, s, before);
        var costume = CharStore.GetAvatarInventory(result.Row).First(i => i.Slot == result.TargetSlot);
        var data = Packets.UpdateAvatar14(result.TargetSlot, costume.ItemId, costume.Period, costume.PurchasedAt,
            costume.Ability, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), CharStore.GetAvatarBagSocket(result.Row, result.TargetSlot));
        await SendAsync(stream, s, 0, 14, AvatarTintRows.Bag(data, CharStore.AvatarTints(result.Row)), "avatar-convert14");
        if (CharStore.ProjectSkillSwitch(result.Row).Rows.Any(r => r.List == 1 && r.Slot == result.TargetSlot))
            await SendSkillSwitchAsync(stream, s, "avatar-convert1361");
        _log.Write($"DIAG avatar-convert-ok char={row.Id} ticket={item.ItemId} slot={sourceSlot} target={result.TargetSlot} newItem={result.NewItem} remaining={result.Remaining} action={action}");
    }
}