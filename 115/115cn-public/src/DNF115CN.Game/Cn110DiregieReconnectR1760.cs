#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    /// <summary>
    /// Rebind an in-process Diregie solo run after its transport connection was
    /// replaced.  Durable stage-clear receipts are authoritative; an unfinished
    /// stage restarts at its authored entrance and cannot duplicate a clear or
    /// reward receipt.
    /// </summary>
    private async Task ReconcileDiregieSingleR1760(
        GameConnectionState c, CancellationToken ct)
    {
        if (PartyRunStoreR1729 == null || adventure == null ||
            c.Session.AccountId is not long account ||
            c.Session.SelectedCharacterId is not long character ||
            c.Disconnected.IsCancellationRequested || c.StreamBroken)
            return;

        Cn115RaidDirectory.Snapshot? group = raids.FindOwned(account, character);
        var memberOwner = new SpecialDungeonOwner(account, character);
        if (group == null || group.Options.Raid != PvfDiregieCatalog.RaidId ||
            !diregieSingleRunsR1740.TryGetValue(group.Key, out var run) ||
            group.RunId != run.Id ||
            !raids.SameEntry(group.Server, group.Channel, c.Cn115ServerNo, c.Cn115ChannelNo))
            return;
        Cn115RaidDirectory.Member? seat = group.Members.FirstOrDefault(m => m.Account == account && m.Character == character);
        if (seat == null) return;
        if (seat.Connection != c)
        {
            if (Current(seat)) return;
            try { group = raids.AttachRun(c, run.Id); }
            catch (InvalidDataException) { return; }
        }
        if (!group.Members.Any(m => m.Connection == c && m.Account == account && m.Character == character && Current(m)))
            return;

        PartyRunSnapshotR1725? saved = PartyRunStoreR1729.PartySnapshotR1725(memberOwner, run.Id);
        PartyRunMemberR1725? member = saved?.Members.SingleOrDefault(row => row.Owner == memberOwner);
        if (saved is not { Closed: false } || member is not { Active: true }) return;

        int completed;
        try { completed = PartyRunStoreR1729.PartyCompletedStagesR1750(memberOwner, run.Id); }
        catch (InvalidDataException ex)
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                "Diregie reconnect stage receipts invalid: " + ex.Message,c.ConnectionId);
            return;
        }
        if (completed < 0 || completed > run.Route.Length ||
            member.Cleared != (completed == run.Route.Length))
        {
            log.Write(ProtocolLogLevel.Warn,"RAID",
                $"Diregie reconnect stage mismatch id={run.Id} completed={completed} cleared={member.Cleared}",
                c.ConnectionId);
            return;
        }
        run.Stage = Math.Max(run.Stage, completed);
        if (member.Cleared)
        {
            await CompleteDiregieSingleR1740(c,group,run,ct);
            return;
        }
        if (run.Stage >= run.Route.Length)
            return;

        if (c.QuestAdventure?.MichaelaLobbyId == run.Id) return;
        // A freshly restored/start-requested run must finish the native C12
        // party handshake before its Diregie world and first stage exist.
        if (!run.NativeWorldProjectedR1780) return;
        if (c.QuestAdventure != null || !Cn110CharacterBulk.InTown(c) ||
            c.PendingReturnTownCharacterId.HasValue || c.PendingTownTeleport.HasValue)
            return;
        if (!await EnterDiregieStageR1740(c,run,ct,includeTeammates: false))
            log.Write(ProtocolLogLevel.Warn,"RAID",
                $"Diregie reconnect stage entry retained id={run.Id} stage={run.Stage}",c.ConnectionId);
    }
}
