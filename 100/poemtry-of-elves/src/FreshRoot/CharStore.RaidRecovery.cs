using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // There is at most one live modern raid per character. Nothing is inferred
    // from an old character's daily count, a lobby, or the contents of the bag.
    private const string RaidDebitKey = "raid_entry_debit";
    private static readonly Guid RaidProcess = Guid.NewGuid();
    private sealed record RaidDebit(Guid Process, Guid Run, int Owner, string Account, byte Kind,
        long Ticket, int Count, long PaidAt, long ExpiresAt, long SeatUntil = 0, long Phase2Start = 0, bool CounterCharged=false);

    private static int RaidDebitSeconds(byte kind, long ticket) => kind switch
        {
            8 => OzmaRun.Phase1Seconds,
            9 => PreyRun.TotalSeconds,
            10 => SiroccoDungeons.Phase1Seconds,
            12 => CosmoFiendWarRun.TotalSeconds,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private static int RaidPhaseTwoSeconds(RaidDebit debit) => debit.Kind switch
    {
        8 => OzmaRun.Phase2Seconds,
        10 => SiroccoDungeons.Phase2Seconds,
        _ => 0
    };

    private static bool ValidRaidDeadline(RaidDebit debit)
    {
        int first = RaidDebitSeconds(debit.Kind, debit.Ticket);
        if (debit.Phase2Start == 0) return debit.ExpiresAt - debit.PaidAt == first;
        int second = RaidPhaseTwoSeconds(debit);
        int pause = debit.Kind == 8 ? OzmaRun.BreakSeconds : SiroccoDungeons.BreakSeconds;
        return second > 0 && debit.Phase2Start >= debit.PaidAt && debit.Phase2Start <= debit.PaidAt + first + pause &&
            debit.ExpiresAt - debit.Phase2Start == second;
    }

    private string RegisterRaidDebit(CharRow row, string state, byte kind, long ticket, int cost,
        Guid run, DateTimeOffset now)
    {
        int seconds = RaidDebitSeconds(kind, ticket);
        var root = JsonNode.Parse(state)!.AsObject();
        root[RaidDebitKey] = JsonSerializer.SerializeToNode(new RaidDebit(RaidProcess, run, row.Id,
            row.AccountId, kind, ticket, cost, now.ToUnixTimeSeconds(), now.AddSeconds(seconds).ToUnixTimeSeconds(),CounterCharged:!UnlimitedEntries));
        return root.ToJsonString();
    }

    private static RaidDebit ReadRaidDebit(CharRow row)
    {
        if (row == null || !row.StateJson.Contains(RaidDebitKey, StringComparison.Ordinal)) return null;
        RaidDebit debit;
        try { debit = JsonNode.Parse(row.StateJson)?[RaidDebitKey]?.Deserialize<RaidDebit>(); }
        catch (JsonException) { return null; }
        if (debit == null || debit.Owner != row.Id || debit.Account != row.AccountId ||
            debit.Run == Guid.Empty || debit.Process == Guid.Empty || debit.PaidAt < 1 ||
            debit.ExpiresAt <= debit.PaidAt || debit.ExpiresAt > DateTimeOffset.MaxValue.ToUnixTimeSeconds()) return null;
        int count = debit.Kind switch
        {
            8 when debit.Ticket is OzmaRun.EntryCostItem or OzmaRun.EntryCostItemGuide => OzmaRun.EntryCostCount,
            9 when debit.Ticket is PreyRun.EntryCostItem or PreyRun.EntryCostItemGuide => PreyRun.EntryCostCount,
            10 when debit.Ticket is SiroccoDungeons.EntryCostItem or SiroccoDungeons.EntryCostItemGuide => SiroccoDungeons.EntryCostCount,
            12 when debit.Ticket is CosmoFiendWarRun.EntryCostItem or CosmoFiendWarRun.EntryCostItemGuide =>
                CosmoFiendWarRun.EntryCostCount,
            _ => 0
        };
        return count > 0 && debit.Count == count && ValidRaidDeadline(debit) &&
            (debit.SeatUntil == 0 || debit.SeatUntil > debit.PaidAt &&
             debit.SeatUntil <= debit.ExpiresAt + AntonRaidCatalog.ReconnectSeconds) ? debit : null;
    }

    internal static Guid RaidDebitId(CharRow row) => ReadRaidDebit(row)?.Run ?? Guid.Empty;

    internal CharRow UpdateRaidPhaseDeadline(CharRow row, byte kind, long start)
    {
        var debit = ReadRaidDebit(row);
        if (debit == null || debit.Process != RaidProcess || debit.Kind != kind ||
            debit.Phase2Start == start || RaidPhaseTwoSeconds(debit) == 0) return row;
        var next = debit with { Phase2Start = start, ExpiresAt = start + RaidPhaseTwoSeconds(debit) };
        if (!ValidRaidDeadline(next)) return null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var root = JsonNode.Parse(row.StateJson)!.AsObject();
            root[RaidDebitKey] = JsonSerializer.SerializeToNode(next);
            var saved = CommitCharacterState(row, root.ToJsonString());
            if (saved != null) return saved;
            row = FindCharacter(row.Id);
            if (row == null || row.AccountId != debit.Account || ReadRaidDebit(row) != debit) return null;
        }
        return null;
    }

    // A disconnect is not a refund. If the original process dies while the seat
    // is reserved, only the unexpired reservation can still be interrupted.
    internal CharRow SetRaidSeatWindow(CharRow snapshot, Guid run, long until)
    {
        if (run == Guid.Empty || snapshot == null) return snapshot;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var row = FindCharacter(snapshot.Id);
            if (row == null || row.AccountId != snapshot.AccountId) return null;
            var debit = ReadRaidDebit(row);
            if (debit == null || debit.Run != run || debit.Process != RaidProcess) return null;
            if (debit.SeatUntil == until) return row;
            var root = JsonNode.Parse(row.StateJson)!.AsObject();
            root[RaidDebitKey] = JsonSerializer.SerializeToNode(debit with { SeatUntil = until });
            var saved = CommitCharacterState(row, root.ToJsonString());
            if (saved != null) return saved;
        }
        return null;
    }

    internal CharRow[] CloseRaidDebits(CharRow[] rows, byte kind)
    {
        var closed = TryCloseRaidDebits(rows, kind);
        if (closed != null) return closed;
        // A stale member must not leave every other seat refundable after a
        // failure. Retry the entire party against the same debit identities.
        var current = new CharRow[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var fresh = FindCharacter(rows[i].Id);
            if (fresh == null || fresh.AccountId != rows[i].AccountId) return null;
            if (ReadRaidDebit(fresh) is {} debit && debit.Run != RaidDebitId(rows[i])) return null;
            current[i] = fresh;
        }
        return TryCloseRaidDebits(current, kind);
    }

    private CharRow[] TryCloseRaidDebits(CharRow[] rows, byte kind)
    {
        var plans = new string[rows.Length];
        bool changed = false;
        for (int i = 0; i < rows.Length; i++)
        {
            var debit = ReadRaidDebit(rows[i]);
            plans[i] = rows[i].StateJson;
            if (debit == null || debit.Process != RaidProcess || debit.Kind != kind) continue;
            var root = JsonNode.Parse(plans[i])!.AsObject();
            root.Remove(RaidDebitKey);
            plans[i] = root.ToJsonString();
            changed = true;
        }
        return changed ? CommitSpecialParty(rows, plans) : rows;
    }

    internal CharRow RecoverInterruptedRaid(CharRow row, DateTimeOffset now)
    {
        var debit = ReadRaidDebit(row);
        if (debit == null || debit.Process == RaidProcess) return row;
        using var process = Process.GetCurrentProcess();
        return RecoverRaidAtStart(row, now, new DateTimeOffset(process.StartTime).ToUnixTimeSeconds());
    }

    private CharRow RecoverRaidAtStart(CharRow row, DateTimeOffset now, long startedAt)
    {
        var debit = ReadRaidDebit(row);
        if (debit == null || debit.Process == RaidProcess || debit.PaidAt > startedAt) return row;
        var saved = TryRecoverRaidAtStart(row, debit, now, startedAt);
        if (saved != null) return saved;
        var fresh = FindCharacter(row.Id);
        if (fresh == null || fresh.AccountId != row.AccountId) return null;
        return ReadRaidDebit(fresh) == debit ? TryRecoverRaidAtStart(fresh, debit, now, startedAt) : fresh;
    }

    private CharRow TryRecoverRaidAtStart(CharRow row, RaidDebit debit, DateTimeOffset now, long startedAt)
    {
        var root = JsonNode.Parse(NormalizeDungeonCountsState(row.StateJson, now, out _))!.AsObject();
        root.Remove(RaidDebitKey);
        string key = $"raid-ticket:{debit.Run:N}:{row.Id}";
        if (startedAt < debit.ExpiresAt &&
            (debit.SeatUntil == 0 || startedAt < debit.SeatUntil) &&
            root[DungeonOutbox]?[key] == null && root["dungeon_reward_receipts"]?[key] == null)
        {
            // Only reverse counters actually charged at entry, in their own
            // reset period. Prey uses a Saturday week; the other three raids
            // charge their weekly clear on successful settlement instead.
            var paid = DateTimeOffset.FromUnixTimeSeconds(debit.PaidAt);
            var dayKey = debit.Kind switch
            {
                8 => "ozma_daily", 9 => "prey_daily", 10 => "sirocco_raid_daily", _ => "cosmofiend_daily"
            };
            if (debit.CounterCharged && DungeonCountsDay(paid) == DungeonCountsDay(now))
                root[dayKey] = Math.Max(0, ReadCount(root, dayKey) - 1);
            if (debit.CounterCharged && debit.Kind == 9 && PreyWeek(paid) == PreyWeek(now))
                root["prey_weekly"] = Math.Max(0, ReadCount(root, "prey_weekly") - 1);
            ReserveDungeonMail(root, key, "攻坚战中断返票", [(debit.Ticket, debit.Count)]);
            root["dungeon_reward_receipts"] ??= new JsonObject();
            root["dungeon_reward_receipts"]![key] = true;
        }
        return CommitCharacterState(row, root.ToJsonString());
    }
}
