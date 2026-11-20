// Abyss dungeon (S4 "hell party" / 地狱派对), first step: entrance +
// rooms + drops. S4 only.
//
// What "abyss" is here, from the S4 CSVs only (no capture, no
// decompiled source -- user rule: except main quest and skills, do
// NOT reference the 37.8 source tree; the Codex S4 tree is the same
// decompiled lineage, so no monster IDs are taken from it either):
//   cmd 1043 VERY_DIFFICULT_HELL_PARTY -- the client selecting
//     hell-party mode in the dungeon-select UI.
//   cmd 317 SELECT_ULTIMATE_DIFFICULTY -- a separate "ultimate"
//     difficulty; NOT wired here (out of scope for step 1).
//   noti 679 HELL_PARTY_MONSTER_INFO, noti 782 HELL_PARTY_CLEAR,
//     noti 207 HELLPARTY_VALUE, noti 1073 HELL_PARTY_BOOSTER_GAGE,
//     noti 1180 FRIENDSHIP_HELL_PARTY_INFO -- hell-party
//     notifications. Their bodies are undefined in the CSV and in
//     Protocol.md and no capture of them exists, so only the opcode
//     constants are recorded (see S4Opcodes); none are sent yet.
//   The dungeon entry itself reuses the existing flow: op15
//   (ENTER_SELECT_DUNGEON) -> noti 27 -> op16 (SELECT_DUNGEON,
//   [0:4] dungeonId u32, [4] difficulty u8) -> noti 29 StartMap.
//   Hell mode is selected two ways (either triggers abyss):
//     (a) the client sent cmd 1043 first (HellPartySelected flag), or
//     (b) op16's difficulty byte is 4 (hell).
//   The difficulty ladder (0 normal / 1 adventure / 2 warrior /
//   3 king / 4 hell) is the standard DNF ladder and the op16
//   handler already documents difficulty as u8 <= 4, but which
//   value the real S4 client sends for hell is UNVERIFIED -- a
//   real-client test must confirm it (the log records the
//   difficulty byte on every op16).
//
// Entrance condition: level 100 ("100级以后的深渊", user
// 2026-11-20). A lower-level character that asks for hell mode
// gets no reply (the router logs the gate); the client stays in
// town.
//
// Rooms: 3 rooms, grids (0,0)/(1,0)/(2,0), maps 76030/76031/76032
// (unused map ids, next to the tutorial dungeon's 76020/76021).
// Monsters use ONLY the three template IDs verified from
// game-19-10 (75025/16700/16702), with their Level byte raised to
// 100 -- no high-level hell-party monster template IDs are taken
// from any source tree (user rule above). Real hell-party monster
// template IDs must be extracted from Script.pvf / a real S4
// capture and replace the placeholder rows below; the rows are
// marked PLACEHOLDER so a later pass can find them.
//
// Drops: when a monster dies in abyss mode, one epic-drop roll is
// made (EpicDropChance, placeholder 10%). On a hit the session's
// AbyssEpicDrops counter increments and the DIE_MONSTER tailCount
// carries the cumulative drop count (the capture reads [163] as a
// drop count -- guess, unproven, same as the kill count in [0]).
// The hit is ALSO turned into a real ground item: the router's drop
// loop (HandleUseSkill) asks DropService for one noti 40 per hit
// entity (see GameSession.EpicDropEntities), so the epic item can
// be picked up with C2S op43 and lands in the bag like any other
// drop. The epic item ids below are PLACEHOLDERS -- the 6
// already-verified starter equipment ids, because no real S4 epic
// item id is known yet; replace the table with the Script.pvf
// epic equipment index when drop-table calibration lands.
// The chance is a settable static so tests can force drops
// (Program.cs overrides it from the DNF_ABYSS_EPIC_CHANCE env
// var); default is the placeholder 10%.

namespace DnfServer.Game.Dungeon;

public static class AbyssDungeon
{
    // Minimum character level to enter the abyss ("100级以后的深渊").
    public const byte MinLevel = 100;

    // op16 difficulty byte value that means hell/abyss mode.
    // ASSUMPTION (see header): standard DNF ladder, unverified
    // against the real S4 client.
    public const byte HellDifficulty = 4;

    // Abyss room maps (unused ids next to the tutorial 76020/76021).
    public const uint Room1MapId = 76030;
    public const uint Room2MapId = 76031;
    public const uint Room3MapId = 76032;

    // Stand-in HP for an abyss-room monster. Placeholder: 2 hits
    // from a Lv.1 skill-25 cast (120 dmg). Real HP comes from PVF
    // monster stats later.
    public const int MonsterMaxHp = 240;

    // Placeholder epic-drop chance per monster kill (10%).
    // Overridden from the DNF_ABYSS_EPIC_CHANCE env var at startup
    // (see Program.cs) for tests/calibration.
    public const double EpicDropChanceDefault = 0.10;
    public static double EpicDropChance { get; set; } = EpicDropChanceDefault;

    // Epic item table (PLACEHOLDER): the 6 already-verified starter
    // equipment ids (DropTable.StarterEquipmentIds). No real S4 epic
    // item id is known yet -- replace this table with the Script.pvf
    // epic equipment index when drop-table calibration lands. Until
    // then an "epic" drop is a starter item the client can already
    // resolve; the drop SIGNAL (noti 40 + pickup + bag) is what this
    // step proves, not the item identity.
    public static readonly uint[] EpicItemIds = DnfServer.Game.Items.DropTable.StarterEquipmentIds;

    // Deterministic pick by epic ordinal (1-based, the value of
    // AbyssEpicDrops at roll time): rotate through the table so a
    // test can predict exactly which item each hit grants.
    public static uint EpicItemForDrop(int epicOrdinal) =>
        EpicItemIds[(epicOrdinal - 1) % EpicItemIds.Length];

    public static bool IsAbyssMap(uint mapId) =>
        mapId is Room1MapId or Room2MapId or Room3MapId;

    // One epic-drop roll per monster killed in abyss mode.
    public static bool RollEpicDrop() =>
        Random.Shared.NextDouble() < EpicDropChance;

    // (gridX, gridY) -> (mapId, actors). Same shape as
    // RoomActors.TryGetRoom; unknown grids return false.
    public static bool TryGetRoom(byte gridX, byte gridY, out uint mapId, out IReadOnlyList<StartMapActor> actors)
    {
        if (gridX == 0 && gridY == 0)
        {
            mapId = Room1MapId;
            actors = new[]
            {
                // PLACEHOLDER rows: verified template IDs only
                // (75025/16700/16702, game-19-10), Level raised to
                // 100. Real hell-party monster template IDs are NOT
                // taken from any source tree -- extract from
                // Script.pvf / a real S4 capture and replace these.
                new StartMapActor(0, 0, 1, 75025, 100, 0, 0, 0, 0, 100, 0),
                new StartMapActor(0, 0, 2, 16700, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 1, 3, 16702, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 0, 4, 75025, 100, 0, 0, 0, 0, 100, 0),
            };
            return true;
        }
        if (gridX == 1 && gridY == 0)
        {
            mapId = Room2MapId;
            actors = new[]
            {
                // PLACEHOLDER rows (see room 1).
                new StartMapActor(0, 0, 1, 75025, 100, 0, 0, 0, 0, 100, 0),
                new StartMapActor(0, 0, 2, 16700, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 1, 3, 16702, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 0, 4, 75025, 100, 0, 0, 0, 0, 100, 0),
                new StartMapActor(0, 0, 5, 16700, 100, 5, 0, 0, 0, 0, 0),
            };
            return true;
        }
        if (gridX == 2 && gridY == 0)
        {
            mapId = Room3MapId;
            actors = new[]
            {
                // PLACEHOLDER rows (see room 1).
                new StartMapActor(0, 0, 1, 75025, 100, 0, 0, 0, 0, 100, 0),
                new StartMapActor(0, 0, 2, 16700, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 1, 3, 16702, 100, 5, 0, 0, 0, 0, 0),
                new StartMapActor(0, 0, 4, 75025, 100, 0, 0, 0, 0, 100, 0),
                new StartMapActor(0, 1, 5, 16702, 100, 5, 0, 0, 0, 0, 0),
            };
            return true;
        }
        mapId = 0;
        actors = Array.Empty<StartMapActor>();
        return false;
    }
}
