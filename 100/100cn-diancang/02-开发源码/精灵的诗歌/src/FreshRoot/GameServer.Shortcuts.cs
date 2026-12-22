#if CN100_SHORTCUTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public static partial class Packets
{
    // Use the same coordinates as the map sent to this client, including quest rooms.
    internal static bool ShortcutCell(uint map, out int x, out int y)
    {
        x = y = 0;
        if (!StartMapRooms.TryGetValue(map, out var cell)) return false;
        x = cell.X;
        y = cell.Y;
        return true;
    }
}

public sealed partial class GameServer
{
    private sealed record ShortcutRules(HashSet<long> Sale, Dictionary<string, string[]> Doors, HashSet<long> Disjoint);
    private static readonly Lazy<ShortcutRules> ShortcutData = new(() =>
    {
        using var input = typeof(GameServer).Assembly.GetManifestResourceStream("FreshRoot.shortcut-rules.json");
        return JsonSerializer.Deserialize<ShortcutRules>(input!) ?? throw new InvalidDataException("缺少快捷助手规则。");
    });

    // A single key press obtains and consumes one short-lived plan. Nothing from the
    // client specifies item IDs, prices, destination coordinates or a target player.
    private sealed record ShortcutPlan(string Ticket, long Deadline, int Peer, int Character,
        string Action, string Phase, uint Dungeon, long Run, uint Map, int Room,
        DungeonGroundDrop[] Drops, uint[] TutorialGold, CharRow GearRow, int GearMask);
    private ShortcutPlan _shortcut;
    private long _nextShortcut;

    // Each operation has its own per-role file. Keep the 0.2 sale file compatible.
    private static Dictionary<int, int> ReadGearPreferences(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var values = JsonSerializer.Deserialize<Dictionary<int, int>>(stream);
            if (values == null || values.Any(p => p.Key <= 0 || p.Value is < 0 or > 255))
                throw new JsonException("装备品质设置无效。");
            return values;
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    private static void StoreGearPreferences(string path, Dictionary<int, int> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(values));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal async Task<object> HandleShortcutAsync(JsonElement payload, string preferencesPath)
    {
        string action = payload.GetProperty("action").GetString();
        if (action == "current")
        {
            var online = _online.ToArray();
            int id = online.Length == 1 && online[0].Value.IsLoopback && CurrentPlayer(online[0].Value)
                ? online[0].Key : 0;
            return new { cid = id };
        }
        if (action is not ("pickup" or "sell" or "disjoint" or "left" or "right" or "up" or "down"
                           or "settings" or "disjointsettings"))
            return new { status = "invalid" };
        if (!await _testCommandGate.WaitAsync(350)) return new { status = "busy" };
        _testCommandContext.Value = true; // Shared serialization with DispatchAsync and the settlement timer.
        try
        {
            long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - payload.GetProperty("pressed").GetInt64();
            if (age is < -100 or > 1500) return new { status = "changed" };
            var live = _online.ToArray();
            if (live.Length != 1) return new { status = "character" };
            var s = live[0].Value;
            if (!s.IsLoopback || !CurrentPlayer(s) || s.Stream == null || s.Selected.Id != live[0].Key)
                return new { status = "character" };
            int cid = s.Selected.Id;
            if (payload.GetProperty("cid").GetInt32() != cid) return new { status = "character" };
            bool disjoint = action is "disjoint" or "disjointsettings";
            bool gearAction = action is "sell" or "disjoint";
            int gearMask = 0;
            if (gearAction || action is "settings" or "disjointsettings")
            {
                if (!payload.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
                    !version.TryGetInt32(out int protocol) || protocol != (disjoint ? 3 : 2))
                    return new { status = "version" };
                try
                {
                    var path = disjoint ? Path.Combine(Path.GetDirectoryName(preferencesPath)!, "shortcut-disjoint.json")
                                        : preferencesPath;
                    var values = ReadGearPreferences(path);
                    bool first = disjoint && !values.ContainsKey(cid);
                    // The 90US preset includes rare and unique. It is only a draft until
                    // this character explicitly saves it. A saved zero stays zero.
                    gearMask = values.GetValueOrDefault(cid, disjoint ? 15 : 3);
                    if (!gearAction)
                    {
                        if (!payload.TryGetProperty("mask", out var requested))
                            return new { status = first ? "defaults" : "settings", cid, mask = gearMask };
                        if (requested.ValueKind != JsonValueKind.Number || !requested.TryGetInt32(out int mask) ||
                            mask is < 0 or > 255 || !payload.TryGetProperty("previous", out var previous) ||
                            previous.ValueKind != JsonValueKind.Number || !previous.TryGetInt32(out int prior))
                            return new { status = "invalid" };
                        if (prior != (first ? -1 : gearMask)) return new { status = "stale" };
                        values[cid] = mask;
                        StoreGearPreferences(path, values);
                        _shortcut = null;
                        return new { status = "saved", cid, mask };
                    }
                    if (first) return new { status = "choosequalities" };
                    if (gearMask == 0) return new { status = "noselection" };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    _log.Write($"MOD-0001 {action} preferences cid={cid} error={ex.GetType().Name}");
                    return new { status = "preferences" };
                }
            }
            if (gearAction)
            {
                if (s.Phase != "Town" || !s.BackpackInitSent) return new { status = "town" };
                if (s.PendingChangeAbility != null) return new { status = "busy" };
            }
            else if (s.Phase != "Dungeon" || s.MapId == 0 || s.PlayerDead)
                return new { status = "dungeon" };

            long now = Environment.TickCount64;
            if (!payload.TryGetProperty("ticket", out var ticket))
            {
                if (now < _nextShortcut) return new { status = "busy" };
                var drops = action == "pickup"
                    ? s.GroundDrops.Values.Where(d => !d.Picked && d.Map == s.MapId && d.Count > 0)
                        .OrderBy(d => d.Key).ToArray()
                    : Array.Empty<DungeonGroundDrop>();
                var tutorialGold = action == "pickup" ? TutorialGoldInRoom(s) : Array.Empty<uint>();
                if (action == "pickup" && drops.Length == 0 && tutorialGold.Length == 0)
                    return new { status = "empty" };
                var gear = gearAction ? _store.FindCharacter(cid) : null;
                if (gearAction && (gear == null || gear.AccountId != s.Account ||
                    !CharStore.GetInventory(gear).SequenceEqual(CharStore.GetInventory(s.Selected))))
                    return new { status = "changed" };
                _shortcut = new ShortcutPlan(Guid.NewGuid().ToString("N"), now + 1200, s.Peer, cid,
                    action, s.Phase, s.DungeonId, s.DungeonEnteredAt.UtcTicks, s.MapId, s.Room, drops, tutorialGold, gear, gearMask);
                return new { status = "ready", ticket = _shortcut.Ticket, cid, v = disjoint ? 3 : 2 };
            }

            var plan = _shortcut;
            if (plan == null || ticket.GetString() != plan.Ticket) return new { status = "changed" };
            _shortcut = null;
            if (now > plan.Deadline || plan.Action != action || plan.Peer != s.Peer ||
                plan.Character != cid || plan.GearMask != gearMask || plan.Phase != s.Phase || plan.Dungeon != s.DungeonId ||
                plan.Run != s.DungeonEnteredAt.UtcTicks || plan.Map != s.MapId || plan.Room != s.Room)
                return new { status = "changed" };
            _nextShortcut = now + 400;
            if (action == "pickup") return await PickupRoomAsync(s.Stream, s, plan);
            if (gearAction) return await ProcessSelectedGearAsync(s.Stream, s, plan.GearRow, gearMask, disjoint);
            return await MoveAdjacentAsync(s.Stream, s, action);
        }
        finally
        {
            _testCommandContext.Value = false;
            _testCommandGate.Release();
        }
    }

    // 7115 uses two fixed Op38_Clear170 notifications instead of GroundDrops.
    // Match only deaths recorded in THIS room to their published object IDs.
    private static uint[] TutorialGoldInRoom(GameSession s)
    {
        if (s.DungeonId != 7115) return Array.Empty<uint>();
        var available = new List<uint>(2);
        if (s.RoomKills.Contains(412) && !s.PickedDrops.Contains(415)) available.Add(415);
        if (s.RoomKills.Contains(416) && !s.PickedDrops.Contains(421)) available.Add(421);
        return available.ToArray();
    }

    private async Task<object> PickupRoomAsync(Stream stream, GameSession s, ShortcutPlan plan)
    {
        // Keep the old drop count for 0.3 clients. Item units and credited gold
        // are separate totals, calculated only after the normal pickup commits.
        int picked = 0;
        long items = 0, gold = 0;
        static long WalletGain(CharRow before, CharRow after)
        {
            if (before == null || after == null || before.Id != after.Id ||
                before.AccountId != after.AccountId || ReferenceEquals(before, after)) return 0;
            return Math.Max(0L, (long)CharStore.GetGold(after) - CharStore.GetGold(before));
        }
        foreach (var d in plan.Drops)
        {
            if (!CurrentPlayer(s) || s.Stream != stream || s.Selected.Id != plan.Character ||
                s.Phase != "Dungeon" || s.MapId != plan.Map || s.DungeonEnteredAt.UtcTicks != plan.Run)
                break;
            if (!s.GroundDrops.TryGetValue(d.Key, out var current) || current != d || current.Picked) continue;
            // Only issued ground objects go through the normal pickup handler.
            // Never use the legacy fallback for unknown gold keys.
            var before = s.Selected;
            await HandleDungeonPickupAsync(stream, s, BitConverter.GetBytes(d.Key));
            if (!s.GroundDrops.TryGetValue(d.Key, out var after) || !after.Picked) continue;
            picked++;
            if (d.Item == 0) gold += WalletGain(before, s.Selected);
            else if (JadeInventory.IsJade(d.Item) || JadeInventory.IsCompass(d.Item)) items++;
            else items += d.Count;
        }
        foreach (uint key in plan.TutorialGold)
        {
            if (!CurrentPlayer(s) || s.Stream != stream || s.Phase != "Dungeon" || s.Room != plan.Room ||
                s.Selected.Id != plan.Character || s.DungeonEnteredAt.UtcTicks != plan.Run) break;
            if (!TutorialGoldInRoom(s).Contains(key)) continue;
            var before = s.Selected;
            await DispatchAsync(stream, s, "local-shortcut", 43, BitConverter.GetBytes(key));
            if (!s.PickedDrops.Contains(key)) continue;
            picked++;
            gold += WalletGain(before, s.Selected);
        }
        int skipped = plan.Drops.Count(d => s.GroundDrops.TryGetValue(d.Key, out var left) && !left.Picked)
                    + plan.TutorialGold.Count(key => !s.PickedDrops.Contains(key));
        _log.Write($"MOD-0001 pickup cid={plan.Character} map={plan.Map} picked={picked} items={items} gold={gold} left={skipped}");
        return new { status = "picked", count = picked, items, gold, skipped };
    }

    private static bool SelectedGear(long id, int mask, bool disjoint)
    {
        int rarity = EquipmentMetadata.Rarity(id);
        if (rarity is < 0 or > 7 || (mask & (1 << rarity)) == 0 ||
            EquipmentMetadata.WornSlot(id) is < 11 or 17 or > 23 ||
            GiftCatalog.IsTitle(id) || GiftCatalog.IsCreature(id) || CharStore.AvatarWornSlot(id) >= 0) return false;
        return disjoint ? ShortcutData.Value.Disjoint?.Contains(id) == true :
            ShortcutData.Value.Sale.Contains(id) && EquipmentMetadata.SellPrice(id) > 0;
    }

    private async Task<object> ProcessSelectedGearAsync(Stream stream, GameSession s, CharRow row, int mask, bool disjoint)
    {
        if (row == null || row.Id != s.Selected.Id || row.AccountId != s.Account ||
            _store.FindCharacter(row.Id) != row) return new { status = "changed" };
        var inventory = CharStore.GetInventory(row);
        using var doc = JsonDocument.Parse(row.StateJson);
        var state = doc.RootElement;
        if (!state.TryGetProperty("inventory", out var raw)) return new { status = "nothing" };
        // The current save format has exactly [slot,item,count]. Never normalize
        // unfamiliar per-instance metadata away on a bulk operation.
        if (raw.ValueKind != JsonValueKind.Array || raw.GetArrayLength() != inventory.Count ||
            raw.EnumerateArray().Any(i => i.ValueKind != JsonValueKind.Array || i.GetArrayLength() != 3) ||
            inventory.Select(i => i.Slot).Distinct().Count() != inventory.Count)
            return new { status = "protected" };
        var keep = new HashSet<int>();
        foreach (string key in new[] { "equipment_craft", "change_ability", "unsealed",
            "equipment_lock", "inventory_locks", "sort_lock" })
        {
            if (!state.TryGetProperty(key, out var map) || map.ValueKind == JsonValueKind.Null) continue;
            if (map.ValueKind != JsonValueKind.Object) return new { status = "protected" };
            foreach (var field in map.EnumerateObject())
            {
                if (!int.TryParse(field.Name, out int slot)) return new { status = "protected" };
                keep.Add(slot);
            }
        }
        int last = Math.Min(64, 40 + CharStore.GetExpansionExtraSlots(row));
        var targets = inventory.Where(i => i.Slot >= 9 && i.Slot <= last && i.Count == 1 &&
                !keep.Contains(i.Slot) && SelectedGear(i.ItemId, mask, disjoint))
            .OrderBy(i => i.Slot).ToArray();
        if (targets.Length == 0) return new { status = "nothing" };
        if (disjoint)
        {
            // Use the same reward calculation and single atomic commit as the town machine.
            // No native machine window is open, so refresh the bag without a machine dialog.
            var rewards = new List<(uint ItemId, uint Qty)>();
            foreach (var item in targets)
            {
                var parts = DisassemblyRewards((uint)item.ItemId, Random.Shared, out bool known);
                if (!known || parts.Count == 0) return new { status = "protected" };
                rewards.AddRange(parts);
            }
            if (!CurrentPlayer(s) || s.Stream != stream || s.Selected.Id != row.Id || s.Phase != "Town")
                return new { status = "changed" };
            var slots = targets.Select(t => (ushort)t.Slot).ToArray();
            var result = _store.CommitDisassembly(row, slots, rewards);
            if (result.Row == null) return new { status = "refused" };
            ApplyTicketRow(s, result.Row);
            long clear = 0, colored = 0, other = 0;
            foreach (var r in result.Rewards)
            {
                if (r.ItemId == 3037) clear += r.Granted;
                else if (DisjointColoredCubes.Contains(r.ItemId)) colored += r.Granted;
                else other += r.Granted;
            }
            _log.Write($"MOD-0001 disjoint cid={row.Id} mask={mask} items={string.Join(",",targets.Select(i => $"{i.Slot}:{i.ItemId}"))} clear={clear} colored={colored} other={other}");
            await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town((uint)CharStore.GetGold(result.Row),
                CharStore.GetInventory(result.Row), CharStore.GetExpansionExtraSlots(result.Row),
                CharStore.GetUnsealed(result.Row), CharStore.GetDurability(result.Row)), "shortcut-disjoint13");
            return new { status = "disjointed", count = slots.Length, clear, colored, other };
        }
        var items = targets.Select(i => (List: (byte)0, Slot: (ushort)i.Slot, Count: 1u)).ToArray();
        if (!CharStore.TryPrepareSale(row, items, out var next, out long total, out var detail) || total <= 0)
            return new { status = "refused" };
        if (!CurrentPlayer(s) || s.Stream != stream) return new { status = "changed" };
        var after = _store.CommitSale(row, next);
        if (after == null) return new { status = "changed" };
        ApplyTicketRow(s, after);
        uint balance = (uint)CharStore.GetGold(after);
        _log.Write($"MOD-0001 sale cid={after.Id} mask={mask} items={detail} gold+{total} balance={balance}");
        // No NPC shop dialog is open. Refresh the real town bag and wallet directly.
        await SendAsync(stream, s, 0, 13, Packets.ItemMain13Town(balance, CharStore.GetInventory(after),
            CharStore.GetExpansionExtraSlots(after), CharStore.GetUnsealed(after),
            CharStore.GetDurability(after)), "shortcut-sale13");
        await SendAsync(stream, s, 0, 14, Packets.GoldWallet14(balance), "shortcut-wallet14");
        return new { status = "sold", count = items.Length, gold = total };
    }

    private static bool HasExit(string[] rows, int x, int y, int bit, bool leaving)
    {
        if (y < 0 || y >= rows.Length || x < 0 || x >= rows[y].Length) return false;
        char c = rows[y][x];
        if (leaving && char.IsLower(c)) return false; // Same-cell story transition.
        int mask = char.ToUpperInvariant(c) - 'A';
        return mask is >= 0 and <= 15 && (mask & bit) != 0;
    }

    private async Task<object> MoveAdjacentAsync(Stream stream, GameSession s, string direction)
    {
        if (s.SettlementStarted || s.SettlementPublished || s.Op31Sent) return new { status = "finished" };
        if (s.PartyId != 0 || s.SpecialRunKind != 0 || s.MiangRun != null || s.SiroccoChallenge != null ||
            s.Anton != null || s.DungeonId is 7115 or AwakeningTrial.Dungeon ||
            TutorialCatalog.IsTutorial(s.DungeonId) || EnlightenmentScene.IsCurrent(s) || s.MapId == SirocoStory.Map)
            return new { status = "native" };
        if (!Packets.ShortcutCell(s.MapId, out int x, out int y)) return new { status = "native" };
        if (!RoomClearedFor(s)) return new { status = "monsters" };
        if (s.DungeonId == 53 && s.MapId == 16408 &&
            (!s.KilledByMap.TryGetValue(s.MapId, out var dead) || !dead.Contains(402)))
            return new { status = "native" };

        var (dx, dy, bit, reverse) = direction switch
        {
            "left" => (-1, 0, 4, 1), "right" => (1, 0, 1, 4),
            "up" => (0, -1, 2, 8), "down" => (0, 1, 8, 2),
            _ => (0, 0, 0, 0)
        };
        int tx = x + dx, ty = y + dy;
        if (tx is < 0 or > 255 || ty is < 0 or > 255) return new { status = "wall" };
        int maze = 0;
        uint target;
        var layout = s.SirocoChainQuest == 0 ? null : SirocoQuestChain.ForQuest(s.SirocoChainQuest);
        if (layout != null)
        {
            if (layout.Dungeon != s.DungeonId || !layout.Rooms.Any(r => !r.Layer && r.Id == s.MapId && r.X == x && r.Y == y) ||
                layout.Rooms.Any(r => r.Layer && r.X == x && r.Y == y)) return new { status = "native" };
            var info = new byte[10];
            SirocoQuestChain.ApplyDungeonInfo(info, layout);
            maze = info[7];
            target = layout.Rooms.FirstOrDefault(r => !r.Layer && r.X == tx && r.Y == ty)?.Id ?? 0;
        }
        else
        {
            if (s.SirocoChainQuest != 0 || Packets.RoomAt(s.DungeonId, (byte)x, (byte)y).MapId != s.MapId)
                return new { status = "native" };
            target = Packets.RoomAt(s.DungeonId, (byte)tx, (byte)ty).MapId;
            if (s.DungeonId == 100000151u && tx == 1 && ty == 0 && Packets.IsWisdomBossMap(s.WisdomBossMap))
                target = s.WisdomBossMap;
        }
        if (!ShortcutData.Value.Doors.TryGetValue($"{s.DungeonId}/{maze}", out var doors))
            return new { status = "native" };
        if (target == 0 || target == s.MapId || !HasExit(doors, x, y, bit, true) ||
            !HasExit(doors, tx, ty, reverse, false)) return new { status = "wall" };
        if (!Packets.ShortcutCell(target, out int mx, out int my) || mx != tx || my != ty)
            return new { status = "native" };

        // Hand off to the same entry used by walking through a door, including
        // fatigue, previous kills, quest layers, map publishing and load completion.
        var body = new byte[64];
        body[0] = (byte)tx;
        body[1] = (byte)ty;
        uint from = s.MapId;
        await DispatchAsync(stream, s, "local-shortcut", 45, body);
        if (s.MapId != target) return new { status = "native" };
        _log.Write($"MOD-0001 move cid={s.Selected.Id} dungeon={s.DungeonId} maze={maze} from={from} dir={direction} to={target}");
        return new { status = "moved" };
    }
}
#endif
