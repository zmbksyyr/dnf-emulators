// S4 (V34.1.6.0) jobs.
//
// The user stated on 2026-11-20 16:21 that S4 has new jobs ("S4有新职业的").
// What the sources actually show:
//
// 1. S4 and 37.8 share the SAME job ID space (0-15). The 16-entry JobTags
//    arrays in the Codex S4 source are identical to the ones in the 37.8
//    lineage (live7 clean backup). There is no new job ID in S4 vs 37.8.
//    See JobIds.cs for the full table and its sources.
//
// 2. The "new jobs" are IDs 13/14/15 (魔枪士 / 女圣职者 / 枪剑士）:
//    they are present in the 16-entry JobTags arrays but ABSENT from the
//    truncated 13-entry tables (ItemMetadataResolver.GetJobKey,
//    ChronicleRefineJobMatcher.JobNames, ExperienceItemDefinition.
//    CharacterJobLabels), which only cover IDs 0-12. A client that only
//    knows the 13-job set cannot offer or resolve jobs 13-15; the S4
//    client can, so they read as "new" in S4.
//
// 3. 弓箭手 (Archer) is NOT in any server source: both the S4 Codex source
//    and the 37.8 live7 source cap Job at 15 (job > 15 is rejected, e.g.
//    Codex GameWorld/TutorialRouteResolver.cs:35 and
//    Network/Builders/RosterBodyBuilder.cs:225). If the real S4 client
//    offers Archer at character creation, it would need a job ID 16,
//    which this codebase cannot represent. That needs a real-client check:
//    create an Archer in the S4 client and see which job byte it sends
//    (CREATE_CHARACTER, S4 cmd 5). Do NOT add a job 16 from memory.
//
// 4. The S4 protocol package (DNF_V34.1.6.0_Protocol.md, Opcodes CSVs,
//    Protobuf.json) contains NO job definitions. The job table comes from
//    server sources (Codex S4 source + live7 + S9A1), not from the
//    protocol docs.
//
// 5. CREATE_CHARACTER is S4 cmd 5 (DNF_V34.1.6.0_Opcodes_cmd.csv:7).
//    The create packet carries the job byte; the server must accept any
//    job 0-15 (JobIds.IsValidJob). The rewrite has no character-create
//    flow yet (first-login auto-create makes a job-0 character); when the
//    create flow is added, it must accept the new jobs 13-15, not just 0-12.

namespace DnfServer.Game.Characters;

public static class S4Jobs
{
    // The "new" jobs in S4: present in the 16-entry JobTags arrays, absent
    // from the truncated 13-entry tables (IDs 0-12 only).
    public const byte Lancer = JobIds.Lancer;              // 13 魔枪士
    public const byte FemalePriest = JobIds.FemalePriest;  // 14 女圣职者
    public const byte Agent = JobIds.Agent;                // 15 枪剑士

    public static readonly byte[] NewJobs = { Lancer, FemalePriest, Agent };

    public static bool IsNewJob(byte job) => job is Lancer or FemalePriest or Agent;

    // S4 uses the same job table as 37.8 (JobIds). These forwarders exist
    // so S4 code reads S4Jobs.X instead of reaching into JobIds directly.
    public static bool IsValidJob(byte job) => JobIds.IsValidJob(job);
    public static string JobTag(byte job) => JobIds.JobTag(job);
    public static string ChineseName(byte job) => JobIds.ChineseName(job);
}
