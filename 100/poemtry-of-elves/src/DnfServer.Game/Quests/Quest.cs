// Quest definitions for the main storyline (100 级以前的主线).
// Evidence:
//   - S4 CSVs: cmd 31 ACCEPT_QUEST, 32 GIVEUP_QUEST, 33 SET_QUEST_TRIGGER,
//     34 FINISH_QUEST; noti 21 ACCEPTABLE_QUEST_LIST, 291 QUEST_TRIGGER_LIST,
//     356 CLEAR_QUEST_LIST. 37.8 uses the same numbers (game-24 proves
//     C2S op31 and S2C op21; HF proves S2C op21).
//   - game-24: C2S op31 accepted quest 3145 (recv-0042, Lv.1 char);
//     S2C op21 acceptable list at Lv.1 = 3105-3112 (send-0071).
//   - HF.pcapng: S2C op21 frame #76, Lv.100, 169 acceptable quest ids
//     (includes 3140-3144 but NOT 3145-3149 -- the Lv.100 char already
//     completed the main chain, so they left the acceptable list).
// Chain (user, 2026-11-20): 3147 林纳斯的请求 -> 3148 -> 4875 -> 3149
// 营救赛丽亚. The capture adds 3145 as the Lv.1 accepted quest, so
// 3147's prerequisite is 3145. Quest 3146 IS attested in play logs
// (server-134/146/307/308: finished between 3157 and 3147, type 44
// composite parent, questLevel 3) but its exact prerequisite role is
// still unverified, so the 3147 -> 3145 link is left as-is; correcting
// it needs the PVF [pre required quest] field, not play order alone.
// Quest names live in the client's PVF; server-side names here are for
// logs only. Only 3147 (林纳斯的请求) and 3149 (营救赛丽亚) names are
// user-confirmed; the rest are placeholders.

namespace DnfServer.Game.Quests;

public enum QuestState
{
    NotAccepted = 0,
    InProgress = 1,
    Completed = 2,   // objectives done, not yet turned in (reserved for a future two-step flow)
    Delivered = 3,   // turned in (FINISH_QUEST) -- reward granted, terminal state
}

public enum QuestObjectiveKind
{
    Talk = 0, // talk to an NPC (dialogue) -- satisfied on FINISH_QUEST
    // Kill = 1, // kill N monsters -- not implemented yet
}

public sealed record QuestDefinition(
    int Id,
    string Name,
    int? PrerequisiteQuestId,
    int RequiredLevel,
    QuestObjectiveKind ObjectiveKind,
    int ObjectiveCount,
    int RewardExp,
    int RewardGold);

public static class QuestCatalog
{
    public const int RescueSeriaQuestId = 3149;

    // Early quests, acceptable at Lv.1 (game-24 send-0071 op21 list).
    public static readonly IReadOnlyList<QuestDefinition> All = new[]
    {
        new QuestDefinition(3105, "主线 3105", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3106, "主线 3106", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3107, "主线 3107", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3108, "主线 3108", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3109, "主线 3109", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3110, "主线 3110", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3111, "主线 3111", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3112, "主线 3112", null, 1, QuestObjectiveKind.Talk, 1, 10, 10),
        new QuestDefinition(3145, "主线 3145", null, 1, QuestObjectiveKind.Talk, 1, 50, 50),
        new QuestDefinition(3147, "林纳斯的请求", 3145, 1, QuestObjectiveKind.Talk, 1, 100, 100),
        new QuestDefinition(3148, "主线 3148", 3147, 1, QuestObjectiveKind.Talk, 1, 150, 150),
        new QuestDefinition(4875, "主线 4875", 3148, 1, QuestObjectiveKind.Talk, 1, 200, 200),
        new QuestDefinition(3149, "营救赛丽亚", 4875, 1, QuestObjectiveKind.Talk, 1, 500, 500),

        // ---------------------------------------------------------------
        // Post-3149 main chain (3150-3286) -- PROVISIONAL, 待真机验证.
        // Do NOT treat as confirmed data.
        //
        // Evidence -- NOT copied from the Codex decompiled tree (user,
        // 2026-11-20: that tree has known Ghent North Gate / Village-
        // of-Doubt elevator bugs; copying it would import the bugs).
        // No quest datum below was taken from Codex code at all: the
        // Codex tree loads quest data from the PVF at runtime, so it
        // has no hardcoded chain to copy. Sources used:
        //   (a) Real play logs (~/workspace/user/files/server-*.log):
        //       chronological FINISH order per session + questLevel /
        //       gold / exp from FINISH lines. Order cross-validated
        //       across independent sessions (e.g. 3214-3227 in
        //       server-276, 3236-3245 in server-294/295/296/297,
        //       3246-3253 in server-302).
        //   (b) S9A1 real-PVF tests/docs: 3249 Requires 3248 +
        //       MinLevel 35; 3286 Requires 3285 + MinLevel 40 with
        //       children 3613/3614; 3210 Lv.29 + Requires 3209; 3150
        //       Lv.13.
        // Prerequisite links are INFERRED from observed play order
        // (each quest's prerequisite = the previous quest finished in
        // the same session), NOT from PVF [pre required quest] fields.
        // Links jumping over unattested IDs are marked GAP: if the PVF
        // has quests between them, the link must be corrected to the
        // real predecessor.
        // Ghent / snow-mountain caveat: the Ghent arc (3246-3276,
        // town 42) and snow-mountain arc (3285-3286) touch the areas
        // with the known reference-tree bugs （根特北门 / 疑惑之村电梯）.
        // The data here is log-derived only -- verify against the real
        // client before trusting it. Sub-quests 3613/3614 (children of
        // 3286) are DELIBERATELY NOT added: they need the parent-active
        // rule (parent must be in progress), which this rewrite does
        // not implement yet; adding them without it would reproduce
        // the snow-mountain popup bug.
        // Levels are PVF questLevel values from FINISH log lines,
        // except 3254 (same band as 3253) and 3285 (same band as 3276),
        // which are interpolated and flagged. Rewards are observed
        // FINISH gold/exp from the same logs (the 11-16 server's
        // computed values); the rewrite only logs rewards, it does
        // not grant them yet.
        // Stopping point: 3286 (Lv.40). The 3286 -> Lv.50 segment has
        // no data on this VM (no logs past 3276, no PVF dump); it
        // needs PVF quest files or more play logs. NOT invented.
        // Quest names: only 3160 / 3210 / 3254 / 3286 are
        // source-confirmed; the rest are placeholders.
        // ---------------------------------------------------------------
        new QuestDefinition(3150, "主线 3150", 3149, 13, QuestObjectiveKind.Talk, 1, 84656, 0),
        new QuestDefinition(3151, "主线 3151", 3150, 15, QuestObjectiveKind.Talk, 1, 123389, 0),
        new QuestDefinition(3152, "主线 3152", 3151, 15, QuestObjectiveKind.Talk, 1, 27728, 655),
        new QuestDefinition(3153, "主线 3153", 3152, 15, QuestObjectiveKind.Talk, 1, 27728, 655),
        // GAP: 3154-3156, 3158 unattested (never finished in any log).
        new QuestDefinition(3159, "主线 3159", 3153, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3160, "挡路的帝国军队", 3159, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3161, "主线 3161", 3160, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3162, "主线 3162", 3161, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3163, "主线 3163", 3162, 17, QuestObjectiveKind.Talk, 1, 73860, 756),
        // GAP: 3164 unattested.
        new QuestDefinition(3165, "主线 3165", 3163, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3166, "主线 3166", 3165, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3167, "主线 3167", 3166, 17, QuestObjectiveKind.Talk, 1, 2896, 756),
        new QuestDefinition(3168, "主线 3168", 3167, 19, QuestObjectiveKind.Talk, 1, 99243, 864),
        new QuestDefinition(3169, "主线 3169", 3168, 19, QuestObjectiveKind.Talk, 1, 99243, 0),
        new QuestDefinition(3170, "主线 3170", 3169, 20, QuestObjectiveKind.Talk, 1, 113747, 922),
        new QuestDefinition(3171, "主线 3171", 3170, 20, QuestObjectiveKind.Talk, 1, 113747, 0),
        new QuestDefinition(3172, "主线 3172", 3171, 20, QuestObjectiveKind.Talk, 1, 4460, 922),
        new QuestDefinition(3173, "主线 3173", 3172, 20, QuestObjectiveKind.Talk, 1, 4460, 922),
        new QuestDefinition(3174, "主线 3174", 3173, 20, QuestObjectiveKind.Talk, 1, 4460, 922),
        new QuestDefinition(3175, "主线 3175", 3174, 20, QuestObjectiveKind.Talk, 1, 4460, 922),
        new QuestDefinition(3176, "主线 3176", 3175, 20, QuestObjectiveKind.Talk, 1, 4460, 922),
        // GAP: 3177-3183 unattested.
        new QuestDefinition(3184, "主线 3184", 3176, 21, QuestObjectiveKind.Talk, 1, 5079, 979),
        new QuestDefinition(3185, "主线 3185", 3184, 21, QuestObjectiveKind.Talk, 1, 5079, 979),
        new QuestDefinition(3186, "主线 3186", 3185, 21, QuestObjectiveKind.Talk, 1, 5079, 979),
        new QuestDefinition(3187, "主线 3187", 3186, 21, QuestObjectiveKind.Talk, 1, 5079, 979),
        new QuestDefinition(3188, "主线 3188", 3187, 22, QuestObjectiveKind.Talk, 1, 146612, 1037),
        new QuestDefinition(3189, "主线 3189", 3188, 22, QuestObjectiveKind.Talk, 1, 146612, 1037),
        new QuestDefinition(3190, "主线 3190", 3189, 23, QuestObjectiveKind.Talk, 1, 165056, 1094),
        new QuestDefinition(3191, "主线 3191", 3190, 23, QuestObjectiveKind.Talk, 1, 6472, 1094),
        new QuestDefinition(3192, "主线 3192", 3191, 23, QuestObjectiveKind.Talk, 1, 6472, 1094),
        new QuestDefinition(3193, "主线 3193", 3192, 23, QuestObjectiveKind.Talk, 1, 6472, 1094),
        new QuestDefinition(3194, "主线 3194", 3193, 24, QuestObjectiveKind.Talk, 1, 7250, 1152),
        new QuestDefinition(3195, "主线 3195", 3194, 24, QuestObjectiveKind.Talk, 1, 7250, 1152),
        new QuestDefinition(3196, "主线 3196", 3195, 24, QuestObjectiveKind.Talk, 1, 7250, 1152),
        new QuestDefinition(3197, "主线 3197", 3196, 24, QuestObjectiveKind.Talk, 1, 184892, 1152),
        new QuestDefinition(3198, "主线 3198", 3197, 24, QuestObjectiveKind.Talk, 1, 184892, 1152),
        // GAP: 3199-3200 unattested.
        new QuestDefinition(3201, "主线 3201", 3198, 26, QuestObjectiveKind.Talk, 1, 228918, 1267),
        new QuestDefinition(3202, "主线 3202", 3201, 26, QuestObjectiveKind.Talk, 1, 228918, 1267),
        new QuestDefinition(3203, "主线 3203", 3202, 27, QuestObjectiveKind.Talk, 1, 253192, 1325),
        new QuestDefinition(3204, "主线 3204", 3203, 27, QuestObjectiveKind.Talk, 1, 253192, 1325),
        new QuestDefinition(3205, "主线 3205", 3204, 28, QuestObjectiveKind.Talk, 1, 279018, 1382),
        // GAP: 3206 unattested.
        new QuestDefinition(3207, "主线 3207", 3205, 29, QuestObjectiveKind.Talk, 1, 12017, 1440),
        new QuestDefinition(3208, "主线 3208", 3207, 29, QuestObjectiveKind.Talk, 1, 12017, 1440),
        new QuestDefinition(3209, "主线 3209", 3208, 29, QuestObjectiveKind.Talk, 1, 12017, 0),
        new QuestDefinition(3210, "前往天帷巨兽的肚子里", 3209, 29, QuestObjectiveKind.Talk, 1, 306436, 1440),
        new QuestDefinition(3211, "主线 3211", 3210, 29, QuestObjectiveKind.Talk, 1, 306436, 1440),
        new QuestDefinition(3212, "主线 3212", 3211, 30, QuestObjectiveKind.Talk, 1, 335498, 0),
        // GAP: 3213 unattested.
        new QuestDefinition(3214, "主线 3214", 3212, 30, QuestObjectiveKind.Talk, 1, 335498, 1512),
        new QuestDefinition(3215, "主线 3215", 3214, 30, QuestObjectiveKind.Talk, 1, 335498, 1512),
        new QuestDefinition(3216, "主线 3216", 3215, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3217, "主线 3217", 3216, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3218, "主线 3218", 3217, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3219, "主线 3219", 3218, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3220, "主线 3220", 3219, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3221, "主线 3221", 3220, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3222, "主线 3222", 3221, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3223, "主线 3223", 3222, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3224, "主线 3224", 3223, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3225, "主线 3225", 3224, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        new QuestDefinition(3226, "主线 3226", 3225, 30, QuestObjectiveKind.Talk, 1, 13156, 0),
        new QuestDefinition(3227, "主线 3227", 3226, 30, QuestObjectiveKind.Talk, 1, 13156, 1512),
        // GAP: 3228 unattested.
        new QuestDefinition(3229, "主线 3229", 3227, 30, QuestObjectiveKind.Talk, 1, 323218, 1512),
        new QuestDefinition(3230, "主线 3230", 3229, 30, QuestObjectiveKind.Talk, 1, 323218, 1512),
        new QuestDefinition(3231, "主线 3231", 3230, 31, QuestObjectiveKind.Talk, 1, 14361, 1584),
        new QuestDefinition(3232, "主线 3232", 3231, 31, QuestObjectiveKind.Talk, 1, 352816, 1584),
        new QuestDefinition(3233, "主线 3233", 3232, 31, QuestObjectiveKind.Talk, 1, 352816, 1584),
        // GAP: 3234-3235 unattested.
        new QuestDefinition(3236, "主线 3236", 3233, 31, QuestObjectiveKind.Talk, 1, 352816, 1584),
        new QuestDefinition(3237, "主线 3237", 3236, 32, QuestObjectiveKind.Talk, 1, 384065, 1656),
        new QuestDefinition(3238, "主线 3238", 3237, 32, QuestObjectiveKind.Talk, 1, 384065, 1656),
        new QuestDefinition(3239, "主线 3239", 3238, 32, QuestObjectiveKind.Talk, 1, 384065, 1656),
        new QuestDefinition(3240, "主线 3240", 3239, 33, QuestObjectiveKind.Talk, 1, 416994, 1728),
        new QuestDefinition(3241, "主线 3241", 3240, 33, QuestObjectiveKind.Talk, 1, 416994, 1728),
        new QuestDefinition(3242, "主线 3242", 3241, 33, QuestObjectiveKind.Talk, 1, 416994, 1728),
        new QuestDefinition(3243, "主线 3243", 3242, 34, QuestObjectiveKind.Talk, 1, 451648, 1800),
        new QuestDefinition(3244, "主线 3244", 3243, 34, QuestObjectiveKind.Talk, 1, 451648, 1800),
        new QuestDefinition(3245, "主线 3245", 3244, 34, QuestObjectiveKind.Talk, 1, 451648, 1800),
        // Ghent arc (town 42) -- see header caveat: log-derived only,
        // verify against the real client; North Gate area has known
        // reference-tree bugs, not copied here.
        new QuestDefinition(3246, "主线 3246", 3245, 35, QuestObjectiveKind.Talk, 1, 488048, 0),
        new QuestDefinition(3247, "主线 3247", 3246, 35, QuestObjectiveKind.Talk, 1, 488048, 1872),
        new QuestDefinition(3248, "主线 3248", 3247, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        new QuestDefinition(3249, "主线 3249", 3248, 35, QuestObjectiveKind.Talk, 1, 19866, 3744),
        new QuestDefinition(3250, "主线 3250", 3249, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        new QuestDefinition(3251, "主线 3251", 3250, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        new QuestDefinition(3252, "主线 3252", 3251, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        new QuestDefinition(3253, "主线 3253", 3252, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        // 3254: accepted in server-302 (Lv.41, "被带走的两人"), never
        // finished in any log; level/reward interpolated from 3253.
        new QuestDefinition(3254, "被带走的两人", 3253, 35, QuestObjectiveKind.Talk, 1, 19866, 1872),
        // GAP: 3255-3256 unattested.
        new QuestDefinition(3257, "主线 3257", 3254, 36, QuestObjectiveKind.Talk, 1, 500535, 1944),
        new QuestDefinition(3258, "主线 3258", 3257, 36, QuestObjectiveKind.Talk, 1, 500535, 1944),
        new QuestDefinition(3259, "主线 3259", 3258, 37, QuestObjectiveKind.Talk, 1, 538592, 2016),
        new QuestDefinition(3260, "主线 3260", 3259, 37, QuestObjectiveKind.Talk, 1, 538592, 2016),
        new QuestDefinition(3261, "主线 3261", 3260, 37, QuestObjectiveKind.Talk, 1, 538592, 2016),
        new QuestDefinition(3262, "主线 3262", 3261, 38, QuestObjectiveKind.Talk, 1, 578416, 2088),
        new QuestDefinition(3263, "主线 3263", 3262, 38, QuestObjectiveKind.Talk, 1, 578416, 2088),
        new QuestDefinition(3264, "主线 3264", 3263, 38, QuestObjectiveKind.Talk, 1, 578416, 2088),
        new QuestDefinition(3265, "主线 3265", 3264, 38, QuestObjectiveKind.Talk, 1, 578416, 2088),
        new QuestDefinition(3266, "主线 3266", 3265, 38, QuestObjectiveKind.Talk, 1, 24753, 2088),
        new QuestDefinition(3267, "主线 3267", 3266, 38, QuestObjectiveKind.Talk, 1, 24753, 2088),
        new QuestDefinition(3268, "主线 3268", 3267, 38, QuestObjectiveKind.Talk, 1, 24753, 0),
        new QuestDefinition(3269, "主线 3269", 3268, 38, QuestObjectiveKind.Talk, 1, 24753, 2088),
        new QuestDefinition(3270, "主线 3270", 3269, 38, QuestObjectiveKind.Talk, 1, 24753, 0),
        new QuestDefinition(3271, "主线 3271", 3270, 39, QuestObjectiveKind.Talk, 1, 620041, 2160),
        // GAP: 3272 unattested.
        new QuestDefinition(3273, "主线 3273", 3271, 39, QuestObjectiveKind.Talk, 1, 620041, 4320),
        new QuestDefinition(3274, "主线 3274", 3273, 39, QuestObjectiveKind.Talk, 1, 620041, 2160),
        new QuestDefinition(3275, "主线 3275", 3274, 39, QuestObjectiveKind.Talk, 1, 620041, 0),
        new QuestDefinition(3276, "主线 3276", 3275, 39, QuestObjectiveKind.Talk, 1, 26535, 1728),
        // Snow-mountain arc -- see header caveat: 3285 exists (it is
        // 3286's prerequisite per S9A1's real-PVF test) but the
        // 3276 -> 3285 link jumps over unattested 3277-3284 (GAP).
        // Level/reward interpolated from the 3276 band.
        new QuestDefinition(3285, "主线 3285", 3276, 39, QuestObjectiveKind.Talk, 1, 620041, 2160),
        // 3286: S9A1 real-PVF test -- Requires 3285, MinLevel 40,
        // children 3613/3614 (sub-quests, deliberately NOT added).
        // Reward interpolated from the 3271-3275 band.
        new QuestDefinition(3286, "雪山隐藏的秘密", 3285, 40, QuestObjectiveKind.Talk, 1, 620041, 2160),
    };

    private static readonly Dictionary<int, QuestDefinition> ById =
        All.ToDictionary(q => q.Id);

    public static QuestDefinition? Get(int id)
        => ById.TryGetValue(id, out QuestDefinition? q) ? q : null;
}
