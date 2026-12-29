#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

/// <summary>R43 isolated, in-process inventory reservation ledger. No DB/packet hookup.</summary>
public sealed class Cn110R43ItemReservations
{
    private readonly object gate = new();
    private readonly Dictionary<(long owner, int item), int> balances = new();
    private readonly Dictionary<string, Reservation> receipts = new(StringComparer.Ordinal);
    private sealed record Reservation(long Owner, int Item, int Amount, bool Committed);
    public void LoadAuthoritativeBalance(long owner, int item, int amount)
    {
        if (owner <= 0 || item <= 0 || amount < 0) throw new ArgumentOutOfRangeException();
        lock (gate)
        {
            if (Outstanding(owner, item)) throw new InvalidOperationException("Outstanding reservation");
            balances[(owner, item)] = amount;
        }
    }
    public int Available(long owner, int item)
    {
        lock (gate) return AvailableCore(owner, item);
    }
    private bool Outstanding(long owner, int item)
    {
        foreach (var r in receipts.Values) if (!r.Committed && r.Owner == owner && r.Item == item) return true;
        return false;
    }
    private int AvailableCore(long owner, int item)
    {
        int value = balances.TryGetValue((owner, item), out var b) ? b : 0;
        foreach (var r in receipts.Values)
            if (!r.Committed && r.Owner == owner && r.Item == item) value -= r.Amount;
        return value;
    }
    public bool TryReserve(string? request, long owner, int item, int amount, bool catalogValid, bool authorized)
    {
        if (string.IsNullOrWhiteSpace(request) || request.Length > 128 || owner <= 0 || item <= 0
            || amount <= 0 || !catalogValid || !authorized) return false;
        lock (gate)
        {
            if (receipts.TryGetValue(request, out var old))
                return !old.Committed && old.Owner == owner && old.Item == item && old.Amount == amount;
            if (AvailableCore(owner, item) < amount) return false;
            receipts.Add(request, new Reservation(owner, item, amount, false));
            return true;
        }
    }
    public bool TryCommit(string? request, long owner)
    {
        if (request is null) return false;
        lock (gate)
        {
            if (!receipts.TryGetValue(request, out var r) || r.Owner != owner || r.Committed) return false;
            var key = (r.Owner, r.Item);
            if (!balances.TryGetValue(key, out int current) || current < r.Amount) return false;
            balances[key] = current - r.Amount;
            receipts[request] = r with { Committed = true };
            return true;
        }
    }
    public bool TryCancel(string? request, long owner)
    {
        if (request is null) return false;
        lock (gate)
        {
            if (!receipts.TryGetValue(request, out var r) || r.Owner != owner || r.Committed) return false;
            return receipts.Remove(request);
        }
    }
}
/// <summary>R43 deterministic raid model for snapshot/recovery and one-time final rewards. Not a raid runtime.</summary>
public sealed class Cn110R43RaidSession
{
    private readonly object gate = new();
    private bool holdingOrb;
    private bool claimed;
    private long deadline;
    private int meter;
    public Cn110R43RaidSession(long storedDeadline, int savedMeter, bool savedClaimed = false)
    {
        if (storedDeadline < 0 || savedMeter < 0 || savedMeter > 10000) throw new ArgumentOutOfRangeException();
        deadline = storedDeadline; meter = savedMeter; claimed = savedClaimed;
    }
    public (long deadline, int meter, bool claimed) Snapshot()
    {
        lock (gate) return (deadline, meter, claimed);
    }
    public bool TryBeginWeather(long now, long duration)
    {
        lock (gate)
        {
            if (deadline != 0 || now < 0 || duration <= 0 || now > long.MaxValue - duration) return false;
            deadline = now + duration; return true;
        }
    }
    public bool TryPickOrb(bool sceneValid, bool orbExists)
    {
        lock (gate)
        {
            if (!sceneValid || !orbExists || holdingOrb || claimed) return false;
            holdingOrb = true; return true;
        }
    }
    public bool TryCastOrb(bool nativeAction, bool targetValid)
    {
        lock (gate)
        {
            if (!holdingOrb || !nativeAction || !targetValid) return false;
            holdingOrb = false; return true;
        }
    }
    public bool TryAddPenalty(int delta)
    {
        lock (gate)
        {
            if (claimed || delta < 0) return false;
            meter = (int)Math.Min(10000L, (long)meter + delta);
            return true;
        }
    }
    public bool TryMarkClear(bool verifiedClear, bool resultCommitted, bool hardModeTitleEligible)
    {
        lock (gate)
        {
            if (!verifiedClear || !resultCommitted || claimed) return false;
            claimed = true;
            return true;
        }
    }
}

/// <summary>R43 owner-scoped companion presence and invitation deduplication; no puppet VM or live packet integration.</summary>
public sealed class Cn110R43CompanionRoster
{
    private readonly object gate = new();
    private readonly Dictionary<(long owner,long guest), (int scene, bool pending, bool joined)> members = new();
    public bool TrySpawn(long owner, long guest, int scene, bool inSameAccount, bool sceneReady)
    {
        if (owner <= 0 || guest <= 0 || owner == guest || scene <= 0 || !inSameAccount || !sceneReady) return false;
        lock (gate)
        {
            if (members.ContainsKey((owner,guest))) return false;
            members[(owner, guest)] = (scene, false, false); return true;
        }
    }
    public bool TryInvite(long owner, long guest, bool ownerOnline, bool availableSlot)
    {
        lock (gate)
        {
            var key = (owner,guest);
            if (!ownerOnline || !availableSlot || !members.TryGetValue(key,out var m) || m.pending || m.joined) return false;
            members[key] = (m.scene, true, false); return true;
        }
    }
    public bool TryAccept(long owner, long guest, bool guestReady)
    {
        lock (gate)
        {
            var key = (owner,guest);
            if (!guestReady || !members.TryGetValue(key,out var m) || !m.pending || m.joined) return false;
            members[key] = (m.scene,false,true); return true;
        }
    }
    public bool TryFollow(long owner, long guest, int nextScene, bool ownerPresent, bool sceneReady)
    {
        lock (gate)
        {
            var key = (owner,guest);
            if (nextScene <= 0 || !ownerPresent || !sceneReady || !members.TryGetValue(key,out var m) || !m.joined) return false;
            members[key]=(nextScene,false,true); return true;
        }
    }
    public bool Remove(long owner, long guest) { lock(gate) return members.Remove((owner,guest)); }
}

/// <summary>R43 in-process seller inventory transaction coordinator; settlement and money transfers require external transactions.</summary>
public sealed class Cn110R43StallLedger
{
    private readonly object gate = new();
    private readonly Dictionary<(long seller,int item), (int stock, int price)> shelves = new();
    private readonly HashSet<string> committed = new(StringComparer.Ordinal);
    public bool TryList(long seller, int item, int stock, int price, bool mapAllowed, bool modEnabled)
    {
        if (seller <= 0 || item <= 0 || stock < 0 || price <= 0 || !mapAllowed || !modEnabled) return false;
        lock(gate) { shelves[(seller,item)] = (stock,price); return true; }
    }
    public bool TryPurchase(string? request, long seller, long buyer, int item, int count,
                            int buyerBalance, bool authorized, out int remainingBalance)
    {
        remainingBalance = buyerBalance;
        if (string.IsNullOrWhiteSpace(request) || request.Length > 128 || seller <= 0 || buyer <= 0
            || seller == buyer || item <= 0 || count <= 0 || buyerBalance < 0 || !authorized) return false;
        lock(gate)
        {
            if (committed.Contains(request) || !shelves.TryGetValue((seller,item),out var shelf) || shelf.stock < count) return false;
            long price = (long)shelf.price * count;
            if (price > buyerBalance || price < 0) return false;
            // In-memory commit only. External currency/inventory transaction is NOT performed here.
            shelves[(seller,item)] = (shelf.stock-count,shelf.price);
            committed.Add(request);
            remainingBalance = (int)(buyerBalance-price);
            return true;
        }
    }
    public int Stock(long seller, int item)
    {
        lock(gate) return shelves.TryGetValue((seller,item),out var shelf) ? shelf.stock : 0;
    }
}
