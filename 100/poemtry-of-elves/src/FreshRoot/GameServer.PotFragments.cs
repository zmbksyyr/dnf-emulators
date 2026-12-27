using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

internal static class PotFragments
{
    public const long Item = 490026290;
    public const int Limit = 40;
    public const string Counter = "d/pot-fragments";
    // The event documents a chance per monster, but not its exact rate.
    public const int ChancePercent = 15;
}

public sealed partial class CharStore
{
    internal CharRow? PickPotFragment(CharRow row, uint dungeon, DateTimeOffset now)
    {
        if (!Packets.SeasonRecommended(row, dungeon)) return null;
        var state = GetSeason(row.AccountId);
        state.Reset(now);
        if (!state.Take(PotFragments.Counter, PotFragments.Limit)) return null;
        var inventory = GetInventory(row);
        if (!BladeSongGrant(inventory, PotFragments.Item, 1, new(), GetExpansionExtraSlots(row))) return null;
        // Inventory and daily account counter share the same conditional commit.
        return SaveSeason(row, state, inventory);
    }
}

public sealed partial class GameServer
{
    private byte[] GroundDeathWithPot(GameSession s, ushort actor, ushort owner, List<DungeonGroundDrop> drops)
    {
        RollPotFragment(s, actor, drops, Random.Shared.Next(100), DateTimeOffset.UtcNow);
        return Packets.GroundDeath(actor, owner, drops);
    }

    private void RollPotFragment(GameSession s, ushort actor, List<DungeonGroundDrop> drops, int roll, DateTimeOffset now)
    {
        if (roll >= PotFragments.ChancePercent || s.Selected == null || s.Account != s.Selected.AccountId ||
            !Packets.SeasonRecommended(s.Selected, s.DungeonId) ||
            !TryGetRoomMonsterFor(s, actor, out uint code, out _, out byte special) ||
            code is 0 or 56718 || special == 1 || Packets.IsExtendedFriend(s.MapId, actor) ||
            Packets.IsStoryExtra(s.MapId, actor)) return;

        var state = _store.GetSeason(s.Account);
        int used = state.Day == CharStore.FatigueDay(now) ? state.Counts.GetValueOrDefault(PotFragments.Counter) : 0;
        int pending = s.GroundDrops.Values.Count(d => d.Map == s.MapId && !d.Picked && d.Item == PotFragments.Item);
        if (used + pending >= PotFragments.Limit) return;

        uint key;
        do { key = 400000u + (uint)++s.GroundDropCounter; } while (s.GroundDrops.ContainsKey(key));
        ushort scene = s.StoryParty?.NextScene() ?? (ushort)(1999 + s.GroundDropCounter % 60000);
        var drop = new DungeonGroundDrop(key, scene, PotFragments.Item, 1, s.MapId);
        s.GroundDrops.Add(key, drop);
        drops.Add(drop);
    }
}
