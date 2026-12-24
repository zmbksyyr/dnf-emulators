using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static partial class GrowthCapsules
{
    public const long GoldenLv95 = 490710140;
    internal const long TrainingItem = 10317080;
    internal const long PassItem = 490707105;
    internal const int TrainingCap = 10000;
    internal enum Kind { Fixed, Percent, Rift, Danjin, Jump, Honor, Training, Dimension, Pass }
    internal sealed record Rule(Kind Effect, int Amount, int Min, int Max, int Jobs = 0,
        bool Seria = false, bool RequireBranch = false, int Cooldown = 0)
    {
        internal bool Eligible(CharRow row)
        {
            if (row.Level < Min || row.Level > Max) return false;
            if (Jobs != 0 && (row.Job is < 0 or > 15 || (Jobs & (1 << row.Job)) == 0)) return false;
            return !RequireBranch || row.Job is 9 or 10 || (CharStore.GetGrowType(row) & 15) != 0;
        }
    }
    private static readonly Dictionary<long, Rule> Rules = BuildRules();
    internal static Rule Lookup(long item) => Rules.GetValueOrDefault(item);
    public static bool IsCapsule(long itemId) => Rules.ContainsKey(itemId);
    public static int TargetLevel(long itemId) => Lookup(itemId) is { Effect: Kind.Jump } r ? r.Amount : 0;

    // These two legacy scripts specify expUpByCrackOfDimension without a numeric amount.
    private const int RiftBasisPoints = 75;

    internal static bool ApplyRole(JsonObject root, CharRow row, long item, Rule rule, out int level)
    {
        level = row.Level;
        if (rule.Effect == Kind.Honor)
        {
            int rank = root["honor_level"]?.GetValue<int>() ?? 0;
            long progress = root["honor_exp"]?.GetValue<long>() ?? 0;
            if (rank < 0 || rank >= HonorCost.Length - 1 || progress < 0 || progress >= HonorCost[rank + 1]) return false;
            progress = checked(progress + rule.Amount);
            while (rank + 1 < HonorCost.Length && progress >= HonorCost[rank + 1])
                progress -= HonorCost[++rank];
            root["honor_level"] = rank;
            root["honor_exp"] = rank + 1 == HonorCost.Length ? 0L : progress;
            return true;
        }
        if (level is < 1 or >= 100) return false;
        ulong floor = CharStore.TotalExpForLevel(level);
        ulong threshold = CharStore.TotalExpForLevel(level + 1);
        ulong current = Math.Max(CharStore.GetExp(row), floor);
        if (threshold <= current) return false;
        ulong span = threshold - floor;
        if ((item == 2749682 && level == 70 || item == 2749909 && level == 80) &&
            (current - floor) * 2 >= span) return false;
        ulong target = rule.Effect switch
        {
            Kind.Fixed => current + (ulong)rule.Amount,
            Kind.Percent => current + Math.Max(1UL, span * (ulong)rule.Amount / 100),
            Kind.Danjin => current + (ulong)DanjinAmount(level),
            Kind.Rift => current + span * RiftBasisPoints / 10000,
            Kind.Jump => CharStore.TotalExpForLevel(rule.Amount),
            _ => current
        };
        target = Math.Min(target, CharStore.TotalExpForLevel(100));
        if (target <= current) return false;
        level = CharStore.LevelForTotalExp(target);
        if (level < row.Level || rule.Effect == Kind.Jump && level != rule.Amount) return false;
        root["level"] = level;
        root["exp"] = target;
        return true;
    }
}

internal sealed partial class AdventureLedger
{
    // Persist the credit receipt with the balance. Mailbox storage can lag a ledger commit.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HashSet<string>? CapsuleMailCredits { get; set; }
}

public sealed partial class CharStore
{
    private static bool CreditTraining(AdventureLedger ledger, long amount)
    {
        if (ledger.Capsules < 0 || amount < 1 || amount > GrowthCapsules.TrainingCap - ledger.Capsules) return false;
        ledger.Capsules += (int)amount;
        return true;
    }

    internal CharRow? ClaimTrainingMail(string account, int id, long amount, ulong mail, int attachment, long created)
    {
        if (mail == 0 || attachment < 0) return null;
        lock (_gate)
        {
            var row = FindCharacter(id);
            if (row == null || row.AccountId != account) return null;
            var team = AdventureData(account);
            var ledger = team.Data;
            string key = $"{mail}/{created}/{attachment}";
            ledger.CapsuleMailCredits ??= new();
            if (ledger.CapsuleMailCredits.Contains(key)) return row;
            if (!CreditTraining(ledger, amount)) return null;
            ledger.CapsuleMailCredits.Add(key);
            return CommitTeamAndCharacter(row, team, row.StateJson, row.Level);
        }
    }

    internal static bool CanSpendCapsule(CharRow row, int slot, long item)
    {
        if (slot is not (>= 3 and <= 8) && !AllowedBagPosition(row, item, slot)) return false;
        var inv = GetInventory(row);
        return inv.Count(x => x.Slot == slot) == 1 &&
            inv.Any(x => x.Slot == slot && x.ItemId == item && x.Count > 0) && !IsLockedForOpening(row, slot);
    }

    // Older servers put this mail-only currency in the bag. Convert only spendable
    // stacks and leave any excess in place until the account has free capacity.
    internal CharRow? RecoverTrainingCapsules(CharRow row)
    {
        const long item = GrowthCapsules.TrainingItem;
        var stacks = GetInventory(row).Where(x => x.ItemId == item && CanSpendCapsule(row,x.Slot,item)).ToArray();
        if (stacks.Length == 0) return null;
        lock (_gate)
        {
            var team = AdventureData(row.AccountId);
            if (team.Data.Capsules is < 0 or >= GrowthCapsules.TrainingCap) return null;
            int room = GrowthCapsules.TrainingCap - team.Data.Capsules;
            var lines = new List<(uint,int,long,long)>();
            foreach (var stack in stacks)
            {
                var take = (int)Math.Min(stack.Count, room);
                lines.Add((0u,stack.Slot,item,take));
                room -= take;
                if (room == 0) break;
            }
            var root = PrepareBagRemoval(row, lines, out var bag);
            if (root == null || !CreditTraining(team.Data,lines.Sum(line => line.Item4))) return null;
            return CommitTeamAndCharacter(row,team,WithInventory(root.ToJsonString(),bag),row.Level);
        }
    }

    internal CharRow? SpendCapsule(CharRow row, int slot, long item)
    {
        var rule = GrowthCapsules.Lookup(item);
        if (row == null || rule == null || GiftCatalog.RetiredEventItem(item)
            || !rule.Eligible(row) || !CanSpendCapsule(row, slot, item)) return null;
        lock (_gate)
        {
            var root = PrepareBagRemoval(row, [(0u,slot,item,1L)], out var bag);
            if (root == null) return null;
            if (rule.Effect is GrowthCapsules.Kind.Training or GrowthCapsules.Kind.Dimension)
            {
                var team = AdventureData(row.AccountId);
                if (rule.Effect == GrowthCapsules.Kind.Training)
                {
                    if (!CreditTraining(team.Data, 1)) return null;
                }
                else
                {
                    if (!HasNeo(row)) return null;
                    var book = team.Data.Dimension ?? new NeoDimensionCN.Book();
                    int day = DimensionDay();
                    if (book.Day > day || book.Level is < 1 or >= 60 || book.Exp < 0) return null;
                    team.Data.Dimension = (book.Day == day ? book : book.ForDay(day)).Experience(rule.Amount);
                }
                return CommitTeamAndCharacter(row, team, WithInventory(root.ToJsonString(),bag), row.Level);
            }
            if (!GrowthCapsules.ApplyRole(root, row, item, rule, out var level)) return null;
            return CommitCharacterState(row, WithInventory(root.ToJsonString(),bag), level: level);
        }
    }
}
