#nullable enable
using System;
using System.IO;
using System.Text;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private bool ConfirmAuctionProjectionR174(ModernRaidRun run, GameConnectionState connection)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        RaidAuction? auction = run.Auction;
        if (!account.HasValue || !character.HasValue || auction is null) return false;

        string id = run.Id.ToString("N");
        string digest = Cn110RaidAuctionProjectionR174.Digest(auction);
        string operation = $"auction-projection-r174:{character}:{run.PhaseIndex}:{auction.Revision}:{(int)auction.State}:{process}:{connection.ConnectionId}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.PhaseIndex}|{auction.Revision}|{(int)auction.State}|{digest}|{process}|{connection.ConnectionId}");
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmAuctionProjectionR174(account.Value, character.Value,
                        run.PhaseIndex, auction.Revision, auction.State, digest,
                        process, connection.ConnectionId))
                    throw new InvalidDataException("Modern raid auction projection generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }
}

public sealed partial class Cn115LegacyRaidPreparation
{
    private bool ConfirmAuctionProjectionR174(RaidRun run, GameConnectionState connection)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        RaidAuction? auction = run.Auction;
        if (!account.HasValue || !character.HasValue || auction is null ||
            !run.ResultStartedAt.HasValue) return false;

        string id = run.Id.ToString("N");
        string digest = Cn110RaidAuctionProjectionR174.Digest(auction);
        string operation = $"legacy-auction-projection-r174:{character}:{run.PhaseIndex}:{auction.Revision}:{(int)auction.State}:{process}:{connection.ConnectionId}";
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{account}|{character}|{run.PhaseIndex}|{run.ResultStartedAt.Value.ToUnixTimeMilliseconds()}|{auction.Revision}|{(int)auction.State}|{digest}|{process}|{connection.ConnectionId}");
        var owner = new SpecialDungeonOwner(account.Value, character.Value);
        try
        {
            return runs.Execute(owner, id, operation, identity, Clock.GetUtcNow(), next =>
            {
                if (!next.ConfirmAuctionProjectionR174(account.Value, character.Value,
                        run.PhaseIndex, run.ResultStartedAt.Value, auction.Revision, auction.State,
                        digest, process, connection.ConnectionId))
                    throw new InvalidDataException("Legacy raid auction projection generation changed");
                return new LegacyRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
        }
        catch (InvalidDataException) { return false; }
    }
}
