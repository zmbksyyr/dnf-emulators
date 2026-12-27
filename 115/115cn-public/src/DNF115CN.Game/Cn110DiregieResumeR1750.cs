#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private static readonly TimeSpan ExplicitResumeGrantLifetimeR1796 = TimeSpan.FromMinutes(5);
    private readonly Dictionary<SpecialDungeonOwner, (string RunId, DateTimeOffset ExpiresAt)> explicitResumeGrantsR1796 = new();

    private enum DiregieResumePayloadMatchR1796
    {
        ExactSameGroup,
        RebindableVerified,
        LegacyMissingIdentity,
        Mismatch
    }

    internal static string ComputeDiregieRouteFingerprintR1796(QuestAdventureProfile[] route)
    {
        string spec = string.Join(",", route.Select(stage => stage.Id));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(spec));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    internal static string FormatDiregieRosterIdentityR1796(IReadOnlyList<SpecialDungeonOwner> owners) =>
        string.Join(",", owners
            .OrderBy(owner => owner.Account)
            .ThenBy(owner => owner.Character)
            .Select(owner => $"{owner.Account}:{owner.Character}"));

    internal static byte[] BuildDiregiePayloadR1796(
        Cn115RaidDirectory.Snapshot group,
        QuestAdventureProfile[] route,
        PvfDiregieCatalog.Dialect dialect,
        bool dedicatedSolo,
        IReadOnlyList<SpecialDungeonOwner> owners)
    {
        string routeHash = ComputeDiregieRouteFingerprintR1796(route);
        string roster = FormatDiregieRosterIdentityR1796(owners);
        return Encoding.UTF8.GetBytes(
            $"raid=14;server={group.Server};channel={group.Channel};group={group.Key};stages={route.Length};members={owners.Count};dialect={dialect};solo={(dedicatedSolo ? 1 : 0)};route={routeHash};roster={roster};ver=2");
    }

    private bool HasProtectedPartyProgressR1796(
        SpecialDungeonOwner memberOwner,
        string content,
        string runId,
        PartyRunMemberR1725 member,
        out int completedStages,
        out bool invalidReceipts)
    {
        completedStages = 0;
        invalidReceipts = false;
        if (PartyRunStoreR1729 == null) return member.Cleared || member.RewardCommitted || member.RewardDelivered;
        try
        {
            completedStages = PartyRunStoreR1729.PartyCompletedStagesR1750(memberOwner, runId);
        }
        catch (InvalidDataException)
        {
            invalidReceipts = true;
            return true;
        }
        return member.Cleared || member.RewardCommitted || member.RewardDelivered || completedStages > 0;
    }

    private bool HasValidExplicitResumeGrantR1796(SpecialDungeonOwner owner, string runId)
    {
        if (!explicitResumeGrantsR1796.TryGetValue(owner, out var grant)) return false;
        if (grant.ExpiresAt < Clock.GetUtcNow())
        {
            explicitResumeGrantsR1796.Remove(owner);
            return false;
        }
        return string.Equals(grant.RunId, runId, StringComparison.Ordinal);
    }

    private bool ConsumeExplicitResumeGrantR1796(SpecialDungeonOwner owner, string runId)
    {
        if (!HasValidExplicitResumeGrantR1796(owner, runId)) return false;
        explicitResumeGrantsR1796.Remove(owner);
        return true;
    }

    private DiregieSingleRunR1740? RestoreDiregieSingleR1750(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        SpecialDungeonOwner owner,
        SpecialDungeonOwner[] owners,
        QuestAdventureProfile[] route,
        PvfDiregieCatalog.Dialect dialect,
        bool dedicatedSolo,
        out bool blocked,
        out bool cleared,
        out string? blockedNotice)
    {
        blocked = false;
        cleared = false;
        blockedNotice = null;
        if (PartyRunStoreR1729 == null) return null;

        DiregieSingleRunR1740? restored = null;
        string? restoredGrantRunId = null;

        foreach (string runId in PartyRunStoreR1729.ActivePartyRunsR1729(
            owner, Cn110DiregieSinglePlayableR1740.Content))
        {
            PartyRunSnapshotR1725? snapshot = PartyRunStoreR1729.PartySnapshotR1725(owner, runId);
            PartyRunMemberR1725? member = snapshot?.Members.SingleOrDefault(row => row.Owner == owner);
            if (snapshot is not { Closed: false } || member is not { Active: true }) continue;

            if (raids.FindRun(runId) != null)
            {
                blocked = true;
                blockedNotice ??= "检测到仍在运行中的狄瑞吉进度，原进度已保留，请先返回原攻坚队。";
                log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie active run is still owned by another live group: " + runId, c.ConnectionId);
                continue;
            }

            if (!member.Loaded)
            {
                if (!PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner, runId, "cancelled",
                    Encoding.UTF8.GetBytes($"diregie-detached:{runId}:cancelled"), [1]))
                {
                    blocked = true;
                    blockedNotice ??= "检测到未完成的狄瑞吉进度，无法清理未装载记录，原进度已保留。";
                    log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie unloaded run could not be cancelled: " + runId, c.ConnectionId);
                }
                continue;
            }

            int stage;
            try { stage = PartyRunStoreR1729.PartyCompletedStagesR1750(owner, runId); }
            catch (InvalidDataException ex)
            {
                blocked = true;
                blockedNotice ??= "检测到狄瑞吉阶段回执异常，原进度已保留；请查看日志或输入 #raid abandon 明确放弃。";
                log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie stage receipts are invalid: " + ex.Message, c.ConnectionId);
                continue;
            }

            bool membersMatch = snapshot.Members.Length == owners.Length &&
                snapshot.Members.All(m => m.Active) &&
                snapshot.Members.Select(m => m.Owner).ToHashSet().SetEquals(owners);

            bool allMembersConsistent = membersMatch;
            if (allMembersConsistent && owners.Length > 1)
            {
                foreach (PartyRunMemberR1725 row in snapshot.Members)
                {
                    if (!row.Loaded || row.Cleared != member.Cleared)
                    {
                        allMembersConsistent = false;
                        break;
                    }
                    try
                    {
                        if (PartyRunStoreR1729.PartyCompletedStagesR1750(row.Owner, runId) != stage)
                        {
                            allMembersConsistent = false;
                            break;
                        }
                    }
                    catch (InvalidDataException)
                    {
                        allMembersConsistent = false;
                        break;
                    }
                }
            }

            DiregieResumePayloadMatchR1796 match = EvaluateDiregieResumePayloadR1796(
                snapshot.Payload, group, route, dialect, dedicatedSolo, owners);

            if (stage == 0 && !member.Cleared &&
                match != DiregieResumePayloadMatchR1796.ExactSameGroup)
            {
                bool anyTeammateProtected = false;
                foreach (PartyRunMemberR1725 row in snapshot.Members)
                {
                    if (!row.Active) continue;
                    if (HasProtectedPartyProgressR1796(row.Owner, snapshot.Content, runId, row, out _, out _))
                    {
                        anyTeammateProtected = true;
                        break;
                    }
                }
                if (!anyTeammateProtected &&
                    PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner, runId, "abandoned",
                        Encoding.UTF8.GetBytes($"diregie-stale-stage0:{runId}:abandoned"), [1]))
                {
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        "Diregie stale zero-progress run abandoned: " + runId, c.ConnectionId);
                    continue;
                }
            }

            bool validStageBounds = stage >= 0 && stage <= route.Length &&
                (stage == route.Length) == member.Cleared;

            if (restored != null || snapshot.RulesHash != Cn110DiregieSinglePlayableR1740.Rules || !validStageBounds)
            {
                blocked = true;
                blockedNotice ??= $"检测到无法安全恢复的狄瑞吉进度（已完成 {Math.Max(0, stage)} 阶段），原进度已保留；请查看日志或输入 #raid abandon 明确放弃。";
                log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie durable run was preserved but could not be restored safely: " + runId, c.ConnectionId);
                continue;
            }

            if (!allMembersConsistent)
            {
                blocked = true;
                blockedNotice ??= $"检测到未完成的狄瑞吉进度（已完成 {stage} 阶段），当前角色或队伍成员与原进度不一致，原进度已保留。请使用原队伍重建续关，或输入 #raid abandon 明确放弃。";
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Diregie durable run roster mismatch preserved: {runId} stage={stage}", c.ConnectionId);
                continue;
            }

            if (match == DiregieResumePayloadMatchR1796.LegacyMissingIdentity)
            {
                if (!HasValidExplicitResumeGrantR1796(owner, runId))
                {
                    blocked = true;
                    blockedNotice ??= $"检测到旧版狄瑞吉进度（已完成 {stage} 阶段，缺少难度/路线身份字段），原进度已保留。请输入 #raid resume 明确恢复，或输入 #raid abandon 放弃旧进度。";
                    log.Write(ProtocolLogLevel.Warn, "RAID",
                        $"Diregie legacy durable run requires explicit resume/abandon choice: {runId} stage={stage}", c.ConnectionId);
                    continue;
                }
                restoredGrantRunId = runId;
            }
            else if (match == DiregieResumePayloadMatchR1796.Mismatch)
            {
                blocked = true;
                blockedNotice ??= $"检测到未完成的狄瑞吉进度（已完成 {stage} 阶段），当前难度、模式或路线版本与原存档不一致，原进度已保留。请按原配置重建续关，或输入 #raid abandon 明确放弃。";
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Diregie durable run config mismatch preserved: {runId} stage={stage} dialect={dialect}", c.ConnectionId);
                continue;
            }

            restored = new DiregieSingleRunR1740(runId, owner, route, dialect)
            {
                Stage = stage,
                DedicatedSoloR1789 = dedicatedSolo
            };
            cleared = member.Cleared;
        }

        // Also ensure no teammate owns a distinct protected Diregie archive when restoring or starting.
        if (!blocked && owners.Length > 1)
        {
            foreach (SpecialDungeonOwner mate in owners)
            {
                if (mate == owner) continue;
                foreach (string mateRunId in PartyRunStoreR1729.ActivePartyRunsR1729(mate, Cn110DiregieSinglePlayableR1740.Content))
                {
                    if (restored != null && string.Equals(mateRunId, restored.Id, StringComparison.Ordinal))
                        continue;
                    PartyRunSnapshotR1725? mateSnap = PartyRunStoreR1729.PartySnapshotR1725(mate, mateRunId);
                    PartyRunMemberR1725? mateRow = mateSnap?.Members.SingleOrDefault(r => r.Owner == mate);
                    if (mateSnap is not { Closed: false } || mateRow is not { Active: true }) continue;
                    if (HasProtectedPartyProgressR1796(mate, mateSnap.Content, mateRunId, mateRow, out int mateStages, out _))
                    {
                        blocked = true;
                        blockedNotice ??= $"队员存在未完成的狄瑞吉进度（已完成 {mateStages} 阶段），原进度已保留；请先完成或由该队员输入 #raid abandon 放弃。";
                        log.Write(ProtocolLogLevel.Warn, "RAID",
                            $"Diregie teammate protected run blocked start: run={mateRunId} char={mate.Character} stages={mateStages}", c.ConnectionId);
                        break;
                    }
                }
                if (blocked) break;
            }
        }

        if (blocked || restored == null) return null;
        try
        {
            raids.BindRun(c, restored.Id);
            diregieSingleRunsR1740.Add(group.Key, restored);
            ConsumeExplicitResumeGrantR1796(owner, restored.Id);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Diregie durable single run restored: {restored.Id} group={group.Key} dialect={dialect} stage={restored.Stage}", c.ConnectionId);
            return restored;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            blocked = true;
            blockedNotice ??= "狄瑞吉进度重新绑定失败，原进度已保留，请稍后重试或查看服务端日志。";
            log.Write(ProtocolLogLevel.Warn, "RAID", "Diregie durable run bind failed: " + ex.Message, c.ConnectionId);
            return null;
        }
    }

    private DiregieResumePayloadMatchR1796 EvaluateDiregieResumePayloadR1796(
        byte[] payload,
        Cn115RaidDirectory.Snapshot group,
        QuestAdventureProfile[] route,
        PvfDiregieCatalog.Dialect dialect,
        bool dedicatedSolo,
        IReadOnlyList<SpecialDungeonOwner> owners)
    {
        if (!TryParseKeyValuePayloadR1796(payload, out var fields))
            return DiregieResumePayloadMatchR1796.Mismatch;

        if (!fields.TryGetValue("raid", out string? raid) || raid != "14" ||
            !fields.TryGetValue("server", out string? serverText) || !byte.TryParse(serverText, out byte savedServer) ||
            !fields.TryGetValue("channel", out string? channelText) || !byte.TryParse(channelText, out byte savedChannel) ||
            !fields.TryGetValue("group", out string? savedGroupText) || !uint.TryParse(savedGroupText, out uint savedGroup) ||
            !fields.TryGetValue("stages", out string? savedStagesText) || !int.TryParse(savedStagesText, out int savedStages))
            return DiregieResumePayloadMatchR1796.Mismatch;

        if (!raids.SameEntry(savedServer, savedChannel, group.Server, group.Channel) || savedStages != route.Length)
            return DiregieResumePayloadMatchR1796.Mismatch;

        bool hasV2Identity =
            fields.TryGetValue("ver", out string? version) && version == "2" &&
            fields.TryGetValue("dialect", out string? savedDialect) &&
            fields.TryGetValue("solo", out string? savedSolo) &&
            fields.TryGetValue("route", out string? savedRoute) &&
            fields.TryGetValue("roster", out string? savedRoster) &&
            fields.TryGetValue("members", out string? savedMembers);

        if (hasV2Identity)
        {
            string expectedSolo = dedicatedSolo ? "1" : "0";
            string expectedRoute = ComputeDiregieRouteFingerprintR1796(route);
            string expectedRoster = FormatDiregieRosterIdentityR1796(owners);
            bool identityMatches =
                string.Equals(fields["dialect"], dialect.ToString(), StringComparison.Ordinal) &&
                string.Equals(fields["solo"], expectedSolo, StringComparison.Ordinal) &&
                string.Equals(fields["route"], expectedRoute, StringComparison.Ordinal) &&
                string.Equals(fields["roster"], expectedRoster, StringComparison.Ordinal) &&
                string.Equals(fields["members"], owners.Count.ToString(), StringComparison.Ordinal);
            if (!identityMatches)
                return DiregieResumePayloadMatchR1796.Mismatch;

            return savedGroup == group.Key
                ? DiregieResumePayloadMatchR1796.ExactSameGroup
                : DiregieResumePayloadMatchR1796.RebindableVerified;
        }

        // Legacy payload (missing dialect/solo/route/roster identity fields)
        if (fields.Count is not (5 or 6))
            return DiregieResumePayloadMatchR1796.Mismatch;
        if (fields.TryGetValue("members", out string? legacyMembers) &&
            legacyMembers != owners.Count.ToString())
            return DiregieResumePayloadMatchR1796.Mismatch;

        if (savedGroup == group.Key && savedServer == group.Server && savedChannel == group.Channel)
            return DiregieResumePayloadMatchR1796.ExactSameGroup;

        return DiregieResumePayloadMatchR1796.LegacyMissingIdentity;
    }

    private static bool TryParseKeyValuePayloadR1796(byte[] payload, out Dictionary<string, string> fields)
    {
        fields = new Dictionary<string, string>(StringComparer.Ordinal);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(payload); }
        catch (DecoderFallbackException) { return false; }
        foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = part.IndexOf('=');
            if (split <= 0 || split == part.Length - 1 || !fields.TryAdd(part[..split], part[(split + 1)..]))
                return false;
        }
        return fields.Count > 0;
    }

    /// <summary>
    /// Production interactive-board gate for Raid 14: when UseDiregieInteractiveBoard is active,
    /// inspect any leftover legacy staged Diregie archive so zero-progress remnants are cleared
    /// cleanly while completed-stage progress is never silently abandoned or misbound to the board.
    /// Returns true if C2089 was handled (either resumed via explicit user choice or blocked with notice).
    /// </summary>
    private async Task<bool> HandleDiregieInteractiveLegacyArchiveR1796Async(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot snapshot,
        byte[] body,
        ushort sequence,
        CancellationToken ct)
    {
        if (PartyRunStoreR1729 == null) return false;
        long actor = c.Session.SelectedCharacterId!.Value;
        var leaderSeat = snapshot.Members.FirstOrDefault(m => m.Character == actor);
        if (leaderSeat == null) return false;
        var leaderOwner = new SpecialDungeonOwner(leaderSeat.Account, leaderSeat.Character);
        var owners = snapshot.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();

        // First check whether any member holds an active staged Diregie archive.
        string? explicitResumeRunId = null;
        string? protectedRunId = null;
        int protectedStages = 0;
        bool protectedCleared = false;
        bool protectedInvalid = false;

        foreach (SpecialDungeonOwner memberOwner in owners)
        {
            foreach (string runId in PartyRunStoreR1729.ActivePartyRunsR1729(memberOwner, Cn110DiregieSinglePlayableR1740.Content))
            {
                if (raids.FindRun(runId) != null)
                {
                    protectedRunId ??= runId;
                    continue;
                }
                PartyRunSnapshotR1725? saved = PartyRunStoreR1729.PartySnapshotR1725(memberOwner, runId);
                PartyRunMemberR1725? member = saved?.Members.SingleOrDefault(r => r.Owner == memberOwner);
                if (saved is not { Closed: false } || member is not { Active: true }) continue;

                if (!member.Loaded)
                {
                    PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, runId, "cancelled",
                        Encoding.UTF8.GetBytes($"diregie-board-legacy-unloaded:{runId}:{memberOwner.Character}"), [1]);
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"Cancelled unloaded legacy staged Diregie run={runId} before interactive board start", c.ConnectionId);
                    continue;
                }

                if (!HasProtectedPartyProgressR1796(memberOwner, saved.Content, runId, member, out int stages, out bool invalid))
                {
                    // Zero-progress legacy staged remnant: clear cleanly so players migrating to the 80-node board are not locked out.
                    bool anyOtherProtected = saved.Members.Any(r =>
                        r.Active && r.Owner != memberOwner &&
                        HasProtectedPartyProgressR1796(r.Owner, saved.Content, runId, r, out _, out _));
                    if (!anyOtherProtected &&
                        PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, runId, "abandoned",
                            Encoding.UTF8.GetBytes($"diregie-board-legacy-stage0:{runId}:{memberOwner.Character}"), [1]))
                    {
                        log.Write(ProtocolLogLevel.Info, "RAID",
                            $"Abandoned zero-progress legacy staged Diregie run={runId} before interactive board start", c.ConnectionId);
                        continue;
                    }
                }

                if (memberOwner == leaderOwner && !invalid && HasValidExplicitResumeGrantR1796(leaderOwner, runId))
                {
                    explicitResumeRunId = runId;
                }
                else
                {
                    protectedRunId = runId;
                    protectedStages = stages;
                    protectedCleared = member.Cleared;
                    protectedInvalid = invalid;
                }
            }
        }

        if (explicitResumeRunId != null && protectedRunId == null)
        {
            if (HasDiregieRuntimeR1740 && adventure != null)
            {
                // Route this explicit resume request into the staged Diregie path so the player can finish/settle their legacy run.
                await StartDiregieSingleR1740(c, snapshot, body, sequence, ct);
                return true;
            }
            await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                "当前服务器未装载旧版分阶段狄瑞吉路线，无法继续旧存档；原进度已保留，如需开启互动战盘请输入 #raid abandon 放弃旧进度。"), ct);
            return true;
        }

        if (protectedRunId != null)
        {
            string stateText = protectedInvalid
                ? "回执异常"
                : protectedCleared ? "已通关待领奖" : $"已完成 {protectedStages} 阶段";
            string hint = HasDiregieRuntimeR1740 && !protectedInvalid
                ? "请输入 #raid resume 继续完成旧进度，或输入 #raid abandon 放弃旧进度后再开启互动战盘。"
                : "请输入 #raid abandon 明确放弃旧进度后再开启互动战盘。";
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Diregie interactive board start blocked by protected legacy staged run={protectedRunId} ({stateText})", c.ConnectionId);
            await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                $"检测到旧版狄瑞吉分阶段进度（{stateText}），当前为互动战盘模式，原进度已保留。{hint}"), ct);
            return true;
        }

        // Also clear detached zero-progress cross-raid locks (such as Michaela) before starting the 80-node Diregie board.
        if (!ReleaseDetachedCrossRaidRunsR1789(c, owners, "modern-raid:14", out string? blockedCrossNotice))
        {
            await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                blockedCrossNotice ?? "检测到其他攻坚战未完成的阶段进度，原进度已保留。请先完成原进度，或在聊天框输入 #raid abandon 明确放弃。"), ct);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Handles explicit player archive choices (#raid status / #raid resume / #raid abandon) via C12 party title.
    /// </summary>
    public async Task<bool> HandleRaidResumeCommandAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Cn115KeyMaterial is not { Length: 334 } keys || frame.Length < 45 || (frame.Length - 13) % 16 != 0 ||
            c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long character ||
            !Cn110CharacterBulk.InTown(c))
            return false;

        PartyCn115.CreateRequest request;
        try { request = PartyCn115.ParseCreate(Cn115PacketCipher.Transform(keys, 12, frame.Span[13..], false)); }
        catch (InvalidDataException) { return false; }

        if (request is not { Mode: 0, Action: 0 }) return false;
        string title;
        try { title = new UTF8Encoding(false, true).GetString(request.Title).Trim(); }
        catch (DecoderFallbackException) { return false; }

        if (!title.StartsWith("#raid", StringComparison.OrdinalIgnoreCase) ||
            (title.Length > 5 && title[5] != ' '))
            return false;

        await TrySend(c, 1, 12, LegionCommandCn115.Failure(MistPartyWire.FailureCode), ct);
        string notice = ExecuteRaidResumeCommandR1796(new SpecialDungeonOwner(account, character), title, c);
        await TrySend(c, 0, 488, Cn110RaidWave3.Notice(notice), ct);
        return true;
    }

    public string ExecuteRaidResumeCommandR1796(SpecialDungeonOwner owner, string command, GameConnectionState? connection = null)
    {
        if (PartyRunStoreR1729 == null)
            return "当前服务端未启用团本进度存储。";

        string normalized = command.Trim();
        string[] parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string sub = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "status";
        bool force = parts.Length >= 3 && parts[2].Equals("force", StringComparison.OrdinalIgnoreCase);

        string[] knownContents = [Cn110DiregieSinglePlayableR1740.Content, MichaelaContentR1729];
        var records = new List<(string Content, string RunId, PartyRunSnapshotR1725 Snapshot, PartyRunMemberR1725 Member, int Stages, bool Invalid, bool Live)>();
        foreach (string content in knownContents)
        {
            foreach (string runId in PartyRunStoreR1729.ActivePartyRunsR1729(owner, content))
            {
                PartyRunSnapshotR1725? snap = PartyRunStoreR1729.PartySnapshotR1725(owner, runId);
                PartyRunMemberR1725? member = snap?.Members.SingleOrDefault(r => r.Owner == owner);
                if (snap is not { Closed: false } || member is not { Active: true }) continue;
                HasProtectedPartyProgressR1796(owner, content, runId, member, out int stages, out bool invalid);
                records.Add((content, runId, snap, member, stages, invalid, HasLiveConnectedRaidMemberR1797(runId)));
            }
        }

        if (sub is "status" or "info")
        {
            if (records.Count == 0)
                return "当前角色没有挂起或保留中的团本进度。";
            var summary = new StringBuilder("当前保留团本进度：");
            foreach (var rec in records)
            {
                string raidName = rec.Content == Cn110DiregieSinglePlayableR1740.Content ? "狄瑞吉" : "米歇尔";
                string status = rec.Invalid
                    ? "回执异常"
                    : rec.Member.Cleared ? "已通关待领奖" : $"已完成 {rec.Stages} 阶段";
                bool legacyPayload = rec.Content == Cn110DiregieSinglePlayableR1740.Content &&
                    (!TryParseKeyValuePayloadR1796(rec.Snapshot.Payload, out var f) || !f.TryGetValue("ver", out var v) || v != "2");
                summary.Append($"{raidName}({status}{(legacyPayload ? ",旧版缺身份字段" : "")}{(rec.Live ? ",运行中" : "")})；");
            }
            summary.Append("可选 #raid resume 恢复 或 #raid abandon 放弃。");
            return summary.ToString();
        }

        if (sub == "resume")
        {
            var diregieRec = records.FirstOrDefault(r => r.Content == Cn110DiregieSinglePlayableR1740.Content && !r.Live);
            if (diregieRec.RunId == null)
            {
                return records.Any(r => r.Live)
                    ? "当前仍有运行中的攻坚队，请直接返回原队伍继续。"
                    : "当前没有可显式恢复的挂起狄瑞吉进度。";
            }
            if (diregieRec.Invalid)
                return "该狄瑞吉进度阶段回执异常，无法安全恢复；如需清理请输入 #raid abandon。";
            if (!HasDiregieRuntimeR1740)
                return "当前服务器未装载旧版分阶段狄瑞吉路线，无法恢复旧存档；如需开启互动战盘请输入 #raid abandon 放弃旧进度。";

            explicitResumeGrantsR1796[owner] = (diregieRec.RunId, Clock.GetUtcNow() + ExplicitResumeGrantLifetimeR1796);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Explicit resume grant recorded run={diregieRec.RunId} char={owner.Character} stages={diregieRec.Stages}",
                connection?.ConnectionId);
            return $"已确认恢复狄瑞吉进度（已完成 {diregieRec.Stages} 阶段），请在 5 分钟内重新创建并开始狄瑞吉攻坚队。";
        }

        if (sub == "abandon")
        {
            if (records.Count == 0)
            {
                explicitResumeGrantsR1796.Remove(owner);
                return "当前角色没有需要放弃的挂起团本进度。";
            }

            if (records.Any(r => r.Live))
                return "当前仍有进行中的攻坚队，请先离开或通过 NPC 放弃当前攻坚队。";

            if (!force && records.Any(r => r.Member.Cleared && !r.Member.RewardDelivered))
                return "检测到已通关但尚未领奖的团本进度，建议先恢复领奖；若确认放弃奖励，请输入 #raid abandon force。";

            int abandonedCount = 0;
            foreach (var rec in records)
            {
                string phase = rec.Member.Loaded ? "abandoned" : "cancelled";
                if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                    owner, rec.RunId, phase,
                    Encoding.UTF8.GetBytes($"explicit-raid-abandon:{rec.RunId}:{owner.Character}:{phase}"), [1]))
                {
                    CleanupReclaimedRaidRuntime(rec.RunId);
                    abandonedCount++;
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"Explicitly {phase} detached {rec.Content} run={rec.RunId} char={owner.Character} stages={rec.Stages}",
                        connection?.ConnectionId);
                }
            }
            explicitResumeGrantsR1796.Remove(owner);
            return abandonedCount > 0
                ? $"已明确放弃 {abandonedCount} 条保留的团本进度，现在可重新开启任意攻坚战。"
                : "未能放弃当前团本进度，请稍后重试或查看服务端 RAID 日志。";
        }

        return "未知指令。可用：#raid status 查看状态，#raid resume 明确恢复旧进度，#raid abandon 明确放弃旧进度。";
    }

    private int AbandonDetachedRunsByNpcR1796(GameConnectionState c, SpecialDungeonOwner owner)
    {
        if (PartyRunStoreR1729 == null) return 0;
        int count = 0;
        string[] knownContents = [Cn110DiregieSinglePlayableR1740.Content, MichaelaContentR1729];
        foreach (string content in knownContents)
        {
            foreach (string runId in PartyRunStoreR1729.ActivePartyRunsR1729(owner, content))
            {
                if (raids.FindRun(runId) != null) continue;
                PartyRunSnapshotR1725? snap = PartyRunStoreR1729.PartySnapshotR1725(owner, runId);
                PartyRunMemberR1725? member = snap?.Members.SingleOrDefault(r => r.Owner == owner);
                if (snap is not { Closed: false } || member is not { Active: true }) continue;
                string phase = member.Loaded ? "abandoned" : "cancelled";
                if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner, runId, phase,
                    Encoding.UTF8.GetBytes($"npc-abandon-detached:{runId}:{owner.Character}:{phase}"), [1]))
                {
                    count++;
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"NPC explicitly {phase} detached {content} run={runId} char={owner.Character}", c.ConnectionId);
                }
            }
        }
        explicitResumeGrantsR1796.Remove(owner);
        return count;
    }
}
