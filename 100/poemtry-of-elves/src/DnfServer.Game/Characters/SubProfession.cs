// Sub-professions (副职业） for S4 only: 分解师 / 附魔师 / 炼金术师 / 控偶师.
//
// HOW A SUB-PROFESSION IS LEARNED: by QUEST COMPLETION ONLY.
// There is NO dedicated sub-profession select opcode in the S4
// protocol package -- verified 2026-11-20 against
// DNF_V34.1.6.0_Opcodes_cmd.csv (1338 rows), _noti.csv (1220 rows)
// and Protocol.md (0 hits for 副职业/分解/附魔/炼金/控偶):
//   - cmd 168 AGREE_ENCHANT / 169 TRY_ENCHANT / 170 PUT_ITEM_FOR_ENCHANT
//     / 272 ENCHANT_BY_BEAD / 602 USE_ENCHANT_STORE (and noti 156/157/
//     158/534) are ENCHANT ACTIONS on items (what an 附魔师 does to an
//     item), not profession selection. They are NOT wired here.
//   - cmd 126 SET_SUB_GUILD_MASTER is a guild role, not a profession.
//   - No SELECT_SUB_PROFESSION / LEARN_SUB_PROFESSION / DISASSEMBLE
//     / ALCHEMY / PUPPET opcode exists in either CSV.
// In the real game a sub-profession is learned by talking to the
// sub-profession NPC and finishing its learn quest, so this follows
// the same quest-driven pattern as Awakening.cs (which also has no
// dedicated opcode): the learn quest is accepted with op31
// ACCEPT_QUEST and finished with op34 FINISH_QUEST; the Delivered
// row in character_quests IS the learn record, and the level is
// kept in character_subprofessions (SubProfessionStore).
// The "confirmation packet" for learning is therefore the refreshed
// noti 21 acceptable-quest list that op34 already returns (the learn
// quest leaves the list); there is no separate confirm opcode to send.
//
// One sub-profession per character (DNF rule): once any learn quest
// is Delivered, the other three stop being acceptable and op31 for
// them is refused. Switching/abandoning a sub-profession is future
// work (needs a verified abandon path; none exists in the CSVs).
//
// What is NOT in any source (so it is NOT invented here):
// - Learn-quest IDs. They live in the client's PVF quest files and
//   no PVF quest dump is in this repo. The IDs below (9201-9204) are
//   PLACEHOLDERS -- clearly marked -- to be replaced with the real
//   PVF IDs once extracted. Until then the real S4 client will not
//   recognise them in the op21 list (it looks quests up in its PVF
//   by ID); the mechanic is still testable end-to-end with a Python
//   client, which is what the test does.
// - The learn level gate. The real game requires a minimum level to
//   learn a sub-profession, but no level is attested in any source on
//   this VM (CSVs, Protocol.md, captures, play logs -- 0 hits). The
//   learn quests below carry RequiredLevel 1 (no gate) so the mechanic
//   is testable; do NOT treat 1 as the real requirement -- extract the
//   real gate from the PVF quest files with the real IDs.
// - Sub-profession SKILLS and crafting (disassemble / enchant /
//   alchemy / puppet actions): no skill IDs or action opcodes are
//   verified in the CSVs. The level store (SubProfessionStore) is the
//   hook for them; the actions themselves are future work.

using DnfServer.Game.Quests;

namespace DnfServer.Game.Characters;

public static class SubProfession
{
    // The four sub-professions (DNF). IDs are our own 0-3 ordinals
    // (no sub-profession ID exists in the S4 protocol package);
    // they are stored as-is in character_subprofessions.
    public const byte Disassembler = 0; // 分解师
    public const byte Enchanter = 1;    // 附魔师
    public const byte Alchemist = 2;    // 炼金术师
    public const byte Puppeteer = 3;    // 控偶师

    public const byte Count = 4;

    public const int MaxLevel = 11;

    public static string ChineseName(byte id) => id switch
    {
        Disassembler => "分解师",
        Enchanter => "附魔师",
        Alchemist => "炼金术师",
        Puppeteer => "控偶师",
        _ => "未知副职业",
    };

    public static bool IsValid(byte id) => id < Count;

    // ---- learn quests ----
    //
    // One learn quest per sub-profession. PLACEHOLDER IDs (see header):
    // 9201 = 分解师, 9202 = 附魔师, 9203 = 炼金术师, 9204 = 控偶师.
    // No collision with the main chain (3105-3286) or awakening
    // (9001-9016 / 9101-9116 / 6413 / 6423).

    public const int LearnQuestIdBase = 9201;

    public static int LearnQuestId(byte subProfessionId) => LearnQuestIdBase + subProfessionId;

    public static bool IsLearnQuest(int questId)
        => questId >= LearnQuestIdBase && questId < LearnQuestIdBase + Count;

    public static byte? SubProfessionForQuest(int questId)
        => IsLearnQuest(questId) ? (byte)(questId - LearnQuestIdBase) : null;

    // Learn quests are Talk objectives (satisfied on FINISH_QUEST,
    // like the main-chain Talk quests -- there is no NPC dialogue
    // system yet; the client drives the turn-in after talking to the
    // sub-profession NPC). RequiredLevel 1 = no gate (see header:
    // the real gate is unverified, do NOT treat 1 as the real value).
    public static QuestDefinition? GetQuestDefinition(int questId)
    {
        byte? subId = SubProfessionForQuest(questId);
        if (subId == null)
            return null;
        return new QuestDefinition(
            questId,
            $"学习副职业·{ChineseName(subId.Value)}（占位）",
            null,
            1,
            QuestObjectiveKind.Talk,
            1,
            0,
            0);
    }

    // Does this character already have a sub-profession? Derived from
    // delivered learn quests, so the Game layer needs no store
    // dependency (the same delegate pattern as Awakening.StageOf).
    public static bool HasAny(Func<int, QuestState> getState)
    {
        for (byte id = 0; id < Count; id++)
        {
            if (getState(LearnQuestId(id)) >= QuestState.Completed)
                return true;
        }
        return false;
    }

    // Learn quests acceptable right now: all four, when the character
    // has no sub-profession yet and the quest is NotAccepted. Level
    // is checked against the quest definition (currently 1 = no gate;
    // see header).
    public static IReadOnlyList<int> ListAcceptableIds(Character character, Func<int, QuestState> getState)
    {
        if (HasAny(getState))
            return Array.Empty<int>();
        var ids = new List<int>();
        for (byte id = 0; id < Count; id++)
        {
            int questId = LearnQuestId(id);
            QuestDefinition? quest = GetQuestDefinition(questId);
            if (quest == null)
                continue;
            if (character.Level < quest.RequiredLevel)
                continue;
            if (getState(questId) != QuestState.NotAccepted)
                continue;
            ids.Add(questId);
        }
        return ids;
    }
}
