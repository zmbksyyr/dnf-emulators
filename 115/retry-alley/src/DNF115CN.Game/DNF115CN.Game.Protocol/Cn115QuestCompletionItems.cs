using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Original-PVF permanent slot-unlock targets, committed atomically by the
/// existing quest reward transaction together with one source item and receipt.
/// This is not the legacy C34 coupon UI, nor the C1422 past-story operation.</summary>
public sealed class Cn115QuestCompletionItems(SqliteCharacterStore characters, SqliteInventoryStore items,
    PvfContentStore content, PvfQuestChain chain, PvfQuestRewards rewards, Cn115Progression progression,
    Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log)
{
    private readonly string process = Guid.NewGuid().ToString("N");
    public TimeProvider Clock { get; init; } = TimeProvider.System;
    public Cn115Premiums? Premiums { get; init; }
    public static bool Handles(uint action) => action == PvfQuestCompletionItem.Action;

    public InventoryUseResult Use(GameConnectionState c, CharacterRecord character, string key, byte[] identity)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId
            || c.Session.SelectedCharacterId != character.Id)
            throw new InvalidDataException("Invalid quest-completion item owner or request");
        RequestOwner owner = CaptureOwner(c, character);
        void EnsureCurrent() => owner.EnsureCurrent(c, default);
        InventoryUseResult result = UseCore(c, character, key, identity, EnsureCurrent);
        EnsureCurrent();
        return result;
    }

    private InventoryUseResult UseCore(GameConnectionState c, CharacterRecord character, string key,
        byte[] identity, Action ensureCurrentSelection)
    {
        ensureCurrentSelection();
        EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
        if (c.Session.State != SessionState.CharacterSelected || c.Session.AccountId != character.AccountId
            || c.Session.SelectedCharacterId != character.Id || !Handles(request.Action)
            || request.SourceSpace != 0 || request.SourceSlot is < 65 or > 120
            || request.TargetSpace != 0 || request.TargetSlot != 0)
            throw new InvalidDataException("Invalid quest-completion item owner or request");
        // A committed request must replay before re-reading a now-empty/reused slot.
        InventoryUseResult? prior = items.FindUse(character.AccountId, character.Id, key, identity);
        if (prior != null)
        {
            ensureCurrentSelection();
            return prior;
        }
        ValidateTown(c, character);
        InventoryItemRecord source = items.List(character.AccountId, character.Id)
            .SingleOrDefault(i => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot))
            ?? throw new InvalidDataException("Missing owned quest-completion source");
        PvfContentRecord script = content.FindStackable(source.Item)
            ?? throw new InvalidDataException("Missing original quest-completion item definition");
        PvfQuestCompletionItem rule = PvfQuestCompletionItem.Read(script, inventory.ItemsNeverExpire);
        DateTimeOffset now = Clock.GetUtcNow();
        string? job = inventory.JobToken(character);
        if (source.Instance <= 0 || source.State.Length != 212
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
            || !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.SourceSlot, options)
            || character.Level < rule.Use.MinimumLevel
            || (rule.Use.Jobs.Length != 0 && !rule.Use.Jobs.Contains("[all]") && !rule.Use.Jobs.Contains(job))
            || Cn115ItemExpiration.IsExpired(source.State, rule.Use.ExpirationLocal, now, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Quest-completion source level, job, slot, instance or expiry restriction");
        bool needsDeadline = new[] { "[usable period]", "[daily delete item]", "[weekly delete item]", "[fatiguetime monthly delete]" }
            .Any(tag => script.Sections.TryGetProperty(tag, out _));
        uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(56));
        if (needsDeadline && !inventory.ItemsNeverExpire && deadline is 0 or uint.MaxValue)
            throw new InvalidDataException("Timed quest-completion source has no instance deadline");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (count == 0 || (rule.Use.StackLimit.HasValue && count > rule.Use.StackLimit.Value))
            throw new InvalidDataException("Invalid quest-completion source count");

        var completed = characters.CompletedQuests(character.AccountId, character.Id);
        var active = characters.ActiveQuests(character.AccountId, character.Id);
        // A retired ID in the same authored list is not manufactured as a quest.
        ushort[] targets = rule.Quests.Where(q => content.FindQuest(q) != null).ToArray();
        if (targets.Length is < 1 or > 128)
            throw new InvalidDataException("Quest item has no current target or exceeds the bounded atomic plan");
        // Native action128 carries no target or reward choice: one use covers the authored list.
        // Partial-completed/unlocked lists are retained until native skip semantics are established.
        var plans = new System.Collections.Generic.List<(ushort Quest, uint Experience, byte[] Response, uint? Remaining)>();
        byte flags = 0;
        uint experience = 0;
        int bonus = Premiums?.ExperienceBonusPercent(character.AccountId) ?? 0;
        long available = Math.Max(0L, rewards.MaximumExperience(options.SupportedTownMaximumLevel) - character.Experience);
        foreach (ushort target in targets)
        {
            if (!chain.Supports(target) || completed.Contains(target) || chain.CyclePolicy(target) != null
                || chain.CompletionScope(target) != QuestCompletionScope.Character
                || !chain.SlotExpansion(target).HasValue || !chain.CanAccept(character, target, completed, active, c.Cn115ServerNo))
                throw new InvalidDataException("Quest item target is complete, inapplicable, scoped or unsupported");
            PvfQuestRewards.Reward reward = rewards.Read(target, character);
            if (reward.SlotExpansion is not (>= 0 and <= 2) || reward.Items.Length != 0
                || reward.CreatureEvolution != null || reward.ExpertJob.HasValue || reward.Gold != 0)
                throw new InvalidDataException("Quest item target is not an ordinary slot-unlock reward");
            byte targetFlags = EquipmentSlotLocksCn115.Bit(reward.SlotExpansion.Value);
            if ((character.EquipmentSlots & targetFlags) == targetFlags || (flags & targetFlags) != 0)
                throw new InvalidDataException("Quest item slot is already unlocked or duplicated; source retained");
            if (bonus > 0)
                reward = reward with { Experience = checked((uint)Math.Min(Cn115Premiums.ApplyExperienceBonus(reward.Experience, bonus),
                    Math.Max(0L, available - experience))) };
            if (reward.Experience > available - experience)
                throw new InvalidDataException("Quest-completion experience exceeds the supported boundary");
            experience = checked(experience + reward.Experience);
            flags |= targetFlags;
            var entry = Cn115QuestEvidence.Entries.SingleOrDefault(e => e.Id == target);
            QuestCompletionCn115.Reply template = entry?.Finish ?? new(target, 0u, 0,
                Array.Empty<QuestCompletionCn115.Reward>(), Convert.FromHexString(options.QuestFinishTrailerHex), options.QuestFinishType);
            byte[] response = QuestCompletionCn115.Build(template with
                { Quest = target, Experience = reward.Experience, Rewards = Array.Empty<QuestCompletionCn115.Reward>() });
            plans.Add((target, reward.Experience, response, active.SingleOrDefault(q => q.Id == target)?.Remaining));
        }
        ushort quest = plans[0].Quest;
        byte[] completion = plans[0].Response;
        long total = checked(character.Experience + experience);
        byte level = rewards.Level(total);
        byte[]? remaining = count == 1 ? null : source.State.ToArray();
        if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
        byte[] useResponse = EtcItemCn115.Result(request, consumed: 1);
        InventoryUseCooldown? cooldown = rule.Use.CooldownMilliseconds == 0 ? null : new(
            rule.Use.CooldownGroup.HasValue ? $"group:{rule.Use.CooldownGroup.Value}" : $"item:{source.Item}",
            now.ToUnixTimeMilliseconds(), checked(now.ToUnixTimeMilliseconds() + rule.Use.CooldownMilliseconds))
            { CurrentUnixMilliseconds = () => Clock.GetUtcNow().ToUnixTimeMilliseconds() };
        var itemUse = new QuestItemFinishUse(key, identity, source, remaining, plans[0].Remaining,
            useResponse, character, cooldown)
        {
            AdditionalTargets = plans.Skip(1).Select(p => new QuestItemFinishTarget(p.Quest, p.Remaining, p.Response)).ToArray(),
            EnsureCurrentSelection = ensureCurrentSelection,
            ValidateNewUse = () =>
            {
                ValidateTown(c, character);
                if (Cn115ItemExpiration.IsExpired(source.State, rule.Use.ExpirationLocal, Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                    throw new InvalidDataException("Quest-completion source expired during use");
            }
        };
        return characters.FinishQuestItem(character.AccountId, character.Id, quest, experience, level, completion,
            new QuestItemConsumption(source, remaining), flags, itemUse)
            ?? throw new InvalidDataException("Quest, owner, source or cooldown changed; no consumption");
    }

    public Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request,
        byte[] identity, ushort sequence, CancellationToken ct)
        => UseAsync(c, character, request, identity, sequence, CaptureOwner(c, character), ct);

    internal async Task UseAsync(GameConnectionState c, CharacterRecord character, EtcItemCn115.Request request,
        byte[] identity, ushort sequence, RequestOwner owner, CancellationToken requestCancellation)
    {
        requestCancellation.ThrowIfCancellationRequested();
        using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(
            requestCancellation, owner.Selection.Cancellation, c.Disconnected);
        CancellationToken ct = selectedRequest.Token;
        bool Current() => !ct.IsCancellationRequested && owner.IsCurrent(c);
        void EnsureCurrent() => owner.EnsureCurrent(c, ct);
        if (owner.AccountId != character.AccountId || owner.CharacterId != character.Id
            || owner.Keys is not { Length: 334 } keys || !Current()) return;
        string key = $"quest-item:{process}:{c.ConnectionId}:{sequence}:{request.Action}";
        try
        {
            InventoryUseResult used;
            try { used = UseCore(c, character, key, identity, EnsureCurrent); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
            {
                EnsureCurrent();
                log.Write(ProtocolLogLevel.Warn, "QUEST-ITEM", "Quest item retained: " + ex.Message, c.ConnectionId);
                using var rejected = c.GuardRequestProjection(keys, Current);
                await Send(c, keys, EtcItemCn115.Result(request, options.AvatarChangeFailureCode), ct);
                return;
            }

            // A storage result represents the durable decision. Projection failures must not emit rejection.
            EnsureCurrent();
            using var projection = c.GuardRequestProjection(keys, Current);
            await Send(c, keys, used.Response, ct);
            if (!Current()) return;
            CharacterRecord current = characters.Find(character.AccountId, character.Id)
                ?? throw new InvalidDataException("Quest item committed owner disappeared");
            if (!Current()) return;
            await c.Sink.SendAsync(progression.BuildCompletedQuestsFrame(c, current), "CN115 quest item completed snapshot", ct);
            if (!Current()) return;
            await progression.SendProgressAsync(c, current, ct, Current);
            if (!Current()) return;
            await c.Sink.SendAsync(progression.BuildQuestListFrame(c, current), "CN115 quest item available snapshot", ct);
            if (!Current()) return;
            await inventory.SendBagsAsync(c, current, ct, Current);
            if (!Current()) return;
            await progression.SendExperienceAsync(c, current, ct, Current);
            if (!Current()) return;
            byte[]? stats = inventory.BuildStats(c, current, Current);
            if (stats != null && Current()) await c.Sink.SendAsync(stats, "CN115 quest item slot-unlock stats", ct);
            if (Current()) log.Write(ProtocolLogLevel.Info, "QUEST-ITEM", $"Quest item committed action={request.Action} replay={used.Replayed}", c.ConnectionId);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
        {
            // Roster return, disconnect, or reauthentication invalidated just this operation.
        }
    }

    private void ValidateTown(GameConnectionState c, CharacterRecord character)
    {
        if (c.QuestAdventure != null || c.QuestDungeonMenu || !c.QuestTownId.HasValue
            || (c.SceneEntrySent && !c.TutorialReturnSent) || !character.TutorialCompleted
            || character.Level > options.SupportedTownMaximumLevel)
            throw new InvalidDataException("Quest-completion item requires the supported town state");
    }

    internal readonly record struct RequestOwner(long AccountId, long CharacterId, byte[]? Keys,
        string? SessionToken, Cn115TitleSync.SelectionToken Selection)
    {
        public bool IsCurrent(GameConnectionState c) => c.Session.State == SessionState.CharacterSelected
            && ReferenceEquals(c.LiveCn115KeyMaterial, Keys) && ReferenceEquals(c.Session.Token, SessionToken)
            && Cn115TitleSync.IsCurrentSelection(c, AccountId, CharacterId, Selection);

        public void EnsureCurrent(GameConnectionState c, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsCurrent(c)) throw new OperationCanceledException("Quest-completion request identity changed", ct);
        }
    }

    private static RequestOwner CaptureOwner(GameConnectionState c, CharacterRecord character) =>
        new(character.AccountId, character.Id, c.LiveCn115KeyMaterial, c.Session.Token, Cn115TitleSync.CaptureSelection(c));

    private static Task Send(GameConnectionState c, byte[] keys, byte[] body, CancellationToken ct) =>
        c.Sink.SendAsync(GamePacketCn115.Seal(1, 507,
            Cn115PacketCipher.Transform(keys, 507, SkillLearningCn115.Pad(body, 16), true)),
            "CN115 quest-completion item result", ct);
}
