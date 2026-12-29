using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn110OrdinaryClock
{
    private readonly long started = Stopwatch.GetTimestamp();
    internal Cn110OrdinaryTime? Result { get; private set; }

    internal static Cn110OrdinaryClock? Start(QuestAdventureState run)
    {
        var p = run.Profile;
        return p.Ordinary && !p.IsPractice && !p.IsTrainingRoom && !p.IsBoostUpTraining &&
            !p.IsOdyssey && !p.IsWeiyang && p.Tournament == null && run.LegacyHell == null &&
            run.Wisdom == null && run.Abyss == null && run.Subjugation == null ? new() : null;
    }

    internal void Finish(byte difficulty) =>
        Result ??= new(difficulty, Math.Clamp((long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1, int.MaxValue));
}

public sealed partial class Cn115Inventory
{
    // A ground stack can fill the bag and spill into the quick bar in the same commit.
    // N39 should point at the first real bag destination even if only the quick slot was topped up.
    internal static short? GroundDestination(Cn115StackGrantPlanner.Plan plan, short first, short last)
    {
        var addresses = plan.Updates.Select(u => u.Before.Address).Concat(plan.NewItems.Select(d => d.Address)).ToArray();
        return addresses.Where(a => a.Space == 0 && a.Slot >= first && a.Slot <= last)
            .Concat(addresses).Select(a => (short?)a.Slot).FirstOrDefault();
    }

    internal async Task RefreshPickup(GameConnectionState c, CharacterRecord character,
        GroundPickup? pickup, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !c.Session.Owns(stamp)) return;
        if (pickup is { Plan: var plan } && plan.Updates.Length + plan.NewItems.Length is > 0 and <= 8)
        {
            var changes = plan.Updates.Select(u => (u.Before.Address, u.After, Instance: (long?)u.Before.Instance))
                .Concat(plan.NewItems.Select(d => (d.Address, d.State, Instance: (long?)null))).ToArray();
            bool Simple(ItemAddress address) => address.Space == 0 &&
                (address.Slot >= options.ShopConsumableFirstSlot && address.Slot <= options.ShopConsumableLastSlot ||
                 address.Slot >= options.ShopMaterialFirstSlot && address.Slot <= options.ShopMaterialLastSlot ||
                 address.Slot is >= Cn115StackableSlots.ExpertMaterialFirst and <= Cn115StackableSlots.ExpertMaterialLast ||
                 address.Slot is >= Cn115StackableSlots.QuickFirst and <= Cn115StackableSlots.QuickLast);
            if (changes.All(change => Simple(change.Item1) && change.Item2.Length == 212))
            {
                var items = Items(character).ToDictionary(i => i.Address);
                if (changes.All(change => items.TryGetValue(change.Item1, out var item) &&
                    (change.Instance == null || item.Instance == change.Instance) &&
                    Rule(item.Item) == null && item.Sockets.Length == 0 && item.Auxiliary.Length == 0 &&
                    item.Fusion is not { Length: > 0 } && item.AvatarSuffix == 0 && item.State.AsSpan().SequenceEqual(change.Item2)))
                {
                    foreach (var (address, state, _) in changes)
                    {
                        if (!c.Session.Owns(stamp)) return;
                        var body = WeiyangCraftCn115.Update(address.Space, address.Slot, state);
                        await c.Sink.SendAsync(GamePacketCn115.Seal(0, 14,
                            Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, 14, body, true)), "CN115 ground stack", ct);
                    }
                    return;
                }
            }
        }
        if (c.Session.Owns(stamp)) await SendBagsAsync(c, character, ct);
    }
}
