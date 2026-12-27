#nullable enable
using System;
using System.Runtime.CompilerServices;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110DungeonDeliveryStampR480(
        LogicalSession.IdentityStamp Identity, long Connection, string RunId);

    private sealed class Cn110CardDeliveryOwnersR480
    {
        internal Cn110DungeonDeliveryStampR480? Free { get; set; }
        internal Cn110DungeonDeliveryStampR480? Paid { get; set; }
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110CardDeliveryOwnersR480>
        Cn110CardDeliveryOwnershipR480 = new();

    private static Cn110DungeonDeliveryStampR480 CaptureDungeonDeliveryR480(
        GameConnectionState connection, CharacterRecord character, string runId)
    {
        LogicalSession.IdentityStamp identity = connection.Session.ReadIdentity();
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            !connection.Session.Owns(identity) || connection.Disconnected.IsCancellationRequested ||
            string.IsNullOrWhiteSpace(runId))
            throw new InvalidOperationException("Dungeon delivery owner changed");
        return new(identity, connection.ConnectionId, runId);
    }

    private static bool OwnsDungeonDeliveryR480(
        GameConnectionState connection, CharacterRecord character,
        Cn110DungeonDeliveryStampR480 stamp, QuestAdventureState? run = null)
    {
        if (connection.ConnectionId != stamp.Connection || connection.Disconnected.IsCancellationRequested ||
            stamp.Identity.Account != character.AccountId || stamp.Identity.Character != character.Id ||
            !connection.Session.Owns(stamp.Identity)) return false;
        LogicalSession.IdentityStamp current = connection.Session.ReadIdentity();
        if (!current.Equals(stamp.Identity)) return false;
        return run == null || (ReferenceEquals(connection.QuestAdventure, run) && run.RunId == stamp.RunId);
    }

    private static void RememberCardDeliveryOwnerR480(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, bool paid)
    {
        Cn110CardDeliveryOwnersR480 owners = Cn110CardDeliveryOwnershipR480.GetOrCreateValue(run);
        Cn110DungeonDeliveryStampR480 stamp = CaptureDungeonDeliveryR480(connection, character, run.RunId);
        if (paid) owners.Paid = stamp;
        else owners.Free = stamp;
    }

    private static bool OwnsCardDeliveryR480(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, bool paid)
    {
        if (!Cn110CardDeliveryOwnershipR480.TryGetValue(run, out Cn110CardDeliveryOwnersR480? owners))
            return false;
        Cn110DungeonDeliveryStampR480? stamp = paid ? owners.Paid : owners.Free;
        return stamp != null && OwnsDungeonDeliveryR480(connection, character, stamp, run);
    }
}
