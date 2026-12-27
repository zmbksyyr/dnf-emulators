using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private async Task SendExpansionProjectionAsync(Stream stream, GameSession s, CharRow saved, ExpansionKind kind, int newStage, string tag)
    {
        if (kind == ExpansionKind.Inventory)
        {
            await SendAsync(stream, s, 0, 66, Packets.InventoryExpanded66((ushort)(newStage * 8)), tag + "-66-inventory");
        }
        else if (kind == ExpansionKind.Cargo)
        {
            await SendAsync(stream, s, 0, 66, Packets.CargoExpanded66(CharStore.GetCargoCapacity(saved)), tag + "-66-cargo");
        }
        else if (kind == ExpansionKind.Avatar)
        {
            await SendAsync(stream, s, 0, 66, Packets.AvatarExpanded66((ushort)(newStage * 8)), tag + "-66-avatar");
            await SendAvatarInventoryAsync(stream, s);
        }
        else if (kind == ExpansionKind.SkillTree)
        {
            await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), tag + "-skilltree2");
            await SendAsync(stream, s, 0, 19, Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(saved, SkillMasterForDisplay(s))), tag + "-skilltree19");
        }
    }

    private async Task HandleUpgradeInventoryAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || body.Length != 2)
        {
            await SendAsync(stream, s, 1, 422, Packets.Fail(19), "upgrade-inventory422-reject");
            return;
        }
        ushort slot = BitConverter.ToUInt16(body, 0);
        var row = _store.FindCharacter(s.Selected.Id);
        var item = row == null ? default : CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot);
        var info = item.ItemId > 0 ? ExpansionCatalog.Resolve(item.ItemId) : null;
        if (row == null || item.ItemId <= 0 || info?.Kind != ExpansionKind.Inventory)
        {
            _log.Write($"DIAG upgrade-inventory422-reject char={s.Selected?.Id} slot={slot} item={item.ItemId} reason=not-inventory-ticket");
            await SendAsync(stream, s, 1, 422, Packets.Fail(19), "upgrade-inventory422-reject");
            return;
        }
        var saved = _store.UseExpansionItem(row, slot, item.ItemId, out var kind, out int newStage, out string why);
        if (saved == null)
        {
            _log.Write($"DIAG upgrade-inventory422-reject char={row.Id} slot={slot} item={item.ItemId} reason={why}");
            await SendAsync(stream, s, 1, 422, Packets.Fail(19), "upgrade-inventory422-reject");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 422, new byte[] { 1 }, "upgrade-inventory422-ack");
        await SendExpansionProjectionAsync(stream, s, saved, kind, newStage, "upgrade-inventory422");
        long left = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "upgrade-inventory422-item14");
        _log.Write($"DIAG upgrade-inventory422-ok char={s.Selected?.Id} slot={slot} item={item.ItemId} stage={CharStore.GetExpansionStage(saved)} remaining={left}");
    }

    private async Task HandleUpgradeCargoAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || body.Length != 2)
        {
            await SendAsync(stream, s, 1, 400, Packets.Fail(19), "upgrade-cargo400-reject");
            return;
        }
        ushort slot = BitConverter.ToUInt16(body, 0);
        var row = _store.FindCharacter(s.Selected.Id);
        var item = row == null ? default : CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot);
        var info = item.ItemId > 0 ? ExpansionCatalog.Resolve(item.ItemId) : null;
        if (row == null || item.ItemId <= 0 || info?.Kind != ExpansionKind.Cargo)
        {
            _log.Write($"DIAG upgrade-cargo400-reject char={s.Selected?.Id} slot={slot} item={item.ItemId} reason=not-cargo-ticket");
            await SendAsync(stream, s, 1, 400, Packets.Fail(19), "upgrade-cargo400-reject");
            return;
        }
        var saved = _store.UseExpansionItem(row, slot, item.ItemId, out var kind, out int newStage, out string why);
        if (saved == null)
        {
            _log.Write($"DIAG upgrade-cargo400-reject char={row.Id} slot={slot} item={item.ItemId} reason={why}");
            await SendAsync(stream, s, 1, 400, Packets.Fail(19), "upgrade-cargo400-reject");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 400, new byte[] { 1 }, "upgrade-cargo400-ack");
        await SendExpansionProjectionAsync(stream, s, saved, kind, newStage, "upgrade-cargo400");
        long left = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "upgrade-cargo400-item14");
        _log.Write($"DIAG upgrade-cargo400-ok char={s.Selected?.Id} slot={slot} item={item.ItemId} stage={CharStore.GetCargoStage(saved)} capacity={CharStore.GetCargoCapacity(saved)} remaining={left}");
    }


    private async Task HandleUpgradeAvatarAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || body.Length < 2)
        {
            await SendAsync(stream, s, 1, 1111, Packets.Fail(19), "upgrade-avatar1111-reject");
            return;
        }
        ushort slot = BitConverter.ToUInt16(body, 0);
        var row = _store.FindCharacter(s.Selected.Id);
        var item = row == null ? default : CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot);
        var info = item.ItemId > 0 ? ExpansionCatalog.Resolve(item.ItemId) : null;
        if (row == null || item.ItemId <= 0 || info?.Kind != ExpansionKind.Avatar)
        {
            _log.Write($"DIAG upgrade-avatar1111-reject char={s.Selected?.Id} slot={slot} item={item.ItemId} reason=not-avatar-ticket");
            await SendAsync(stream, s, 1, 1111, Packets.Fail(19), "upgrade-avatar1111-reject");
            return;
        }
        var saved = _store.UseExpansionItem(row, slot, item.ItemId, out var kind, out int newStage, out string why);
        if (saved == null)
        {
            _log.Write($"DIAG upgrade-avatar1111-reject char={row.Id} slot={slot} item={item.ItemId} reason={why}");
            await SendAsync(stream, s, 1, 1111, Packets.Fail(19), "upgrade-avatar1111-reject");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1111, new byte[] { 1 }, "upgrade-avatar1111-ack");
        await SendExpansionProjectionAsync(stream, s, saved, kind, newStage, "upgrade-avatar1111");
        long left = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "upgrade-avatar1111-item14");
        _log.Write($"DIAG upgrade-avatar1111-ok char={s.Selected?.Id} slot={slot} item={item.ItemId} stage={CharStore.GetAvatarStage(saved)} remaining={left}");
    }

    private async Task<bool> TryHandleExpansionUse507Async(Stream stream, GameSession s, ushort slot, uint action, CharRow row, (int Slot, long ItemId, long Count) item)
    {
        var info = ExpansionCatalog.Resolve(item.ItemId);
        if (info == null) return false;
        if (!CurrentPlayer(s) || s.Phase != "Town" || row.AccountId != s.Account)
        {
            await SendTicket507FailAsync(stream, s, slot, action);
            return true;
        }
        var saved = _store.UseExpansionItem(row, slot, item.ItemId, out var kind, out int newStage, out string why);
        if (saved == null)
        {
            _log.Write($"DIAG use507-expansion-reject char={row.Id} slot={slot} item={item.ItemId} action={action} reason={why}");
            await SendTicket507FailAsync(stream, s, slot, action);
            return true;
        }
        ApplyTicketRow(s, saved);
        var ack = new byte[8];
        ack[0] = 1;
        BitConverter.GetBytes(slot).CopyTo(ack, 1);
        BitConverter.GetBytes(action).CopyTo(ack, 4);
        await SendAsync(stream, s, 1, 507, ack, "ack-use507-expansion");
        long left = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "use507-expansion-item14");
        await SendExpansionProjectionAsync(stream, s, saved, kind, newStage, "use507-expansion");
        _log.Write($"DIAG use507-expansion-ok char={row.Id} slot={slot} item={item.ItemId} action={action} kind={kind} stage={newStage} remaining={left}");
        return true;
    }

    private async Task<bool> TryOpenExpansionBoosterAsync(Stream stream, GameSession s, byte[] body, ushort opcode)
    {
        if (body.Length < 2 || s.Selected == null || s.Account == null || s.Selected.AccountId != s.Account) return false;
        ushort slot = BitConverter.ToUInt16(body, 0);
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null) return false;
        var item = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot && i.Count > 0);
        if (item.ItemId <= 0 || !ExpansionCatalog.IsCargoBooster(item.ItemId)) return false;
        if (!CurrentPlayer(s) || s.Phase != "Town")
        {
            await SendAsync(stream, s, 1, opcode, Packets.CeraPackageFailed510(4), "expansion-booster-rejected");
            return true;
        }
        var saved = _store.UseExpansionItem(row, slot, item.ItemId, out var kind, out int newStage, out string why);
        if (saved == null)
        {
            _log.Write($"DIAG expansion-booster-reject char={row.Id} slot={slot} item={item.ItemId} reason={why}");
            await SendAsync(stream, s, 1, opcode, Packets.CeraPackageFailed510(4), "expansion-booster-rejected");
            return true;
        }
        ApplyTicketRow(s, saved);
        var plan = new GiftCatalog.Plan(slot, item.ItemId,
            new List<(int Slot, long ItemId, long Count)>(),
            new List<(int Slot, long ItemId, int Period, long PurchasedAt, long Count, int Ability)>(),
            new List<GiftCatalog.Reward>(), new List<int>()) { OpenCount = 1 };
        await SendAsync(stream, s, 1, opcode, GiftCatalog.Opened(plan), "expansion-booster-ack");
        long left = CharStore.GetInventory(saved).Where(i => i.Slot == slot).Sum(i => i.Count);
        await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, left > 0 ? item.ItemId : uint.MaxValue, left, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "expansion-booster-item14");
        await SendExpansionProjectionAsync(stream, s, saved, kind, newStage, "expansion-booster");
        _log.Write($"DIAG expansion-booster-ok op={opcode} char={row.Id} slot={slot} item={item.ItemId} kind={kind} stage={newStage} remaining={left}");
        return true;
    }

    private async Task HandleChangeSkillTreeAsync(Stream stream, GameSession s, byte[] body)
    {
        byte[] Fail() => new byte[] { 0, 19, 0 };
        if (!CurrentPlayer(s) || s.Selected == null || s.Phase != "Town" || body.Length is not (1 or 5) || body[0] > 1)
        {
            await SendAsync(stream, s, 1, 260, Fail(), "skill-tree260-reject");
            return;
        }
        var updated = _store.SwitchSkillTree(s.Selected, body[0], out string why);
        if (updated == null)
        {
            _log.Write($"DIAG skill-tree260-reject char={s.Selected?.Id} body={Convert.ToHexString(body)} reason={why}");
            await SendAsync(stream, s, 1, 260, Fail(), "skill-tree260-reject");
            return;
        }
        ApplyTicketRow(s, updated);
        int target = CharStore.GetActiveSkillTree(updated);
        await SendAsync(stream, s, 1, 260, new byte[] { 1, (byte)target }, "skill-tree260-ack");
        await SendAsync(stream, s, 0, 19, Packets.SkillInfoTrees(CharStore.GetSkillTreeSnapshots(updated, SkillMasterForDisplay(s))), "skill-tree260-skills19");
        _log.Write($"DIAG skill-tree260-ok char={updated.Id} reported={body[0]} active={target}");
    }
}
