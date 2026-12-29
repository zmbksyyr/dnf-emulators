// DNFOrigin.Consumable — host bridge (adapter layer) for the 79-type stackable matrix (rebuild/consumable2).
// Business decisions live in rebuild/consumable2/src/DNFOrigin.Consumable (own csproj, offline-tested);

//   · matrix path  → one atomic SqliteInventoryStore.UseOnce (consume + grants)
//   · capsule path → UseOnce (consume + expected level/experience CAS + receipt)
//   · amplify path → failure packet only, nothing consumed
//

//   DFO_CONSUMABLE_BOOSTER / _SELECTION / _PACKAGE / _LEGACYBOX / _ACK / _IGNORE_EXPIRY  (matrix)
//   DFO_CONSUMABLE_CAPSULE   [action type] `[boost up mode capsule]` → raise to the level cap
//   DFO_CONSUMABLE_AMPLIFY   [equipment amplify reinforcement ticket] → "pick equipment in the amplify UI"
//   DFO_CONSUMABLE_ENCHANT   the eight enchant/gem/card/ticket/effect types (EnchantGemFamilies):
//                            [scale effect]/[only effect] acknowledge, [multi upgradable legacy] box grants,
//                            [auto enchant]/[flag gem]/[gold kaleido]/[primeval legacy item change tickets]
//                            hold on their target equipment, [monster tarot card] holds on its gold price
//   DFO_CONSUMABLE_UPGRADE   upgrade/recipe families; crafting material costs use the inventory transaction
//                            target-dependent recipes and buff prerequisites remain non-consuming holds
//
// Every failure is thrown as InvalidDataException so the existing handler catch turns it into the


using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using DNFOrigin.Consumable;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class DNFOriginConsumableBridge
{
    private const string CapsuleFlag = "DFO_CONSUMABLE_CAPSULE";
    private const string AmplifyFlag = "DFO_CONSUMABLE_AMPLIFY";
    private const string EnchantGemFlag = "DFO_CONSUMABLE_ENCHANT";
    private const string LevelCapFlag = "DFO_CONSUMABLE_LEVEL_CAP";
    private const string ExpLevel1Flag = "DFO_CONSUMABLE_EXP_HEX_LV1";
    private const string ExpLevel2Flag = "DFO_CONSUMABLE_EXP_HEX_LV2";

    




    internal static bool TryHandle(
        GameConnectionState connection,
        CharacterRecord character,
        ICharacterStore characters,
        Cn115Inventory inventory,
        SqliteInventoryStore store,
        Cn115ShopInventory delivery,
        PvfContentRecord script,
        InventoryItemRecord source,
        StackableUseCn115.Request request,
        string idempotencyKey,
        byte[] requestIdentity,
        TimeProvider clock,
        out byte[] response,
        out string note,
        out byte[]? followUp,
        Cn115TitleUseRuntime? titleUse = null,
        Action? beforeCommit = null, Action<bool>? onUseReceipt = null)
    {
        response = Array.Empty<byte>();
        note = string.Empty;
        followUp = null;

        bool dungeon = IsDungeon(connection);
        uint currentTown = connection.QuestTownId ?? character.TownId;
        uint currentArea = connection.QuestTownId.HasValue ? connection.QuestTownArea : character.AreaId;
        bool seriaRoom = !dungeon && currentTown == 38 && currentArea == 1;
        string matrixPlace = dungeon ? "[dungeon]" : "[village]";
        var use = new ConsumableUseRequest(
            idempotencyKey,
            character.AccountId,
            character.Id,
            request.Item,
            request.Slot,
            request.Space,
            1,
            character.Level,
            inventory.JobToken(character) ?? "[all]",
            matrixPlace,
            character.IsOdyssey);

        var now = clock.GetUtcNow();
        void EnsureNativeExpiration()
        {
            // A plan can precede a blocking SQLite writer wait. Validate using
            // current time, and reject clock callbacks that revoke the session.
            DateTimeOffset useNow = clock.GetUtcNow();
            beforeCommit?.Invoke();
            EnsureNotExpired(script, source.State, useNow, inventory.ItemsNeverExpire);
        }
        if (script.Id == MiracleGrowthItem)
        {
            if (dungeon || !connection.QuestTownId.HasValue || connection.QuestDungeonMenu)
                throw new InvalidDataException("Miracle growth requires an active town");
            var plan = MiracleGrowthPlan(script, character, source, inventory, HostFacts.Resolve(inventory));
            return CommitCapsule(connection, character, characters, store, source, request,
                idempotencyKey, requestIdentity, plan, now, EnsureNativeExpiration, beforeCommit,
                out response, out note, out followUp);
        }
        if (script.Id == Cn115DivineProtection.Item)
        {
            response = Cn115DivineProtection.Use(connection,character,store,inventory,script,source,request,idempotencyKey,
                requestIdentity,clock,beforeCommit,titleUse).Response;
            note = Cn115DivineProtection.Policy;
            return true;
        }
        if (script.Id == Cn115SacredBlessing.Item)
        {
            response = Cn115SacredBlessing.Use(connection,character,store,inventory,script,source,request,idempotencyKey,
                requestIdentity,clock,beforeCommit,titleUse).Response;
            note = Cn115SacredBlessing.Policy;
            return true;
        }
        if (script.Id == Cn115QuestDropBlessing.Item)
        {
            response = Cn115QuestDropBlessing.Use(character,store,inventory,script,source,request,idempotencyKey,
                requestIdentity,clock,beforeCommit,titleUse).Response;
            note = Cn115QuestDropBlessing.Policy;
            return true;
        }
        if (script.Id == Cn115FameBlessing.Item)
        {
            response = Cn115FameBlessing.Use(character,store,inventory,script,source,request,idempotencyKey,
                requestIdentity,clock,beforeCommit,titleUse).Response;
            note = Cn115FameBlessing.Policy;
            return true;
        }
        if (Cn115UpgradeBuffs.Matches(script))
        {
            // Current-PVF native buff processing has its own validated inventory transaction.
            response = Cn115UpgradeBuffs.Use(character,store,inventory,script,source,request,idempotencyKey,
                requestIdentity,seriaRoom ? "[seria room]" : matrixPlace,clock,delivery.Stackable,beforeCommit,titleUse).Response;
            note = script.Id == PvfAlchemyReinforcementElixir.Item ? PvfAlchemyReinforcementElixir.Policy : Cn115UpgradeBuffs.Policy;
            return true;
        }
        var options = ReadOptions();
        if (!options.EnableBoosterGrant && !options.EnableSelection && !options.EnablePackageGrant
            && !options.EnableLegacyBox && !options.EnableAcknowledge && !options.EnableCapsule && !options.EnableAmplify
            && !options.EnableEnchantGem && !options.EnableUpgradeFamily)
        {
            return false;
        }

        PvfScript pvf;
        try
        {
            pvf = HostScripts.ToPvfScript(script);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            
            return false;
        }

        // Recovery waste items keep the ordinary C44 validation, shared cooldown and potion checkpoint.
        // The generic acknowledge matrix only commits consumption and must not bypass that contract.
        if (pvf.TypeValue() == "[waste]"
            && (pvf.Has("[hp recovery]") || pvf.Has("[mp recovery]")
                || pvf.Has("[active status recovery]") || pvf.Has("[sanity recovery]")))
        {
            return false;
        }

        var facts = HostFacts.Resolve(inventory);
        var special = ConsumableDispatcher.Dispatch(
            pvf,
            seriaRoom ? use with { Place = ConsumableSpecials.SeriaRoom } : use,
            options,
            facts,
            now);

        switch (special.Route)
        {
            case ConsumableRoute.Applied:
                return CommitCapsule(connection, character, characters, store,
                    source, request, idempotencyKey, requestIdentity, special.Capsule!, now, EnsureNativeExpiration, beforeCommit, out response, out note, out followUp);

            case ConsumableRoute.Prompt:
                EnsureNativeExpiration();
                // Nothing is consumed: the ticket only becomes usable once the client sends (1,80) with a
                // target equipment. Answer with the same failure body the host uses for every rejected use.
                response = StackableUseCn115.BuildFailure(request);
                note = $"amplify ticket held (not consumed): {special.Detail} [{special.Evidence}]";
                return true;

            case ConsumableRoute.Rejected:
                throw new InvalidDataException($"DNFOrigin consumable {special.Reason}: {special.Detail}");
        }

        // These types already have a host C44 lifecycle. The ACK matrix only decrements a stack;
        // it cannot replace pet satiety, disguise arming, quick-slot rules, potion checkpoints,
        // shared cooldowns or the narrow town-potion restriction checks. Keep even unsupported
        // shapes on that path so enabling ACK cannot turn a rejected use into effect-free loss.
        // Special dispatch above still owns its explicitly recognized actions (e.g. boost capsule).
        if (pvf.TypeValue() is "[waste]" or "[feed]" or "[disguise]"
            or "[unlimited waste]" or "[expert town potion]")
        {
            return false;
        }
        // ---- matrix path -------------------------------------------------------------------
        var ledger = new HostLedger(character, inventory, store, delivery, source, request, idempotencyKey, requestIdentity, clock, EnsureNativeExpiration, script, titleUse, beforeCommit, onUseReceipt);
        var service = new ConsumableService(new HostCatalog(delivery), ledger, HostRandom.Instance, options, clock);
        var outcome = service.Use(use);
        switch (outcome.Status)
        {
            case ConsumableStatus.Applied:
                response = ledger.Response ?? StackableUseCn115.BuildSuccess(request);
                note = $"{outcome.Strategy} {outcome.Reason} grants={Describe(outcome.Grants)} [{outcome.Evidence}]";
                return true;

            case ConsumableStatus.PendingSelection:
                
                return false;

            case ConsumableStatus.PendingTarget:
            case ConsumableStatus.PendingCost:
                EnsureNativeExpiration();
                // Structured hold instead of an exception: the item is untouched, the client gets the same
                
                // (target equipment write / gold debit) plus the script line that proved it.
                response = StackableUseCn115.BuildFailure(request);
                note = $"{outcome.Reason} held (nothing consumed): {outcome.Detail} [{outcome.Evidence}]";
                return true;

            case ConsumableStatus.Failed:
                throw new InvalidDataException($"DNFOrigin consumable {outcome.Reason}: {outcome.Detail} [{outcome.Evidence}]");

            default:
                if (outcome.Reason == ConsumableReasons.FeatureDisabled)
                {
                    // Rollout switch off for this family → original behaviour, untouched.
                    return false;
                }
                throw new InvalidDataException($"DNFOrigin consumable {outcome.Reason}: {outcome.Detail} [{outcome.Evidence}]");
        }
    }

    private static void EnsureNotExpired(PvfContentRecord script, byte[] state, DateTimeOffset now, bool permanent)
    {
        var rule = PvfStackableInventoryRules.Read(script);
        if (Cn115ItemExpiration.IsExpired(state, rule.ExpirationLocal, now, permanent))
        {
            throw new InvalidDataException("DNFOrigin consumable expired: native PVF/state56 check");
        }
    }

    // A committed receipt survives a failed N37 transport. Re-project the authoritative current
    // progress on its successful replay; do not re-run the capsule plan or consume the source again.
    internal static byte[]? ReplayFollowUp(GameConnectionState connection, CharacterRecord character,
        Cn115Inventory inventory, PvfContentRecord? script, byte[] response)
    {
        if (response.Length == 0 || response[0] != 1 || script is null
            || (!MiracleGrowthSource(script) && ConsumableSpecials.Classify(HostScripts.ToPvfScript(script)) != ConsumableSpecialKind.BoostCapsule))
            return null;
        HostFacts.Resolve(inventory);
        return HostFacts.BuildExperienceFrame(connection, character);
    }
    // [SERVER_POLICY] ACT885 shelf 9: add a floored 30% of the current level width.
    // Carry excess to the next level, but never fund progress beyond the supported cap.
    private const uint MiracleGrowthItem = 490041693;
    private static bool MiracleGrowthSource(PvfContentRecord script) =>
        script.Id == MiracleGrowthItem && script.Path == "stackable/490041001/chn_490041693.stk"
        && string.Equals(script.Sha256, "ba0fea0e7d03aa454e8ad6f45a7048d33b2538554254438b8c8c46e386a204a7", StringComparison.OrdinalIgnoreCase);

    private static CapsulePlan MiracleGrowthPlan(PvfContentRecord script, CharacterRecord role,
        InventoryItemRecord source, Cn115Inventory inventory, IConsumableLevelFacts facts)
    {
        var config = HostFacts.Options ?? throw new InvalidDataException("Missing growth settings");
        var rule = PvfStackableInventoryRules.Read(script);
        if (!MiracleGrowthSource(script) || rule.Type != "[etc]" || PvfConsumableRules.MaximumLevel(script) != 114
            || !script.Sections.TryGetProperty("[increase status type]", out var effect)
            || effect.ValueKind != JsonValueKind.Array || effect.GetArrayLength() != 1
            || effect[0].ValueKind != JsonValueKind.Array || effect[0].GetArrayLength() != 2
            || effect[0][0].ValueKind != JsonValueKind.String || effect[0][0].GetString() != "[expUpByPercent]"
            || effect[0][1].ValueKind != JsonValueKind.Number || !effect[0][1].TryGetInt32(out var percent) || percent != 30
            || role.IsOdyssey || role.Level is < 1 or > 114 || facts.LevelCap is < 2 or > 115 || role.Level >= facts.LevelCap
            || source.Item != script.Id || source.Address.Space != 0 || source.State.Length != 212
            || BinaryPrimitives.ReadInt16LittleEndian(source.State) != source.Address.Slot
            || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
            || !Cn115StackableSlots.CanPlace(rule, source.Address.Slot, config))
            throw new InvalidDataException("Miracle growth eligibility, shape or source mismatch");
        long lower = role.Level == 1 ? 0 : checked(facts.MaximumExperience((byte)(role.Level - 1)) + 1);
        long next = checked(facts.MaximumExperience(role.Level) + 1);
        if (lower < 0 || (role.Level > 1 && lower == 0) || role.Experience < lower || role.Experience >= next)
            throw new InvalidDataException("Miracle growth curve or current progress mismatch");
        long add = checked((next - lower) * percent) / 100;
        long target = checked(role.Experience + add);
        byte level = target < next ? role.Level : checked((byte)(role.Level + 1));
        if (level == facts.LevelCap) target = next;
        if (target <= role.Experience || target > facts.MaximumExperience(level))
            throw new InvalidDataException("Miracle growth invalid target progress");
        return new CapsulePlan(true, ConsumableReasons.Applied, script.Path,
            $"[SERVER_POLICY] ACT885 30% of level {role.Level} (+{target - role.Experience})", level, target, true);
    }
    private static bool CommitCapsule(
        GameConnectionState connection,
        CharacterRecord character,
        ICharacterStore characters,
        SqliteInventoryStore store,
        InventoryItemRecord source,
        StackableUseCn115.Request request,
        string idempotencyKey,
        byte[] requestIdentity,
        CapsulePlan plan,
        DateTimeOffset now,
        Action ensureNotExpired,
        Action? beforeCommit,
        out byte[] response,
        out string note,
        out byte[]? followUp)
    {
        response = Array.Empty<byte>();
        followUp = null;

        ensureNotExpired();
        uint stack = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
        if (stack == 0)
        {
            throw new InvalidDataException("Empty consumable");
        }
        byte[]? remaining = stack == 1 ? null : source.State.ToArray();
        if (remaining is not null)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), stack - 1);
        }

        var updated = character with { Level = plan.TargetLevel, Experience = plan.TargetExperience };
        byte[] preparedFollowUp = HostFacts.BuildExperienceFrame(connection, updated)
            ?? throw new InvalidDataException("Capsule authoritative experience projection unavailable");
        byte[] echo = StackableUseCn115.BuildSuccess(request);
        long nowSeconds = now.ToUnixTimeSeconds();
        beforeCommit?.Invoke();
        var applied = store.UseOnceValidated(ensureNotExpired, character.AccountId, character.Id, idempotencyKey, requestIdentity, source,
                remaining, Array.Empty<InventoryGrant>(), echo,
                nowSeconds: nowSeconds,
                characterProgress: new CharacterProgressUpdate(plan.TargetLevel, plan.TargetExperience)
                { ExpectedLevel = character.Level, ExpectedExperience = character.Experience },
                ensureCurrentSelection: beforeCommit)
            ?? throw new InvalidDataException("Consumable inventory conflict");

        response = applied.Response;
        if (applied.Replayed)
        {
            updated = characters.Find(character.AccountId, character.Id)
                ?? throw new InvalidDataException("Capsule receipt owner unavailable");
            followUp = HostFacts.BuildExperienceFrame(connection, updated)
                ?? throw new InvalidDataException("Capsule receipt experience projection unavailable");
        }
        else
        {
            followUp = preparedFollowUp;
        }
        note = $"capsule {plan.Detail}; consumed 1 of {request.Item}, level now {updated.Level} exp {updated.Experience}; transaction={applied.Replayed switch { true => "replay", false => "committed" }} [{plan.Evidence}]";
        return true;
    }

    private static string Describe(IReadOnlyList<ItemGrant> grants) =>
        grants.Count == 0 ? "none" : string.Join(",", grants.Select(g => $"{g.ItemId}x{g.Count}@{g.Target}"));

    private static bool IsDungeon(GameConnectionState connection) =>
        connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent);

    internal static ConsumableOptions ReadOptions() => new()
    {
        EnableBoosterGrant = Flag("DFO_CONSUMABLE_BOOSTER"),
        EnableSelection = Flag("DFO_CONSUMABLE_SELECTION"),
        EnablePackageGrant = Flag("DFO_CONSUMABLE_PACKAGE"),
        EnableLegacyBox = Flag("DFO_CONSUMABLE_LEGACYBOX"),
        EnableAcknowledge = Flag("DFO_CONSUMABLE_ACK"),
        EnableCapsule = Flag(CapsuleFlag),
        EnableAmplify = Flag(AmplifyFlag),
        EnableEnchantGem = Flag(EnchantGemFlag),
        EnableUpgradeFamily = Flag("DFO_CONSUMABLE_UPGRADE"),
        IgnoreExpiration = Flag("DFO_CONSUMABLE_IGNORE_EXPIRY"),
    };

    private static bool Flag(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return value is not null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Dictionary-backed catalog over the host's stackable PVF records, cached per item id.</summary>
    private sealed class HostCatalog(Cn115ShopInventory delivery) : IStackableCatalog
    {
        private static readonly ConcurrentDictionary<uint, PvfScript> Cache = new();

        public bool TryGet(uint itemId, out PvfScript script)
        {
            if (Cache.TryGetValue(itemId, out script!))
            {
                return true;
            }
            var record = delivery.Stackable(itemId);
            if (record is null)
            {
                script = null!;
                return false;
            }
            try
            {
                script = HostScripts.ToPvfScript(record);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                script = null!;
                return false;
            }
            if (Cache.Count > 4096)
            {
                Cache.Clear();
            }
            Cache[itemId] = script;
            return true;
        }
    }

    /// <summary>
    /// IConsumableLedger over one SqliteInventoryStore.UseOnce: Begin/Consume/ReserveMaterials/Grant only buffer,
    /// Complete performs the single atomic write and Rollback clears the uncommitted buffers.
    /// </summary>
    private sealed class HostLedger(
        CharacterRecord character,
        Cn115Inventory inventory,
        SqliteInventoryStore store,
        Cn115ShopInventory delivery,
        InventoryItemRecord source,
        StackableUseCn115.Request request,
        string key,
        byte[] identity,
        TimeProvider clock,
        Action ensureNotExpired,
        PvfContentRecord script,
        Cn115TitleUseRuntime? titleUse,
        Action? beforeCommit, Action<bool>? onUseReceipt) : IConsumableLedger, IConsumableMaterialLedger
    {
        private readonly List<ItemGrant> _grants = new();
        private readonly List<UpgradeCostLine> _materials = new();
        private int _consume;
        private ConsumableUseRequest? _request;

        public byte[]? Response { get; private set; }

        public bool TryReplay(string idempotencyKey, out ConsumableOutcome outcome)
        {
            var replay = store.FindUse(character.AccountId, character.Id, idempotencyKey, identity);
            if (replay is null)
            {
                outcome = null!;
                return false;
            }
            Response = replay.Response;
            outcome = new ConsumableOutcome(ConsumableStatus.Applied, ConsumableStrategy.ConsumeOnly, "(replay)",
                ConsumableReasons.Replay, Array.Empty<ItemGrant>(), null, null, key) { Consumed = true };
            return true;
        }

        public void Begin(string idempotencyKey, ConsumableUseRequest request)
        {
            _request = request;
            _grants.Clear();
            _materials.Clear();
            _consume = 0;
        }

        public void Consume(string idempotencyKey, ConsumableUseRequest request, int count)
        {
            uint stack = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
            long total = (long)_consume + count;
            if (source.Item != request.ItemId || count <= 0 || total > int.MaxValue || total > stack)
            {
                throw new ConsumableLedgerException($"invalid total consumption {total} from stock {stack} for {request.ItemId}");
            }
            _consume = (int)total;
        }

        public void Grant(string idempotencyKey, ConsumableUseRequest request, ItemGrant grant)
        {
            if (grant.ItemId == 0 || grant.Count <= 0)
            {
                throw new ConsumableLedgerException($"invalid grant {grant.ItemId}x{grant.Count}");
            }
            _grants.Add(grant);
        }

        public void ReserveMaterials(string idempotencyKey, ConsumableUseRequest request, IReadOnlyList<UpgradeCostLine> materials)
        {
            if (_request is null || _request != request || idempotencyKey != request.IdempotencyKey
                || _materials.Count != 0 || materials.Count == 0)
                throw new ConsumableLedgerException("invalid or duplicate additional material reservation");
            foreach (var material in materials)
            {
                if (material.ItemId == 0 || material.Count <= 0)
                    throw new ConsumableLedgerException("invalid additional material cost");
            }
            _materials.AddRange(materials);
        }

        public void Complete(string idempotencyKey, ConsumableOutcome outcome, bool consumed)
        {
            // null means "delete the row" for UseOnce, so an unlimited type (nothing consumed) must keep its state.
            byte[]? remaining = source.State;
            if (consumed && _consume > 0)
            {
                uint stack = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (stack == (uint)_consume)
                {
                    remaining = null;
                }
                else
                {
                    remaining = source.State.ToArray();
                    BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), stack - (uint)_consume);
                }
            }

            byte[] echo = StackableUseCn115.BuildSuccess(request);
            var required = _materials.Select(m => (Item: m.ItemId, Count: (uint)m.Count))
                .Concat(consumed && _consume > 0 ? new[] { (Item: source.Item, Count: (uint)_consume) } : Array.Empty<(uint Item, uint Count)>())
                .GroupBy(m => m.Item)
                .Select(g => (Item: g.Key, Count: checked((uint)g.Sum(m => (long)m.Count)))).ToArray();
            bool CanConsume(InventoryItemRecord item)
            {
                if (item.Address.Space != 0 || item.State.Length != 212
                    || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item
                    || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0
                    || item.Sockets.Length != 0 || item.Auxiliary.Length != 0)
                    return false;
                var materialScript = delivery.Stackable(item.Item);
                if (materialScript is null) return false;
                var rule = PvfStackableInventoryRules.Read(materialScript);
                if (item.Address.Space == 0 && !Cn115StackableSlots.CanPlace(rule, item.Address.Slot,
                        HostFacts.Options ?? throw new ConsumableLedgerException("inventory placement rules are unavailable")))
                    return false;
                return !Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, clock.GetUtcNow(), inventory.ItemsNeverExpire);
            }
            var stored = inventory.Items(character);
            var exchange = consumed && _consume > 0 && (_grants.Count > 0 || _materials.Count > 0)
                ? new Cn115ItemExchange(stored, source, required, canConsume: _materials.Count > 0 ? CanConsume : null)
                : null;
            if (!consumed && _grants.Count == 0)
            {
                // Nothing was decided (PendingSelection) or an unlimited type kept its stack: touching the store
                
                Response = echo;
                return;
            }
            ensureNotExpired();
            long nowSeconds = clock.GetUtcNow().ToUnixTimeSeconds();
            var rewards = _grants.Select(g => (Item: g.ItemId, Count: (uint)g.Count)).ToArray();
            if (rewards.Length == 0)
            {
                if (exchange is not null)
                {
                    var costs = exchange.ResolveCosts(source);
                    beforeCommit?.Invoke();
                    var appliedWithCosts = store.UseOnceValidated(ensureNotExpired, character.AccountId, character.Id, idempotencyKey, identity, source,
                            costs.Source.Remaining, Array.Empty<InventoryGrant>(), echo,
                            nowSeconds: nowSeconds, materials: costs.Materials,
                            successfulUse: consumed && _consume > 0 && outcome.Status == ConsumableStatus.Applied && outcome.Consumed
                                ? titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter, 1, source.Item, script) : null,
                            ensureCurrentSelection: beforeCommit)
                        ?? throw new ConsumableLedgerException("consumable or material inventory conflict");
                    onUseReceipt?.Invoke(appliedWithCosts.Replayed);
                    Response = appliedWithCosts.Response;
                    return;
                }
                beforeCommit?.Invoke();
                var plain = store.UseOnceValidated(ensureNotExpired, character.AccountId, character.Id, idempotencyKey, identity, source,
                        remaining, Array.Empty<InventoryGrant>(), echo, nowSeconds: nowSeconds,
                        successfulUse: consumed && _consume > 0 && outcome.Status == ConsumableStatus.Applied && outcome.Consumed
                            ? titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter, 1, source.Item, script) : null,
                        ensureCurrentSelection: beforeCommit)
                    ?? throw new ConsumableLedgerException("consumable inventory conflict");
                onUseReceipt?.Invoke(plain.Replayed);
                Response = plain.Response;
                return;
            }

            // Rewards must be planned after the actual costs: consuming the last source frees its
            // slot, and topping up the source must start from its post-consumption quantity.
            var plan = delivery.Plan(exchange?.AfterCosts() ?? stored, rewards, allowQuestItems: false)
                ?? throw new ConsumableLedgerException("consumable grant does not fit the inventory");
            var resolved = exchange is not null
                ? exchange.Resolve(source, plan)
                : (Source: new InventoryConsumption(source, plan.Updates.FirstOrDefault(u => u.Before.Instance == source.Instance)?.After ?? remaining),
                    Materials: Array.Empty<InventoryConsumption>(),
                    Updates: plan.Updates.Where(u => u.Before.Instance != source.Instance).ToArray());
            beforeCommit?.Invoke();
            var applied = store.UseOnceValidated(ensureNotExpired, character.AccountId, character.Id, idempotencyKey, identity, source,
                    resolved.Source.Remaining, Array.Empty<InventoryGrant>(), echo,
                    stackUpdates: resolved.Updates,
                    nowSeconds: nowSeconds,
                    materials: resolved.Materials,
                    fullDeliveries: plan.NewItems,
                    equipmentSlotUnlock: 0,
                    successfulUse: consumed && _consume > 0 && outcome.Status == ConsumableStatus.Applied && outcome.Consumed
                        ? titleUse?.Marker(Cn115TitleUseRuntime.BridgeAdapter, 1, source.Item, script) : null,
                    ensureCurrentSelection: beforeCommit)
                ?? throw new ConsumableLedgerException("consumable grant conflicted with the current inventory");
            onUseReceipt?.Invoke(applied.Replayed);
            Response = applied.Response;
        }

        public void Rollback(string idempotencyKey)
        {
            _grants.Clear();
            _materials.Clear();
            _consume = 0;
        }

        public int Stock(long characterId, GrantTarget target, uint itemId) =>
            target == GrantTarget.Stackable && itemId == source.Item
                ? (int)BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6))
                : 0;
    }

    private sealed class HostRandom : IRandomSource
    {
        public static readonly HostRandom Instance = new();

        public long NextInt64(long exclusiveMax) => exclusiveMax <= 0 ? 0 : Random.Shared.NextInt64(exclusiveMax);
    }

    





    private static class HostFacts
    {
        private static readonly object Gate = new();
        private static Cn115BootstrapOptions? _options;
        private static PvfContentStore? _content;
        private static PvfQuestRewards? _rewards;
        private static bool _resolved;

        public static Cn115BootstrapOptions? Options => ResolveOnce(null).Options;

        public static IConsumableLevelFacts Resolve(Cn115Inventory? inventory)
        {
            var state = ResolveOnce(inventory);
            byte cap = state.Options?.SupportedTownMaximumLevel ?? 0;
            if (cap < 2)
            {
                cap = byte.TryParse(Environment.GetEnvironmentVariable(LevelCapFlag), out var fromEnv) ? fromEnv : (byte)115;
            }
            return new CapsuleFacts(cap, state.Rewards);
        }

        private sealed record State(Cn115BootstrapOptions? Options, PvfQuestRewards? Rewards);

        private static State ResolveOnce(Cn115Inventory? inventory)
        {
            lock (Gate)
            {
                if (_resolved)
                {
                    return new State(_options, _rewards);
                }
                if (inventory is not null)
                {
                    foreach (var field in inventory.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
                    {
                        if (_options is null && field.FieldType == typeof(Cn115BootstrapOptions))
                        {
                            _options = field.GetValue(inventory) as Cn115BootstrapOptions;
                        }
                        else if (_content is null && field.FieldType == typeof(PvfContentStore))
                        {
                            _content = field.GetValue(inventory) as PvfContentStore;
                        }
                    }
                    if (_content is not null && _rewards is null)
                    {
                        try
                        {
                            _rewards = new PvfQuestRewards(_content);
                        }
                        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
                        {
                            _rewards = null;
                        }
                    }
                }
                _resolved = inventory is not null && (_options is not null || _content is not null);
                return new State(_options, _rewards);
            }
        }

        private sealed class CapsuleFacts(byte cap, PvfQuestRewards? rewards) : IConsumableLevelFacts
        {
            public byte LevelCap { get; } = cap;

            public long MaximumExperience(byte level)
            {
                if (rewards is null)
                {
                    // -1 → the planner computes 0 and reports REJECT_CONFIG_MISSING instead of writing a wrong level.
                    return -1;
                }
                return rewards.MaximumExperience(level);
            }
        }

        



        public static byte[]? BuildExperienceFrame(GameConnectionState connection, CharacterRecord row)
        {
            var options = Options;
            string? template = options is null
                ? Environment.GetEnvironmentVariable(row.Level == 1 ? ExpLevel1Flag : ExpLevel2Flag)
                : (row.Level == 1 ? options.ExperienceLevel1Hex : options.ExperienceLevel2Hex);
            if (string.IsNullOrWhiteSpace(template))
            {
                template = Environment.GetEnvironmentVariable(row.Level == 1 ? ExpLevel1Flag : ExpLevel2Flag);
            }
            if (string.IsNullOrWhiteSpace(template) || connection.Cn115KeyMaterial is not { Length: 334 })
            {
                return null;
            }
            byte[] body;
            try
            {
                body = Convert.FromHexString(template);
            }
            catch (FormatException)
            {
                return null;
            }
            if (body.Length != 96)
            {
                return null;
            }
            body[0] = row.Level;
            BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(1), row.Experience);
            return GamePacketCn115.Seal(0, 37, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 37, body, encrypt: true));
        }
    }

    /// <summary>
    /// Renders the compiled token stream back into the indented .stk text the module parses.
    /// The PVF decoder's conventions are kept: labels on their own line, quoted strings in
    /// backticks, pooled strings as {8=`text`}. Nesting is resolved like the pre-existing ScriptDocumentBuilder:
    /// only labels that have a matching close label are containers, so unclosed tags stay leaves.
    /// </summary>
    internal static class HostScripts
    {
        public static PvfScript ToPvfScript(PvfContentRecord record)
        {
            var tokens = new List<(int Kind, string Text)>(record.Tokens.GetArrayLength());
            foreach (var token in record.Tokens.EnumerateArray())
            {
                int kind = token[0].GetInt32();
                var value = token[1];
                string text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
                tokens.Add((kind, text));
            }

            var containers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (kind, text) in tokens)
            {
                if (kind == 3 && text.StartsWith("[/", StringComparison.Ordinal))
                {
                    containers.Add("[" + text[2..].TrimEnd(']') + "]");
                }
            }

            var builder = new StringBuilder();
            int depth = 0;
            int valueIndent = 1;
            var values = new List<string>();

            void FlushValues()
            {
                if (values.Count == 0)
                {
                    return;
                }
                builder.Append('\t', valueIndent).Append(string.Join('\t', values)).Append('\n');
                values.Clear();
            }

            foreach (var (kind, text) in tokens)
            {
                if (kind == 3)
                {
                    FlushValues();
                    if (text.StartsWith("[/", StringComparison.Ordinal))
                    {
                        depth = Math.Max(0, depth - 1);
                        valueIndent = depth + 1;
                        continue;
                    }
                    string tag = text.StartsWith('[') ? text : "[" + text + "]";
                    builder.Append('\t', depth).Append(tag).Append('\n');
                    if (containers.Contains(tag))
                    {
                        depth++;
                        valueIndent = depth;
                    }
                    else
                    {
                        valueIndent = depth + 1;
                    }
                    continue;
                }
                switch (kind)
                {
                    case 0:
                    case 2:
                        values.Add(text);
                        break;
                    case 5:
                        values.Add("{5=``}");
                        break;
                    case 6:
                        values.Add("`" + text + "`");
                        break;
                    case 7:
                        values.Add("{7=``}");
                        break;
                    case 8:
                    case 10:
                        values.Add("{" + kind.ToString(CultureInfo.InvariantCulture) + "=`" + text + "`}");
                        break;
                }
            }
            FlushValues();
            return PvfScript.Parse(record.Path, builder.ToString());
        }
    }
}
