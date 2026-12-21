using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// 110CN 皮肤仓库（Skin Storage）服务端流程：
// - 进城/副本同步：先 N1545（拥有列表）再 N1546（已选列表），再 N2251 快捷语、N1547 最近获得
// - C1565 选择/取消选择皮肤、C1591 林纳斯武器幻化、C1551 发送即时表情、C2038 快捷语、
//   C2139 城镇喷漆、C254 切换情绪表情
// - C507 Action=200/203（皮肤券）与 264（表情解锁券）
public sealed partial class GameServer
{
    private int _skinSpraySequence;

    private async Task SendSkinStorageSyncAsync(Stream stream, GameSession s, string reason)
    {
        if (s.Selected == null || s.Account == null) return;
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = CharStore.GetSkinState(row);
        var accountState = _store.GetAccountSkinState(s.Account);
        var sanitized = SkinStorageRules.SanitizeSelections(charState, accountState, (byte)row.Job, now);
        // 100CN 客户端按类型逐条接收 N1545/N1546（不支持 mode=8 汇总包）：
        // 先发完拥有列表，再发已选列表；N1546 会按 N1545 的拥有表校验已选项。
        foreach (byte type in SkinStoragePackets.SyncTypes)
        {
            await SendAsync(stream, s, 0, SkinStoragePackets.SkinCargoInfoOpcode,
                SkinStoragePackets.OwnedSingle(type, sanitized, accountState, now), $"{reason}-skin1545-{type}");
        }
        foreach (byte type in SkinStoragePackets.SyncTypes)
        {
            await SendAsync(stream, s, 0, SkinStoragePackets.SelectedSkinListOpcode,
                SkinStoragePackets.SelectedSingle(type, sanitized), $"{reason}-skin1546-{type}");
        }
        if (charState.EmoticonShortcuts.Count > 0)
            await SendAsync(stream, s, 0, SkinStoragePackets.EmoticonShortcutNoticeOpcode,
                SkinStoragePackets.ShortcutNotice(false, charState.EmoticonShortcuts), reason + "-skin2251-char");
        if (accountState.EmoticonShortcuts.Count > 0)
            await SendAsync(stream, s, 0, SkinStoragePackets.EmoticonShortcutNoticeOpcode,
                SkinStoragePackets.ShortcutNotice(true, accountState.EmoticonShortcuts), reason + "-skin2251-account");
        if (charState.RecentAdded.Count > 0)
            await SendAsync(stream, s, 0, SkinStoragePackets.RecentAddedSkinOpcode,
                SkinStoragePackets.RecentAdded(charState.RecentAdded), reason + "-skin1547");
        _log.Write($"DIAG skin-sync char={row.Id} reason={reason} owned={charState.Owned.Count}/{accountState.Owned.Count} selected=pf:{sanitized.PartyFrame},cut:{sanitized.SkillCutIns.Count},df:{sanitized.DamageFont},emo:{sanitized.EmoticonSlots.Count},wp:{sanitized.WeaponSkin},spray:{sanitized.Spray}");
    }

    private async Task SendSkinNoticeToSceneAsync(GameSession source, ushort opcode, byte[] body, string tag, bool includeSelf)
    {
        if (includeSelf && source.Stream != null)
            await SendAsync(source.Stream, source, 0, opcode, body, tag + "-self");
        foreach (var peer in _online.Values.Distinct()
            .Where(p => p != source && p.Stream != null && p.Selected != null && SharesTown(source, p)).ToArray())
            await SendToSessionAsync(peer, 0, opcode, body, tag + "-peer");
    }

    // ======================== C507 皮肤券 / 表情解锁券 ========================

    private async Task HandleSkinVoucher507Async(Stream stream, GameSession s, ushort slot, byte list, uint reserved, uint action, uint arg0, uint arg1)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        async Task Reject(ushort error, string reason, bool requiresVillage = false)
        {
            await SendAsync(stream, s, 1, 507, SkinStoragePackets.VoucherRejected(slot, list, action), "skin-voucher-fail507");
            if (requiresVillage)
                await SendAsync(stream, s, 0, 488, CrystalNotice488("请离开赛丽亚房间，到城镇后再使用这张皮肤券。"), "skin-voucher-notice488");
            _log.Write($"DIAG skin-voucher-fail char={s.Selected?.Id} slot={slot} item?={reason} action={action} err={error} list={list} reserved={reserved} args={arg0}/{arg1}");
            if (requiresVillage) _log.Write("DIAG skin-voucher-needs-village");
        }

        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null || s.Phase != "Town")
        {
            await Reject(3, "not-town");
            return;
        }
        if (list != 0 || reserved != 0 || arg0 != 0 || arg1 != 0)
        {
            await Reject(3, "bad-tail");
            return;
        }
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account)
        {
            await Reject(3, "no-character");
            return;
        }
        var inventory = CharStore.GetInventory(row);
        int srcIndex = inventory.FindIndex(i => i.Slot == slot && i.Count > 0);
        if (srcIndex < 0)
        {
            await Reject(3, "empty-slot");
            return;
        }
        var item = inventory[srcIndex];
        var definition = SkinStorageCatalog.Current.GetVoucher(item.ItemId);
        if (definition == null)
        {
            await Reject(3, $"not-voucher-{item.ItemId}");
            return;
        }
        bool isEmotionAction = action == 264;
        if (isEmotionAction != definition.IsEmotionExpression)
        {
            await Reject(3, $"action-mismatch-{item.ItemId}");
            return;
        }
        if (row.Level < definition.MinLevel)
        {
            await Reject(19, $"low-level-{row.Level}-need-{definition.MinLevel}");
            return;
        }
        if (!SkinStorageRules.PermitsJob(definition.UsableJobs, (byte)row.Job))
        {
            await Reject(19, $"job-{row.Job}");
            return;
        }
        bool inSeriaRoom = s.Town == 38 && s.Area == 1;
        string place = inSeriaRoom ? "seria room" : "village";
        bool placeAllowed = definition.Places.Length == 0
            || definition.Places.Any(p => string.Equals(p, place, StringComparison.OrdinalIgnoreCase));
        if (!placeAllowed)
        {
            bool requiresVillage = inSeriaRoom
                && definition.Places.Any(p => string.Equals(p, "village", StringComparison.OrdinalIgnoreCase));
            await Reject(3, $"place-{place}-item-{item.ItemId}", requiresVillage);
            return;
        }
        long skinExpiresAt = SkinStorageRules.ComputeExpiresAt(definition.ExpKind, definition.ExpValue, now);
        if (skinExpiresAt > 0 && skinExpiresAt <= now)
        {
            await Reject(17, "skin-expired");
            return;
        }

        var charState = SkinStorageRules.NormalizeCharacter(CharStore.GetSkinState(row), now, pruneExpired: true);
        var accountState = _store.GetAccountSkinState(s.Account);
        List<uint> skinIds = definition.SkinType == SkinStorageRules.TypeSkillCutIn
            ? definition.SkinIds.Select(SkinStorageCatalog.Current.ToCutInGroupId).Distinct().ToList()
            : definition.SkinIds.ToList();

        List<uint> granted;
        if (definition.IsAccount)
        {
            if (!SkinStorageRules.TryMergeOwned(accountState.Owned, definition.SkinType, skinIds, skinExpiresAt, now, out var merged, out granted))
            {
                await Reject(20, $"already-owned-account-{item.ItemId}");
                return;
            }
            accountState = new AccountSkinState { Owned = merged, EmoticonShortcuts = accountState.EmoticonShortcuts };
        }
        else
        {
            if (!SkinStorageRules.TryMergeOwned(charState.Owned, definition.SkinType, skinIds, skinExpiresAt, now, out var merged, out granted))
            {
                await Reject(20, $"already-owned-char-{item.ItemId}");
                return;
            }
            charState.Owned = merged;
        }
        charState.RecentAdded = SkinStorageRules.AppendRecentAdded(charState.RecentAdded, definition.SkinType, granted);

        var nextInventory = inventory.Select(x => x).ToList();
        long remaining = item.Count - 1;
        if (remaining > 0) nextInventory[srcIndex] = (item.Slot, item.ItemId, remaining);
        else nextInventory.RemoveAt(srcIndex);
        string nextState = CharStore.WithInventoryState(row.StateJson, nextInventory);
        if (remaining <= 0) nextState = CharStore.WithoutDurability(nextState, item.Slot);
        nextState = CharStore.WithCharSkinState(nextState, charState);

        var saved = _store.CommitSkinChange(row, nextState, definition.IsAccount ? s.Account : null, definition.IsAccount ? accountState : null);
        if (saved == null)
        {
            await Reject(3, "persist-failed");
            return;
        }
        ApplyTicketRow(s, saved);

        // 客户端 ACK507 回调会直接打开皮肤仓库窗口并高亮新增皮肤，因此
        // N1545（受影响类型）与 N1547 必须严格先于 ACK507 发出。
        await SendAsync(stream, s, 0, SkinStoragePackets.SkinCargoInfoOpcode,
            SkinStoragePackets.OwnedSingle(definition.SkinType, charState, accountState, now), "skin-voucher-1545");
        if (charState.RecentAdded.Count > 0)
            await SendAsync(stream, s, 0, SkinStoragePackets.RecentAddedSkinOpcode,
                SkinStoragePackets.RecentAdded(charState.RecentAdded), "skin-voucher-1547");
        await SendAsync(stream, s, 1, 507, SkinStoragePackets.VoucherAccepted(slot, list, action), "skin-voucher-ok507");
        await SendAsync(stream, s, 0, 14,
            Packets.UpdateItem14(slot, remaining > 0 ? item.ItemId : uint.MaxValue, remaining,
                CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "skin-voucher-item14");
        _log.Write($"DIAG skin-voucher-ok char={row.Id} slot={slot} item={item.ItemId} action={action} type={definition.SkinType} account={definition.IsAccount} granted=[{string.Join(",", granted)}] remaining={remaining}");
    }

    // ======================== C1565 选择/取消皮肤 ========================

    private async Task HandleSelectSkinAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(ushort error, string reason)
        {
            await SendAsync(stream, s, 1, SkinStoragePackets.SelectSkinOpcode,
                SkinStoragePackets.SelectSkinRejected(error), "skin-select-fail1565");
            _log.Write($"DIAG skin-select-fail char={s.Selected?.Id} err={error} reason={reason}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            await Reject(3, "unauth");
            return;
        }
        if (body.Length != 44)
        {
            await Reject(3, $"badlen-{body.Length}");
            return;
        }
        int type = BitConverter.ToInt32(body, 0);
        if (type is < 0 or > SkinStorageRules.TypeSpray)
        {
            await Reject(3, $"badtype-{type}");
            return;
        }
        var skins = new uint[10];
        for (int i = 0; i < 10; i++) skins[i] = BitConverter.ToUInt32(body, 4 + i * 4);
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account)
        {
            await Reject(3, "no-character");
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = CharStore.GetSkinState(row);
        var accountState = _store.GetAccountSkinState(s.Account);
        try
        {
            var (next, ackSkins, appearanceChanged) = SkinStorageRules.ApplySelect(charState, accountState, type, skins, (byte)row.Job, now);
            var normalized = SkinStorageRules.NormalizeCharacter(next, now, pruneExpired: true);
            string nextState = CharStore.WithCharSkinState(row.StateJson, normalized);
            var saved = _store.CommitSkinState(row, nextState);
            if (saved == null)
            {
                await Reject(3, "persist-failed");
                return;
            }
            ApplyTicketRow(s, saved);
            // 110CN: 主边框/武器皮肤变化时先刷外观（N2 Mode0 + 343 + 549），再回 ACK1565。
            if (appearanceChanged && s.Phase == "Town")
            {
                await SendAsync(stream, s, 0, 2, UserInfo637For(s, 2), "skin-select-appearance2");
                await RestoreAppearanceAsync(stream, s);
                await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "skin-select-actor2");
            }
            await SendAsync(stream, s, 1, SkinStoragePackets.SelectSkinOpcode,
                SkinStoragePackets.SelectSkinAccepted(type, ackSkins), "skin-select-ok1565");
            _log.Write($"DIAG skin-select-ok char={row.Id} type={type} requested=[{string.Join(",", skins)}] applied=[{string.Join(",", ackSkins)}] appearance={appearanceChanged}");
        }
        catch (SkinStorageRefusal refusal)
        {
            await Reject(refusal.Error, refusal.Message);
        }
    }

    // ======================== C1591 林纳斯武器幻化 ========================

    private async Task HandleMakeWeaponSkinAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(ushort error, string reason)
        {
            await SendAsync(stream, s, 1, SkinStoragePackets.MakeSkinOpcode,
                SkinStoragePackets.MakeSkinRejected(error), "skin-make-fail1591");
            _log.Write($"DIAG skin-make-fail char={s.Selected?.Id} err={error} reason={reason} len={body.Length}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            await Reject(3, "unauth");
            return;
        }
        if (body.Length != 8)
        {
            await Reject(3, $"badlen-{body.Length}");
            return;
        }
        byte skinType = body[0];
        uint makeMode = BitConverter.ToUInt32(body, 1);
        byte listType = body[5];
        ushort itemSlot = BitConverter.ToUInt16(body, 6);
        if (skinType != SkinStorageRules.TypeWeaponSkin || listType != 0)
        {
            await Reject(3, $"bad-target-type{skinType}-list{listType}");
            return;
        }
        if (s.Phase != "Town")
        {
            await Reject(3, "not-town");
            return;
        }
        var catalog = SkinStorageCatalog.Current;
        if (!catalog.TryGetWeaponRecipe(makeMode, out uint recipeResult, out uint materialId, out uint materialCount))
        {
            await Reject(3, $"bad-mode-{makeMode}");
            return;
        }
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account)
        {
            await Reject(3, "no-character");
            return;
        }
        var inventory = CharStore.GetInventory(row);
        int weaponIndex = inventory.FindIndex(i => i.Slot == itemSlot && i.Count > 0);
        if (weaponIndex < 0)
        {
            await Reject(3, $"empty-slot-{itemSlot}");
            return;
        }
        var weapon = inventory[weaponIndex];
        uint weaponId = (uint)weapon.ItemId;
        if (!catalog.IsWeaponCandidate(weaponId) || CharStore.WornSlotForEquipment(weapon.ItemId) != 11)
        {
            await Reject(101, $"not-weapon-{weapon.ItemId}");
            return;
        }
        if (makeMode == 2 && !CharStore.WeaponMatchesJob(row.Job, weapon.ItemId))
        {
            await Reject(101, $"job-mismatch-{row.Job}-{weapon.ItemId}");
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = SkinStorageRules.NormalizeCharacter(CharStore.GetSkinState(row), now, pruneExpired: true);
        var accountState = _store.GetAccountSkinState(s.Account);
        // mode1（秘传模具）进账号级武器皮肤仓库；mode2（神奇模具）进角色级。
        bool isAccount = makeMode == 1;
        List<uint> granted;
        if (isAccount)
        {
            if (!SkinStorageRules.TryMergeOwned(accountState.Owned, SkinStorageRules.TypeWeaponSkin, new[] { weaponId }, 0, now, out var merged, out granted))
            {
                await Reject(20, $"already-owned-account-{weaponId}");
                return;
            }
            accountState = new AccountSkinState { Owned = merged, EmoticonShortcuts = accountState.EmoticonShortcuts };
        }
        else
        {
            if (!SkinStorageRules.TryMergeOwned(charState.Owned, SkinStorageRules.TypeWeaponSkin, new[] { weaponId }, 0, now, out var merged, out granted))
            {
                await Reject(20, $"already-owned-char-{weaponId}");
                return;
            }
            charState.Owned = merged;
        }
        charState.RecentAdded = SkinStorageRules.AppendRecentAdded(charState.RecentAdded, SkinStorageRules.TypeWeaponSkin, granted);

        var nextInventory = inventory.Select(x => x).ToList();
        if (weapon.Count > 1) nextInventory[weaponIndex] = (weapon.Slot, weapon.ItemId, weapon.Count - 1);
        else nextInventory.RemoveAt(weaponIndex);
        uint remainingMaterial = materialCount;
        foreach (int matSlot in inventory
            .Where(i => i.ItemId == materialId && i.Count > 0 && i.Slot != itemSlot)
            .OrderBy(i => i.Slot).Select(i => i.Slot).ToArray())
        {
            if (remainingMaterial == 0) break;
            int mi = nextInventory.FindIndex(x => x.Slot == matSlot && x.ItemId == materialId && x.Count > 0);
            if (mi < 0) continue;
            var mat = nextInventory[mi];
            uint take = (uint)Math.Min(remainingMaterial, mat.Count);
            if (mat.Count > take) nextInventory[mi] = (mat.Slot, mat.ItemId, mat.Count - take);
            else nextInventory.RemoveAt(mi);
            remainingMaterial -= take;
        }
        if (remainingMaterial > 0)
        {
            await Reject(104, $"missing-material-{materialId}-x{remainingMaterial}");
            return;
        }
        string nextState = CharStore.WithInventoryState(row.StateJson, nextInventory);
        if (!nextInventory.Any(x => x.Slot == itemSlot)) nextState = CharStore.WithoutDurability(nextState, itemSlot);
        nextState = CharStore.WithCharSkinState(nextState, charState);
        var saved = _store.CommitSkinChange(row, nextState, isAccount ? s.Account : null, isAccount ? accountState : null);
        if (saved == null)
        {
            await Reject(3, "persist-failed");
            return;
        }
        ApplyTicketRow(s, saved);

        await SendAsync(stream, s, 0, SkinStoragePackets.SkinCargoInfoOpcode,
            SkinStoragePackets.OwnedSingle(SkinStorageRules.TypeWeaponSkin, charState, accountState, now), "skin-make-1545");
        await SendAsync(stream, s, 0, SkinStoragePackets.RecentAddedSkinOpcode,
            SkinStoragePackets.RecentAdded(charState.RecentAdded), "skin-make-1547");
        await SendAsync(stream, s, 1, SkinStoragePackets.MakeSkinOpcode,
            SkinStoragePackets.MakeSkinAccepted(), "skin-make-ok1591");
        uint gold = (uint)Math.Max(0, CharStore.GetGold(saved));
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(gold, CharStore.GetInventory(saved),
            (ushort)CharStore.GetExpansionExtraSlots(saved), CharStore.GetUnsealed(saved),
            CharStore.GetDurability(saved), CharStore.GetItemEnchant(saved), CharStore.GetBagSortLocks(saved)), "skin-make-bag13");
        _log.Write($"DIAG skin-make-ok char={row.Id} slot={itemSlot} weapon={weapon.ItemId} mode={makeMode} result={recipeResult} material={materialId}x{materialCount} account={isAccount} granted=[{string.Join(",", granted)}]");
    }

    // ======================== C1551 发送即时表情 ========================

    private async Task HandleSendEmoticonAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null) return;
        if (body.Length != 4)
        {
            _log.Write($"DIAG skin-emoticon-badlen char={s.Selected?.Id} len={body.Length}");
            return;
        }
        uint skinId = BitConverter.ToUInt32(body, 0);
        if (skinId == 0) return;
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = CharStore.GetSkinState(row);
        var accountState = _store.GetAccountSkinState(s.Account);
        if (!SkinStorageRules.OwnsSkin(charState, accountState, SkinStorageRules.TypeEmoticon, skinId, now, (byte)row.Job))
        {
            _log.Write($"DIAG skin-emoticon-not-owned char={row.Id} skin={skinId}");
            return;
        }
        byte[] notice = SkinStoragePackets.EmoticonNotice((ushort)row.Id, skinId);
        await SendSkinNoticeToSceneAsync(s, SkinStoragePackets.EmoticonNoticeOpcode, notice, "skin-emoticon1523", includeSelf: true);
        _log.Write($"DIAG skin-emoticon char={row.Id} skin={skinId}");
    }

    // ======================== C2038 表情快捷语 ========================

    private async Task HandleEmoticonShortcutAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(ushort error, string reason)
        {
            await SendAsync(stream, s, 1, SkinStoragePackets.EmoticonShortcutOpcode,
                SkinStoragePackets.EmoticonShortcutRejected(error), "skin-shortcut-fail2038");
            _log.Write($"DIAG skin-shortcut-fail char={s.Selected?.Id} err={error} reason={reason}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            await Reject(3, "unauth");
            return;
        }
        if (body.Length < 2)
        {
            await Reject(3, "truncated");
            return;
        }
        byte count = body[0];
        if (count > SkinStorageRules.MaxEmoticonShortcuts || body.Length != 2 + count * 25)
        {
            await Reject(3, $"shape-count{count}-len{body.Length}");
            return;
        }
        var entries = new List<EmoticonShortcutEntry>(count);
        for (int i = 0; i < count; i++)
        {
            int off = 1 + i * 25;
            uint skinId = BitConverter.ToUInt32(body, off);
            byte[] keyword = new byte[21];
            Array.Copy(body, off + 4, keyword, 0, 21);
            entries.Add(new EmoticonShortcutEntry { SkinId = skinId, KeywordBase64 = Convert.ToBase64String(keyword) });
        }
        bool isAccount = body[1 + count * 25] != 0;
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account)
        {
            await Reject(3, "no-character");
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = SkinStorageRules.NormalizeCharacter(CharStore.GetSkinState(row), now, pruneExpired: true);
        var accountState = _store.GetAccountSkinState(s.Account);
        foreach (var entry in entries)
        {
            if (entry.SkinId != 0 && !SkinStorageRules.OwnsSkin(charState, accountState, SkinStorageRules.TypeEmoticon, entry.SkinId, now, (byte)row.Job))
            {
                await Reject(21, $"not-owned-{entry.SkinId}");
                return;
            }
        }
        if (isAccount)
        {
            accountState.EmoticonShortcuts = entries;
            if (!_store.SaveAccountSkinState(s.Account, accountState))
            {
                await Reject(3, "persist-failed");
                return;
            }
        }
        else
        {
            charState.EmoticonShortcuts = entries;
            string nextState = CharStore.WithCharSkinState(row.StateJson, charState);
            var saved = _store.CommitSkinState(row, nextState);
            if (saved == null)
            {
                await Reject(3, "persist-failed");
                return;
            }
            ApplyTicketRow(s, saved);
        }
        await SendAsync(stream, s, 1, SkinStoragePackets.EmoticonShortcutOpcode,
            SkinStoragePackets.EmoticonShortcutAccepted(), "skin-shortcut-ok2038");
        await SendAsync(stream, s, 0, SkinStoragePackets.EmoticonShortcutNoticeOpcode,
            SkinStoragePackets.ShortcutNotice(isAccount, entries), "skin-shortcut-2251");
        _log.Write($"DIAG skin-shortcut-ok char={row.Id} account={isAccount} count={entries.Count}");
    }

    // ======================== C2139 城镇喷漆 ========================

    private async Task HandleUseSprayAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(ushort error, string reason)
        {
            await SendAsync(stream, s, 1, SkinStoragePackets.UseSprayOpcode,
                SkinStoragePackets.UseSprayRejected(error), "skin-spray-fail2139");
            _log.Write($"DIAG skin-spray-fail char={s.Selected?.Id} err={error} reason={reason}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            await Reject(3, "unauth");
            return;
        }
        if (body.Length != 22)
        {
            await Reject(3, $"badlen-{body.Length}");
            return;
        }
        if (s.Phase != "Town")
        {
            await Reject(3, "not-town");
            return;
        }
        int posX = BitConverter.ToInt32(body, 13);
        int posY = BitConverter.ToInt32(body, 17);
        byte facing = body[21];
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = CharStore.GetSkinState(row);
        var accountState = _store.GetAccountSkinState(s.Account);
        uint sprayId = charState.Spray == 0 ? SkinStorageRules.DefaultSpray : charState.Spray;
        if (!SkinStorageRules.OwnsSkin(charState, accountState, SkinStorageRules.TypeSpray, sprayId, now, (byte)row.Job))
        {
            await Reject(21, $"spray-not-owned-{sprayId}");
            return;
        }
        uint seq = unchecked((uint)Interlocked.Increment(ref _skinSpraySequence));
        if (seq == 0) seq = unchecked((uint)Interlocked.Increment(ref _skinSpraySequence));
        byte[] notice = SkinStoragePackets.SprayInAreaNotice(1, (ushort)row.Id, sprayId, (int)s.Town, (int)s.Area, posX, posY, facing, seq);
        await SendAsync(stream, s, 1, SkinStoragePackets.UseSprayOpcode, SkinStoragePackets.UseSprayAccepted(), "skin-spray-ok2139");
        await SendSkinNoticeToSceneAsync(s, SkinStoragePackets.SprayInAreaNoticeOpcode, notice, "skin-spray2434", includeSelf: true);
        _log.Write($"DIAG skin-spray-ok char={row.Id} spray={sprayId} town={s.Town} area={s.Area} x={posX} y={posY} seq={seq}");
    }

    // ======================== C254 切换情绪表情 ========================

    private async Task HandleChangeEmotionAsync(Stream stream, GameSession s, byte[] body)
    {
        async Task Reject(ushort error, string reason)
        {
            await SendAsync(stream, s, 1, SkinStoragePackets.ChangeEmotionOpcode,
                SkinStoragePackets.ChangeEmotionRejected(error), "skin-emotion-fail254");
            _log.Write($"DIAG skin-emotion-fail char={s.Selected?.Id} err={error} reason={reason}");
        }
        if (!CurrentPlayer(s) || s.Selected == null || s.Account == null)
        {
            await Reject(3, "unauth");
            return;
        }
        if (body.Length != 2)
        {
            await Reject(3, $"badlen-{body.Length}");
            return;
        }
        ushort emotionId = BitConverter.ToUInt16(body, 0);
        var row = _store.FindCharacter(s.Selected.Id);
        if (row == null || row.AccountId != s.Account)
        {
            await Reject(3, "no-character");
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var charState = CharStore.GetSkinState(row);
        var accountState = _store.GetAccountSkinState(s.Account);
        if (emotionId != 0)
        {
            if (!SkinStorageCatalog.Current.IsKnownEmotion(emotionId, out bool requiresUnlock))
            {
                await Reject(3, $"unknown-emotion-{emotionId}");
                return;
            }
            if (requiresUnlock && !SkinStorageRules.OwnsSkin(charState, accountState, SkinStorageRules.TypeEmotionExpression, emotionId, now, (byte)row.Job))
            {
                await Reject(1, $"locked-emotion-{emotionId}");
                return;
            }
        }
        charState.EmotionId = emotionId;
        string nextState = CharStore.WithCharSkinState(row.StateJson, charState);
        var saved = _store.CommitSkinState(row, nextState);
        if (saved == null)
        {
            await Reject(3, "persist-failed");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, SkinStoragePackets.ChangeEmotionOpcode,
            SkinStoragePackets.ChangeEmotionAccepted(emotionId), "skin-emotion-ok254");
        _log.Write($"DIAG skin-emotion-ok char={row.Id} emotion={emotionId}");
    }
}
