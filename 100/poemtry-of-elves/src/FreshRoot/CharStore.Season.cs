using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed class SeasonState
    {
        public string AccountId { get; set; } = "";
        public long Revision { get; set; }
        public string Day { get; set; } = "";
        public string Week { get; set; } = "";
        public BladePass2021 BladePass {get;set;} = new();
        public int ForestStage { get; set; }
        public int ForestRewards { get; set; }
        public int TreePoints { get; set; }
        public int Mileage {get;set;}
        public MineState Mines {get;set;} = new();
        public int MileageCash {get;set;}
        public int Research { get; set; } = SeasonCatalog.Data.DefenseResearch;
        public int AngelPoints { get; set; }
        public int MaxDefense { get; set; }
        public int[] Tree { get; set; } = new int[18];
        public HashSet<int> Recipes { get; set; } = new();
        public int Ring { get; set; }
        public long RingUntil { get; set; }
        public Dictionary<string, int> Counts { get; set; } = new();
        public Dictionary<int, int> WatcherGauge { get; set; } = new();
        public int RingOwner { get; set; }
        public bool HasOpal { get; set; }
        public int ActiveRing(int character) => RingOwner == character && RingUses > 0 ? Ring : 0;
        public int RingUses { get; set; }
        public Dictionary<int, Dictionary<int, int>> Undelivered { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore]
        internal Dictionary<int, int> Pending { get; } = new();

        public void Reset(DateTimeOffset now)
        {
            string day = FatigueDay(now), week = DungeonCountsWeek(now);
            if (week != Week)
            {
                Array.Clear(Tree, 4, 4);
                foreach (var k in Counts.Keys.Where(k => k.StartsWith("w/")).ToArray()) Counts.Remove(k);
                Week = week;
            }
            if (day != Day)
            {
                Array.Clear(Tree, 0, 4);
                foreach (var k in Counts.Keys.Where(k => k.StartsWith("d/")).ToArray()) Counts.Remove(k);
                var delta = DateTime.TryParseExact(Day, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var old)
                    ? Math.Max(1, (DateTime.ParseExact(day, "yyyyMMdd", null) - old).Days) : 1;
                ForestRewards = Math.Min(3, ForestRewards + delta);
                Day = day;
            }
        }

        public void Grant(int item, int count = 1) => Pending[item] = checked(Pending.GetValueOrDefault(item) + count);
        public bool Take(string key, int limit = 1, int count = 1)
        {
            int used = Counts.GetValueOrDefault(key);
            if (count <= 0 || used > limit - count) return false;
            Counts[key] = used + count;
            return true;
        }
        public void Advance(int id, int amount = 1)
        {
            var mission = SeasonCatalog.Data.Tree[id];
            if (Tree[id] >= mission[0]) return;
            Tree[id] = Math.Min(mission[0], Tree[id] + amount);
            if (Tree[id] != mission[0]) return;
            Grant(mission[1], mission[2]);
            int old = TreePoints;
            TreePoints += mission[3];
            foreach (var milestone in SeasonCatalog.Data.Milestones)
                if (old < milestone[0] && TreePoints >= milestone[0]) Grant(milestone[1], milestone[2]);
        }
        public void Login()
        {
            if (!Take("d/login")) return;
            Advance(4); Advance(8);
        }
        public void CourtClear(int character, int floor, DateTimeOffset now)
        {
            Reset(now);
            if (floor is < 1 or > 20) return;
            if (Take($"w/court/{character}/{floor}"))
            {
                Grant(490016958);
                Grant(490016968);
            }
            if (!SeasonCatalog.DarkHunt(now)) return;
            if (Take($"w/attend/{character}")) Grant(490016960);
            // Local solo clear condition until the channel-wide HP event is available.
            if (floor == 20 && Take($"w/intercept/{character}")) Grant(490016959);
        }
        public void ForestClear(int index, bool tree)
        {
            var table = SeasonCatalog.Data.Forest[index];
            bool first = index == ForestStage;
            if (first)
            {
                ForestStage++;
                Grant(table[1]);
                if (tree) Advance(17, 1);
            }
            if (ForestRewards > 0)
            {
                ForestRewards--;
                Grant(table[2]);
                if (tree) { Advance(2); Advance(6); Advance(16); }
            }
        }
    }

    internal static bool NeedsFestivalSort(CharRow row) =>
        GetInventory(row).Any(x=>x.ItemId==490023476 || Festival.IsMaterial(x.ItemId) && x.Slot is <121 or >176);

    internal CharRow SettleSeason(CharRow row, SeasonState state, List<(int Slot, long ItemId, long Count)> inventory = null)
    {
        inventory ??= GetInventory(row);
        // Account progress is shared. A full bag must never transfer the prize to another character.
        if (state.Undelivered.Remove(row.Id, out var retry))
            foreach (var (item, count) in retry) state.Grant(item, count);
        int expansion = GetExpansionExtraSlots(row);
        // Move an existing stack only when its full amount fits. A full
        // materials tab must never lose a stack or mint a second one.
        foreach(var old in inventory.Where(x=>x.ItemId==490023476 || Festival.IsMaterial(x.ItemId) && x.Slot is <121 or >176).ToArray())
        {
            long item=old.ItemId==490023476 ? 490024893 : old.ItemId;
            var copy=inventory.ToList();
            if(!copy.Remove(old) || !BladeSongGrant(copy,item,old.Count,new(),expansion))continue;
            inventory=copy;
        }
        foreach (var (item, count) in state.Pending.ToArray())
        {
            int remaining = count;
            int batch = IsKnownEquipment(item) ? 1 : count;
            while (remaining > 0 && BladeSongGrant(inventory, item, batch, new(), expansion)) remaining -= batch;
            if (remaining > 0)
            {
                if (!state.Undelivered.ContainsKey(row.Id)) state.Undelivered[row.Id] = new();
                state.Undelivered[row.Id][item] = remaining;
            }
        }
        state.Pending.Clear();
        return SaveSeason(row, state, inventory);
    }
    internal CharRow ChargeGuide(CharRow row, uint dungeon, bool jewels, bool solo, out int effect)
        => ChargeGuide(row, dungeon, jewels, solo, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out effect, out _, out _);

    internal CharRow ChargeGuide(CharRow row, uint dungeon, bool jewels, bool solo, long nowUnix, out int effect)
        => ChargeGuide(row, dungeon, jewels, solo, nowUnix, out effect, out _, out _);

    internal CharRow ChargeGuide(CharRow row, uint dungeon, bool jewels, bool solo, out int effect, out bool boosted)
        => ChargeGuide(row, dungeon, jewels, solo, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out effect, out boosted, out _);

    internal CharRow ChargeGuide(CharRow row, uint dungeon, bool jewels, bool solo, long nowUnix, out int effect, out bool boosted)
        => ChargeGuide(row, dungeon, jewels, solo, nowUnix, out effect, out boosted, out _);

    internal CharRow ChargeGuide(CharRow row, uint dungeon, bool jewels, bool solo, long nowUnix, out int effect, out bool boosted, out bool prionBoosted)
    {
        boosted = false;
        effect = 0;
        prionBoosted = false;
        if (dungeon is not (100000151 or 100002511 or 100002512)) return null;
        var state = GetSeason(row.AccountId);
        var inv = GetInventory(row);
        if (dungeon == 100002512)
        {
            int gauge = state.WatcherGauge.GetValueOrDefault(row.Id);
            if (gauge < 100000) return null;
            state.WatcherGauge[row.Id] = gauge - 100000;
        }
        var ticket = GuidePass(inv, dungeon == 100000151);
        bool pass = ticket.ItemId == 490022683 || IsWatcherReusablePass(ticket.ItemId);
        bool singlePass = !pass && ticket.ItemId != 0;
        if (singlePass)
        {
            int at = inv.IndexOf(ticket);
            if (ticket.Count == 1) inv.RemoveAt(at);
            else inv[at] = (ticket.Slot, ticket.ItemId, ticket.Count - 1);
        }
        if (jewels)
        {
            effect = state.ActiveRing(row.Id) switch
            {
                14 when solo && dungeon == 100000151 => 14,
                18 when !pass && !singlePass => 18,
                21 when solo && dungeon == 100002511 => 21,
                31 when solo && dungeon == 100002512 => 31,
                _ => 0
            };
        }
        bool discount = effect == 18;
        int cost = dungeon == 100000151 ? 18 : 27;
        if(!pass && !singlePass)
        {
            int due=cost-(discount?1:0);
            if(!ConsumeWisdomStones(inv,due))return null;
        }
        if (effect != 0) state.RingUses--;
        // Tickets, gauge/ring uses and the fixed entry fatigue share one revision check.
        int fatigue = GetFatigue(row);
        if (fatigue < DungeonFatigue.Minimum(dungeon)) return null;
        var json = WithFatigue(WithInventory(row.StateJson, inv),
            ApplyFatigueCost(fatigue, DungeonFatigue.Cost(dungeon)));
        bool prionUsed=false, wisdomUsed=false;
        // 普利昂追击药水：仅单人进入裂缝注视者(100002511)消耗 1 次；普通药水翻倍出现率，完美药水 100% 出现。
        if (dungeon == 100002511 && solo)
        {
            var prionRoot = JsonNode.Parse(json)!.AsObject();
            if (ConsumePrionPotionEntry(prionRoot, nowUnix, out _, out _))
            {
                json = prionRoot.ToJsonString();
                prionUsed = true;
            }
        }
        bool consume = false;
        if(dungeon == 100000151 && solo)
        {
            json = ApplyWisdomPotion(row,json,nowUnix,out consume);
            wisdomUsed = consume;
        }
        var saved = effect != 0 || dungeon == 100002512
            ? CommitSeasonState(row, state, row with { StateJson = json }, 0)
            : CommitCharacterState(row, json);
        boosted = wisdomUsed && saved != null;
        prionBoosted = prionUsed && saved != null;
        return saved;
    }
    internal CharRow ChargeGrowthCard(CharRow row)
    {
        var inv = GetInventory(row);
        if (!BladeSongConsume(inv, 490025849, 1, new()) && !BladeSongConsume(inv, 490025850, 1, new())) return null;
        return CommitCharacterState(row, WithInventory(row.StateJson, inv));
    }

    internal NpcBuyResult BuySeason(CharRow row, uint npc, uint shop, uint item, uint qty, DateTimeOffset now)
    {
        if (row == null || qty == 0 || qty > 65535) return null;
        var offer = SeasonCatalog.Data.Shop.FirstOrDefault(o => o.Item == item && o.Shop == shop && o.Npc == npc);
        if (offer == null) return null;
        var state = GetSeason(row.AccountId);
        state.Reset(now);
        var inv = GetInventory(row);
        if (offer.Limit > 0 && !state.Take(offer.Key, offer.Limit, (int)qty)) return null;
        if (offer.Stack > 0 && inv.Where(i => i.ItemId == item).Sum(i => i.Count) + qty > offer.Stack) return null;
        var updates = new List<(int Slot, long Item, long Count)>();
        if (!BladeSongConsume(inv, offer.Currency, (long)qty * offer.Cost, updates) ||
           !BladeSongGrant(inv, item, qty, updates, GetExpansionExtraSlots(row))) return null;
        var saved = SaveSeason(row, state, inv);
        return saved == null ? null : new(saved, updates[^1].Slot, item, qty);
    }
    private static SeasonState CopySeason(SeasonState value) => JsonSerializer.Deserialize<SeasonState>(JsonSerializer.Serialize(value))!;
    public SeasonState GetSeason(string account)
    {
        if (!PostgresUp)
        {
            lock (_gate)
                return _file.Seasons.TryGetValue(account, out var state)
                    ? CopySeason(state) : new() { AccountId = account };
        }
        using var c = new NpgsqlConnection(_cfg.ConnectionString);
        c.Open();
        return ReadSeason(c, account);
    }

    private static SeasonState ReadSeason(NpgsqlConnection c, string account)
    {
        using var cmd = new NpgsqlCommand("SELECT body FROM settings WHERE account_id=@a AND kind=-4182", c);
        cmd.Parameters.AddWithValue("a", account);
        var bytes = cmd.ExecuteScalar() as byte[];
        return bytes == null ? new() { AccountId = account } : JsonSerializer.Deserialize<SeasonState>(bytes)!;
    }

    // Save the character inventory and account counters under the same revision check.
    internal CharRow SaveSeason(CharRow expected, SeasonState state, List<(int Slot, long ItemId, long Count)> inventory)
    {
        if (expected == null || state.AccountId != expected.AccountId) return null;
        var json = WithInventory(expected.StateJson, inventory);
        var oldSlots = GetInventory(expected).Select(i => i.Slot).ToHashSet();
        var craft = GetCraftState(expected);
        bool rolled = false;
        foreach (var item in inventory)
            if (!oldSlots.Contains(item.Slot) && DungeonRewards.IsDropGear(item.ItemId))
            {
                craft[item.Slot] = new CraftState(item.ItemId, Quality: DungeonRewards.NewQuality());
                rolled = true;
            }
        var next = expected with { StateJson = rolled ? WithCraftState(json, craft) : json };
        return CommitSeasonState(expected,state,next,0);
    }
    private CharRow CommitSeasonState(CharRow expected,SeasonState state,CharRow next,int cost,ExpeditionSnapshot? team=null)
    {
        if(cost<0 || expected.AccountId!=state.AccountId)return null;
        next=next with {StateJson=EnsureMythOptions(next.StateJson)};
        if(team!=null && _startedOnPostgres!=PostgresUp)return null;
        string? ledger = team==null ? null : JsonSerializer.Serialize(team.Data);
        var saved = CopySeason(state);
        saved.Revision = checked(saved.Revision + 1);
        if (PostgresUp)
        {
            try
            {
                using var c = new NpgsqlConnection(_cfg.ConnectionString);
                c.Open();
                using var tx = c.BeginTransaction();
                using (var guard = new NpgsqlCommand("SELECT id FROM accounts WHERE id=@a FOR UPDATE", c, tx))
                {
                    guard.Parameters.AddWithValue("a", state.AccountId);
                    if (guard.ExecuteScalar() == null) return null;
                }
                if (ReadSeason(c, state.AccountId).Revision != state.Revision) return null;
                using (var update = new NpgsqlCommand(
                    "UPDATE characters SET state_json=@n,revision=revision+1 WHERE id=@id AND account_id=@a AND state_json=@old", c, tx))
                {
                    update.Parameters.AddWithValue("n", next.StateJson);
                    update.Parameters.AddWithValue("id", expected.Id);
                    update.Parameters.AddWithValue("a", expected.AccountId);
                    update.Parameters.AddWithValue("old", expected.StateJson);
                    if (update.ExecuteNonQuery() != 1) return null;
                }
                using (var write = new NpgsqlCommand(
                    "INSERT INTO settings(account_id,kind,body) VALUES(@a,-4182,@b) ON CONFLICT(account_id,kind) DO UPDATE SET body=excluded.body", c, tx))
                {
                    write.Parameters.AddWithValue("a", state.AccountId);
                    write.Parameters.AddWithValue("b", JsonSerializer.SerializeToUtf8Bytes(saved));
                    write.ExecuteNonQuery();
                }
                // The entitlement, mileage, inventory and account debit are one purchase.
                if(team!=null)
                {
                    using var grant = new NpgsqlCommand(team.Raw==null
                        ? "INSERT INTO settings(account_id,kind,body) VALUES(@a,-18830,@b) ON CONFLICT DO NOTHING"
                        : "UPDATE settings SET body=@b WHERE account_id=@a AND kind=-18830 AND body=@old", c, tx);
                    grant.Parameters.AddWithValue("a", expected.AccountId);
                    grant.Parameters.AddWithValue("b", System.Text.Encoding.UTF8.GetBytes(ledger!));
                    if(team.Raw!=null)grant.Parameters.AddWithValue("old",System.Text.Encoding.UTF8.GetBytes(team.Raw));
                    if(grant.ExecuteNonQuery()!=1)return null;
                }
                if(cost>0)DebitInTransaction(c,tx,expected.AccountId,cost);
                tx.Commit();
                state.Revision = saved.Revision;
                return next;
            }
            catch (Exception e)
            {
                _log.Write("DIAG season database commit rejected: " + e.Message);
                return null;
            }
        }
        lock (_gate)
        {
            int index = _file.Characters.FindIndex(r => r.Id == expected.Id && r.AccountId == expected.AccountId && r.StateJson == expected.StateJson);
            _file.Seasons.TryGetValue(state.AccountId, out var before);
            if (index < 0 || (before?.Revision ?? 0) != state.Revision) return null;
            int balance=_file.AccountCera.GetValueOrDefault(expected.AccountId);
            if(balance<cost || (team!=null && _file.AdventureLedgers.GetValueOrDefault(expected.AccountId)!=team.Raw))return null;
            string temp = _filePath + ".season-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                if(team!=null)_file.AdventureLedgers[expected.AccountId]=ledger!;
                if(cost>0)_file.AccountCera[expected.AccountId]=balance-cost;
                _file.Characters[index] = next;
                _file.Seasons[state.AccountId] = saved;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(f, _file);
                    f.Flush(true);
                }
                File.Move(temp, _filePath, true);
                state.Revision = saved.Revision;
                return next;
            }
            catch (Exception e)
            {
                if(team?.Raw!=null)_file.AdventureLedgers[expected.AccountId]=team.Raw;
                else if(team!=null)_file.AdventureLedgers.Remove(expected.AccountId);
                if(cost>0)_file.AccountCera[expected.AccountId]=balance;
                _file.Characters[index] = expected;
                if (before == null) _file.Seasons.Remove(state.AccountId);
                else _file.Seasons[state.AccountId] = before;
                try { File.Delete(temp); } catch (IOException) { }
                _log.Write("DIAG season commit rolled back: " + e.Message);
                return null;
            }
        }
    }
}

