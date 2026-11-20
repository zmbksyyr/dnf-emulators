// Item drops: roll on monster death, pickup on C2S op43. S4 only.
//
// Drop rules are placeholders (see DropTable): gold always drops,
// equipment drops 50% per kill from the verified starter ids.
// Bodies are designed, not captured (see DropPackets) -- a real S4
// client test is the final judge on every layout here.
//
// DieMonster tailCount is left at 0 (CombatService builds it):
// the capture's tailCount 4/2 reads as a drop count, but the drops
// are rolled in the router after UseSkill returns, when the
// DieMonster replies are already built. Wiring the real drop count
// into DieMonster needs UseSkill to return the killed kinds first;
// that refactor belongs to the combat line, not this one.

using DnfServer.Game;
using DnfServer.Game.Dungeon;
using DnfServer.Game.Items;
using DnfServer.Protocol;
using DnfServer.Protocol.S4;

namespace DnfServer.Infrastructure;

public sealed class DropService
{
    private readonly CharacterStore _characters;

    public DropService(CharacterStore characters)
    {
        _characters = characters;
    }

    // Roll drops for one monster death. Always gold; maybe one
    // equipment piece (DropTable). Returns noti 40 DROP_ITEM replies
    // (one per drop), in ground-id order. Ground ids are per-session,
    // assigned in kill order, never reused.
    public IReadOnlyList<GameReply> RollForKill(GameSession session, uint monsterKind)
    {
        var replies = new List<GameReply>();
        uint goldId = session.NextGroundId++;
        uint gold = DropTable.GoldForKind(monsterKind);
        session.GroundItems[goldId] = new GroundItem(goldId, DropTable.GoldItemId, gold, monsterKind);
        replies.Add(new GameReply(S4Opcodes.DropItemNoti, 0,
            DropPackets.DropItem(goldId, DropTable.GoldItemId, gold)));
        Console.WriteLine($"[s4] session={session.Id} drop: monster {monsterKind} -> gold {gold} (ground {goldId})");
        uint? equip = DropTable.EquipmentForGroundId(goldId);
        if (equip.HasValue)
        {
            uint equipId = session.NextGroundId++;
            session.GroundItems[equipId] = new GroundItem(equipId, equip.Value, 1, monsterKind);
            replies.Add(new GameReply(S4Opcodes.DropItemNoti, 0,
                DropPackets.DropItem(equipId, equip.Value, 1)));
            Console.WriteLine($"[s4] session={session.Id} drop: monster {monsterKind} -> item {equip.Value} (ground {equipId})");
        }
        return replies;
    }

    // Grant one abyss epic drop as a ground item (noti 40). Called
    // from the router's drop loop for each entity CombatService
    // recorded in GameSession.EpicDropEntities (epicOrdinal is the
    // 1-based ordinal from that record). The item comes from the
    // abyss epic table (AbyssDungeon.EpicItemForDrop -- placeholder
    // starter ids until PVF epic data lands); count is always 1.
    // The ground item is a normal GroundItem afterwards, so C2S
    // op43 pickup and the noti 39 + noti 14 replies work exactly
    // like a normal equipment drop.
    public IReadOnlyList<GameReply> GrantEpicDrop(GameSession session, int epicOrdinal)
    {
        uint itemId = AbyssDungeon.EpicItemForDrop(epicOrdinal);
        uint groundId = session.NextGroundId++;
        session.GroundItems[groundId] = new GroundItem(groundId, itemId, 1, 0);
        Console.WriteLine($"[s4] session={session.Id} drop: abyss epic ordinal {epicOrdinal} -> item {itemId} (ground {groundId})");
        return new[]
        {
            new GameReply(S4Opcodes.DropItemNoti, 0,
                DropPackets.DropItem(groundId, itemId, 1)),
        };
    }

    // Pick up one ground item (C2S op43 GET_ITEM, body = groundId).
    // On success: remove it from the room, grant it to the
    // character's inventory (gold = item 0), reply noti 39 GET_ITEM
    // (ack) + noti 14 UPDATE_ITEM_LIST (bag refresh). On any failure
    // (no character, not in a dungeon, unknown ground id): log only,
    // no reply -- pickup is fire-and-forget like op38, and a stale
    // ground id (already picked up, or from another room) must not
    // disconnect the client.
    public IReadOnlyList<GameReply> Pickup(GameSession session, uint groundId)
    {
        Character? character = session.SelectedCharacter;
        if (character == null)
        {
            Console.WriteLine($"[s4] session={session.Id} op43 get-item {groundId}: no character selected; ignored");
            return Array.Empty<GameReply>();
        }
        if (!session.InDungeon)
        {
            Console.WriteLine($"[s4] session={session.Id} op43 get-item {groundId}: not in a dungeon; ignored");
            return Array.Empty<GameReply>();
        }
        if (!session.GroundItems.TryGetValue(groundId, out GroundItem? item))
        {
            Console.WriteLine($"[s4] session={session.Id} op43 get-item {groundId}: unknown ground id (picked up already or another room); ignored");
            return Array.Empty<GameReply>();
        }
        session.GroundItems.Remove(groundId);
        _characters.AddInventoryItem(character.Id, item.ItemId, (int)item.Count);
        uint gold = _characters.GetGold(character.Id);
        IReadOnlyList<(uint ItemId, uint Count)> items = _characters.GetInventory(character.Id);
        Console.WriteLine($"[s4] session={session.Id} op43 get-item {groundId}: char '{character.Name}' picked up item {item.ItemId} x{item.Count} (gold now {gold}, bag rows {items.Count})");
        return new[]
        {
            new GameReply(S4Opcodes.GetItemNoti, 0,
                DropPackets.GetItemAck(groundId, item.ItemId, item.Count)),
            new GameReply(S4Opcodes.UpdateItemList, 0,
                DropPackets.UpdateItemList(gold, items)),
        };
    }
}
