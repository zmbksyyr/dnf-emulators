#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    internal long StoryPartyDeliveryGenerationR343 { get; set; }
    internal byte StoryPartyDeliveryFlagsR343 { get; set; }
}

public sealed partial class Cn115QuestAdventure
{
    private const byte StoryPartyRoomR343 = 1;
    private const byte StoryPartyWarpR343 = 2;
    private const byte StoryPartyResultR343 = 4;
    private const byte StoryPartyObjectiveR343 = 8;
    private sealed record StoryPartyLeaseR343(long Connection, LogicalSession.IdentityStamp Identity, long Generation);
    private static readonly ConditionalWeakTable<QuestAdventureState, StoryPartyLeaseR343> StoryPartyLeasesR343 = new();

    private static bool IsStoryPartyR343(QuestAdventureState run) =>
        run.OrdinaryPartyR175 != null && !run.Profile.Ordinary && run.Profile.Quest != 0;

    private static void BindStoryPartyDeliveryR343(Cn110OrdinaryPartyR175.Participant member)
    {
        QuestAdventureState run = member.State;
        if (!IsStoryPartyR343(run)) return;
        run.StoryPartyDeliveryGenerationR343 = checked(run.StoryPartyDeliveryGenerationR343 + 1);
        run.StoryPartyDeliveryFlagsR343 = 0;
        StoryPartyLeasesR343.Remove(run);
        StoryPartyLeasesR343.Add(run, new(member.Connection.ConnectionId,
            member.Connection.Session.ReadIdentity(), run.StoryPartyDeliveryGenerationR343));
        SaveDurableOrdinaryPartyR175(run);
    }

    private static bool OwnsStoryPartyDeliveryR343(GameConnectionState connection, QuestAdventureState run)
    {
        if (!IsStoryPartyR343(run)) return true;
        if (!StoryPartyLeasesR343.TryGetValue(run, out StoryPartyLeaseR343? lease) ||
            lease.Generation != run.StoryPartyDeliveryGenerationR343 ||
            lease.Connection != connection.ConnectionId || !connection.Session.Owns(lease.Identity) ||
            connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            !ReferenceEquals(connection.QuestAdventure, run)) return false;
        return run.OrdinaryPartyR175!.Members.Any(member => member.Current &&
            ReferenceEquals(member.State, run) && ReferenceEquals(member.Connection, connection) &&
            member.Identity == lease.Identity);
    }

    private static bool ConfirmStoryPartyDeliveryR343(
        GameConnectionState connection, QuestAdventureState run, byte flags)
    {
        if (!IsStoryPartyR343(run)) return true;
        if (!OwnsStoryPartyDeliveryR343(connection, run)) return false;
        byte next = (byte)(run.StoryPartyDeliveryFlagsR343 | flags);
        if (next != run.StoryPartyDeliveryFlagsR343)
        {
            run.StoryPartyDeliveryFlagsR343 = next;
            SaveDurableOrdinaryPartyR175(run);
        }
        return true;
    }

    private async Task ReplayStoryPartyReconnectR343Async(
        Cn110OrdinaryPartyR175.Participant member, CancellationToken ct)
    {
        QuestAdventureState run = member.State;
        if (!IsStoryPartyR343(run) || !run.Settled || !OwnsStoryPartyDeliveryR343(member.Connection, run)) return;
        await ReplayStorySettlementR114Async(member.Connection, member.Player, run, ct);
        if (!OwnsStoryPartyDeliveryR343(member.Connection, run)) return;
        byte flags = StoryPartyResultR343;
        if (run.PendingObjectiveRequest == null) flags |= StoryPartyObjectiveR343;
        ConfirmStoryPartyDeliveryR343(member.Connection, run, flags);
    }
}
