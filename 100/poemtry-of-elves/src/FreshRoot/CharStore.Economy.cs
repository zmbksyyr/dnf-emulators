#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Expected character + projected state. Account cera is separate from character gold.
    internal sealed record EconomyChange(CharRow Before, CharRow After, int Cera = 0)
    {
        internal EconomyChange Stamp(string id)
        {
            var state = JsonNode.Parse(After.StateJson)!.AsObject();
            state["economy_commit"] = id;
            return this with { After = After with { StateJson = state.ToJsonString() } };
        }
    }

    internal static CharRow? PlanAuctionListing(CharRow row, long item, long amount, long fee)
    {
        var inventory = GetInventory(row);
        int index = inventory.FindIndex(i => i.ItemId == item);
        if (index < 0 || inventory[index].Count < amount || amount <= 0 || fee < 1 ||
            LockedInBag(row, inventory[index].Slot)) return null;
        var stack = inventory[index];
        if (stack.Slot < 3 || inventory.Count(i => i.Slot == stack.Slot) != 1 ||
            GetBagSortLocks(row).Contains(stack.Slot)) return null;
        // An ordinary C183 only carries a template and quantity. Do not strip
        // investment, restrictions, unsealing or binding when moving such gear.
        if (stack.Slot is >= 9 and <= 64 || CategoryRange(item).Start == 9)
        {
            var craft = GetCraftState(row).GetValueOrDefault(stack.Slot);
            if (stack.Count != 1 || amount != 1 || RegisteredForBuff(row, stack.Slot) ||
                craft != null && craft != new CraftState(item) ||
                GetUnsealed(row).ContainsKey(stack.Slot) || GetChangeAbility(row).ContainsKey(stack.Slot) ||
                GetDurabilityFor(row, (int)item, stack.Slot) < RepairCatalog.MaxDurability((int)item))
                return null;
        }
        if (stack.Count == amount) inventory.RemoveAt(index);
        else inventory[index] = (stack.Slot, item, stack.Count - amount);
        string source = row.StateJson;
        if (stack.Count == amount)
        {
            var root = JsonNode.Parse(source)!.AsObject();
            if (!ClearBagPosition(root, row, stack.Slot, false)) return null;
            source = root.ToJsonString();
        }
        var state = WithInventory(source, inventory);
        return EconomyGold(row with { StateJson = state }, -fee);
    }

    internal static CharRow? EconomyGold(CharRow row, long delta)
    {
        int gold = GetGold(row);
        if (delta < -gold || delta > int.MaxValue - gold) return null;
        if (delta == 0) return row;
        int balance = gold + (int)delta;
        var result = row with { StateJson = WithGold(row.StateJson, balance) };
        return GetGold(result) == balance ? result : null;
    }

    // Read on the original backend only. Recovery cannot interpret a temporary SQL
    // outage, a deleted character, or a changed owner as a rolled-back transaction.
    internal void RequireGmRosterStorage()
    {
        if (_startedOnPostgres!=PostgresUp) throw new IOException("Character storage unavailable");
    }

    internal bool EconomyCommitted(bool postgres, int id, string account, string receipt)
    {
        RequireGmRosterStorage();
        if (postgres != PostgresUp) throw new InvalidDataException("Economy backend changed");
        string? state;
        if (postgres)
        {
            using var db = new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            // Serialize with a possibly still committing SQL transaction after a lost response.
            using var command = new NpgsqlCommand("SELECT state_json FROM characters WHERE id=@id AND account_id=@account FOR UPDATE", db);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("account", account);
            state = command.ExecuteScalar() as string;
        }
        else
        {
            lock (_gate) state = _file.Characters.SingleOrDefault(c => c.Id == id && c.AccountId == account)?.StateJson;
        }
        if (state == null) throw new InvalidDataException("Cannot resolve economy owner");
        using var document = JsonDocument.Parse(state);
        return document.RootElement.TryGetProperty("economy_commit", out var stamp) && stamp.GetString() == receipt;
    }

    internal bool CommitEconomy(bool postgres, EconomyChange buyer, EconomyChange? seller)
    {
        RequireGmRosterStorage();
        if (postgres != PostgresUp) throw new InvalidDataException("Economy backend changed");
        if (!postgres && seller == null)
            return CommitCharacterState(buyer.Before, buyer.After.StateJson, Math.Max(0, -buyer.Cera),
                ceraCredit: Math.Max(0, buyer.Cera)) != null;

        // Gold consignment exchanges two characters and one or two wallet balances.
        if (seller != null && (buyer.Before.Id == seller.Before.Id || buyer.Before.AccountId == seller.Before.AccountId)) return false;
        EconomyChange[] changes = seller == null ? [buyer] : [buyer, seller];
        if (postgres)
        {
            using var db = new NpgsqlConnection(_cfg.ConnectionString);
            db.Open();
            using var tx = db.BeginTransaction();
            foreach (var c in changes.OrderBy(c => c.Before.Id))
            {
                using var update = new NpgsqlCommand("UPDATE characters SET state_json=@next, revision=revision+1 WHERE id=@id AND account_id=@account AND state_json=@previous", db, tx);
                update.Parameters.AddWithValue("id", c.Before.Id);
                update.Parameters.AddWithValue("account", c.Before.AccountId);
                update.Parameters.AddWithValue("previous", c.Before.StateJson);
                update.Parameters.AddWithValue("next", c.After.StateJson);
                if (update.ExecuteNonQuery() != 1) return false;
            }
            foreach (var c in changes.Where(c => c.Cera != 0).OrderBy(c => c.Before.AccountId, StringComparer.Ordinal))
            {
                using var wallet = new NpgsqlCommand("UPDATE accounts SET cera=cera+@delta WHERE id=@id AND cera BETWEEN @min AND @max", db, tx);
                wallet.Parameters.AddWithValue("id", c.Before.AccountId);
                wallet.Parameters.AddWithValue("delta", c.Cera);
                wallet.Parameters.AddWithValue("min", Math.Max(0, -c.Cera));
                wallet.Parameters.AddWithValue("max", int.MaxValue - Math.Max(0, c.Cera));
                if (wallet.ExecuteNonQuery() != 1) return false;
            }
            tx.Commit();
            return true;
        }
        lock (_gate)
        {
            foreach (var c in changes)
            {
                if (!_file.Characters.Contains(c.Before)) return false;
                int balance = _file.AccountCera.GetValueOrDefault(c.Before.AccountId);
                if (balance < 0 || (long)balance + c.Cera is < 0 or > int.MaxValue) return false;
            }
            // CommitCharacterState holds this same re-entrant lock through the atomic file rename.
            if (seller == null) throw new InvalidOperationException();
            int index = _file.Characters.IndexOf(seller.Before);
            string account = seller.Before.AccountId;
            bool existed = _file.AccountCera.TryGetValue(account, out int before);
            _file.Characters[index] = seller.After;
            if (seller.Cera != 0) _file.AccountCera[account] = before + seller.Cera;
            bool saved = false;
            try
            {
                saved = CommitEconomy(false, buyer, null);
                return saved;
            }
            finally
            {
                if (!saved)
                {
                    _file.Characters[index] = seller.Before;
                    if (existed) _file.AccountCera[account] = before;
                    else _file.AccountCera.Remove(account);
                }
            }
        }
    }
}
