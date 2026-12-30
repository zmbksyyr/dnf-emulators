#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// An uncommitted inventory transaction is not a weekly-cap denial. Keep the immutable
// member draw and bind retries to the original reward week, not the date of recovery.
internal static class Cn110RaidRewardClaim
{
    internal readonly record struct Result(SpecialDungeonCommitResult? Commit, bool WeeklyCap)
    {
        public bool Deferred => !WeeklyCap && Commit == null;
    }

    internal sealed record Pending(string Week, string Difficulty);

    internal static Pending? Find(SqliteSpecialDungeonStore runs, SpecialDungeonOwner owner, string runId)
    {
        var receipt = runs.FindReceipt(owner.Account, owner.Character, runId,
            SqliteSpecialDungeonStore.PartyMemberKeyR1725("reward-deferred", owner.Character), [1]);
        if (receipt == null) return null;
        string[] fields = Encoding.UTF8.GetString(receipt.Response).Split('|');
        if (fields.Length != 2 || fields[1] is not ("single" or "normal" or "match" or "hard") ||
            !DateOnly.TryParseExact(fields[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ||
            day.DayOfWeek != DayOfWeek.Thursday)
            throw new InvalidDataException("Invalid deferred raid reward");
        return new(fields[0], fields[1]);
    }

    internal static Result Pay(SqliteSpecialDungeonStore runs, SqliteInventoryStore inventory,
        SpecialDungeonOwner actor, string runId, string content, string difficulty,
        DateTimeOffset now, DungeonAccessSettings access, byte[] claim,
        Func<Cn115ContentRewards.Delivery?> allocate)
    {
        bool michaela = content == Cn110MichaelaSingleAwardsR1730.Content;
        if ((!michaela && content != Cn110DiregieSinglePlayableR1740.Content) ||
            difficulty is not ("single" or "normal" or "match" or "hard"))
            throw new InvalidDataException("Invalid raid reward mode");
        Pending? pending = Find(runs, actor, runId);
        if (pending != null && pending.Difficulty != difficulty)
            throw new InvalidDataException("Deferred reward difficulty mismatch");
        int clearLimit = access.IgnoreRewardLimits ? int.MaxValue : access.WeeklyLimit(1);
        int rewardLimit = access.RewardLimit(1);
        string week = pending?.Week ?? DazzlementStash.Week(now);
        int cleared = runs.Usage(actor.Account, actor.Character, content, week, "clear", -1);
        int rewarded = runs.Usage(actor.Account, actor.Character, content, week, "reward", -1);
        if (cleared >= clearLimit || rewarded >= rewardLimit) return new(null, true);

        Result Defer()
        {
            if (pending == null && !runs.AcknowledgePartyMemberR1725(actor, runId, "reward-deferred", [1],
                    Encoding.UTF8.GetBytes($"{week}|{difficulty}")))
                throw new InvalidDataException("Missing frozen raid reward or inactive member");
            return new(null, false);
        }

        var delivery = allocate();
        if (delivery == null) return Defer();
        uint gold = checked((uint)inventory.Gold(actor.Account, actor.Character));
        if ((ulong)gold + delivery.Direct.Gold > uint.MaxValue) return Defer();
        long sent = now.ToUnixTimeSeconds();
        string prefix = michaela ? "michaela" : "diregie";
        Guid mail = new(SHA256.HashData(
            Encoding.UTF8.GetBytes($"{prefix}-single-mail:{runId}:{actor.Character}")).AsSpan(0, 16));
        var economy = new SpecialDungeonEconomy(actor, gold, 0, delivery.Direct.Gold, [], [],
            delivery.Direct.Inventory.NewItems, delivery.Direct.Inventory.Updates,
            [new SpecialDungeonUsage(week, "clear", -1, 1, clearLimit, cleared),
             new SpecialDungeonUsage(week, "reward", -1, 1, rewardLimit, rewarded)])
        {
            Mail = delivery.Mail.Length == 0 ? null : new SpecialDungeonMail(mail,
                michaela ? "米歇尔单人攻坚奖励" : "狄瑞吉单人攻坚奖励", sent, checked(sent + 2592000), delivery.Mail)
        };
        var committed = Cn110PartyMemberEconomyR1725.CommitReward(runs, inventory, actor, runId, claim, [1], [economy]);
        return committed == null ? Defer() : new(committed, false);
    }
}
