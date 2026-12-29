#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Rebuilds the safe Bakal post-restart camp projection and persists completion
/// of the existing roster/state/symbol/life/availability/portrait/buff/party
/// delivery chain per socket generation.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> RecoverBakalCampsR169(
        ModernRaidRun run, Cn115RaidDirectory.Snapshot raid, CancellationToken ct)
    {
        if (run.RaidId != 8 || adventure is null)
            return true;

        string id = run.Id.ToString("N");
        string digest = run.BakalProjectionDigestR169();
        PvfBakalNavigation? navigation = catalog[8].BakalNavigation;
        if (navigation is null)
            return false;

        // Prune stale campDeliveries belonging to withdrawn, expired, or disconnected members
        // (reconnecting members are re-enqueued below on their new connection generation).
        foreach (var pendingKey in campDeliveries.Keys.Where(key => key.Run == id).ToArray())
        {
            ModernRaidRun.Member? activeSaved = run.ActiveMembers.SingleOrDefault(m => m.Character == pendingKey.Character);
            Cn115RaidDirectory.Member? dirMember = raid.Members.SingleOrDefault(m => m.Character == pendingKey.Character);
            if (activeSaved is null || dirMember is null || !Current(dirMember))
            {
                campDeliveries.Remove(pendingKey);
            }
        }

        foreach (ModernRaidRun.Member saved in run.ActiveMembers.OrderBy(member => member.Seat))
        {
            Cn115RaidDirectory.Member? current = raid.Members.SingleOrDefault(member =>
                member.Account == saved.Account && member.Character == saved.Character);
            if (current is null || !Current(current) || current.Connection is null ||
                run.BakalProjectionDeliveredR169(saved.Account, saved.Character, run.PhaseIndex,
                    process, current.Connection.ConnectionId, digest))
                continue;

            ModernRaidRun.PartyState? party = run.Parties.SingleOrDefault(value => value.Party == saved.Party);
            if (party?.Location is not int location || party.ReturnCampArea is not int area ||
                !navigation.Slots.TryGetValue(location, out PvfBakalNavigation.Slot? slot) ||
                slot.Type != "camp")
                continue;

            // Only force a camp relocation on initial entry, phase change, restart, reconnect,
            // or when the client is not already standing in this party's camp area.
            bool alreadyInCamp =
                saved.BakalProjectionProcessR169 == process &&
                saved.BakalProjectionConnectionR169 == current.Connection.ConnectionId &&
                saved.BakalProjectionPhaseR169 == run.PhaseIndex &&
                current.Connection.QuestAdventure is null &&
                !current.Connection.PendingReturnTownCharacterId.HasValue &&
                current.Connection.QuestTownId == 152u &&
                current.Connection.QuestTownArea == checked((uint)area);
            if (alreadyInCamp)
                continue;

            campDeliveries.TryAdd((id, saved.Character), (raid.Key, area));
        }

        await RetryBakalCamps(ct);
        return true;
    }

    private bool ConfirmBakalProjectionR169(
        ModernRaidRun run, string id, Cn115RaidDirectory.Member member,
        GameConnectionState connection)
    {
        if (run.RaidId != 8 || !run.Owns(member.Account, member.Character, connection.ConnectionId))
            return false;

        string digest = run.BakalProjectionDigestR169();
        if (run.BakalProjectionDeliveredR169(member.Account, member.Character, run.PhaseIndex,
                process, connection.ConnectionId, digest))
            return true;
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{member.Account}|{member.Character}|{run.PhaseIndex}|{process}|{connection.ConnectionId}|{digest}");
        string operation = Cn110RaidReceiptKey.Key("bpr169", identity);
        var owner = new SpecialDungeonOwner(member.Account, member.Character);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmBakalProjectionR169(member.Account, member.Character,
                        run.PhaseIndex, process, connection.ConnectionId, digest))
                    throw new InvalidDataException("Bakal world projection generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
