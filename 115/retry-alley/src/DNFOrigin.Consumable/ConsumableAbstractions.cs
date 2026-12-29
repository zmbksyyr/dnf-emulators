namespace DNFOrigin.Consumable;

/// <summary>Resolves an item id to its .stk script. The server adapter is not wired in this module on purpose.</summary>
public interface IStackableCatalog
{
    bool TryGet(uint itemId, out PvfScript script);
}

/// <summary>Dictionary backed catalog. Used by the offline tests; a server adapter can wrap Cn115 delivery the same way.</summary>
public sealed class DictionaryStackableCatalog : IStackableCatalog
{
    private readonly Dictionary<uint, PvfScript> _scripts = new();

    public DictionaryStackableCatalog Add(uint itemId, PvfScript script)
    {
        _scripts[itemId] = script;
        return this;
    }

    public bool TryGet(uint itemId, out PvfScript script) => _scripts.TryGetValue(itemId, out script!);

    public int Count => _scripts.Count;
}

/// <summary>Injectable randomness so weight selection is reproducible in tests.</summary>
public interface IRandomSource
{
    long NextInt64(long exclusiveMax);
}

public sealed class SeededRandomSource : IRandomSource
{
    private readonly Random _random;

    public SeededRandomSource(int seed) => _random = new Random(seed);

    public long NextInt64(long exclusiveMax) => exclusiveMax <= 0 ? 0 : _random.NextInt64(exclusiveMax);
}

public sealed class ConsumableLedgerException : Exception
{
    public ConsumableLedgerException(string message) : base(message)
    {
    }
}

/// <summary>
/// Transaction + idempotency boundary. One call to <see cref="Begin"/> must be closed by
/// either <see cref="Complete"/> or <see cref="Rollback"/>; a rollback must restore every
/// consume/grant made under the same key.
/// </summary>
public interface IConsumableLedger
{
    bool TryReplay(string key, out ConsumableOutcome outcome);

    void Begin(string key, ConsumableUseRequest request);

    void Consume(string key, ConsumableUseRequest request, int count);

    void Grant(string key, ConsumableUseRequest request, ItemGrant grant);

    void Complete(string key, ConsumableOutcome outcome, bool consumed);

    void Rollback(string key);

    int Stock(long characterId, GrantTarget target, uint itemId);
}

/// <summary>Optional host capability: additional materials join the same source/grant transaction.</summary>
public interface IConsumableMaterialLedger
{
    void ReserveMaterials(string key, ConsumableUseRequest request, IReadOnlyList<UpgradeCostLine> materials);
}

/// <summary>In-memory ledger with snapshot rollback, replay cache and a grant failure hook.</summary>
public sealed class InMemoryConsumableLedger : IConsumableLedger
{
    private sealed class Open
    {
        public int Consumed;
        public ConsumableUseRequest Request = null!;
        public readonly List<ItemGrant> Granted = new();
    }

    private readonly Dictionary<string, Open> _open = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConsumableOutcome> _done = new(StringComparer.Ordinal);
    private readonly Dictionary<(long Character, GrantTarget Target, uint Item), int> _stock = new();

    /// <summary>When set, the N-th grant (0 based) in any transaction throws after the consume.</summary>
    public int? FailOnGrantOrdinal { get; set; }

    public int Stock(long characterId, GrantTarget target, uint itemId) =>
        _stock.TryGetValue((characterId, target, itemId), out var value) ? value : 0;

    public void SetStock(long characterId, GrantTarget target, uint itemId, int count) =>
        _stock[(characterId, target, itemId)] = count;

    public bool TryReplay(string key, out ConsumableOutcome outcome) => _done.TryGetValue(key, out outcome!);

    public void Begin(string key, ConsumableUseRequest request)
    {
        if (_open.ContainsKey(key))
        {
            throw new ConsumableLedgerException($"transaction already open: {key}");
        }
        _open[key] = new Open { Request = request };
    }

    public void Consume(string key, ConsumableUseRequest request, int count)
    {
        var open = Require(key);
        var key2 = (request.CharacterId, GrantTarget.Stackable, request.ItemId);
        var have = _stock.TryGetValue(key2, out var value) ? value : 0;
        if (have < count)
        {
            throw new ConsumableLedgerException($"not enough stock for {request.ItemId}: have {have}, need {count}");
        }
        _stock[key2] = have - count;
        open.Consumed += count;
    }

    public void Grant(string key, ConsumableUseRequest request, ItemGrant grant)
    {
        var open = Require(key);
        var ordinal = open.Granted.Count;
        if (FailOnGrantOrdinal.HasValue && FailOnGrantOrdinal.Value == ordinal)
        {
            throw new ConsumableLedgerException($"injected grant failure at ordinal {ordinal}");
        }
        var key2 = (request.CharacterId, grant.Target, grant.ItemId);
        _stock[key2] = (_stock.TryGetValue(key2, out var value) ? value : 0) + grant.Count;
        open.Granted.Add(grant);
    }

    public void Complete(string key, ConsumableOutcome outcome, bool consumed)
    {
        if (!_open.TryGetValue(key, out var open))
        {
            throw new ConsumableLedgerException($"no open transaction: {key}");
        }
        _open.Remove(key);
        _done[key] = outcome with { Consumed = consumed, Replayed = false };
    }

    public void Rollback(string key)
    {
        if (!_open.TryGetValue(key, out var open))
        {
            return;
        }
        _open.Remove(key);
        if (open.Consumed != 0)
        {
            var key2 = (open.Request.CharacterId, GrantTarget.Stackable, open.Request.ItemId);
            _stock[key2] = (_stock.TryGetValue(key2, out var value) ? value : 0) + open.Consumed;
        }
        foreach (var grant in open.Granted)
        {
            var key3 = (open.Request.CharacterId, grant.Target, grant.ItemId);
            var left = (_stock.TryGetValue(key3, out var value) ? value : 0) - grant.Count;
            _stock[key3] = left <= 0 ? 0 : left;
        }
    }

    private Open Require(string key) =>
        _open.TryGetValue(key, out var open) ? open : throw new ConsumableLedgerException($"no open transaction: {key}");
}
