// Raid (团本) framework, S4 only.
//
// Opcode numbers come from DNF_V34.1.6.0_Opcodes_cmd.csv /
// _Opcodes_noti.csv (CREATE_RAID=665, LEAVE_RAID=666,
// START_RAID=667, RAID_MONSTER_HP=696, noti 591 RAID_LIST,
// noti 588 RAID_STATE, noti 596 START_RAID, noti 602
// RAID_RESULT, noti 635 RAID_MONSTER_HP). The CSVs name the
// opcodes but define NO body layouts, and no raid packet appears
// in any capture (game-19-10/11/12, cap-game24: 0 raid frames),
// so every raid reply body in this file is a minimal provisional
// shape -- see RaidPackets. A real S4 client test must confirm
// (or correct) each one.
//
// The .md's "Raid 1554/1767" line refers to later-version flat
// opcodes outside the classic enum, not to S4 V34.1.6.0; the CSV
// numbers above win.
//
// Boss id rule (user direction 2026-11-20): Boss 先用已验证的怪
// 物 ID 当占位（75025），真 Boss ID 留待从 PVF/抓包提取，注释
// 写明“未从源码取 ID”。The Boss template below is the
// already-verified tutorial monster id from game-19-10 room 2,
// NOT taken from the Codex S4 tree (37.8 decompiled lineage --
// the user forbade referencing it for anything but main quest
// and skills). Boss HP is a server-side stand-in like
// CombatService.MonsterMaxHp (the client owns the real stats).

using DnfServer.Game.Dungeon;

namespace DnfServer.Game.Raid;

// One raid definition (static data, not per-group state).
public sealed record RaidDefinition(
    int Id,
    uint MapId,
    int MinLevel,
    int MinMembers,
    int MaxMembers,
    uint BossTemplateId,
    ushort BossEntityId,
    byte BossLevel,
    int BossMaxHp);

public static class RaidCatalog
{
    // First raid (placeholder content): map 76040 is unused by any
    // measured room (tutorial uses 76020/76021, cap16 uses 76121+),
    // so it cannot collide with the normal dungeon table.
    // MinLevel 80 and MaxMembers 20 are placeholders pending PVF
    // data (20 = the classic Anton raid size; the client enforces
    // its own requirement, the server gate is a stand-in).
    // MinMembers 1 = solo entry for now -- 待接组队: the Party
    // system has not landed yet; raise to 4 once Party exists and
    // require the group to be a party.
    public static readonly RaidDefinition FirstRaid = new(
        Id: 1,
        MapId: 76040,
        MinLevel: 80,
        MinMembers: 1,
        MaxMembers: 20,
        BossTemplateId: 75025,
        BossEntityId: 1,
        BossLevel: 100,
        BossMaxHp: 1000);

    // The Boss actor for StartMap: same record shape as the 75025
    // monster in RoomActors room 2 (ActorType 0, Team 100), only
    // the level is raised to the raid's level.
    public static StartMapActor BossActor(RaidDefinition raid) =>
        new(0, 0, raid.BossEntityId, raid.BossTemplateId, raid.BossLevel,
            0, 0, 0, 0, 100, 0);

    // Reward cards (step 1): after the Boss dies the group gets 4
    // cards to flip; the client picks one and its item goes to the
    // bag. Card items are the first 4 of the 6 already-verified
    // starter equipment ids (101010912/10400/14400/12400/18400/
    // 16400) -- no new item data, and no id taken from the Codex
    // S4 tree (37.8 decompiled lineage). Which card holds which
    // item is fixed for now (no random shuffle); the real flip
    // animation / multi-reward rules are later steps.
    public static readonly IReadOnlyList<uint> RewardCardItemIds =
        new uint[] { 101010912, 10400, 14400, 12400 };
}

// Minimal provisional bodies for raid replies. Every layout here
// is a guess (no capture, no doc defines one); each is marked
// where it is used, and a real S4 client test must confirm it.
public static class RaidPackets
{
    // noti 591 RAID_LIST: [u32 count][u32 groupId] * count.
    // 8B for a single raid group.
    public static byte[] RaidListBody(int groupId)
    {
        var body = new byte[8];
        BitConverter.GetBytes(1u).CopyTo(body, 0);
        BitConverter.GetBytes((uint)groupId).CopyTo(body, 4);
        return body;
    }

    // noti 591 RAID_LIST, empty (no raids).
    public static byte[] RaidListEmptyBody() => BitConverter.GetBytes(0u);

    // noti 588 RAID_STATE: 1B state (0 = waiting, 1 = started,
    // 2 = finished). Provisional.
    public static byte[] RaidStateBody(byte state) => new[] { state };

    // noti 596 START_RAID: 1B {1}. Provisional.
    public static byte[] StartRaidBody() => new byte[] { 1 };

    // noti 602 RAID_RESULT: 1B {1} = cleared. Provisional.
    public static byte[] RaidResultBody() => new byte[] { 1 };

    // noti 635 RAID_MONSTER_HP: [u32 hp][u32 maxHp]. Provisional.
    public static byte[] RaidMonsterHpBody(int hp, int maxHp)
    {
        var body = new byte[8];
        BitConverter.GetBytes((uint)Math.Max(0, hp)).CopyTo(body, 0);
        BitConverter.GetBytes((uint)maxHp).CopyTo(body, 4);
        return body;
    }

    // noti 601 RAID_REWARD_LIST: [u32 count][u32 itemId LE] * count.
    // 20B for the 4 reward cards. DESIGNED -- no raid frame in any
    // capture defines this layout; a real S4 client test must
    // confirm whether the client shows the flip cards from it.
    public static byte[] RaidRewardListBody(IReadOnlyList<uint> cardItemIds)
    {
        var body = new byte[4 + 4 * cardItemIds.Count];
        BitConverter.GetBytes((uint)cardItemIds.Count).CopyTo(body, 0);
        for (int i = 0; i < cardItemIds.Count; i++)
            BitConverter.GetBytes(cardItemIds[i]).CopyTo(body, 4 + 4 * i);
        return body;
    }

    // C2S op661 SELECT_RAID_REWARD_CARD parse: 4B [u32 cardIndex
    // LE] (0-based into the offered cards). Longer bodies are
    // accepted, extra bytes ignored (the real client may carry
    // extra fields); shorter than 4B is rejected.
    public static bool TryParseSelectRewardCard(byte[] body, out uint cardIndex)
    {
        cardIndex = 0;
        if (body.Length < 4)
            return false;
        cardIndex = BitConverter.ToUInt32(body, 0);
        return true;
    }

    // op661 SELECT_RAID_REWARD_CARD ack (same-opcode ack, the
    // op29/op80 precedent -- the noti CSV defines no separate
    // pick-result noti): 8B [u8 result=1 ok][u8 cardIndex]
    // [u16 0][u32 itemId LE]. DESIGNED, same caveat as above.
    public static byte[] RaidRewardPickAckBody(byte cardIndex, uint itemId)
    {
        var body = new byte[8];
        body[0] = 1;
        body[1] = cardIndex;
        BitConverter.GetBytes(itemId).CopyTo(body, 4);
        return body;
    }
}
