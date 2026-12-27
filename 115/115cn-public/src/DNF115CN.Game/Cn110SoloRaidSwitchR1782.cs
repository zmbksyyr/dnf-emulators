#nullable enable
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    /// <summary>
    /// The native UI can create another solo raid while the actor still owns
    /// the prior solo roster on the same channel.  Previous-channel cleanup
    /// cannot see that case, so retire only an owned, one-player local run
    /// before C656 authors the replacement roster.
    /// </summary>
    public async Task<bool> ReleaseLocalSoloBeforeCreateR1782Async(
        GameConnectionState c, byte targetRaid, Cn115PartyDirectory ordinaryParties,
        CancellationToken ct)
    {
        if (!Cn110CharacterBulk.InTown(c) || c.PendingReturnTownCharacterId.HasValue ||
            c.PendingTownTeleport.HasValue)
            return false;

        bool changed = false;
        Cn115PartyDirectory.Snapshot? ordinary = ordinaryParties.Find(c);
        bool retireSingle = ordinary is { RunId: null, Closing: false, Members: [var member] } &&
            member.Connection == c && ordinary.Leader == member.Character;
        bool retireCompanionOnly = ordinary is { RunId: null, Closing: false } &&
            Cn115PartyDirectory.IsCompanionOnlyParty(ordinary);
        if (retireSingle || retireCompanionOnly)
        {
            ordinaryParties.Leave(c);
            c.CompanionTownPartySuspended = false;
            if (retireCompanionOnly && c.Cn115KeyMaterial is { Length: 334 } keys)
            {
                byte[] disband = new byte[16];
                DNF115CN.Protocol.Game.PartyCn115.EncodeDisband(ordinary!.Id, ordinary.Server, ordinary.Channel).CopyTo(disband, 0);
                await c.Sink.SendAsync(
                    DNF115CN.Protocol.Game.GamePacketCn115.Seal(0, DNF115CN.Protocol.Game.PartyCn115.Roster,
                        Cn115PacketCipher.Transform(keys, DNF115CN.Protocol.Game.PartyCn115.Roster, disband, encrypt: true)),
                    "CN115 retire companion town party before raid create",
                    ct);
            }
            changed = true;
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Retired {(retireCompanionOnly ? "companion-only" : "stale one-player")} ordinary party before C656 target={targetRaid}",
                c.ConnectionId);
        }

        Cn115RaidDirectory.Snapshot? group = raids.Find(c);
        if (group == null || group.Options.Raid == targetRaid || group.Members.Length != 1 ||
            group.Members[0].Connection != c)
            return changed;

        if (group.Options.Raid == PvfDiregieCatalog.RaidId &&
            group.RunId is { } runId &&
            diregieSingleRunsR1740.TryGetValue(group.Key,out var run) && run.Id == runId)
        {
            bool hasProtectedProgress = false;
            if (PartyRunStoreR1729 != null)
            {
                var snap = PartyRunStoreR1729.PartySnapshotR1725(run.Owner, run.Id);
                var memberSnap = snap?.Members.SingleOrDefault(m => m.Owner == run.Owner);
                if (snap is { Closed: false } && memberSnap is { Active: true })
                    hasProtectedProgress = HasProtectedPartyProgressR1796(run.Owner, snap.Content, run.Id, memberSnap, out _, out _);
            }
            if (hasProtectedProgress)
            {
                await RetainDiregieSingleR1762(c, group, run, $"solo-switch-retain:{targetRaid}", ct);
                log.Write(ProtocolLogLevel.Info, "RAID",
                    $"Retained Diregie solo run with completed progress before C656 target={targetRaid}", c.ConnectionId);
                return true;
            }
            bool loaded = c.QuestAdventure?.MichaelaLobbyId == run.Id;
            PartyRunStoreR1729?.AcknowledgePartyMemberR1725(
                run.Owner, run.Id, loaded ? "abandoned" : "cancelled",
                Encoding.UTF8.GetBytes($"solo-switch:{run.Id}:{targetRaid}"), [1]);
            if (loaded && adventure != null)
                await adventure.ExitMichaelaLobby(c,run.Owner.Account,run.Owner.Character,run.Id,ct);
            raids.ReleaseRun(run.Id);
            diregieSingleRunsR1740.Remove(group.Key);
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Retired Diregie solo run before C656 target={targetRaid}",c.ConnectionId);
            return true;
        }

        if (group.Options.Raid == PvfMichaelaCatalog.RaidId &&
            michaelaLobbies.TryGetValue(group.Key,out var lobby) && group.RunId == lobby.Id)
        {
            EndMichaela(group.Key,lobby);
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Retired Michaela solo run before C656 target={targetRaid}",c.ConnectionId);
            return true;
        }

        if (group.RunId == null)
        {
            raids.Leave(c);
            log.Write(ProtocolLogLevel.Info,"RAID",
                $"Retired stale solo recruitment before C656 target={targetRaid}",c.ConnectionId);
            return true;
        }
        return changed;
    }
}
