#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Wisdom
{
    internal bool CommitPartyR184(
        string runId,
        IReadOnlyList<(CharacterRecord Player, Prepared Entry)> entries,
        byte[] identity)
    {
        if (!Guid.TryParseExact(runId, "N", out _) || entries.Count is < 2 or > 4)
            throw new InvalidDataException("Invalid Wisdom party admission receipt");
        var economy = entries.Select(row =>
        {
            Cn115EquipmentPayment.Plan payment = row.Entry.Payment;
            return new SpecialDungeonEconomy(
                new(row.Player.AccountId, row.Player.Id),
                payment.GoldBefore,
                payment.GoldCost,
                0,
                payment.Materials,
                payment.Shared,
                Array.Empty<CashShopDelivery>(),
                Array.Empty<InventoryStackUpdate>(),
                Array.Empty<SpecialDungeonUsage>())
            { Fatigue = row.Entry.Fatigue };
        }).ToArray();
        SpecialDungeonOwner[] roster = economy.Select(row => row.Owner).ToArray();
        var checkpoint = new SpecialDungeonCheckpoint(
            runId,
            "wisdom-party-r184",
            content.Source.Fingerprint,
            -1,
            identity,
            Closed: true);
        return store.CommitSpecialDungeon(roster[0], checkpoint, roster, "entry", identity, [1], economy) != null;
    }
}

public sealed partial class QuestAdventureState
{
    internal static bool OrdinaryPartyPaidRulesR184(byte[] bytes, string rulesHash)
    {
        try
        {
            Cn110OrdinaryPartyPayloadR175 payload = ReadOrdinaryPartyR175(bytes);
            return IsPaidDungeonR159(payload.State) &&
                InspectPaidDungeonR159(payload.State).RulesHash == rulesHash;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}

public sealed partial class Cn115QuestAdventure
{
    private async Task<bool> TryEnterPaidPartyR184Async(
        GameConnectionState leaderConnection,
        CharacterRecord leaderPlayer,
        Cn115LegacyHell.Prepared? legacy,
        Cn115Wisdom.Prepared? wisdomEntry,
        QuestTournamentRun? tournament,
        QuestAdventureProfile profile,
        Cn115DungeonEntry selection,
        byte[] request,
        CancellationToken ct)
    {
        Cn115PartyDirectory? parties = OrdinaryPartiesR175;
        Cn115PartyDirectory.Snapshot? party = parties?.Find(leaderConnection);
        if (party == null || Cn115PartyDirectory.HumanMemberCount(party) <= 1) return false;
        if (legacy == null && wisdomEntry == null && tournament == null) return false;

        try
        {
            if (legacy != null)
                throw new InvalidDataException(
                    "Traditional Hell party entry is disabled: its carried-ticket quote cannot yet be rebuilt from the shared randomized route without changing the verified reward roll");
            if (tournament != null)
                throw new InvalidDataException(
                    "Tournament party entry is disabled: the verified admission policy is explicitly solo and no multiplayer round protocol is available");
            if (wisdomEntry == null || Wisdom == null || _inventory == null || Fatigue == null)
                throw new InvalidDataException("Wisdom party admission services are unavailable");
            if (party.Leader != leaderPlayer.Id || party.Options.Mode != 0 || party.RunId != null ||
                selection.Practice || selection.Quest != 0 || profile.IsPractice)
                throw new InvalidDataException("Wisdom party roster is not eligible for shared entry");
            Cn110PartyDungeonSettlement.CheckAdmission(leaderConnection, party.Members);
            if (!Cn110SubjugationPartyGuard.Ready(party, leaderConnection))
                throw new InvalidDataException("Wisdom party roster is no longer ready");

            int seed = Random.Shared.Next();
            DateTimeOffset now = Clock.GetUtcNow();
            long actorBudget = party.Members.Max(member => member.Character);
            var prepared = new List<(Cn115PartyDirectory.Member Member, CharacterRecord Player, Cn115Wisdom.Prepared Entry)>();
            foreach (Cn115PartyDirectory.Member member in party.Members.OrderBy(member => member.Seat))
            {
                if (member.Connection == null || member.Identity == null)
                    throw new InvalidDataException("Wisdom party member connection disappeared");
                CharacterRecord player = _characters.Find(member.Account, member.Character)
                    ?? throw new InvalidDataException("Wisdom party member disappeared");
                Cn115Wisdom.Prepared quote = Wisdom.Prepare(
                    member.Connection,
                    player,
                    selection.Difficulty,
                    Fatigue,
                    new Random(seed),
                    now);
                QuestAdventureProfile mapped = RemapActors(leaderConnection, quote.Profile, actorBudget)
                    ?? throw new InvalidDataException("Wisdom party actor budget exhausted");
                prepared.Add((member, player, quote with { Profile = mapped }));
            }
            string[] rules = prepared.Select(row => OrdinaryPartyRulesR175(row.Entry.Profile)).Distinct().ToArray();
            if (rules.Length != 1)
                throw new InvalidDataException("Wisdom party randomized room layout diverged before payment");

            string runId = Guid.NewGuid().ToString("N");
            var team = new Cn110OrdinaryPartyR175();
            foreach (var row in prepared)
            {
                var state = new QuestAdventureState(row.Entry.Profile)
                {
                    RunId = runId,
                    PartySeat = row.Member.Seat,
                    OrdinaryPartyR175 = team,
                    Wisdom = row.Entry.Run
                };
                team.Members.Add(new(
                    row.Member.Account,
                    row.Member.Character,
                    row.Member.Seat,
                    row.Member.Connection!,
                    row.Player,
                    state,
                    row.Member.Identity!.Value));
            }

            bool started = parties!.TryStartOrdinaryR175(leaderConnection, party, runId, () =>
            {
                var charges = prepared.Select(row => (row.Player, row.Entry)).ToArray();
                if (!Wisdom.CommitPartyR184(runId, charges, request)) return false;
                foreach (Cn110OrdinaryPartyR175.Participant member in team.Members)
                {
                    member.Connection.QuestAdventure = member.State;
                    member.Connection.QuestDungeonMenu = false;
                    member.Connection.PendingQuestContinuation = null;
                    member.Connection.PreviousQuestSettlement = null;
                    member.Connection.QuestContinuationRetryRequested = false;
                    member.Connection.ReturnedQuestCinematic = null;
                    RememberOrdinaryEntryR98(member.State, selection);
                    RememberPaidOrdinaryEntryR104(member.State, selection);
                    BindSpecialSharedR118(member.Connection, member.Player, member.State);
                }
                return true;
            });
            if (!started)
                throw new InvalidDataException("Wisdom party changed or an atomic member charge failed before shared entry");

            RememberDurableOrdinaryPartyR175(team, party, request);
            foreach (Cn110OrdinaryPartyR175.Participant member in team.Members)
            {
                try
                {
                    using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                    peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await SendOrdinaryPartyEntryR175Async(member, peerTimeout.Token);
                    if (member.Current && member.State.Wisdom != null)
                        await Send(member.Connection, 0, 1766, member.State.Wisdom.Preview, peerTimeout.Token);
                    if (member.Current)
                        await _inventory.SendBagsAsync(member.Connection, member.Player, peerTimeout.Token);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException oce && (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(oce, member.Connection, ct) || !ct.IsCancellationRequested)))
                {
                    _log.Write(DNF115CN.Game.Diagnostics.ProtocolLogLevel.Warn, "PARTY", $"R184 paid entry fanout isolated for member={member.Character}: {ex.Message}", member.Connection.ConnectionId);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException)
        {
            await RefuseEntryAsync(leaderConnection, ex.Message, ct, 4);
            return true;
        }
    }
}
