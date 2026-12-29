#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    // Restore a durable single-player run after a server/process restart.  The
    // old path marked every loaded run abandoned immediately before creating a
    // replacement, which made the durable lifecycle impossible to resume.
    private Lobby31? RestoreMichaelaRunR1749(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot roster,
        SpecialDungeonOwner owner,
        QuestAdventureProfile home,
        out bool blocked)
    {
        blocked = false;
        if (PartyRunStoreR1729 == null) return null;

        string[] active = PartyRunStoreR1729.ActivePartyRunsR1729(owner,MichaelaContentR1729);
        Lobby31? restored = null;
        foreach (string runId in active)
        {
            PartyRunSnapshotR1725? snapshot = PartyRunStoreR1729.PartySnapshotR1725(owner,runId);
            PartyRunMemberR1725? member = snapshot?.Members.SingleOrDefault(row => row.Owner == owner);
            if (snapshot is not { Closed: false } || member is not { Active: true }) continue;

            if (!member.Loaded)
            {
                if (!PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner,runId,"cancelled",
                    Encoding.UTF8.GetBytes($"michaela-detached:{runId}:cancelled"),[0x01]))
                {
                    blocked = true;
                    log.Write(ProtocolLogLevel.Warn,"RAID","Michaela unloaded run could not be cancelled: " + runId,c.ConnectionId);
                }
                continue;
            }

            if (!HasProtectedPartyProgressR1796(owner, snapshot.Content, runId, member, out _, out _) &&
                !ValidMichaelaResumePayloadR1749(snapshot.Payload, roster, home.Id))
            {
                if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(owner, runId, "abandoned",
                    Encoding.UTF8.GetBytes($"michaela-stale:{runId}:abandoned"), [0x01]))
                {
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        "Michaela stale un-cleared run abandoned: " + runId, c.ConnectionId);
                    continue;
                }
            }

            if (restored != null || snapshot.RulesHash != MichaelaRulesR1729 ||
                !ValidMichaelaResumePayloadR1749(snapshot.Payload,roster,home.Id))
            {
                blocked = true;
                log.Write(ProtocolLogLevel.Warn,"RAID","Michaela durable run was preserved but could not be restored safely: " + runId,c.ConnectionId);
                continue;
            }

            // ReadyAt is reconstructed as already elapsed.  The durable member
            // receipts decide whether combat or settlement is resumed.
            MichaelaMode restoredMode = PvfMichaelaCatalog.ResolveMode(roster.Options.NativeOptions);
            string payloadText = new UTF8Encoding(false, true).GetString(snapshot.Payload);
            foreach (string part in payloadText.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith("mode=", StringComparison.Ordinal))
                {
                    restoredMode = part[5..] switch
                    {
                        "single" => MichaelaMode.Single,
                        "hard" => MichaelaMode.Hard,
                        "match" => MichaelaMode.Match,
                        "normal" => MichaelaMode.Normal,
                        _ => restoredMode,
                    };
                    break;
                }
            }
            restored = new Lobby31(runId,owner,[owner],restoredMode == MichaelaMode.Single,restoredMode,home,Clock.GetUtcNow() - Cn110MichaelaLobbyR31.StartDelay)
            {
                CountdownSent = true,
                ExtraHpPercent = ParseMichaelaExtraHpPercent(roster.Options.NativeOptions),
            };
            RestoreMichaelaRuntimeCheckpoint(restored);
        }

        if (blocked || restored == null) return null;
        try
        {
            raids.BindRun(c,restored.Id);
            michaelaLobbies.Add(roster.Key,restored);
            log.Write(ProtocolLogLevel.Info,"RAID","Michaela durable single run restored: " + restored.Id,c.ConnectionId);
            return restored;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            blocked = true;
            log.Write(ProtocolLogLevel.Warn,"RAID","Michaela durable run bind failed: " + ex.Message,c.ConnectionId);
            return null;
        }
    }

    private static bool ValidMichaelaResumePayloadR1749(
        byte[] payload,
        Cn115RaidDirectory.Snapshot roster,
        uint home)
    {
        string text;
        try { text = new UTF8Encoding(false,true).GetString(payload); }
        catch (DecoderFallbackException) { return false; }
        var fields = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (string part in text.Split(';',StringSplitOptions.RemoveEmptyEntries))
        {
            int split = part.IndexOf('=');
            if (split <= 0 || split == part.Length - 1 || !fields.TryAdd(part[..split],part[(split + 1)..]))
                return false;
        }
        return fields.Count is >= 5 and <= 7 && fields.TryGetValue("raid",out string? raid) && raid == "15" &&
            fields.TryGetValue("server",out string? server) && server == roster.Server.ToString() &&
            fields.TryGetValue("channel",out string? channel) && channel == roster.Channel.ToString() &&
            fields.TryGetValue("group",out string? group) && uint.TryParse(group,out uint savedGroup) &&
            savedGroup == roster.Key &&
            fields.TryGetValue("home",out string? savedHome) && savedHome == home.ToString();
    }

    /// <summary>
    /// Cleans up detached (no live in-memory raid) zero-progress raid runs
    /// so BeginPartyRunR1729 does not permanently reject new raids with "运行存档冲突",
    /// while strictly preserving any run that already has completed stage receipts,
    /// final clear settlement, or corrupted receipts unless the player explicitly abandons it.
    /// Returns true if no protected cross-raid progress blocks starting <paramref name="currentContent"/>.
    /// </summary>
    private bool ReleaseDetachedCrossRaidRunsR1789(
        GameConnectionState c,
        SpecialDungeonOwner[] owners,
        string currentContent,
        out string? blockedNotice)
    {
        blockedNotice = null;
        if (PartyRunStoreR1729 == null) return true;
        bool blocked = false;
        string[] knownContents = [MichaelaContentR1729, Cn110DiregieSinglePlayableR1740.Content];
        foreach (SpecialDungeonOwner memberOwner in owners)
        {
            foreach (string content in knownContents)
            {
                bool sameContent = string.Equals(content, currentContent, StringComparison.Ordinal);
                foreach (string runId in PartyRunStoreR1729.ActivePartyRunsR1729(memberOwner, content))
                {
                    if (raids.FindRun(runId) != null) continue;
                    PartyRunSnapshotR1725? snapshot = PartyRunStoreR1729.PartySnapshotR1725(memberOwner, runId);
                    PartyRunMemberR1725? member = snapshot?.Members.SingleOrDefault(row => row.Owner == memberOwner);
                    if (snapshot is not { Closed: false } || member is not { Active: true }) continue;
                    if (!member.Loaded)
                    {
                        if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, runId, "cancelled",
                            Encoding.UTF8.GetBytes($"cross-raid-stale:{runId}:{memberOwner.Character}:cancelled"), [0x01]))
                        {
                            log.Write(ProtocolLogLevel.Info, "RAID",
                                $"Cancelled detached unloaded {content} run={runId} char={memberOwner.Character} before starting {currentContent}",
                                c.ConnectionId);
                        }
                        continue;
                    }
                    if (HasProtectedPartyProgressR1796(memberOwner, content, runId, member, out int completedStages, out bool invalidReceipts))
                    {
                        blocked = true;
                        string raidName = content == Cn110DiregieSinglePlayableR1740.Content ? "狄瑞吉" : "米歇尔";
                        string progressText = invalidReceipts
                            ? "回执异常"
                            : member.Cleared ? "已通关待领奖" : $"已完成 {completedStages} 阶段";
                        blockedNotice ??= $"检测到未完成的{raidName}进度（{progressText}），原进度已保留，未自动放弃。请先回原团本继续，或输入 #raid abandon 明确放弃。";
                        log.Write(ProtocolLogLevel.Warn, "RAID",
                            $"Preserved detached {content} run={runId} char={memberOwner.Character} stages={completedStages} cleared={member.Cleared} invalid={invalidReceipts} before starting {currentContent}",
                            c.ConnectionId);
                        continue;
                    }
                    // For same-content 1P runs, RestoreMichaelaRunR1749 / RestoreDiregieSingleR1750 already handled them;
                    // for cross-content zero-progress stale runs with no live raid owner, abandon cleanly.
                    if (!sameContent || owners.Length > 1)
                    {
                        bool anyOtherMemberProtected = snapshot.Members.Any(row =>
                            row.Active && row.Owner != memberOwner &&
                            HasProtectedPartyProgressR1796(row.Owner, content, runId, row, out _, out _));
                        if (anyOtherMemberProtected)
                        {
                            blocked = true;
                            blockedNotice ??= "检测到关联队伍存在未完成的攻坚阶段进度，原进度已保留，未自动放弃。";
                            continue;
                        }
                        if (PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, runId, "abandoned",
                            Encoding.UTF8.GetBytes($"cross-raid-stale:{runId}:{memberOwner.Character}:abandoned"), [0x01]))
                        {
                            log.Write(ProtocolLogLevel.Info, "RAID",
                                $"Abandoned detached zero-progress {content} run={runId} char={memberOwner.Character} before starting {currentContent}",
                                c.ConnectionId);
                        }
                    }
                }
            }
        }
        return !blocked;
    }
}
