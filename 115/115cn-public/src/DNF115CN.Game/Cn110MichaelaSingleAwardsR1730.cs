#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Durable single-Michaela reward pipeline recovered from the 1.1.0 ordering:
/// clear -> immutable draw -> atomic economy commit -> presentation ack.
/// Wire presentation remains the responsibility of the raid preparation layer.
/// </summary>
public sealed class Cn110MichaelaSingleAwardsR1730(
    PvfRaidRewardsCatalog catalog,
    SqliteSpecialDungeonStore runs,
    SqliteInventoryStore inventory,
    Cn115ContentRewards rewards,
    Func<DungeonAccessSettings>? access = null)
{
    public const int Raid = 15;
    public const string Content = "michaela-raid:15:single:local-v1";

    public sealed record FrozenDraw(
        string Run,
        string RewardRules,
        SpecialDungeonOwner Owner,
        RaidRules.Reward[] Cards,
        Cn115ContentRewards.Draw[] Items);

    public FrozenDraw Freeze(SpecialDungeonOwner actor, string runId, Random random, string difficulty = "normal")
    {
        ArgumentNullException.ThrowIfNull(random);
        PartyRunSnapshotR1725 snapshot = RequireRun(actor, runId, requireCleared: true);
        byte[]? saved = runs.PartyRewardDrawR1730(actor, runId);
        if (saved != null) return Read(actor, runId, saved, difficulty);

        RaidRules.Reward[] rows = ResolveRewardRows(difficulty);
        RaidRules.Reward[] cards = PvfRaidRewardsCatalog.RollCards(rows, random);
        var requests = cards.Select(card =>
            new Cn115ContentRewards.Request(checked((uint)card.Recipe), 1, card.Kind)).ToArray();
        Cn115ContentRewards.Draw[] items = rewards.ResolveOwned(
            actor.Account, actor.Character, requests, random,
            checked((uint)catalog.Definitions[Raid].RepresentativeDungeon), 0);
        var draw = new FrozenDraw(runId, catalog.Fingerprint, actor, cards, items);
        byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(draw);
        byte[] identity = DrawIdentity(snapshot, actor);
        if (!runs.FreezePartyRewardDrawR1730(actor, runId, identity, encoded))
        {
            saved = runs.PartyRewardDrawR1730(actor, runId);
            if (saved == null) throw new InvalidOperationException("Michaela reward draw conflicted");
            return Read(actor, runId, saved, difficulty);
        }
        return Read(actor, runId, encoded, difficulty);
    }

    public SpecialDungeonCommitResult? Settle(
        SpecialDungeonOwner actor, string runId, DateTimeOffset now, Random random, string difficulty = "normal")
    {
        FrozenDraw draw = Freeze(actor, runId, random, difficulty);
        Cn115ContentRewards.Delivery? delivery = rewards.AllocateWithMail(
            inventory.List(actor.Account, actor.Character), draw.Items,
            rewards.AvatarLastSlot(actor.Account, actor.Character));
        if (delivery == null) return null;
        uint goldBefore = checked((uint)inventory.Gold(actor.Account, actor.Character));
        if ((ulong)goldBefore + delivery.Direct.Gold > uint.MaxValue) return null;

        DungeonAccessSettings currentAccess = access?.Invoke() ?? new DungeonAccessSettings();
        int clearLimit = currentAccess.IgnoreRewardLimits ? int.MaxValue : currentAccess.WeeklyLimit(1);
        int rewardLimit = currentAccess.RewardLimit(1);
        string week = DazzlementStash.Week(now);
        int clearBefore = runs.Usage(actor.Account, actor.Character, Content, week, "clear", -1);
        int rewardBefore = runs.Usage(actor.Account, actor.Character, Content, week, "reward", -1);
        if (clearBefore >= clearLimit || rewardBefore >= rewardLimit) return null;
        long sent = now.ToUnixTimeSeconds();
        Guid mail = new(SHA256.HashData(
            Encoding.UTF8.GetBytes($"michaela-single-mail:{runId}:{actor.Character}")).AsSpan(0, 16));
        var economy = new SpecialDungeonEconomy(
            actor, goldBefore, 0, delivery.Direct.Gold,
            Array.Empty<EquipmentMaterialConsumption>(),
            Array.Empty<EquipmentSharedConsumption>(),
            delivery.Direct.Inventory.NewItems,
            delivery.Direct.Inventory.Updates,
            [
                new SpecialDungeonUsage(week, "clear", -1, 1, clearLimit, clearBefore),
                new SpecialDungeonUsage(week, "reward", -1, 1, rewardLimit, rewardBefore)
            ])
        {
            Mail = delivery.Mail.Length == 0 ? null :
                new SpecialDungeonMail(mail, "米歇尔单人攻坚奖励", sent, checked(sent + 2592000), delivery.Mail)
        };
        byte[] claim = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(draw));
        return Cn110PartyMemberEconomyR1725.CommitReward(
            runs, inventory, actor, runId, claim, [1], [economy]);
    }

    public bool Presented(SpecialDungeonOwner actor, string runId, byte[] identity)
    {
        if (identity.Length is < 1 or > 65536) return false;
        return runs.AcknowledgePartyMemberR1725(
            actor, runId, "reward-delivered", identity, [1]);
    }

    public bool Committed(SpecialDungeonOwner actor, string runId)
    {
        PartyRunSnapshotR1725 snapshot = runs.PartySnapshotR1725(actor, runId) ??
            throw new InvalidDataException("Missing Michaela party run");
        PartyRunMemberR1725 member = snapshot.Members.SingleOrDefault(row => row.Owner == actor) ??
            throw new InvalidDataException("Missing Michaela reward owner");
        if (snapshot.Content != Content)
            throw new InvalidDataException("Michaela reward is not ready");
        if (member.RewardCommitted)
            return true;
        if (!member.Cleared)
            throw new InvalidDataException("Michaela reward is not ready");
        return false;
    }

    public bool Delivered(SpecialDungeonOwner actor, string runId, string phase, byte[] identity)
    {
        return runs.FindReceipt(actor.Account, actor.Character, runId,
            SqliteSpecialDungeonStore.PartyMemberKeyR1725(phase, actor.Character), identity) != null;
    }

    public bool ConfirmDelivery(
        SpecialDungeonOwner actor, string runId, string phase, byte[] identity)
    {
        return runs.AcknowledgePartyMemberR1725(actor, runId, phase, identity, [1]);
    }

    public Cn115RaidAwards.Draw Projection(FrozenDraw draw)
    {
        return new Cn115RaidAwards.Draw(
            Guid.ParseExact(draw.Run, "N"), Raid, "normal", 0, draw.RewardRules,
            [new Cn115RaidAwards.MemberDraw(draw.Owner, 0, draw.Cards, draw.Items)]);
    }

    private RaidRules.Reward[] ResolveRewardRows(string difficulty)
    {
        try { return catalog.ModernPhase(Raid, difficulty, 0); }
        catch (Exception ex) when (ex is System.Collections.Generic.KeyNotFoundException or InvalidDataException)
        {
            return catalog.ModernPhase(Raid, "normal", 0);
        }
    }

    private FrozenDraw Read(SpecialDungeonOwner actor, string runId, byte[] bytes, string difficulty = "normal")
    {
        FrozenDraw draw = JsonSerializer.Deserialize<FrozenDraw>(bytes) ??
            throw new InvalidDataException("Missing Michaela reward draw");
        if (draw.Run != runId || draw.Owner != actor || draw.RewardRules != catalog.Fingerprint)
            throw new InvalidDataException("Michaela reward draw differs from its run or current PVF");
        RaidRules.Reward[] rows = ResolveRewardRows(difficulty);
        if (draw.Cards.Length is < 1 or > 2 ||
            draw.Cards.Any(card => card.Kind is not ("party_card" or "squad_item") || (!rows.Contains(card) && !catalog.ModernPhase(Raid, "normal", 0).Contains(card))) ||
            draw.Cards.Select(card => card.Kind).Distinct().Count() != draw.Cards.Length ||
            draw.Items.Any(item => !draw.Cards.Any(card => card.Kind == item.Kind)))
            throw new InvalidDataException("Unowned Michaela reward card category");
        Cn115ContentRewards.Validate(draw.Items);
        return draw;
    }

    private PartyRunSnapshotR1725 RequireRun(
        SpecialDungeonOwner actor, string runId, bool requireCleared)
    {
        PartyRunSnapshotR1725 snapshot = runs.PartySnapshotR1725(actor, runId) ??
            throw new InvalidDataException("Missing Michaela party run");
        PartyRunMemberR1725 member = snapshot.Members.SingleOrDefault(row => row.Owner == actor) ??
            throw new InvalidDataException("Missing Michaela reward owner");
        if (snapshot.Content != Content || snapshot.Closed || !member.Active ||
            requireCleared && !member.Cleared)
            throw new InvalidDataException("Michaela reward is not ready");
        return snapshot;
    }

    private byte[] DrawIdentity(PartyRunSnapshotR1725 snapshot, SpecialDungeonOwner actor)
    {
        return Encoding.UTF8.GetBytes(
            $"{snapshot.RunId}|{snapshot.RulesHash}|{catalog.Fingerprint}|{actor.Account}|{actor.Character}");
    }
}
