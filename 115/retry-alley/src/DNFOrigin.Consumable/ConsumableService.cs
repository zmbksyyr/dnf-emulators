using System.Globalization;

namespace DNFOrigin.Consumable;

/// <summary>
/// Strategy table driven handler for the C2S (1,44) "use stackable" request.
/// Nothing here throws at the caller: every failure is a <see cref="ConsumableOutcome"/> with a stable reason code.
/// </summary>
public sealed class ConsumableService
{
    private readonly IStackableCatalog _catalog;
    private readonly IConsumableLedger _ledger;
    private readonly IRandomSource _random;
    private readonly ConsumableOptions _options;
    private readonly TimeProvider _clock;
    private readonly Dictionary<string, (SelectionPlan Plan, ConsumableUseRequest Request)> _pending = new(StringComparer.Ordinal);

    public ConsumableService(
        IStackableCatalog catalog,
        IConsumableLedger ledger,
        IRandomSource random,
        ConsumableOptions options,
        TimeProvider? clock = null)
    {
        _catalog = catalog;
        _ledger = ledger;
        _random = random;
        _options = options;
        _clock = clock ?? TimeProvider.System;
    }

    public ConsumableTypeRow? Describe(uint itemId) =>
        _catalog.TryGet(itemId, out var script) && ConsumableTypeTable.TryGet(script.TypeValue(), out var row) ? row : null;

    public ConsumableOutcome Use(ConsumableUseRequest request)
    {
        if (_ledger.TryReplay(request.IdempotencyKey, out var replay))
        {
            return replay with { Replayed = true };
        }
        if (!_catalog.TryGet(request.ItemId, out var script))
        {
            return Reject(ConsumableStrategy.Unknown, "(missing)", ConsumableReasons.ConfigMissing, $"item={request.ItemId}", "no script registered");
        }

        var type = script.TypeValue() ?? "(none)";
        ConsumableTypeTable.TryGet(type, out var row);
        var strategy = row?.Strategy ?? ConsumableStrategy.Unknown;

        // Level/job/place/expiry only gate strategies that actually act on the item.
        // A rune or a recipe is refused by the matrix, not by its [usable job] list.
        if (strategy is ConsumableStrategy.Grant or ConsumableStrategy.Selection
            or ConsumableStrategy.ConsumeOnly or ConsumableStrategy.ClientSide)
        {
            var guard = CheckGuards(script, request);
            if (guard is not null)
            {
                return Reject(strategy, type, guard.Value.Reason, guard.Value.Evidence, guard.Value.Detail);
            }
        }

        // Dedicated branch: the eight enchant/gem/card/ticket/effect families. They are answered before the
        // matrix switch because the matrix can only say "reject", while four of them are either fully
        // servable (client effect / weighted box) or need a structured hold with the target spelled out.
        if (_options.EnableEnchantGem && !script.Has("[equipment amplify reinforcement ticket]")
            && EnchantGemFamilies.Classify(script) != EnchantGemFamily.None)
        {
            return UseEnchantGem(script, request);
        }

        // Dedicated branch: the ten strengthen/amplify/recipe/creature families. They are answered before
        // the matrix switch because the matrix only knows "reject" for the cube/recipe types and would
        // under-grant the two-block boosters (one block per category instead of every block).
        if (_options.EnableUpgradeFamily && UpgradeFamilies.Classify(script) != UpgradeFamily.None)
        {
            return UseUpgrade(script, request);
        }

        // Dedicated branch: [etc] amplification tickets are not boosters and do not grant anything.
        if (script.Has("[equipment amplify reinforcement ticket]"))
        {
            return UseAmplifyTicket(script, request, type);
        }

        if (row is null)
        {
            return Reject(ConsumableStrategy.Unknown, type, ConsumableReasons.UnknownType, $"{script.Path}:1", "type absent from the 79 row matrix");
        }

        return row.Strategy switch
        {
            ConsumableStrategy.Grant => UseGrant(script, request, row),
            ConsumableStrategy.Selection => UseSelection(script, request, row),
            ConsumableStrategy.ConsumeOnly => UseAcknowledge(script, request, row, ConsumableReasons.ConsumeOnly),
            ConsumableStrategy.ClientSide => UseAcknowledge(script, request, row, ConsumableReasons.ClientSide),
            ConsumableStrategy.Reject => UseReject(row, script),
            _ => UseUnknown(row, script),
        };
    }

    private ConsumableOutcome UseGrant(PvfScript script, ConsumableUseRequest request, ConsumableTypeRow row)
    {
        var enabled = row.Parser switch
        {
            ConsumableGrantParser.BoosterInfo => _options.EnableBoosterGrant,
            ConsumableGrantParser.GroupedBox => _options.EnableBoosterGrant,
            ConsumableGrantParser.Package => _options.EnablePackageGrant,
            ConsumableGrantParser.LegacyBox => _options.EnableLegacyBox,
            _ => false,
        };
        if (!enabled)
        {
            return Reject(ConsumableStrategy.Grant, row.Type, ConsumableReasons.FeatureDisabled, $"{row.EvidencePath}:{row.EvidenceLine}", $"parser {row.Parser} disabled by rollout switch");
        }

        IReadOnlyList<ItemGrant> grants;
        string evidence;
        try
        {
            switch (row.Parser)
            {
                case ConsumableGrantParser.BoosterInfo:
                {
                    var info = BoosterInfoParser.Parse(script);
                    grants = BoosterInfoParser.Roll(info, _random, _options.BoosterMode);
                    evidence = $"{script.Path}:{info.Line}";
                    break;
                }
                case ConsumableGrantParser.GroupedBox:
                {
                    var info = GroupedBoxParser.Parse(script);
                    grants = BoosterInfoParser.Roll(info, _random, _options.BoosterMode);
                    evidence = $"{script.Path}:{info.Line}";
                    break;
                }
                case ConsumableGrantParser.Package:
                {
                    grants = PackageParser.Parse(script);
                    evidence = $"{script.Path}:{script.First("[package data]")!.Line}";
                    break;
                }
                case ConsumableGrantParser.LegacyBox:
                {
                    var info = LegacyBoxParser.Parse(script);
                    grants = BoosterInfoParser.Roll(info, _random, _options.BoosterMode);
                    evidence = $"{script.Path}:{info.Line}";
                    break;
                }
                default:
                    return Reject(ConsumableStrategy.Grant, row.Type, ConsumableReasons.UnknownStructure, $"{row.EvidencePath}:{row.EvidenceLine}", "no parser bound to row");
            }
        }
        catch (ConsumableFormatException ex)
        {
            return Reject(ConsumableStrategy.Grant, row.Type, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message);
        }

        if (grants.Count == 0)
        {
            return Reject(ConsumableStrategy.Grant, row.Type, ConsumableReasons.EmptyBox, evidence, "parser produced no grants");
        }
        return Execute(request, ConsumableStrategy.Grant, row.Type, grants, evidence, unlimited: false);
    }

    private ConsumableOutcome UseSelection(PvfScript script, ConsumableUseRequest request, ConsumableTypeRow row)
    {
        if (!_options.EnableSelection)
        {
            return Reject(ConsumableStrategy.Selection, row.Type, ConsumableReasons.FeatureDisabled, $"{row.EvidencePath}:{row.EvidenceLine}", "DFO_CONSUMABLE_SELECTION is off");
        }
        SelectionPlan plan;
        try
        {
            plan = SelectionParser.Parse(script);
        }
        catch (ConsumableFormatException ex)
        {
            return Reject(ConsumableStrategy.Selection, row.Type, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message);
        }
        if (plan.Categories.Count == 0)
        {
            return Reject(ConsumableStrategy.Selection, row.Type, ConsumableReasons.EmptyBox, $"{script.Path}:{plan.Line}", "no candidate categories");
        }

        // Deliberately not consumed yet: the packet the client sends after the player picks a slot
        // has never been captured, so consuming here would lose the item if the reply never comes.
        var evidence = $"{script.Path}:{plan.Line}";
        _ledger.Begin(request.IdempotencyKey, request);
        var outcome = new ConsumableOutcome(ConsumableStatus.PendingSelection, ConsumableStrategy.Selection, row.Type,
            ConsumableReasons.PendingSelection, Array.Empty<ItemGrant>(), plan, null, evidence);
        _ledger.Complete(request.IdempotencyKey, outcome, consumed: false);
        _pending[request.IdempotencyKey] = (plan, request);
        return outcome;
    }

    /// <summary>
    /// Completes a pending selection. The reply packet is not known yet, so this is only reachable from
    /// server-side code or tests; when the packet is captured this becomes the handler entry point.
    /// </summary>
    public ConsumableOutcome Choose(string idempotencyKey, int categoryIndex, int candidateIndex)
    {
        if (!_pending.TryGetValue(idempotencyKey, out var pending))
        {
            return Reject(ConsumableStrategy.Selection, "(pending)", ConsumableReasons.BadSelection, "pending", "no pending selection for key");
        }
        var plan = pending.Plan;
        var category = plan.Categories.FirstOrDefault(c => c.Index == categoryIndex);
        if (category is null || candidateIndex < 0 || candidateIndex >= category.Candidates.Count)
        {
            return Reject(ConsumableStrategy.Selection, "(pending)", ConsumableReasons.BadSelection,
                $"{category?.Line ?? plan.Line}", $"category {categoryIndex} / candidate {candidateIndex} out of range");
        }
        var candidate = category.Candidates[candidateIndex];
        var applyRequest = pending.Request with { IdempotencyKey = idempotencyKey + ":apply" };
        var grant = new ItemGrant(category.Target, candidate.ItemId, candidate.Count, category.Bucket, candidate.Line);
        var outcome = Execute(applyRequest, ConsumableStrategy.Selection, pending.Request.ItemId.ToString(CultureInfo.InvariantCulture),
            new[] { grant }, $"{category.Bucket}:{candidate.Line}", unlimited: false, consumeItemId: pending.Request.ItemId);
        if (outcome.Status == ConsumableStatus.Applied)
        {
            _pending.Remove(idempotencyKey);
        }
        return outcome;
    }

    private ConsumableOutcome UseAcknowledge(PvfScript script, ConsumableUseRequest request, ConsumableTypeRow row, string reason)
    {
        if (!_options.EnableAcknowledge)
        {
            return Reject(row.Strategy, row.Type, ConsumableReasons.FeatureDisabled, $"{row.EvidencePath}:{row.EvidenceLine}", "DFO_CONSUMABLE_ACK is off");
        }
        var unlimited = ConsumableTypeTable.IsUnlimitedType(row.Type) || script.Has("[unlimited waste]");
        var evidence = $"{script.Path}:{row.EvidenceLine}";
        return Execute(request, row.Strategy, row.Type, Array.Empty<ItemGrant>(), evidence, unlimited);
    }

    private ConsumableOutcome UseReject(ConsumableTypeRow row, PvfScript script)
    {
        var reason = row.Reject switch
        {
            ConsumableRejectCode.ItemNotUsable => ConsumableReasons.ItemNotUsable,
            ConsumableRejectCode.RequiresTarget => ConsumableReasons.RequiresTarget,
            ConsumableRejectCode.RequiresQuestService => ConsumableReasons.RequiresQuestService,
            _ => ConsumableReasons.UnknownStructure,
        };
        return Reject(ConsumableStrategy.Reject, row.Type, reason, $"{row.EvidencePath}:{row.EvidenceLine}", $"matrix code {row.Reject}");
    }

    private ConsumableOutcome UseUnknown(ConsumableTypeRow row, PvfScript script)
    {
        var reason = row.Reject == ConsumableRejectCode.RequiresQuestService
            ? ConsumableReasons.RequiresQuestService
            : ConsumableReasons.UnknownStructure;
        return Reject(ConsumableStrategy.Unknown, row.Type, reason, $"{row.EvidencePath}:{row.EvidenceLine}", row.Note);
    }

    /// <summary>
    /// op-44 for the eight enchant/gem families. Two of them commit here (client effect acknowledge,
    /// weighted box grant); the rest hold with nothing consumed and the missing channel named in Detail.
    /// </summary>
    private ConsumableOutcome UseEnchantGem(PvfScript script, ConsumableUseRequest request)
    {
        var type = script.TypeValue() ?? "(none)";
        EnchantGemDecision decision;
        try
        {
            decision = EnchantGemFamilies.Decide(script, _random);
        }
        catch (ConsumableFormatException ex)
        {
            return Reject(ConsumableStrategy.Unknown, type, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message);
        }

        switch (decision.Status)
        {
            case ConsumableStatus.Applied:
                return Execute(request, decision.Strategy, type, decision.Grants, decision.Evidence, decision.Unlimited,
                    detail: decision.Detail);

            case ConsumableStatus.PendingTarget:
            case ConsumableStatus.PendingCost:
            {
                // Hold, exactly like PendingSelection: nothing is consumed and the store is not touched,
                // so the item stays in the bag and the original request can be retried later.
                _ledger.Begin(request.IdempotencyKey, request);
                var held = new ConsumableOutcome(decision.Status, decision.Strategy, type, decision.Reason,
                    Array.Empty<ItemGrant>(), null, null, decision.Evidence, Detail: decision.Detail);
                _ledger.Complete(request.IdempotencyKey, held, consumed: false);
                return held;
            }

            default:
                return new ConsumableOutcome(ConsumableStatus.Rejected, decision.Strategy, type, decision.Reason,
                    Array.Empty<ItemGrant>(), null, null, decision.Evidence, Detail: decision.Detail);
        }
    }

    /// <summary>
    /// op-44 for the ten strengthen/amplify/recipe/creature families. Three of them commit here
    /// ([aeterna recipe], cost-free [dungeon and life booster] / [booster item crafting]); the cube
    /// families hold with nothing consumed because the target slot travels with the UI packet, and the
    /// two types that carry no amount at all ([creature expitem], [dungeon and life recipe]) fail closed.
    /// </summary>
    private ConsumableOutcome UseUpgrade(PvfScript script, ConsumableUseRequest request)
    {
        var type = script.TypeValue() ?? "(none)";
        UpgradeDecision decision;
        try
        {
            decision = UpgradeFamilies.Decide(script, _random, _ledger is IConsumableMaterialLedger);
        }
        catch (ConsumableFormatException ex)
        {
            return Reject(ConsumableStrategy.Unknown, type, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message);
        }

        // The matrix may classify a cube as Reject (so CheckGuards never ran); the guards still apply
        // to every family that would actually consume the item.
        if (decision.Status is ConsumableStatus.Applied or ConsumableStatus.PendingTarget or ConsumableStatus.PendingCost)
        {
            var guard = CheckGuards(script, request);
            if (guard is not null)
            {
                return Reject(decision.Strategy, type, guard.Value.Reason, guard.Value.Evidence, guard.Value.Detail);
            }
        }

        switch (decision.Status)
        {
            case ConsumableStatus.Applied:
                return Execute(request, decision.Strategy, type, decision.Grants, decision.Evidence, decision.Unlimited,
                    materials: decision.Plan.Cost);

            case ConsumableStatus.PendingTarget:
            case ConsumableStatus.PendingCost:
            {
                _ledger.Begin(request.IdempotencyKey, request);
                var held = new ConsumableOutcome(decision.Status, decision.Strategy, type, decision.Reason,
                    Array.Empty<ItemGrant>(), null, null, decision.Evidence, Detail: decision.Detail);
                _ledger.Complete(request.IdempotencyKey, held, consumed: false);
                return held;
            }

            default:
                return new ConsumableOutcome(ConsumableStatus.Rejected, decision.Strategy, type, decision.Reason,
                    Array.Empty<ItemGrant>(), null, null, decision.Evidence, Detail: decision.Detail);
        }
    }

    private ConsumableOutcome UseAmplifyTicket(PvfScript script, ConsumableUseRequest request, string type)
    {
        AmplifyTicketPlan plan;
        try
        {
            plan = AmplifyTicketParser.Parse(script);
        }
        catch (ConsumableFormatException ex)
        {
            return Reject(ConsumableStrategy.ConsumeOnly, type, ConsumableReasons.UnknownStructure, $"{ex.Path}:{ex.Line}", ex.Message);
        }
        // Effect not proven: the ticket needs a target equipment before anything is consumed.
        return new ConsumableOutcome(ConsumableStatus.PendingTarget, ConsumableStrategy.ConsumeOnly, type,
            ConsumableReasons.PendingTarget, Array.Empty<ItemGrant>(), null, plan, $"{script.Path}:{plan.Line}",
            Detail: "target equipment required; effect unverified");
    }

    private ConsumableOutcome Execute(
        ConsumableUseRequest request,
        ConsumableStrategy strategy,
        string type,
        IReadOnlyList<ItemGrant> grants,
        string evidence,
        bool unlimited,
        uint? consumeItemId = null,
        string detail = "",
        IReadOnlyList<UpgradeCostLine>? materials = null)
    {
        var key = request.IdempotencyKey;
        _ledger.Begin(key, request);
        try
        {
            var consumed = false;
            if (!unlimited)
            {
                var actual = consumeItemId.HasValue ? request with { ItemId = consumeItemId.Value } : request;
                _ledger.Consume(key, actual, 1);
                consumed = true;
            }
            if (materials is { Count: > 0 })
            {
                if (_ledger is not IConsumableMaterialLedger materialLedger)
                    throw new ConsumableLedgerException("atomic material debit unavailable");
                materialLedger.ReserveMaterials(key, request, materials);
            }
            foreach (var grant in grants)
            {
                _ledger.Grant(key, request, grant);
            }
            var reason = strategy switch
            {
                ConsumableStrategy.Grant => ConsumableReasons.Applied,
                ConsumableStrategy.ClientSide => ConsumableReasons.ClientSide,
                _ => ConsumableReasons.ConsumeOnly,
            };
            var outcome = new ConsumableOutcome(ConsumableStatus.Applied, strategy, type, reason, grants, null, null, evidence, Detail: detail) { Consumed = consumed };
            _ledger.Complete(key, outcome, consumed);
            return outcome;
        }
        catch (ConsumableLedgerException ex)
        {
            _ledger.Rollback(key);
            return new ConsumableOutcome(ConsumableStatus.Failed, strategy, type, ConsumableReasons.GrantFailed,
                Array.Empty<ItemGrant>(), null, null, evidence, Detail: ex.Message);
        }
    }

    private (string Reason, string Evidence, string Detail)? CheckGuards(PvfScript script, ConsumableUseRequest request)
    {
        if (request.Count != 1)
        {
            return (ConsumableReasons.BadCount, $"{script.Path}:1", $"count {request.Count}");
        }
        var minLevel = script.Int("[minimum level]") ?? 0;
        if (request.CharacterLevel < minLevel)
        {
            return (ConsumableReasons.LevelTooLow, $"{script.Path}:{script.First("[minimum level]")!.Line}", $"level {request.CharacterLevel} < {minLevel}");
        }
        var jobs = script.Tokens("[usable job]").Select(t => t.Trim('`')).Where(t => t.StartsWith('[')).ToArray();
        if (jobs.Length > 0 && !jobs.Contains("[all]") && !jobs.Contains(request.Job))
        {
            return (ConsumableReasons.JobForbidden, $"{script.Path}:{script.First("[usable job]")!.Line}", $"job {request.Job} not in [{string.Join(',', jobs)}]");
        }
        var places = script.Tokens("[action usable place]").Select(t => t.Trim('`')).Where(t => t.StartsWith('[')).ToArray();
        if (places.Length > 0 && !places.Contains(request.Place))
        {
            return (ConsumableReasons.WrongPlace, $"{script.Path}:{script.First("[action usable place]")!.Line}", $"place {request.Place} not in [{string.Join(',', places)}]");
        }
        if (!_options.IgnoreExpiration)
        {
            var expirySection = script.First("[expiration date]");
            var token = expirySection?.Tokens().FirstOrDefault()?.Trim('`');
            if (expirySection is not null && token is not null
                && DateTime.TryParse(token, CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry)
                && expiry < _clock.GetLocalNow().DateTime)
            {
                return (ConsumableReasons.Expired, $"{script.Path}:{expirySection.Line}", $"expired {expiry:yyyy-MM-dd HH:mm}");
            }
        }
        return null;
    }

    private static ConsumableOutcome Reject(ConsumableStrategy strategy, string type, string reason, string evidence, string detail) =>
        new(ConsumableStatus.Rejected, strategy, type, reason, Array.Empty<ItemGrant>(), null, null, evidence, Detail: detail);
}
