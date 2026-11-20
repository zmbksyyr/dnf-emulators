// Awakening stages 1/2/3 (一觉 / 二觉 / 三觉） for S4 only.
// NO job-change (转职） here, and NO GrowType writes anywhere.
//
// JOB + BRANCH ARE FIXED AT CREATION (user, 2026-11-20):
// the character's job AND its grow branch are decided at
// CREATE_CHARACTER (op5 -- the S4 body carries SelectedGrow at
// tail[8], see CreateCharacter.cs). There is NO job-change step
// after creation, and awakening NEVER changes the branch, the job
// byte, or the GrowType byte. E.g. 合金战士 is picked at creation
// as Male Gunner's advancement; nothing after creation changes it.
//
// HOW AWAKENING IS RECORDED: by QUEST COMPLETION ONLY. Finishing
// the awakening quest (op34 FINISH_QUEST) marks it Delivered in
// character_quests, and that IS the awakening record. The stage is
// derived from delivered awakening quests (StageOf below) -- it is
// never written into GrowType or any other character field, and
// op34 sends no GrowType notification (noti 728
// GROWTYPE_CHANGE_JOB_INFO is NOT sent: its name implies a GrowType
// change, which awakening does not do). The client learns the
// awakening from the quest completion itself.
//
// Evidence (Codex S4 source -- protocol facts, not copied code):
// - CharacterGrowthProfile: the GrowType byte is PACKED -- low nibble
//   (bits 0-3) = grow branch (0-5), bits 4-6 = awakening stage (0-3),
//   bit 7 must be clear. The branch and the stage BITS are read here
//   only to check eligibility (branch set at creation); awakening
//   never writes them.
// - Level gates: stage 1 = Lv.50, stage 2 = Lv.75, stage 3 = Lv.100
//   (CharacterGrowthProfile.AdvanceLocal).
// - QuestCharacterConditions: a JobChangeQuestValue == 2 quest (first
//   awakening) is acceptable only when branch > 0 (or job 9/10,
//   Dark Knight / Creator) AND awakening == 0. Value 3 = second
//   awakening (awakening == 1), 4 = third (awakening == 2).
// - Third-awakening quests 6413 (phase 1) / 6423 (phase 2) are the
//   only awakening quest IDs verified anywhere in the sources
//   (SkillAwakeningConditions / SkillAwakeningQualification).
//
// What is NOT in any source (so it is NOT invented here):
// - First/second-awakening quest IDs. They live in the client's PVF
//   quest files (JobChangeQuestValue == 2 / 3, one chain per job tag)
//   and no PVF quest dump is in this repo. The per-job quest IDs below
//   (9001+job for stage 1, 9101+job for stage 2) are PLACEHOLDERS --
//   clearly marked -- to be replaced with the real PVF IDs once they
//   are extracted. Until then the real S4 client will not recognise
//   them in the op21 list (it looks quests up in its PVF by ID); the
//   mechanic is still testable end-to-end with a Python client, which
//   is what the test does.
// - Awakened job TITLES (e.g. 狂战士一觉 = 狱血魔神）. Titles are
//   DISPLAY ONLY: no server packet carries them (subtype-0/1/2 carry
//   job + GrowType only); the client renders the title from its PVF
//   by (job, branch, stage). No title table exists in any server
//   source (0 hits in the Codex source). AwakenedTitle() below is a
//   placeholder for future display tooling, NOT used by any packet
//   path. Do NOT fill it from memory -- extract from PVF.
// - Awakening SKILL grants (skillId, level per stage): the Codex
//   source only has the record shape (AwakeningSkillGrant: Stage,
//   SkillId, Level) -- concrete pairs are built from PVF skill
//   templates per (job, branch, stage) in
//   Client100CharacterTemplateProvider, and no hardcoded IDs exist
//   anywhere. The skills line owns that mapping; there is no skill
//   table here.
//
// Flow (quest-driven, no dedicated awakening opcode exists in the S4
// CSV -- cmd 503 USE_RIGHT_OF_CHANGE_GROW_TYPE is a class-change ITEM
// right, cmd 784 RE_GROWUP_CHANGE is branch SWITCHING, cmd 1033
// EVENT_CHANGE_CLASS is an event class change; none of them is the
// awakening packet):
//   op31 ACCEPT_QUEST (awakening quest, eligible only) ->
//   op34 FINISH_QUEST -> quest Delivered (the awakening record) ->
//   refreshed op21. Stage 3 is a two-quest chain: 6413 (phase 1)
//   -> 6423 (phase 2, completes stage 3).

using DnfServer.Game.Quests;

namespace DnfServer.Game.Characters;

public static class Awakening
{
    // ---- packed GrowType, READ ONLY (CharacterGrowthProfile) ----
    //
    // The GrowType byte is read here only for eligibility (is the
    // branch set?). Awakening NEVER writes it -- see the header.

    public const byte MaxBranch = 5;
    public const byte MaxStage = 3;

    public static byte BranchOf(byte packedGrowType) => (byte)(packedGrowType & 0x0F);

    public static bool IsValidPacked(byte packedGrowType)
        => (packedGrowType & 0x80) == 0 && BranchOf(packedGrowType) <= MaxBranch && ((packedGrowType >> 4) & 0x07) <= MaxStage;

    // Level gates (CharacterGrowthProfile.AdvanceLocal).
    public static int RequiredLevelForStage(int stage) => stage switch
    {
        1 => 50,
        2 => 75,
        3 => 100,
        _ => -1,
    };

    // ---- awakening stage, DERIVED FROM DELIVERED QUESTS ----
    //
    // The stage is NOT stored on the character record. It is derived
    // from which awakening quests are Delivered: 3 when 6423 is
    // delivered, 2 when the stage-2 quest is delivered, 1 when the
    // stage-1 quest is delivered, else 0. The quest-state lookup is a
    // delegate so this Game-layer type does not depend on Infrastructure
    // (QuestStore lives there; dependency runs Infrastructure -> Game).
    public static int StageOf(Character character, Func<int, QuestState> getState)
    {
        if (getState(ThirdAwakeningPhase2QuestId) >= QuestState.Completed)
            return 3;
        if (getState(QuestIdForJobStage2(character.Job)) >= QuestState.Completed)
            return 2;
        if (getState(QuestIdForJobStage1(character.Job)) >= QuestState.Completed)
            return 1;
        return 0;
    }

    // A character may take `stage` when: its derived stage is exactly
    // one below, it meets the level gate, and it has a branch (set at
    // creation) -- or it is Dark Knight (9) / Creator (10), which have
    // no branch. (QuestCharacterConditions, cases 2/3/4.)
    public static bool IsEligibleForStage(Character character, int stage, Func<int, QuestState> getState)
    {
        if (!IsValidPacked(character.GrowType))
            return false;
        if (stage != StageOf(character, getState) + 1)
            return false;
        int levelGate = RequiredLevelForStage(stage);
        if (levelGate < 0 || character.Level < levelGate)
            return false;
        byte branch = BranchOf(character.GrowType);
        return branch > 0 || character.Job is JobIds.DarkKnight or JobIds.Creator;
    }

    // ---- awakening quests ----
    //
    // Stage 1: 9001+job (PLACEHOLDER -- see header).
    // Stage 2: 9101+job (PLACEHOLDER -- see header).
    // Stage 3: 6413 (phase 1) -> 6423 (phase 2), VERIFIED IDs from the
    // Codex source (SkillAwakeningConditions / SkillAwakeningQualification).

    public const int PlaceholderQuestIdBaseStage1 = 9001;
    public const int PlaceholderQuestIdBaseStage2 = 9101;

    public const int ThirdAwakeningPhase1QuestId = 6413;
    public const int ThirdAwakeningPhase2QuestId = 6423;

    public static int QuestIdForJobStage1(byte job) => PlaceholderQuestIdBaseStage1 + job;

    public static int QuestIdForJobStage2(byte job) => PlaceholderQuestIdBaseStage2 + job;

    // The stage a quest belongs to (0 = not an awakening quest).
    public static int QuestStage(int questId)
    {
        if (questId >= PlaceholderQuestIdBaseStage1 && questId < PlaceholderQuestIdBaseStage1 + JobIds.Count)
            return 1;
        if (questId >= PlaceholderQuestIdBaseStage2 && questId < PlaceholderQuestIdBaseStage2 + JobIds.Count)
            return 2;
        if (questId is ThirdAwakeningPhase1QuestId or ThirdAwakeningPhase2QuestId)
            return 3;
        return 0;
    }

    public static bool IsAwakeningQuest(int questId) => QuestStage(questId) != 0;

    public static QuestDefinition? GetQuestDefinition(int questId)
    {
        int stage = QuestStage(questId);
        if (stage == 0)
            return null;
        if (questId == ThirdAwakeningPhase1QuestId)
            return new QuestDefinition(6413, "三觉·一阶段（已确认 ID）", null, 100, QuestObjectiveKind.Talk, 1, 0, 0);
        if (questId == ThirdAwakeningPhase2QuestId)
            return new QuestDefinition(6423, "三觉·二阶段（已确认 ID）", ThirdAwakeningPhase1QuestId, 100, QuestObjectiveKind.Talk, 1, 0, 0);
        byte job = (byte)(stage == 1
            ? questId - PlaceholderQuestIdBaseStage1
            : questId - PlaceholderQuestIdBaseStage2);
        string stageName = stage == 1 ? "一觉" : "二觉";
        return new QuestDefinition(
            questId,
            $"{stageName}（占位） {JobIds.ChineseName(job)}",
            null,
            RequiredLevelForStage(stage),
            QuestObjectiveKind.Talk,
            1,
            0,
            0);
    }

    // Awakening quests acceptable right now for this character: the
    // quest for the NEXT stage only, when eligible and not already
    // accepted/completed.
    public static IReadOnlyList<int> ListAcceptableIds(Character character, Func<int, QuestState> getState)
    {
        int stage = StageOf(character, getState) + 1;
        if (stage < 1 || stage > MaxStage)
            return Array.Empty<int>();
        if (!IsEligibleForStage(character, stage, getState))
            return Array.Empty<int>();
        if (stage == 3)
        {
            if (getState(ThirdAwakeningPhase1QuestId) == QuestState.NotAccepted)
                return new[] { ThirdAwakeningPhase1QuestId };
            if (getState(ThirdAwakeningPhase1QuestId) >= QuestState.Completed
                && getState(ThirdAwakeningPhase2QuestId) == QuestState.NotAccepted)
                return new[] { ThirdAwakeningPhase2QuestId };
            return Array.Empty<int>();
        }
        int questId = stage == 1 ? QuestIdForJobStage1(character.Job) : QuestIdForJobStage2(character.Job);
        if (getState(questId) != QuestState.NotAccepted)
            return Array.Empty<int>();
        return new[] { questId };
    }

    // ---- awakened job titles (DISPLAY ONLY, placeholder) ----
    //
    // See header: titles are rendered by the client from its PVF by
    // (job, branch, stage); no packet carries them and no title table
    // exists in any server source. This method is a placeholder for
    // future display tooling and is NOT used by any packet path.
    // Do NOT fill it from memory -- extract from PVF.
    public static string AwakenedTitle(byte job, byte branch, int stage) => "待确认";

    // ---- 合金战士 (Alloy Warrior): Male Gunner's advancement (S4) ----
    //
    // User (2026-11-20): S4's new job 合金战士 is the advancement of
    // 男神枪手 (job 2). It is a grow BRANCH of job 2, not a new job ID
    // (job IDs are 0-15, shared by S4 and 37.8; see JobIds.cs).
    // The branch is set AT CREATION (op5 SelectedGrow -- see header);
    // there is no post-creation job-change step, and awakening never
    // changes it.
    //
    // Searched 2026-11-20, zero hits everywhere:
    // - Codex S4 source: "合金战士" / "Alloy" / "合金" -- 0 hits.
    // - The rewrite (~/workspace/dnf-rewrite/src) -- 0 hits.
    // - The S4 protocol package (Protocol.md, Opcodes CSVs,
    //   Protobuf.json) -- 0 hits.
    // So the branch NUMBER for 合金战士 is NOT set here. It is a
    // configurable constant left at Unknown (-1) until a real S4
    // client confirms it. Do NOT hard-guess it.
    //
    // How to confirm: create an 合金战士 in the S4 client (picked at
    // creation), then read the GrowType byte from the roster
    // (subtype-2) or town (subtype-0/1) packet -- branch =
    // packed & 0x0F. Then set AlloyWarriorBranch below to that number
    // and re-run the tests. Hypothesis only (NOT a fact): branch 5 is
    // the only free branch slot (branches 1-4 are the four classic
    // Male Gunner advancements; the branch range is 0-5 per
    // CharacterGrowthProfile), so 5 is the candidate. Do NOT set it
    // without the client check.
    //
    // While the branch is unknown, IsAlloyWarriorBranch returns false
    // (safe default: nothing claims to be an Alloy Warrior).

    public const byte AlloyWarriorBaseJob = JobIds.MaleGunner; // 2, user-confirmed

    public const int AlloyWarriorBranchUnknown = -1;

    // Set to the confirmed branch number (0-5) after the real-client
    // check above. -1 = unknown, do not ship a guessed value.
    public const int AlloyWarriorBranch = AlloyWarriorBranchUnknown;

    public static bool IsAlloyWarrior(Character character)
        => character.Job == AlloyWarriorBaseJob
            && AlloyWarriorBranch >= 0
            && BranchOf(character.GrowType) == AlloyWarriorBranch;

    public static bool IsAlloyWarriorBranch(byte branch)
        => AlloyWarriorBranch >= 0 && branch == AlloyWarriorBranch;
}
