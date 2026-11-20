// Job IDs shared by 37.8 and S4.
//
// The job is a single byte carried in the character roster (subtype-2),
// SelfProfile (subtype-0) and Type1 packets, and in CREATE_CHARACTER.
// The server does not interpret the job beyond storing and echoing it;
// the client owns the job's skills, models and creation UI.
//
// Sources (all agree on the same 16-entry table, IDs 0-15):
// - Codex S4 source, 16-entry JobTags arrays:
//   Game/Accounts/AdventureCollectionCatalog.cs:13,
//   GameWorld/QuestRelationIndex.cs:13 (CharacterJobTags),
//   GameWorld/TutorialRouteResolver.cs:10.
// - Codex S4 source, 13-entry tables (IDs 0-12 only, truncated copies):
//   Game/Inventory/ItemMetadataResolver.cs:315 (GetJobKey switch),
//   Game/Inventory/ChronicleRefineJobMatcher.cs:7 (JobNames),
//   Game/Inventory/ExperienceItemDefinition.cs:11 (CharacterJobLabels).
// - 37.8 lineage (live7 clean backup) has the IDENTICAL 16-entry arrays:
//   Game/Accounts/Client100AdventureCollectionCatalog.cs:13,
//   GameWorld/Client100TutorialRouteResolver.cs:10,
//   GameWorld/QuestRelationIndex.cs:14.
//   => S4 and 37.8 share the same job ID space. There is NO new job ID
//   in S4 vs 37.8 in any server source. See S4Jobs.cs for what "new jobs" means.
// - S9A1 reference, same 16-entry array:
//   Server/src/Serve100.Infrastructure/Resources/LocalAbsoluteAvatarCatalog.cs:15,
//   LocalExperienceItemResources.cs:13.
// - S4 protocol package (DNF_V34.1.6.0_Protocol.md, Opcodes CSVs,
//   Protobuf.json) contains NO job definitions; it only has job-related
//   opcodes (EVENT_CHANGE_CLASS, JOB_LEVEL_DECISION, GROWTYPE_CHANGE_JOB_INFO).
//   The job table comes from server sources, not from the protocol docs.
//
// Anchor constants that resolve the two ambiguous tags:
// - Job 9 "demonic swordman" = Dark Knight (黑暗武士， 外传职业）:
//   Codex Game/SelectCharacter/DarkKnightInitialSkillLayout.cs:33
//   ("private const byte DarkKnightJob = 9;").
// - Job 11 "at swordman" = Female Slayer (女鬼剑士）:
//   Codex Game/Inventory/InventoryMoveService.cs:28
//   ("private const byte FemaleSlayerJob = 11;").
// - Job 12 "knight" = Guardian (守护者）:
//   Codex Game/KnightShield/KnightShieldDataProvider.cs:27
//   ("public const byte GuardianJob = 12;").
//
// GrowType (the byte paired with Job in every character record):
// - It is a per-character byte, NOT per-job; there is no per-job GrowType.
// - Observed values: 5 (Lv.1 test char, game-24), 52 (Lv.100 HF char 云栖， job 11).
// - Bounds in server sources: the tutorial resolver rejects grow >= 15
//   (Codex GameWorld/TutorialRouteResolver.cs:35), and the roster builder
//   rejects GrowType >= 128 (Codex Network/Builders/RosterBodyBuilder.cs:225).
// - The bit layout of GrowType is NOT decoded anywhere in the sources;
//   do not guess advancement stages from it. It is stored and echoed as-is.

namespace DnfServer.Game.Characters;

public static class JobIds
{
    public const byte MaleSlayer = 0;      // 男鬼剑士 [swordman]
    public const byte FemaleFighter = 1;   // 女格斗家 [fighter]
    public const byte MaleGunner = 2;      // 男神枪手 [gunner]
    public const byte FemaleMage = 3;      // 女魔法师 [mage]
    public const byte MalePriest = 4;      // 男圣职者 [priest]
    public const byte FemaleGunner = 5;    // 女神枪手 [at gunner]
    public const byte Thief = 6;           // 暗夜使者 [thief]
    public const byte MaleFighter = 7;     // 男格斗家 [at fighter]
    public const byte MaleMage = 8;        // 男魔法师 [at mage]
    public const byte DarkKnight = 9;      // 黑暗武士（外传） [demonic swordman]
    public const byte Creator = 10;        // 缔造者（外传） [creator mage]
    public const byte FemaleSlayer = 11;   // 女鬼剑士 [at swordman]
    public const byte Guardian = 12;       // 守护者 [knight]
    public const byte Lancer = 13;         // 魔枪士 [demonic lancer]
    public const byte FemalePriest = 14;   // 女圣职者 [at priest]
    public const byte Agent = 15;          // 枪剑士 [gun blader]

    public const byte MaxJobId = 15;
    public const int Count = 16;

    // GrowType bounds (see the header comment; the bit layout is unverified).
    public const byte MaxTutorialGrow = 14;   // tutorial resolver rejects grow >= 15
    public const byte MaxRosterGrow = 127;    // roster builder rejects GrowType >= 128

    public static bool IsValidJob(byte job) => job <= MaxJobId;

    // PVF job tag (the "[...]" token used in quest/tutorial/equipment data).
    // Note: index 15 is spelled "[gun blader]" (with a space) in
    // AdventureCollectionCatalog.cs and TutorialRouteResolver.cs, but
    // "[gunblader]" (no space) in QuestRelationIndex.cs. Both spellings
    // refer to the same job; normalize before comparing.
    public static string JobTag(byte job) => job switch
    {
        0 => "[swordman]",
        1 => "[fighter]",
        2 => "[gunner]",
        3 => "[mage]",
        4 => "[priest]",
        5 => "[at gunner]",
        6 => "[thief]",
        7 => "[at fighter]",
        8 => "[at mage]",
        9 => "[demonic swordman]",
        10 => "[creator mage]",
        11 => "[at swordman]",
        12 => "[knight]",
        13 => "[demonic lancer]",
        14 => "[at priest]",
        15 => "[gun blader]",
        _ => string.Empty,
    };

    public static string ChineseName(byte job) => job switch
    {
        0 => "男鬼剑士",
        1 => "女格斗家",
        2 => "男神枪手",
        3 => "女魔法师",
        4 => "男圣职者",
        5 => "女神枪手",
        6 => "暗夜使者",
        7 => "男格斗家",
        8 => "男魔法师",
        9 => "黑暗武士",
        10 => "缔造者",
        11 => "女鬼剑士",
        12 => "守护者",
        13 => "魔枪士",
        14 => "女圣职者",
        15 => "枪剑士",
        _ => string.Empty,
    };
}
