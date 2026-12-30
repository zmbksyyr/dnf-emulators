#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public enum PartyRunResumeActionR1725
{
    Load,
    ResumeCombat,
    ClaimReward,
    DeliverReward,
    Depart,
    Complete
}

public sealed record PartyRunMemberR1725(
    SpecialDungeonOwner Owner,
    bool Active,
    bool Loaded,
    bool Cleared,
    bool RewardCommitted,
    bool RewardDelivered,
    bool Departed,
    bool Abandoned,
    bool Cancelled)
{
    public PartyRunResumeActionR1725 ResumeAction =>
        Departed || Abandoned || Cancelled || !Active ? PartyRunResumeActionR1725.Complete :
        !Loaded ? PartyRunResumeActionR1725.Load :
        !Cleared ? PartyRunResumeActionR1725.ResumeCombat :
        !RewardCommitted ? PartyRunResumeActionR1725.ClaimReward :
        !RewardDelivered ? PartyRunResumeActionR1725.DeliverReward :
        PartyRunResumeActionR1725.Depart;
}

public sealed record PartyRunSnapshotR1725(
    string RunId,
    string Content,
    string RulesHash,
    long Revision,
    bool Closed,
    byte[] Payload,
    PartyRunMemberR1725[] Members);

/// <summary>
/// Shared party-run lifecycle over the existing special-dungeon tables.
/// It adds no schema: member-specific receipts make load, clear, reward delivery
/// and departure replayable without allowing one member to consume another's state.
/// </summary>
public sealed partial class SqliteSpecialDungeonStore
{
    private const string PartyPrefixR1725 = "party-r1725:";
    private const string PartyStartKeyR1729 = PartyPrefixR1725 + "started";

    public bool BeginPartyRunR1729(
        SpecialDungeonOwner actor,
        string runId,
        string content,
        string rulesHash,
        byte[] payload,
        byte[] identity,
        byte[] response,
        IReadOnlyList<SpecialDungeonOwner> roster)
    {
        if (actor.Account < 0 || actor.Character <= 0 ||
            !Guid.TryParseExact(runId, "N", out Guid id) || id == Guid.Empty ||
            string.IsNullOrWhiteSpace(content) || content.Length > 80 ||
            rulesHash.Length != 64 || rulesHash.Any(ch => !Uri.IsHexDigit(ch)) ||
            payload.Length is < 1 or > 2097152 || identity.Length is < 1 or > 65536 ||
            response.Length is < 1 or > 2097152 || roster.Count is < 1 or > 64 ||
            roster.Any(owner => owner.Account < 0 || owner.Character <= 0) ||
            roster.Select(owner => owner.Account).Distinct().Count() != roster.Count ||
            roster.Select(owner => owner.Character).Distinct().Count() != roster.Count ||
            !roster.Contains(actor))
            throw new ArgumentException("Invalid party run start");

        byte[] requestHash = SHA256.HashData(identity);
        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand existing = db.CreateCommand())
        {
            existing.Transaction = tx;
            existing.CommandText = """
                SELECT r.content,r.rules_hash,r.payload,r.closed,q.request_hash
                FROM special_dungeon_run r
                LEFT JOIN special_dungeon_receipt q ON q.run_id=r.run_id AND q.operation_key=$key
                WHERE r.run_id=$run
                """;
            existing.Parameters.AddWithValue("$run", runId);
            existing.Parameters.AddWithValue("$key", PartyStartKeyR1729);
            using SqliteDataReader row = existing.ExecuteReader();
            if (row.Read())
            {
                bool same = row.GetString(0) == content &&
                    row.GetString(1).Equals(rulesHash, StringComparison.OrdinalIgnoreCase) &&
                    ((byte[])row[2]).AsSpan().SequenceEqual(payload) && !row.GetBoolean(3) &&
                    !row.IsDBNull(4) && ((byte[])row[4]).AsSpan().SequenceEqual(requestHash);
                if (row.Read()) throw new InvalidDataException("Duplicate party run identity");
                if (!same) return false;
                using SqliteCommand members = db.CreateCommand();
                members.Transaction = tx;
                members.CommandText = """
                    SELECT account_id,character_id,active FROM special_dungeon_member
                    WHERE run_id=$run ORDER BY character_id
                    """;
                members.Parameters.AddWithValue("$run", runId);
                var saved = new List<(SpecialDungeonOwner Owner, bool Active)>();
                using SqliteDataReader memberRows = members.ExecuteReader();
                while (memberRows.Read())
                    saved.Add((new(memberRows.GetInt64(0), memberRows.GetInt64(1)), memberRows.GetBoolean(2)));
                return saved.Count == roster.Count && saved.All(member => member.Active) &&
                    saved.Select(member => member.Owner).ToHashSet().SetEquals(roster);
            }
        }

        foreach (SpecialDungeonOwner owner in roster)
        {
            using SqliteCommand collision = db.CreateCommand();
            collision.Transaction = tx;
            collision.CommandText = """
                SELECT EXISTS(
                  SELECT 1 FROM special_dungeon_member m
                  JOIN character c ON c.character_id=m.character_id AND c.account_id=m.account_id
                  WHERE m.character_id=$character AND m.active=1)
                """;
            collision.Parameters.AddWithValue("$character", owner.Character);
            if (Convert.ToInt32(collision.ExecuteScalar()) != 0) return false;
        }

        using (SqliteCommand run = db.CreateCommand())
        {
            run.Transaction = tx;
            run.CommandText = """
                INSERT INTO special_dungeon_run(run_id,content,rules_hash,revision,payload,closed)
                VALUES($run,$content,$rules,0,$payload,0)
                """;
            run.Parameters.AddWithValue("$run", runId);
            run.Parameters.AddWithValue("$content", content);
            run.Parameters.AddWithValue("$rules", rulesHash.ToLowerInvariant());
            run.Parameters.AddWithValue("$payload", payload);
            if (run.ExecuteNonQuery() != 1) return false;
        }
        foreach (SpecialDungeonOwner owner in roster)
        {
            using SqliteCommand member = db.CreateCommand();
            member.Transaction = tx;
            member.CommandText = """
                INSERT INTO special_dungeon_member(run_id,character_id,account_id,active)
                SELECT $run,$character,$account,1
                WHERE EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
                """;
            member.Parameters.AddWithValue("$run", runId);
            member.Parameters.AddWithValue("$character", owner.Character);
            member.Parameters.AddWithValue("$account", owner.Account);
            if (member.ExecuteNonQuery() != 1) return false;
        }
        using (SqliteCommand receipt = db.CreateCommand())
        {
            receipt.Transaction = tx;
            receipt.CommandText = """
                INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
                VALUES($run,$key,$hash,0,$response)
                """;
            receipt.Parameters.AddWithValue("$run", runId);
            receipt.Parameters.AddWithValue("$key", PartyStartKeyR1729);
            receipt.Parameters.AddWithValue("$hash", requestHash);
            receipt.Parameters.AddWithValue("$response", response);
            if (receipt.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    public static string PartyMemberKeyR1725(string phase, long character)
    {
        if (character <= 0 || phase.Length is < 1 or > 24 ||
            phase.Any(ch => ch is not (>= 'a' and <= 'z') and not (>= '0' and <= '9') and not '-'))
            throw new ArgumentException("Invalid party member operation", nameof(phase));
        return $"{PartyPrefixR1725}{phase}:{character}";
    }

    public string[] ActivePartyRunsR1729(SpecialDungeonOwner actor, string content)
    {
        if (actor.Account < 0 || actor.Character <= 0 || string.IsNullOrWhiteSpace(content) || content.Length > 80)
            return Array.Empty<string>();
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT r.run_id FROM special_dungeon_run r
            JOIN special_dungeon_member m USING(run_id)
            WHERE r.content=$content AND r.closed=0 AND m.active=1
              AND m.account_id=$account AND m.character_id=$character
            ORDER BY r.run_id
            """;
        command.Parameters.AddWithValue("$content", content);
        command.Parameters.AddWithValue("$account", actor.Account);
        command.Parameters.AddWithValue("$character", actor.Character);
        var runs = new List<string>();
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read()) runs.Add(row.GetString(0));
        return runs.ToArray();
    }

    public PartyRunSnapshotR1725? PartySnapshotR1725(
        SpecialDungeonOwner actor, string runId)
    {
        if (actor.Account < 0 || actor.Character <= 0 ||
            !Guid.TryParseExact(runId, "N", out Guid id) || id == Guid.Empty)
            return null;

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: true);
        string content;
        string rules;
        long revision;
        bool closed;
        byte[] payload;
        using (SqliteCommand run = db.CreateCommand())
        {
            run.Transaction = tx;
            run.CommandText = """
                SELECT r.content,r.rules_hash,r.revision,r.closed,r.payload
                FROM special_dungeon_run r
                JOIN special_dungeon_member m USING(run_id)
                WHERE r.run_id=$run AND m.account_id=$account AND m.character_id=$character
                """;
            run.Parameters.AddWithValue("$run", runId);
            run.Parameters.AddWithValue("$account", actor.Account);
            run.Parameters.AddWithValue("$character", actor.Character);
            using SqliteDataReader row = run.ExecuteReader();
            if (!row.Read()) return null;
            content = row.GetString(0);
            rules = row.GetString(1);
            revision = row.GetInt64(2);
            closed = row.GetBoolean(3);
            payload = (byte[])row[4];
            if (row.Read()) throw new InvalidDataException("Duplicate party run membership");
        }

        var members = new List<PartyRunMemberR1725>();
        using (SqliteCommand roster = db.CreateCommand())
        {
            roster.Transaction = tx;
            roster.CommandText = """
                SELECT m.account_id,m.character_id,m.active,
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$loaded || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$cleared || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$reward || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$delivered || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$departed || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$abandoned || m.character_id),
                  EXISTS(SELECT 1 FROM special_dungeon_receipt p WHERE p.run_id=m.run_id
                    AND p.operation_key=$cancelled || m.character_id)
                FROM special_dungeon_member m WHERE m.run_id=$run ORDER BY m.character_id
                """;
            roster.Parameters.AddWithValue("$run", runId);
            roster.Parameters.AddWithValue("$loaded", PartyPrefixR1725 + "loaded:");
            roster.Parameters.AddWithValue("$cleared", PartyPrefixR1725 + "cleared:");
            roster.Parameters.AddWithValue("$reward", PartyPrefixR1725 + "reward-commit:");
            roster.Parameters.AddWithValue("$delivered", PartyPrefixR1725 + "reward-delivered:");
            roster.Parameters.AddWithValue("$departed", PartyPrefixR1725 + "departed:");
            roster.Parameters.AddWithValue("$abandoned", PartyPrefixR1725 + "abandoned:");
            roster.Parameters.AddWithValue("$cancelled", PartyPrefixR1725 + "cancelled:");
            using SqliteDataReader row = roster.ExecuteReader();
            while (row.Read())
            {
                members.Add(new(
                    new(row.GetInt64(0), row.GetInt64(1)),
                    row.GetBoolean(2), row.GetBoolean(3), row.GetBoolean(4),
                    row.GetBoolean(5), row.GetBoolean(6), row.GetBoolean(7), row.GetBoolean(8),
                    row.GetBoolean(9)));
            }
        }
        tx.Commit();
        if (members.Count == 0 || members.Select(member => member.Owner.Account).Distinct().Count() != members.Count ||
            members.Select(member => member.Owner.Character).Distinct().Count() != members.Count)
            throw new InvalidDataException("Invalid party run roster");
        return new(runId, content, rules, revision, closed, payload, members.ToArray());
    }

    public bool AcknowledgePartyMemberR1725(
        SpecialDungeonOwner actor, string runId, string phase,
        byte[] identity, byte[] response, bool rewardlessDeparture = false) =>
        AcknowledgeMember(actor, runId, phase, identity, response, rewardlessDeparture, false);

    // A recovered town grant has no live raid UI. Never synthesize card acknowledgements.
    public bool DepartAfterRaidRewardRecovery(SpecialDungeonOwner actor, string runId) =>
        FindReceipt(actor.Account, actor.Character, runId, PartyMemberKeyR1725("reward-deferred", actor.Character), [1]) != null &&
        AcknowledgeMember(actor, runId, "departed", "town-recovery"u8.ToArray(), [1], false, true);

    private bool AcknowledgeMember(SpecialDungeonOwner actor, string runId, string phase,
        byte[] identity, byte[] response, bool rewardlessDeparture, bool recoveredInTown)
    {
        if (identity.Length is < 1 or > 65536 || response.Length is < 1 or > 2097152)
            throw new ArgumentException("Invalid party member acknowledgement");
        string key = PartyMemberKeyR1725(phase, actor.Character);
        string? prerequisite = phase switch
        {
            // Allow C37 "loaded" without forcing a prior c2367 row in SQL,
            // so both generic party runs and Michaela Home Lobby / re-entry loads
            // never deadlock on a missing or stale c2367 location receipt.
            "loaded" => null,
            // Native 1.1.0 records C2367 before the first C37 load acknowledgement.
            // It establishes the owned raid location; it is not a clear signal.
            "c2367" => PartyStartKeyR1729,
            "cleared" => PartyMemberKeyR1725("loaded", actor.Character),
            "reward-deferred" => PartyMemberKeyR1725("reward-draw", actor.Character),
            "departed" when recoveredInTown => PartyMemberKeyR1725("reward-commit", actor.Character),
            "result-open" => PartyMemberKeyR1725("reward-commit", actor.Character),
            "card-0" => PartyMemberKeyR1725("result-open", actor.Character),
            "card-1" => PartyMemberKeyR1725("card-0", actor.Character),
            "card-2" => PartyMemberKeyR1725("card-1", actor.Character),
            "result-done" => PartyMemberKeyR1725("card-2", actor.Character),
            "reward-delivered" => PartyMemberKeyR1725("result-done", actor.Character),
            "departed" when rewardlessDeparture => PartyMemberKeyR1725("cleared", actor.Character),
            "departed" => PartyMemberKeyR1725("reward-delivered", actor.Character),
            "abandoned" => PartyMemberKeyR1725("loaded", actor.Character),
            "cancelled" => PartyStartKeyR1729,
            _ when TryPartyStagePhaseR1750(phase,out int stageR1750,out bool clearR1750) =>
                clearR1750
                    ? (stageR1750 == 0
                        ? PartyMemberKeyR1725("loaded", actor.Character)
                        : PartyMemberKeyR1725($"stage-{stageR1750 - 1}-clear", actor.Character))
                    : stageR1750 == 0
                        ? PartyStartKeyR1729
                        : PartyMemberKeyR1725($"stage-{stageR1750 - 1}-clear",actor.Character),
            _ => throw new ArgumentException("Unsupported party member phase", nameof(phase))
        };
        byte[] requestHash = SHA256.HashData(identity);

        using SqliteConnection db = factory.Open();
        using SqliteTransaction tx = db.BeginTransaction(deferred: false);
        using (SqliteCommand replay = db.CreateCommand())
        {
            replay.Transaction = tx;
            replay.CommandText = """
                SELECT request_hash FROM special_dungeon_receipt
                WHERE run_id=$run AND operation_key=$key
                """;
            replay.Parameters.AddWithValue("$run", runId);
            replay.Parameters.AddWithValue("$key", key);
            if (replay.ExecuteScalar() is byte[] previous)
                return previous.AsSpan().SequenceEqual(requestHash);
        }

        using (SqliteCommand receipt = db.CreateCommand())
        {
            receipt.Transaction = tx;
            receipt.CommandText = """
                INSERT INTO special_dungeon_receipt(run_id,operation_key,request_hash,revision,response)
                SELECT r.run_id,$key,$hash,r.revision+1,$response
                FROM special_dungeon_run r
                JOIN special_dungeon_member m USING(run_id)
                WHERE r.run_id=$run AND r.closed=0 AND m.active=1
                  AND m.account_id=$account AND m.character_id=$character
                  AND ($prerequisite IS NULL OR EXISTS(
                    SELECT 1 FROM special_dungeon_receipt p
                    WHERE p.run_id=r.run_id AND p.operation_key=$prerequisite))
                """;
            receipt.Parameters.AddWithValue("$run", runId);
            receipt.Parameters.AddWithValue("$key", key);
            receipt.Parameters.AddWithValue("$hash", requestHash);
            receipt.Parameters.AddWithValue("$response", response);
            receipt.Parameters.AddWithValue("$account", actor.Account);
            receipt.Parameters.AddWithValue("$character", actor.Character);
            receipt.Parameters.AddWithValue("$prerequisite", (object?)prerequisite ?? DBNull.Value);
            if (receipt.ExecuteNonQuery() != 1) return false;
        }

        if (phase is "departed" or "abandoned" or "cancelled")
        {
            using SqliteCommand release = db.CreateCommand();
            release.Transaction = tx;
            release.CommandText = """
                UPDATE special_dungeon_member SET active=0
                WHERE run_id=$run AND account_id=$account AND character_id=$character AND active=1
                """;
            release.Parameters.AddWithValue("$run", runId);
            release.Parameters.AddWithValue("$account", actor.Account);
            release.Parameters.AddWithValue("$character", actor.Character);
            if (release.ExecuteNonQuery() != 1) return false;
        }

        using (SqliteCommand advance = db.CreateCommand())
        {
            advance.Transaction = tx;
            advance.CommandText = """
                UPDATE special_dungeon_run SET revision=revision+1,
                  closed=CASE WHEN $departed=1 AND NOT EXISTS(
                    SELECT 1 FROM special_dungeon_member m
                    WHERE m.run_id=$run AND m.active=1) THEN 1 ELSE closed END
                WHERE run_id=$run AND closed=0
                """;
            advance.Parameters.AddWithValue("$run", runId);
            advance.Parameters.AddWithValue("$departed", phase is "departed" or "abandoned" or "cancelled" ? 1 : 0);
            if (advance.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    private static bool TryPartyStagePhaseR1750(string phase, out int stage, out bool clear)
    {
        stage = -1;
        clear = false;
        const string prefix = "stage-";
        if (!phase.StartsWith(prefix,StringComparison.Ordinal)) return false;
        int split = phase.IndexOf('-',prefix.Length);
        if (split <= prefix.Length || !int.TryParse(phase.AsSpan(prefix.Length,split-prefix.Length),out stage) ||
            stage is < 0 or > 255) return false;
        string suffix = phase[(split + 1)..];
        clear = suffix == "clear";
        return clear || suffix == "c2367";
    }

    public int PartyCompletedStagesR1750(SpecialDungeonOwner actor, string runId)
    {
        PartyRunSnapshotR1725? snapshot = PartySnapshotR1725(actor,runId);
        if (snapshot == null || snapshot.Closed) return -1;
        using SqliteConnection db = factory.Open();
        using SqliteCommand command = db.CreateCommand();
        command.CommandText = """
            SELECT operation_key FROM special_dungeon_receipt
            WHERE run_id=$run AND operation_key LIKE $prefix
            """;
        command.Parameters.AddWithValue("$run",runId);
        command.Parameters.AddWithValue("$prefix",PartyPrefixR1725 + "stage-%-clear:" + actor.Character);
        var stages = new HashSet<int>();
        using SqliteDataReader row = command.ExecuteReader();
        while (row.Read())
        {
            string key = row.GetString(0);
            string phase = key[PartyPrefixR1725.Length..key.LastIndexOf(':')];
            if (!TryPartyStagePhaseR1750(phase,out int stage,out bool clear) || !clear || !stages.Add(stage))
                throw new InvalidDataException("Invalid party stage receipt");
        }
        for (int expected=0; expected<stages.Count; expected++)
            if (!stages.Contains(expected)) throw new InvalidDataException("Non-contiguous party stage receipts");
        return stages.Count;
    }
}

public static class Cn110PartyMemberEconomyR1725
{
    public static SpecialDungeonCommitResult? CommitReward(
        SqliteSpecialDungeonStore runs,
        SqliteInventoryStore inventory,
        SpecialDungeonOwner actor,
        string runId,
        byte[] claimIdentity,
        byte[] response,
        IReadOnlyList<SpecialDungeonEconomy> economy,
        IReadOnlyList<SpecialDungeonQuestProgress>? quests = null,
        string? playClearCounter = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(inventory);
        if (claimIdentity.Length is < 1 or > 65536 || response.Length is < 1 or > 2097152 ||
            economy.Count == 0 || economy.Any(change => change.Owner != actor) ||
            quests?.Any(change => change.Owner != actor) == true)
            throw new ArgumentException("Invalid per-member reward claim");

        string key = SqliteSpecialDungeonStore.PartyMemberKeyR1725("reward-commit", actor.Character);
        byte[] identity = BoundIdentity(runId, actor, claimIdentity);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            PartyRunSnapshotR1725? snapshot = runs.PartySnapshotR1725(actor, runId);
            PartyRunMemberR1725? member = snapshot?.Members.SingleOrDefault(candidate => candidate.Owner == actor);
            if (snapshot == null || snapshot.Closed || member is not { Active: true, Cleared: true }) return null;
            SpecialDungeonCommitResult? replay = runs.FindReceipt(
                actor.Account, actor.Character, runId, key, identity);
            if (replay != null) return replay;

            var checkpoint = new SpecialDungeonCheckpoint(
                runId, snapshot.Content, snapshot.RulesHash, snapshot.Revision, snapshot.Payload);
            SpecialDungeonCommitResult? committed = inventory.CommitSpecialDungeon(
                actor, checkpoint, snapshot.Members.Select(candidate => candidate.Owner).ToArray(),
                key, identity, response, economy, quests, playClearCounter: playClearCounter);
            if (committed != null) return committed;
        }
        return runs.FindReceipt(actor.Account, actor.Character, runId, key, identity);
    }

    private static byte[] BoundIdentity(
        string runId, SpecialDungeonOwner actor, byte[] claimIdentity)
    {
        byte[] digest = SHA256.HashData(claimIdentity);
        return Encoding.UTF8.GetBytes(
            $"{runId}|{actor.Account}|{actor.Character}|{Convert.ToHexString(digest)}");
    }
}
