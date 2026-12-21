using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed record ChangeAbilityState(uint Item, uint Packed)
    {
        public byte[] Bytes() => BitConverter.GetBytes(Packed);
    }

    public static Dictionary<int, ChangeAbilityState> GetChangeAbility(CharRow? row)
    {
        var result = new Dictionary<int, ChangeAbilityState>();
        if (row == null || string.IsNullOrWhiteSpace(row.StateJson)) return result;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("change_ability", out var obj) || obj.ValueKind != JsonValueKind.Object)
                return result;
            foreach (var prop in obj.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out int key)) continue;
                if (prop.Value.ValueKind == JsonValueKind.Array && prop.Value.GetArrayLength() >= 2)
                {
                    uint item = prop.Value[0].GetUInt32();
                    uint packed = prop.Value[1].GetUInt32();
                    if (item > 0 && packed != 0) result[key] = new ChangeAbilityState(item, packed);
                }
            }
        }
        catch { }
        return result;
    }

    public static string WithChangeAbility(string stateJson, int canonicalSlot, uint itemId, uint packed)
    {
        var root = JsonNode.Parse(stateJson)!.AsObject();
        if (root["change_ability"] is not JsonObject obj)
        {
            obj = new JsonObject();
            root["change_ability"] = obj;
        }
        if (packed == 0) obj.Remove(canonicalSlot.ToString());
        else obj[canonicalSlot.ToString()] = new JsonArray(itemId, packed);
        return root.ToJsonString();
    }

    public static string WithoutChangeAbility(string stateJson, int canonicalSlot)
    {
        var root = JsonNode.Parse(stateJson)!.AsObject();
        if (root["change_ability"] is JsonObject obj)
            obj.Remove(canonicalSlot.ToString());
        return root.ToJsonString();
    }

    public CharRow? SetChangeAbility(CharRow expected, int canonicalSlot, uint itemId, uint packed)
        => CommitCharacterState(expected, WithChangeAbility(expected.StateJson, canonicalSlot, itemId, packed));

    public CharRow? TransferChangeAbility(CharRow expected, int srcKey, int dstKey, uint dstItemId, uint packed, int goldCost)
    {
        int gold = GetGold(expected);
        if (gold < goldCost) return null;
        string state = WithGold(expected.StateJson, gold - goldCost);
        state = WithoutChangeAbility(state, srcKey);
        state = WithChangeAbility(state, dstKey, dstItemId, packed);
        return CommitCharacterState(expected, state);
    }
}

public sealed partial class GameServer
{
    // etc/changeability/changeability.etc [change epic] 权重表:
    // 武器: 组 1..6 + 8..13 (共 12 组 × 4 档 = optionId 1..48; 每组第 4 档为最大值)
    // 防具/首饰/特殊 (下装/戒指/辅助装备): 组 1..6 (共 6 组 × 4 档 = optionId 1..24)
    private static byte RollBlackCrowOptionId(bool isWeapon, uint convertType, byte currentOptionId, uint optionParam)
    {
        int groupCount = isWeapon ? 12 : 6;
        int maxOptionId = groupCount * 4;
        if (convertType == 2 && optionParam >= 1 && optionParam <= (uint)maxOptionId)
            return (byte)optionParam;
        if (convertType == 1) // 最大值变更 (恐怖之瞳 x13): 锁定当前词条组直接满值，或随机一组满值
        {
            int groupIdx = (currentOptionId >= 1 && currentOptionId <= maxOptionId)
                ? (currentOptionId - 1) / 4
                : Random.Shared.Next(groupCount);
            return (byte)(groupIdx * 4 + 4);
        }
        // 普通变更 (绝望矿石 x165): 按 PVF 权重 53833 : 25000 : 2500 : 2000 抽取档位 (1..4)
        int g = Random.Shared.Next(groupCount);
        int r = Random.Shared.Next(83333);
        int tier = r < 53833 ? 1 : r < 78833 ? 2 : r < 81333 ? 3 : 4;
        return (byte)(g * 4 + tier);
    }

    private (bool Ok, int Key, uint ItemId, bool IsWeapon) ResolveChangeAbilityTarget(CharRow row, byte list, ushort slot)
    {
        if (list == 0)
        {
            var inv = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == slot);
            if (inv.ItemId <= 0 || !CharStore.IsKnownEquipment(inv.ItemId)) return (false, 0, 0, false);
            bool isWeapon = CharStore.WornSlotForEquipment(inv.ItemId) == 11;
            return (true, slot, (uint)inv.ItemId, isWeapon);
        }
        if (list == 3)
        {
            int equipSlot = CharStore.InternalSlotForActorSlot(slot);
            var eq = CharStore.GetEquipment(row).FirstOrDefault(e => e.EquipSlot == equipSlot);
            if (eq.ItemId == 0) return (false, 0, 0, false);
            return (true, 65536 + equipSlot, eq.ItemId, equipSlot == 11);
        }
        return (false, 0, 0, false);
    }

    // C2S op 1854 RANDOM_CHANGE_ABILITY (11B, Serve100 EquipmentAbilityChangeRequests.Random):
    // [0] U8 list (0/3), [1..2] U16 slot, [3..6] U32 itemId, [7..10] I32 mode (0=圣者遴选, 1=属性变换, 2=最大值遴选).
    // S2C ACK 1854 (9B): [0] U8=1, [1..4] 4B rolled, [5..8] U32 mode.
    private async Task HandleRandomChangeAbilityAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Account == null || body.Length < 11)
        {
            await SendAsync(stream, s, 1, 1854, Packets.Fail(19), "change-ability-invalid1854");
            return;
        }
        byte list = body[0];
        ushort slot = BitConverter.ToUInt16(body, 1);
        uint reqItemId = BitConverter.ToUInt32(body, 3);
        int modeInt = BitConverter.ToInt32(body, 7);
        if ((list != 0 && list != 3) || reqItemId == 0 || modeInt < 0 || modeInt > 2)
        {
            await SendAsync(stream, s, 1, 1854, Packets.Fail(19), "change-ability-badreq1854");
            return;
        }
        uint convertType = (uint)modeInt;

        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        var target = ResolveChangeAbilityTarget(row, list, slot);
        if (!target.Ok || target.ItemId != reqItemId)
        {
            await SendAsync(stream, s, 1, 1854, Packets.Fail(19), "change-ability-notarget1854");
            return;
        }

        // Blessing is a separate free maximization. Never silently fall back to paid materials.
        if(convertType==1 && CharStore.GetInventory(row).Any(i=>i.ItemId==490710935))
        {
            var applied=_store.MaximizeMileageAbility(row,target.Key,target.ItemId,target.IsWeapon?48:24);
            if(applied==null){await SendAsync(stream,s,1,1854,Packets.Fail(19),"invalid-blessing1854");return;}
            s.PendingChangeAbility=null;
            ApplyTicketRow(s,applied);
            var response=new List<byte>{1};
            response.AddRange(CharStore.GetChangeAbility(applied)[target.Key].Bytes());
            Wire.PutU32(response,convertType);
            await SendAsync(stream,s,1,1854,response.ToArray(),"blessing1854");
            await SendCraftChangesAsync(stream,s,row);
            if(list==3)await SendSelfActorAsync(stream,s,TownUserInfo549For(s),"blessing2");
            else await SendItemMain13Async(stream,s);
            return;
        }
        // 材料与金币消耗 (etc/changeability/changeability.etc)
        long matItem = convertType == 0 ? 10319615L : 10319635L;
        int matCount = convertType == 0 ? 165 : convertType == 1 ? 13 : 2;
        int goldCost = convertType == 0 ? 20000 : convertType == 1 ? 300000 : 100000;

        int gold = CharStore.GetGold(row);
        if (gold < goldCost)
        {
            await SendAsync(stream, s, 1, 1854, Packets.Fail(19), "change-ability-nogold1854");
            return;
        }
        var spent = _store.SpendItem(row, matItem, matCount);
        if (spent == null)
        {
            await SendAsync(stream, s, 1, 1854, Packets.Fail(19), "change-ability-nomat1854");
            return;
        }
        var afterGold = _store.SetGold(s.Account, row.Id, gold - goldCost) ?? spent;
        var before = row;
        ApplyTicketRow(s, afterGold);

        var currentMap = CharStore.GetChangeAbility(afterGold);
        byte currentOpt = currentMap.TryGetValue(target.Key, out var cur) && cur.Item == target.ItemId
            ? (byte)(cur.Packed & 0xFF)
            : (byte)0;
        byte rolledOpt = RollBlackCrowOptionId(target.IsWeapon, convertType, currentOpt, 0);
        byte[] rolled = new byte[] { rolledOpt, 0, 0, 0 };

        if (convertType == 0)
        {
            s.PendingChangeAbility = (list, slot, target.Key, target.ItemId, rolled, convertType);
        }
        else
        {
            s.PendingChangeAbility = null;
            uint packed = BitConverter.ToUInt32(rolled, 0);
            var applied = _store.SetChangeAbility(afterGold, target.Key, target.ItemId, packed);
            if (applied != null) { afterGold = applied; ApplyTicketRow(s, afterGold); }
        }

        var ack = new List<byte> { 1 };
        ack.AddRange(rolled);
        Wire.PutU32(ack, convertType);
        await SendAsync(stream, s, 1, 1854, ack.ToArray(), "change-ability-ack1854");
        await SendCraftChangesAsync(stream, s, before);
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, CharStore.GetGold(afterGold))), "change-ability-gold14");
        if (convertType != 0)
        {
            if (list == 3)
            {
                int equipSlot = CharStore.InternalSlotForActorSlot(slot);
                await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(slot, equipSlot, target.ItemId, CharStore.GetUnsealed(afterGold), CharStore.GetDurability(afterGold)), "change-ability-worn14");
                await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "change-ability-worn2");
            }
            else
            {
                var inv = CharStore.GetInventory(afterGold).FirstOrDefault(i => i.Slot == slot);
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, inv.ItemId > 0 ? inv.ItemId : target.ItemId, Math.Max(1, inv.Count), CharStore.GetUnsealed(afterGold), CharStore.GetDurability(afterGold)), "change-ability-bag14");
            }
        }
        _log.Write($"DIAG blackcrow-remodel-roll id={row.Id} list={list} slot={slot} item={target.ItemId} mode={convertType} old={currentOpt} new={rolledOpt}");
    }

    // C2S op 1855 SET_CHANGE_ABILITY (6B, Serve100 ConfirmChangeAbilityCommand): [0..1] U16 slot, [2..5] U32 itemId.
    // S2C ACK 1855 (1B): [1].
    private async Task HandleSetChangeAbilityAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Account == null || s.PendingChangeAbility == null)
        {
            await SendAsync(stream, s, 1, 1855, Packets.Fail(19), "set-ability-invalid1855");
            return;
        }
        var pending = s.PendingChangeAbility.Value;
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        uint packed = BitConverter.ToUInt32(pending.Rolled, 0);
        var saved = _store.SetChangeAbility(row, pending.Key, pending.ItemId, packed);
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 1855, Packets.Fail(19), "set-ability-savefail1855");
            return;
        }
        s.PendingChangeAbility = null;
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1855, new byte[] { 1 }, "set-ability-ack1855");
        if (pending.List == 3)
        {
            int equipSlot = CharStore.InternalSlotForActorSlot(pending.Slot);
            await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(pending.Slot, equipSlot, pending.ItemId, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "set-ability-worn14");
            await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "set-ability-worn2");
        }
        else
        {
            var inv = CharStore.GetInventory(saved).FirstOrDefault(i => i.Slot == pending.Slot);
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(pending.Slot, inv.ItemId > 0 ? inv.ItemId : pending.ItemId, Math.Max(1, inv.Count), CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "set-ability-bag14");
        }
        _log.Write($"DIAG blackcrow-remodel-set id={row.Id} list={pending.List} slot={pending.Slot} item={pending.ItemId} opt={pending.Rolled[0]}");
    }

    // C2S op 1923 SELECT_CHANGE_ABILITY (6B, Serve100 SelectChangeAbilityCommand):
    // [0] U8 list (0/3), [1..2] U16 slot, [3..4] U16 materialSlot, [5] U8 option (0xFF=最大值券, else 指定词条ID).
    // S2C ACK 1923 (5B): [0] U8=1, [1..4] U32 status (0=成功).
    private async Task HandleSelectChangeAbilityAsync(Stream stream, GameSession s, byte[] body)
    {
        byte[] SelectAck(uint status) { var b = new List<byte> { 1 }; Wire.PutU32(b, status); return b.ToArray(); }
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Account == null || body.Length < 6)
        {
            await SendAsync(stream, s, 1, 1923, SelectAck(19), "select-ability-invalid1923");
            return;
        }
        byte list = body[0];
        ushort slot = BitConverter.ToUInt16(body, 1);
        ushort matSlot = BitConverter.ToUInt16(body, 3);
        byte option = body[5];
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        var target = ResolveChangeAbilityTarget(row, list, slot);
        var mat = CharStore.GetInventory(row).FirstOrDefault(i => i.Slot == matSlot && i.Count > 0);
        if (!target.Ok || mat.ItemId <= 0)
        {
            await SendAsync(stream, s, 1, 1923, SelectAck(17), "select-ability-badtarget1923");
            return;
        }
        var currentMap = CharStore.GetChangeAbility(row);
        byte currentOpt = currentMap.TryGetValue(target.Key, out var cur) && cur.Item == target.ItemId
            ? (byte)(cur.Packed & 0xFF) : (byte)0;
        byte nextOpt = option == 0xFF
            ? RollBlackCrowOptionId(target.IsWeapon, 1, currentOpt, 0)
            : option;
        var before = row;
        var spent = _store.SpendItem(row, mat.ItemId, 1);
        if (spent == null)
        {
            await SendAsync(stream, s, 1, 1923, SelectAck(17), "select-ability-nomat1923");
            return;
        }
        uint packed = BitConverter.ToUInt32(new byte[] { nextOpt, 0, 0, 0 }, 0);
        var saved = _store.SetChangeAbility(spent, target.Key, target.ItemId, packed);
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 1923, SelectAck(17), "select-ability-savefail1923");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1923, SelectAck(0), "select-ability-ack1923");
        await SendCraftChangesAsync(stream, s, before);
        if (list == 3)
        {
            int equipSlot = CharStore.InternalSlotForActorSlot(slot);
            await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(slot, equipSlot, target.ItemId, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "select-ability-worn14");
            await SendSelfActorAsync(stream, s, TownUserInfo549For(s), "select-ability-worn2");
        }
        else
        {
            var inv = CharStore.GetInventory(saved).FirstOrDefault(i => i.Slot == slot);
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(slot, inv.ItemId > 0 ? inv.ItemId : target.ItemId, Math.Max(1, inv.Count), CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "select-ability-bag14");
        }
        _log.Write($"DIAG blackcrow-remodel-select id={row.Id} list={list} slot={slot} item={target.ItemId} mat={mat.ItemId} opt={nextOpt}");
    }

    // C2S op 1924 TRANSFER_CHANGE_ABILITY (6B): [0] U8 srcList, [1..2] U16 srcSlot, [3] U8 dstList, [4..5] U16 dstSlot.
    private async Task HandleTransferChangeAbilityAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected == null || s.Account == null || body.Length < 6)
        {
            await SendAsync(stream, s, 1, 1924, Packets.Fail(19), "transfer-ability-invalid1924");
            return;
        }
        byte srcList = body[0];
        ushort srcSlot = BitConverter.ToUInt16(body, 1);
        byte dstList = body[3];
        ushort dstSlot = BitConverter.ToUInt16(body, 4);
        var row = _store.FindCharacter(s.Selected.Id) ?? s.Selected;
        var src = ResolveChangeAbilityTarget(row, srcList, srcSlot);
        var dst = ResolveChangeAbilityTarget(row, dstList, dstSlot);
        if (!src.Ok || !dst.Ok || src.Key == dst.Key || src.IsWeapon != dst.IsWeapon)
        {
            await SendAsync(stream, s, 1, 1924, Packets.Fail(19), "transfer-ability-badtarget1924");
            return;
        }
        var map = CharStore.GetChangeAbility(row);
        if (!map.TryGetValue(src.Key, out var cur) || cur.Item != src.ItemId || cur.Packed == 0)
        {
            await SendAsync(stream, s, 1, 1924, Packets.Fail(19), "transfer-ability-empty1924");
            return;
        }
        var saved = _store.TransferChangeAbility(row, src.Key, dst.Key, dst.ItemId, cur.Packed, 100000);
        if (saved == null)
        {
            await SendAsync(stream, s, 1, 1924, Packets.Fail(19), "transfer-ability-failed1924");
            return;
        }
        ApplyTicketRow(s, saved);
        await SendAsync(stream, s, 1, 1924, new byte[] { 1 }, "transfer-ability-ack1924");
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14((uint)Math.Max(0, CharStore.GetGold(saved))), "transfer-ability-gold14");
        foreach (var (l, sl, itemId) in new[] { (srcList, srcSlot, src.ItemId), (dstList, dstSlot, dst.ItemId) })
        {
            if (l == 3)
                await SendAsync(stream, s, 0, 14, Packets.WornUpdate14(sl, CharStore.InternalSlotForActorSlot(sl), itemId, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "transfer-ability-worn14");
            else
                await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(sl, itemId, 1, CharStore.GetUnsealed(saved), CharStore.GetDurability(saved)), "transfer-ability-bag14");
        }
        _log.Write($"DIAG blackcrow-remodel-transfer id={row.Id} src={srcList}:{srcSlot} dst={dstList}:{dstSlot} opt={cur.Packed & 0xFF}");
    }
}
