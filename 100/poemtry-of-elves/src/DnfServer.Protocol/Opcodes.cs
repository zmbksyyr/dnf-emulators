// Opcode numbers for the DNF100 (37.8) game protocol.
// Values are fixed by the client; they come from measured captures
// (HF pcapng, server-side captures) and the client's own message table.

namespace DnfServer.Protocol;

public static class Opcodes
{
    public const ushort LoginHello = 1;          // op1  login handshake
    public const ushort GetUserInfo = 2;         // op2  user info (subtypes 0..6)
    public const ushort Disconnect = 3;          // op3  client disconnect / menu
    public const ushort CharacterSelect = 4;     // op4  select character (2B body: slot u16) -> enter town
    public const ushort SelectCharacter = 8;     // op8  roster admission (body ff ff 02)
    public const ushort EnterTown = 9;           // op9  town entry notice
    public const ushort Roster = 24;             // op24 town roster
    public const ushort TownInfo = 23;           // op23 town entry
    public const ushort SceneComplete = 124;     // op124 scene complete
    public const ushort TownReady = 120;         // op120 town ready
    public const ushort TownLoading = 1140;      // op1140 town loading
    public const ushort SetUserArea = 36;        // op36 C2S SET_USER_AREA (S4 CSV cmd 36), 21B, town phase (game-19-10 9fea80c7 seq47); log only, no S2C reply. NOT "move/walk" -- no parseable position in it (single sample; [5:7]=205/[7:9]=380 are unconfirmed candidate coords, not parsed).
    public const ushort Fatigue = 36;            // op36 S2C FATIGUE (S4 CSV noti 36): 16B type 0 ([2:4]=fatigue u16, 156=full in all 3 samples) or 8B type 1 ([0]=01). Trigger unknown; builder in MovementPackets, not wired yet.
    public const ushort UseSkill = 38;           // op38 C2S USE_SKILL (S4 CSV cmd 38), 15B ([1:3]=skill id u16: 25/4/11/14 in game-19-10); log only, no S2C reply.
    public const ushort DieMonster = 38;         // op38 S2C DIE_MONSTER (S4 CSV noti 38), 172B type 0 (game-19-10 seq100/seq93, ~5 frames after room-2 StartMap). NOT a movement echo. Builder in MovementPackets, not wired yet (no combat).
    public const ushort Chat = 42;               // op42 chat
    public const ushort AdventureGroup = 1395;   // op1395 adventure group / profile request (NOT StartMap)
    public const ushort EnterSelectDungeon = 15; // op15 C2S enter dungeon selection (4B body: area u32)
    public const ushort DungeonSelectInfo = 27;  // op27 S2C dungeon selection info (reply to op15)
    public const ushort SelectDungeon = 16;      // op16 C2S select dungeon (21B body: dungeonId u32 + difficulty u8)
    public const ushort StartMap = 29;           // op29 S2C StartMap: load a dungeon room
    public const ushort EnterRoom = 30;          // op30 S2C room-entry complete (noti FINISH_LOADING per S4 CSV): 16B all zeros, type 0, once per room after StartMap (game-19-10 idx 86/91/92/97). C2S op30 (= INCREASE_STATUS) never observed.
    public const ushort FinishLoading = 37;      // op37 C2S finish loading (8B, all zeros, town phase idx 32/39/42/48; no reply in 37.8). S2C op37 is a different packet: noti EXP, 16B type 1, [0]=01 (game-19-10 idx 85/90/91/96).
    public const ushort MoveMap = 45;            // op45 C2S move between dungeon rooms
    public const ushort DungeonProgress = 143;   // op143: C2S 6B (00 <flag> 00 00 00 01, flag 30/36, town phase; S4 cmd = CHANGE_TUTORIAL_FLAG; log only) and S2C 16B type 1 [0]=01 (once per room after StartMap, game-19-10 idx 84/90/96)
    public const ushort DprotoCallback = 1270;   // op1270 C2S DPROTO_CALLBACK (0B body): client sync ping, 59x in game-19-10; drains one queued room notice (op143/op37/op30) while in a dungeon
    public const ushort Sync1715 = 1715;         // op1715 C2S dispatch opcode (17B body): client sync ping, 59x; same queue drain as op1270
    public const ushort State1930 = 1930;        // op1930 C2S dispatch opcode (96-212B): client state/movement sync; log only, NO reply -- proven by game-19-10 (17 op1930s in session 9fea80c7 -> 0 S2C op38). Body is a 22B fixed prefix + opaque high-entropy blob; no position decodable (see MovementPackets).
    public const ushort GetChannelList = 1554;   // op1554 channel list request
    public const ushort ChannelList = 1554;      // op1554 channel list reply (1-byte body)
    public const ushort VersionCheck = 1256;     // op1256 version check
    public const ushort Cera = 53;               // op53 cera / points
    public const ushort UserSettings = 376;      // op376 user settings
    public const ushort QuestFlags = 342;        // op342 quest flags
    public const ushort TownPhase = 1367;        // op1367 town id
    public const ushort AppearanceSync = 1929;   // op1929 artifact avatar upgrade gauge
}
