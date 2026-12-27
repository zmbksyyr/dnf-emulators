using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

// One instance per battle participant and connection. Inventory grants stay in the run store.
internal sealed class Cn110MovieDelivery(DNF115CN.Game.Sessions.LogicalSession.IdentityStamp? owner = null)
{
    internal DNF115CN.Game.Sessions.LogicalSession.IdentityStamp? Owner = owner;
    internal DateTimeOffset? ClearSentAt;
    internal bool BagsSent;
    internal bool ResultSent;
    internal bool CardsSent;
    internal bool ReturnAckSent;
    internal bool TownReturnSent;
}

public sealed partial class Cn115QuestAdventure
{
    private static bool OwnsMovieScene(GameConnectionState c, QuestAdventureState scene, long account, long character) =>
        !c.StreamBroken && !c.Disconnected.IsCancellationRequested && c.QuestAdventure == scene &&
        c.Session.AccountId == account && c.Session.SelectedCharacterId == character;

    internal async Task<bool> PresentPartyMovieResult(GameConnectionState c, QuestAdventureState scene,
        long account, long character, Cn110MovieDelivery delivery, TimeProvider clock, int movieSeconds,
        bool movieFinished, Func<Task> refreshBags, Func<byte[]> cards, CancellationToken ct)
    {
        delivery.Owner ??= c.Session.ReadIdentity();
        var identity = delivery.Owner.Value;
        bool Current() => c.Session.Owns(identity) && OwnsMovieScene(c, scene, account, character);
        if (!Current() || !scene.Loaded) return false;
        if (!delivery.ClearSentAt.HasValue)
        {
            await Send(c, 0, 31, Convert.FromHexString(scene.Profile.ClearHex), ct);
            if (!Current()) return false;
            delivery.ClearSentAt = clock.GetUtcNow();
        }
        if (!movieFinished && clock.GetUtcNow() - delivery.ClearSentAt.Value < TimeSpan.FromSeconds(movieSeconds))
            return false;
        if (!delivery.BagsSent && Current())
        {
            c.MailPollAt = 0;
            await refreshBags();
            if (!Current()) return false;
            delivery.BagsSent = true;
        }
        if (!delivery.ResultSent && Current())
        {
            byte[] result = Convert.FromHexString(scene.Profile.ResultHex);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)character));
            await Send(c, 0, 34, result, ct);
            if (!Current()) return false;
            delivery.ResultSent = true;
        }
        if (!delivery.CardsSent && Current())
        {
            await Send(c, 0, 35, cards(), ct, compressed: true);
            if (!Current()) return false;
            delivery.CardsSent = true;
        }
        return delivery.CardsSent && Current();
    }

    internal async Task ReturnPartyMovieScene(GameConnectionState c, QuestAdventureState scene,
        long account, long character, Cn110MovieDelivery delivery, PvfSeonDungeon.Area area,
        bool acknowledgeRetreat, CancellationToken ct)
    {
        delivery.Owner ??= c.Session.ReadIdentity();
        var identity = delivery.Owner.Value;
        bool Current() => c.Session.Owns(identity) && OwnsMovieScene(c, scene, account, character);
        if (!Current()) return;
        var player = _characters.Find(account, character) ?? throw new InvalidDataException("Missing waiting room owner");
        if (!delivery.TownReturnSent)
        {
            await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
            if (!Current()) return;
            delivery.TownReturnSent = true;
        }
        if (acknowledgeRetreat && Current())
            await Send(c, 1, 42, Convert.FromHexString(_options.LoadingAckHex), ct);
        if (!Current()) return;
        c.QuestTownId = checked((uint)area.Town);
        c.QuestTownArea = checked((uint)area.Index);
        c.QuestTownX = checked((ushort)area.X);
        c.QuestTownY = checked((ushort)area.Y);
        await Cn115TownQuestRefresh.SendAsync(c, character, player.TownState, _options, ct);
        if (!Current()) return;
        await Cn115TownQuestRefresh.RestoreUserStateAsync(c, character, ct);
        if (!Current()) return;
        c.QuestAdventure = null;
        c.QuestDungeonMenu = false;
        c.QuestObservedCinematics.Clear();
    }

    // The result acknowledgement may have committed on a connection that never got its town packets.
    internal async Task<bool> RestoreMovieWaitingRoom(Cn115PartyDirectory.Member member, int recruitingTown,
        PvfSeonDungeon.Area waiting, CancellationToken ct)
    {
        var c = member.Connection;
        if (c == null || c.QuestAdventure != null || c.QuestDungeonMenu ||
            (c.QuestTownId != recruitingTown && c.QuestTownId != waiting.Town)) return false;
        if (member.Identity is not { } identity) return false;
        bool Current() => !c.StreamBroken && c.Session.Owns(identity) && identity.Account == member.Account &&
            identity.Character == member.Character && !c.Disconnected.IsCancellationRequested && c.QuestAdventure == null;
        if (!Current()) return false;
        await Send(c, 0, 36, Convert.FromHexString(_options.TutorialReturnHex), ct);
        if (!Current()) return false;
        await ReturnLegionCampAsync(member, new(waiting.Town, waiting.Index, waiting.X, waiting.Y), ct);
        return Current();
    }
}
