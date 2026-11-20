// Opcode numbers for the DNF Season 4 client (DNF.exe V34.1.6.0).
// Verified against DNF_V34.1.6.0_Opcodes_cmd.csv (1338 rows) and
// DNF_V34.1.6.0_Opcodes_noti.csv (1220 rows).
//
// S4 differs from 37.8 in the C2S direction: GET_USERINFO is op8 here
// (37.8: op2), op2 is SET_UDP_IP_PORT, op120 is REQUEST_BLACKLIST
// (37.8: op120 is TownReady), and there is no op1367 TownPhase.
// S2C notification numbers largely match 37.8: noti 2=USERINFO,
// noti 23=USER_AREA, noti 24=AREA_USERS, noti 29=START_MAP,
// noti 124=ENTER_GAMEWORLD_COMPLETE -- so the 37.8 body builders
// (subtype-0/1/2, op23, op24, op29 StartMap 24B, op124) are reused,
// only the opcode numbers change. (.md's "START_MAP=noti 34" is wrong;
// the CSV says noti 29.)

namespace DnfServer.Protocol.S4;

public static class S4Opcodes
{
    // C2S commands (CmdPacketType enum).
    public const ushort Login = 1;               // LOGIN (body = 37.8 C2S op1)
    public const ushort SetUdpIpPort = 2;        // SET_UDP_IP_PORT
    public const ushort SelectCharacter = 4;     // SELECT_CHARACTER (2B body: slot u16)
    public const ushort CreateCharacter = 5;     // CREATE_CHARACTER (S4 body: [job u8][nameLen u32 LE][name][12B tail]; see Game/Characters/CreateCharacter)
    public const ushort CheckDoubleCharacterName = 693; // CHECK_DOUBLE_CHARACTER_NAME (C2S name check, CSV cmd 693; body [nameLen u32 LE][name], zero padding)
    public const ushort CheckCharacterName684 = 684;    // name check (C2S; the Codex S4 tree handles the check on 684, but the S4 CSV says cmd 684=REQ_HUMAN_CERTIFY / noti 684=PVP_CLEAR_COMBOMISSION_LIST -- the sources disagree, so both 693 and 684 are accepted and the reply echoes the request opcode; a real S4 client test will settle it)
    public const ushort GetUserInfo = 8;         // GET_USERINFO (subtype at body[12])
    public const ushort AcceptQuest = 31;        // ACCEPT_QUEST (4B: [u16 31][u16 questId LE]; same shape as 37.8, game-24 recv-0042)
    public const ushort GiveUpQuest = 32;        // GIVEUP_QUEST (4B shape inferred from op31, unproven)
    public const ushort SetQuestTrigger = 33;    // SET_QUEST_TRIGGER (body unknown; log only)
    public const ushort FinishQuest = 34;        // FINISH_QUEST (4B shape inferred from op31, unproven)
    public const ushort EnterSelectDungeon = 15; // ENTER_SELECT_DUNGEON
    public const ushort SelectDungeon = 16;      // SELECT_DUNGEON
    public const ushort VeryDifficultHellParty = 1043; // VERY_DIFFICULT_HELL_PARTY (C2S: client selects hell-party/abyss mode in the dungeon-select UI; CSV cmd 1043. Body layout undefined in the CSV and Protocol.md, no capture exists -- any length accepted, logged, sets HellPartySelected for the next op16; no reply is defined -- noti 679 HELL_PARTY_MONSTER_INFO is the candidate reply but its body is also undefined, so it is NOT sent; a real S4 client test must confirm whether the client waits for one)
    public const ushort FinishLoading = 37;      // FINISH_LOADING (-> noti 124)
    public const ushort MoveMap = 45;            // MOVE_MAP
    public const ushort BackToVillage = 132;     // BACK_2_VILLAGE (C2S return to town from a dungeon; CSV cmd 132; no op132 in any capture -- game-19-10/11/12 + cap-game24 all 0 hits, so body length is unknown and the live7 handler does not parse it; reply mirrors the op4 town entry sequence)
    public const ushort RequestBlacklist = 120;  // REQUEST_BLACKLIST (NOT TownReady)
    public const ushort ChannelList = 1554;      // OPCODE_1554, dispatch (prelogin)
    public const ushort ChangeTutorialFlag = 143; // CHANGE_TUTORIAL_FLAG (C2S 6B; log only)
    public const ushort IncreaseStatus = 30;     // INCREASE_STATUS (C2S; never observed; log only)
    public const ushort DprotoCallback = 1270;   // DPROTO_CALLBACK (C2S 0B sync ping)
    public const ushort Sync1715 = 1715;         // OPCODE_1715, dispatch (C2S 17B sync ping)
    public const ushort State1930 = 1930;        // OPCODE_1930, dispatch (C2S 96-212B state/movement sync; log only, NO reply -- game-19-10: 17 op1930s -> 0 S2C op38; body is a 22B fixed prefix + opaque blob, see MovementPackets)
    public const ushort SetUserArea = 36;        // SET_USER_AREA (C2S 21B; log only, no reply)
    public const ushort UseSkill = 38;           // USE_SKILL (C2S 15B, [1:3]=skill id; damage + DIE_MONSTER via CombatService)
    public const ushort BuySkill = 29;           // BUY_SKILL (C2S: [0]=page, [1]=count, 4B entries, context byte, folded-MD5 trailer; S2C ack op29, see SkillCatalog)
    public const ushort UpgradeItem = 80;        // UPGRADE_ITEM (C2S cmd 80; Kelly reinforcement +1..+15 -- body [u32 itemId LE], first-principles, UNVERIFIED; S2C ack op80 + noti 14, see EnhancementPackets. Failure at target +11..+15 shatters the item (result 3). op80 -> cipher index 10 XOR, so a 4B body is XOR-decrypted on receipt -- the client must send it XORed with the session key word)
    public const ushort InvestItemAmplifyOption = 205; // INVEST_ITEM_AMPLIFY_OPTION (C2S cmd 205; amplification +1..+10 -- body [u32 itemId LE], first-principles, UNVERIFIED; S2C ack op205 + noti 14, same 16B layout as op80, see EnhancementPackets. op205 -> cipher index 9, no algorithm assigned, so the body arrives as plaintext)
    public const ushort InstantReinforce = 562;  // REQUEST_INSTANT_REINFORCE (C2S cmd 562; log-only -- no body layout is defined for it in the CSV, Protocol.md or Protobuf.json (names only), so it is not wired; the raw bytes are logged for a future capture to settle)
    public const ushort RequestCharacSkillInfo = 485; // REQUEST_CHARAC_SKILL_INFO (C2S; log only for now -- noti 19 SKILLINFO body not built yet)
    public const ushort SetPartyInfo = 12;        // SET_PARTY_INFO (C2S; create party -- body layout undefined: no capture, no doc section; any length accepted, logged, ignored)
    public const ushort LeaveParty = 13;          // LEAVE_PARTY (C2S; leave party -- body layout undefined; any length accepted)
    public const ushort WalkoutPartyMember = 14;  // WALKOUT_PARTY_MEMBER (C2S; kick a member -- body [u32 targetCharacterId LE] at [0:4], first-principles; name fallback in PartyPackets)
    public const ushort EntryIntoParty = 706;     // ENTRY_INTO_PARTY (C2S; invite -- body [u32 targetCharacterId LE] at [0:4], first-principles; the leader initiates entry of a member, the invitee accepts with op707)
    public const ushort EntryIntoPartyFinish = 707; // ENTRY_INTO_PARTY_FINISH (C2S; accept invite -- body layout undefined; any length accepted)

    // Shop (商城), S4 only (CSV cmd/noti rows; bodies per
    // CashShopPackets). C2S: op63 CERA is 0B (HF/game-24: type 1,
    // sent during town entry); op64 BUY_CERASHOP_ITEM is 8B designed
    // ([u32 itemId LE][u32 count LE], XTEA-encrypted on the wire --
    // op64 -> cipher index 8); op363 CASH_INVENTORY and op876
    // CHECK_SHOP_ENTRANCE are 0B (index 13 / 8, both passthrough).
    // op65/361/362/716 are log-only (no defined behavior yet):
    // GEN_CERATICKET, REFUND_CERA_ITEM, PICKUP_CERA_ITEM (items go
    // straight to the bag, so there is nothing to pick up from a
    // cash inventory), SHOP_PURCHASE_COUNT. op252
    // BUY_CERASHOP_LIMIT_ITEM is wired in step 2 (same buy flow as
    // op64, incl. the per-character limit check).
    public const ushort Cera = 63;                // CERA (C2S 0B -> noti 53 balance)
    public const ushort BuyCerashopItem = 64;     // BUY_CERASHOP_ITEM (C2S 8B -> noti 53 + noti 14 + noti 316)
    public const ushort GenCeraticket = 65;       // GEN_CERATICKET (C2S; log only)
    public const ushort BuyCerashopLimitItem = 252; // BUY_CERASHOP_LIMIT_ITEM (C2S 8B, same buy flow as op64 incl. limit check -- step 2; op252 -> cipher index 0 XTEA key[0:16])
    public const ushort RefundCeraItem = 361;     // REFUND_CERA_ITEM (C2S; log only)
    public const ushort PickupCeraItem = 362;     // PICKUP_CERA_ITEM (C2S; log only -- items go straight to the bag)
    public const ushort CashInventory = 363;      // CASH_INVENTORY (C2S -> noti 316 purchase history)
    public const ushort ShopPurchaseCount = 716;  // SHOP_PURCHASE_COUNT (C2S; log only)
    public const ushort CheckShopEntrance = 876;  // CHECK_SHOP_ENTRANCE (C2S 0B -> opcode-876 catalog reply)

    // Raid (团本) framework, S4 only (CSV cmd/noti rows; body
    // layouts are NOT defined in the CSVs and no raid packet
    // appears in any capture, so all raid reply bodies in this
    // codebase are minimal provisional shapes -- see Raid.cs /
    // the raid handlers in S4GamePacketRouter. The .md's "Raid
    // 1554/1767" line refers to later-version flat opcodes outside
    // the classic enum; the CSV numbers below are the S4 V34.1.6.0
    // mapping and win on disagreements.
    public const ushort CreateRaid = 665;   // CREATE_RAID (C2S cmd 665)
    public const ushort LeaveRaid = 666;    // LEAVE_RAID (C2S cmd 666)
    public const ushort StartRaid = 667;    // START_RAID (C2S cmd 667)
    public const ushort RaidMonsterHp = 696; // RAID_MONSTER_HP (C2S cmd 696)
    public const ushort SelectRaidRewardCard = 661; // SELECT_RAID_REWARD_CARD (C2S cmd 661; pick a reward card after the Boss dies -- body [u32 cardIndex LE], 4B plaintext: 661 % 14 = 3 (Twofish, 16B block), a 4B body is not block-aligned so it passes through as plaintext, same precedent as op43/op31)
    public const ushort GetItem = 43;            // GET_ITEM (C2S pickup request, CSV cmd 43; body [u32 groundId LE], 4B plaintext -- not CAST-128 block-aligned; see DropPackets)

    // S2C notifications (NotiPacketType enum).
    public const ushort ChannelInfo = 1;              // CHANNELINFO
    public const ushort UserInfo = 2;                 // USERINFO (subtypes 0/1/2)
    public const ushort PartyInfo = 9;                // PARTY_INFO (S2C noti; member list / party panel -- body layout is first-principles, UNVERIFIED: [u8 count][per member: u32 charId LE, u8 level, u8 job, u8 grow, u32 nameLen LE, name GBK]; see PartyPackets)
    public const ushort EntryPartyWait = 658;         // ENTRY_PARTY_WAIT (S2C noti; invite pending, to the invitee -- body [u32 leaderCharId LE][u32 nameLen LE][name GBK], first-principles, UNVERIFIED)
    public const ushort EntryIntoPartyFinishNoti = 659; // ENTRY_INTO_PARTY_FINISH (S2C noti; member joined -- body [u32 joinedCharId LE], first-principles, UNVERIFIED)
    public const ushort ItemList = 13;                // ITEM_LIST (noti 13; full inventory list -- body not built yet)
    public const ushort UpdateItemList = 14;          // UPDATE_ITEM_LIST (noti 14; inventory refresh after pickup, see DropPackets)
    public const ushort GetItemNoti = 39;             // GET_ITEM (noti 39; pickup ack, see DropPackets)
    public const ushort DropItemNoti = 40;            // DROP_ITEM (noti 40; ground item spawn, see DropPackets)
    public const ushort AcceptableQuestList = 21;     // ACCEPTABLE_QUEST_LIST (same body as 37.8 op21: [u32 protobufLen][protobuf field2=level, field4=packed quest ids])
    public const ushort UserArea = 23;                // USER_AREA (town enter)
    public const ushort AreaUsers = 24;               // AREA_USERS (town roster)
    public const ushort EnterSelectDungeonNoti = 27;  // ENTER_SELECT_DUNGEON (reply to op15)
    public const ushort StartMap = 29;                // START_MAP (dungeon room)
    public const ushort FinishLoadingNoti = 30;       // FINISH_LOADING (16B all zeros, type 0; once per room after StartMap)
    public const ushort Fatigue = 36;                 // FATIGUE (16B type 0, [2:4]=fatigue u16, 156=full; or 8B type 1, [0]=01; builder in MovementPackets, not wired yet)
    public const ushort DieMonster = 38;              // DIE_MONSTER (172B type 0; builder in MovementPackets, not wired yet -- no combat)
    public const ushort ExpNoti = 37;                 // EXP (16B type 1, [0]=01; once per room after StartMap)
    public const ushort DeathTowerMapNoti = 143;      // START_DEATH_TOWER_MAP (16B type 1, [0]=01; once per room after StartMap -- 37.8 body reused, S4 acceptance unconfirmed)
    public const ushort EnterGameworldComplete = 124; // ENTER_GAMEWORLD_COMPLETE
    public const ushort CeraNoti = 53;                // CERA (noti 53, 16B CAPTURED: [0]=01, [1:5]=cera u32 LE; sent during town entry after noti 23)
    public const ushort CashInventoryNoti = 316;      // CASH_INVENTORY (noti 316, designed: [u32 count LE][per purchase: u32 itemId LE][u32 count LE][u32 priceCera LE])
    public const ushort CashShopPurchaseLimitInfo = 706; // CASH_SHOP_PURCHASE_LIMIT_INFO (noti 706, DECODED: [0]=01, [1]=count, entries [nameLen][3 zeros][name][56x i32(-100)][28 zeros]; see CashShopPackets -- WIRED in step 2: HandleUserInfo appends it to the op8 roster reply, slot values = per-character purchased counts. Same number as C2S ENTRY_INTO_PARTY (706): different direction, like op38 USE_SKILL / DIE_MONSTER)
    public const ushort CerashopBonusItem = 828;      // CERASHOP_BONUS_ITEM (noti 828; not sent yet)
    public const ushort HellPartyValue = 207;         // HELLPARTY_VALUE (noti; body undefined in CSV/Protocol.md, no capture -- constant only, not sent yet)
    public const ushort HellPartyMonsterInfo = 679;   // HELL_PARTY_MONSTER_INFO (noti; candidate reply to cmd 1043, body undefined -- constant only, not sent yet)
    public const ushort HellPartyClear = 782;         // HELL_PARTY_CLEAR (noti; body undefined in CSV/Protocol.md, no capture -- constant only, not sent yet; future: abyss clear)

    // Raid (团本) notifications, S4 only (CSV noti rows; all
    // bodies provisional -- see RaidPackets).
    public const ushort RaidDungeonState = 586;  // RAID_DUNGEON_STATE
    public const ushort RaidState = 588;         // RAID_STATE (1B state; 0=waiting)
    public const ushort RaidMemberState = 590;   // RAID_MEMBER_STATE
    public const ushort RaidList = 591;          // RAID_LIST ([u32 count][u32 groupId]*)
    public const ushort PrepareStartRaid = 595;  // PREPARE_START_RAID
    public const ushort StartRaidNoti = 596;     // START_RAID (1B {1})
    public const ushort RaidResult = 602;        // RAID_RESULT (1B {1} = cleared)
    public const ushort RaidRewardList = 601;    // RAID_REWARD_LIST (noti 601; reward cards after the Boss dies -- body [u32 count][u32 itemId LE]*count, DESIGNED, see RaidPackets; no raid frame in any capture)
    public const ushort RaidMonsterHpNoti = 635; // RAID_MONSTER_HP ([u32 hp][u32 maxHp])

    // Guild (公会), S4 only, step 1: create + join + member list.
    // C2S cmd rows from DNF_V34.1.6.0_Opcodes_cmd.csv; S2C noti rows
    // from _Opcodes_noti.csv. Body layouts are first-principles
    // (see GuildPackets) -- the CSVs define no layouts, the doc has
    // no guild section, and no capture carries a guild packet except
    // ONE measured fact: game-24 recv-0021 is C2S op140 with a 4B
    // all-zero body, sent once at town entry (after CERA op63,
    // before TownReady op120). There is NO plain CREATE_GUILD C2S:
    // creation goes through cmd 740 REQUEST_GUILD_CREATE_PERMIT
    // (carrying the name) after cmd 156 CHECK_GUILD_NAME_DOUBLE.
    // Cipher indices: 156 -> RC6-byte (16B block), 740/348 -> Noekeon
    // (16B), 140 -> XTEA (8B), 67 -> index 11 (no algorithm:
    // plaintext), 74 -> AES-128 (16B), 153 -> index 13 (no algorithm:
    // plaintext). All step-1 test bodies are non-block-aligned, so
    // they pass through as plaintext; a 16B-aligned 156/740 body
    // would be decrypted instead (use a 10-char guild name in tests).
    public const ushort GuildMemberList = 67;        // GUILD_MEMER_LIST (C2S; member list request -- alias of op140)
    public const ushort GuildInfo = 74;              // GUILD_INFO (C2S; own guild info request -> noti 70)
    public const ushort GuildAllMemberList = 140;    // GUILD_ALL_MEMBER_LIST (C2S; 4B [u32 guildId LE], 0 = my guild -- MEASURED shape, game-24 recv-0021)
    public const ushort RequestGuildSecede = 153;    // REQ_GUILD_SECEDE (C2S; leave guild -- master leaving disbands it)
    public const ushort CheckGuildNameDouble = 156;  // CHECK_GUILD_NAME_DOUBLE (C2S; [u32 nameLen LE][name GBK] -> same-opcode ack)
    public const ushort OpenGuildCreateWindow = 158; // OPEN_GUILD_CREATE_WINDOW (C2S; log only in step 1)
    public const ushort RequestJoinGuild = 348;      // REQUEST_JOIN_GUILD (C2S; [u32 guildId LE] -> direct join, auto-approve in step 1; apply+approve flow is step 2)
    public const ushort RequestGuildCreatePermit = 740; // REQUEST_GUILD_CREATE_PERMIT (C2S; [u32 nameLen LE][name GBK] -> noti 71 + noti 70)
    public const ushort GuildEnterNoti = 58;         // GUILD_ENTER (noti; joined: [u32 guildId LE][u32 nameLen LE][name GBK])
    public const ushort GuildSecedeNoti = 59;        // GUILD_SECEDE (noti; left: 1B {1})
    public const ushort GuildDismissNoti = 61;       // GUILD_DISMISS (noti; disbanded: [u32 guildId LE])
    public const ushort GuildInfoNoti = 70;          // GUILD_INFO (noti; see GuildPackets.GuildInfo)
    public const ushort GuildCreateNoti = 71;        // GUILD_CREATE (noti; creation result, see GuildPackets.GuildCreateResult)
    public const ushort GuildMemberInfoNoti = 127;   // GUILD_MEMBER_INFO (noti; member list, see GuildPackets.GuildMemberInfo)
}

