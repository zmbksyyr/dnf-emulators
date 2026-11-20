// Drop table + ground item record. S4 only.
//
// Design basis: the S4 CSV opcode names ONLY (noti 40 DROP_ITEM,
// cmd 43 GET_ITEM, noti 39 GET_ITEM, noti 14 UPDATE_ITEM_LIST).
// No capture and no 37.8 source defines the body layouts, so the
// layouts in DropPackets are designed from first principles and
// marked UNVERIFIED -- a real S4 client test is the final judge.
//
// Drop rules here are placeholders (task scope: gold + starter
// equipment only): gold always drops, equipment drops 50% per kill
// from the already-verified starter equipment ids. Real rates and
// tables come from the PVF drop data, which is not read yet.

namespace DnfServer.Game.Items;

// One item lying on the ground in the current dungeon room.
// GroundId is server-assigned, per session, from 1 -- it is the
// handle the client sends back in C2S op43 GET_ITEM to pick it up.
public sealed record GroundItem(uint GroundId, uint ItemId, uint Count, uint MonsterKind);

public static class DropTable
{
    // Gold is stored as inventory item 0 (no separate gold column --
    // see CharacterStore.AddInventoryItem; avoids a schema migration
    // on existing DBs). A gold drop always happens on a kill.
    public const uint GoldItemId = 0;

    // Starter equipment ids, already verified to resolve in the
    // client (character-create / fashion work): the same 6 ids the
    // default / created character wears.
    public static readonly uint[] StarterEquipmentIds =
        { 101010912, 10400, 14400, 12400, 18400, 16400 };

    // Gold per kill, deterministic per monster kind (placeholder:
    // real amounts come from the PVF drop tables). Range 10..50.
    public static uint GoldForKind(uint monsterKind) => 10 + monsterKind % 41;

    // Equipment drop: 50% per kill, one random starter-equipment id.
    // Deterministic per ground id (top byte of a Knuth hash spread),
    // so tests are stable; a real random roll belongs here once drop
    // rates are calibrated from PVF data.
    public static uint? EquipmentForGroundId(uint groundId)
    {
        uint roll = (groundId * 2654435761u) >> 24; // 0..255
        if (roll >= 128)
            return null; // 50%: no equipment this kill
        return StarterEquipmentIds[(int)((groundId * 7) % (uint)StarterEquipmentIds.Length)];
    }
}
