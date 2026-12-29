using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn110Subjugation(Cn110SubjugationCatalog catalog, Cn110SubjugationStore progress,
    SqliteInventoryStore items, PvfContentStore content, bool permanentItems,
    Cn110SubjugationPartyIntentStore partyIntents)
{
    public sealed record PartyEconomy(long Account, long Character,
        Cn115EquipmentPayment.Plan Payment, CharacterFatigueConsumption Fatigue, string QuoteHash);

    public sealed record Prepared(uint Dungeon, SubjugationProgress Progress,
        Cn115EquipmentPayment.Plan Payment, CharacterFatigueConsumption Fatigue, byte[] Identity)
    {
        internal Cn115PartyDirectory.Snapshot? Party { get; init; }
        internal GameConnectionState? Connection { get; init; }
        internal PartyEconomy[]? PartyQuotes { get; init; }
    }
    public Cn115PartyDirectory? Parties { get; set; }
    public Cn115GmDropRules? GmDrops { get; set; }
    public string? LastPayFailureStage { get; private set; }

    public bool AcknowledgeDeparture(CharacterRecord player, QuestAdventureState run) =>
        run.Subjugation?.EntryRoster is not { Length: > 1 } ||
        partyIntents.AcknowledgeDeparture(player.AccountId, player.Id, run.RunId);

    public static Cn110Subjugation Create(PvfGameContent content, SqliteConnectionFactory database, bool permanentItems)
    {
        var index = content.Documents.Index("dungeon");
        var catalog = new Cn110SubjugationCatalog(id => content.Source.Read(content.Documents.Resolve("dungeon", index[checked((int)id)])),
            content.Source.Read, index.Keys.ToHashSet(), content.Documents.Index("quest").Keys.ToHashSet());
        return new(catalog, new(database), new(database), content.Items, permanentItems, new(database));
    }

    public Prepared? Prepare(CharacterRecord player, QuestAdventureProfile profile, Cn115Fatigue? fatigue, DateTimeOffset now, GameConnectionState? connection = null)
    {
        if (!profile.Ordinary || profile.Quest != 0 || profile.IsWeiyang || profile.IsPractice || profile.Tournament != null) return null;
        var admission = catalog.Find(profile.Id);
        if (admission == null) return null;
        if (fatigue == null) throw new InvalidDataException("Subjugation fatigue service unavailable");
        var route = catalog.FindRoute(profile.Id)!;
        string day = fatigue.Day(now);
        var rawParty = connection == null ? null : Parties?.Find(connection);
        var party = Cn115PartyDirectory.IsCompanionOnlyParty(rawParty) ? null : rawParty;
        if (Parties != null && (connection == null || connection.Session.AccountId != player.AccountId ||
            connection.Session.SelectedCharacterId != player.Id ||
            (rawParty == null ? Parties.ContainsNonCompanionParty(player.AccountId, player.Id) : rawParty.Options.Mode != 0 || !Parties.IsCurrentRecruitment(rawParty))))
            throw new InvalidDataException("Invalid subjugation party membership");
        // RVA 0x10d72c0 selects the earliest incomplete stage among all participants.
        var seats = party is { Members.Length: > 1 } ? party.Members.Select(m => new SubjugationSeat(m.Account, m.Character,
            progress.Progress(m.Account, m.Character, route.Content, day))).ToArray() : null;
        if (seats?.Any(s => s.Stage < 0 || s.Stage > route.Stages.Length) == true)
            throw new InvalidDataException("Invalid subjugation participant progress");
        int stage = seats?.Min(s => s.Stage) ?? progress.Progress(player.AccountId, player.Id, route.Content, day);
        if (stage < 0) throw new InvalidDataException("讨伐角色归属无效。");
        if (stage >= route.Stages.Length) throw new InvalidDataException($"今天的{route.Name}讨伐已完成，请在每日刷新后再进入。");
        if (!route.Stages[stage].Contains(profile.Id)) throw new InvalidDataException($"请先完成{route.Name}讨伐第 {stage + 1}/{route.Stages.Length} 阶段。");
        IReadOnlyDictionary<uint, uint> costs = GmDrops?.Access.FreeEntryMaterials == true ? new Dictionary<uint, uint>() : admission.Materials;
        PartyEconomy[]? partyQuotes = seats?.Select(seat => Quote(seat.Account, seat.Character)).ToArray();
        PartyEconomy actor = partyQuotes?.Single(q => q.Account == player.AccountId && q.Character == player.Id)
            ?? Quote(player.AccountId, player.Id, player);
        string identity = $"{route.Content}|{day}|{stage}|{profile.Id}|{profile.Difficulty}|{profile.RequestHex}";
        if (seats != null) identity += "|" + string.Join(",", seats.Select(s => $"{s.Account}/{s.Character}/{s.Stage}"));
        return new(profile.Id, new(route.Content, day, stage, route.Stages.Length) { EntryRoster = seats }, actor.Payment, actor.Fatigue,
            Encoding.UTF8.GetBytes(identity)) { Party = party, Connection = connection, PartyQuotes = partyQuotes };

        PartyEconomy Quote(long account, long character, CharacterRecord? selected = null)
        {
            var owner = selected ?? new CharacterRecord(character, account, 0, string.Empty, Array.Empty<byte>(), 0, 0, 1);
            var payment = Cn115EquipmentPayment.Quote(items, owner, content,
                items.ListWithAccountCommonItems(account, character), costs, permanentItems, now);
            var energy = fatigue.QuoteMinimum(account, character, admission.Fatigue, admission.MinimumFatigue, now)
                ?? throw new InvalidDataException($"Subjugation party member fatigue is insufficient: character={character}");
            byte[] canonical = JsonSerializer.SerializeToUtf8Bytes(new
            {
                account,
                character,
                payment,
                fatigue = energy
            });
            return new(account, character, payment, energy,
                Convert.ToHexString(SHA256.HashData(canonical)));
        }
    }

    public bool Pay(CharacterRecord player, Prepared prepared, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out _)) throw new ArgumentException("Invalid subjugation run ID");
        LastPayFailureStage = null;
        var p = prepared.Payment;
        bool Commit()
        {
            if (prepared.PartyQuotes is { Length: > 1 } partyQuotes)
            {
                if (!partyIntents.Reserve(runId, prepared.Dungeon, prepared.Progress, prepared.Identity))
                {
                    LastPayFailureStage = "reserve";
                    return false;
                }
                if (!partyIntents.SaveQuote(player.AccountId, player.Id, runId, prepared.Identity,
                        partyQuotes.Select(q => new SubjugationPartyQuoteMember(q.Account, q.Character, q.QuoteHash)).ToArray()))
                {
                    LastPayFailureStage = "save-quote";
                    return false;
                }

                // No Anton/Luke-specific ready opcode has been evidenced.  The
                // last existing party admission boundary already proves that
                // every frozen member is online and owns the selected town
                // session, so record that existing fact per member and commit
                // every quoted economy in one durable special-run transaction.
                foreach (PartyEconomy member in partyQuotes)
                    if (!partyIntents.ConfirmReady(member.Account, member.Character, runId,
                        prepared.Identity, out _))
                    {
                        LastPayFailureStage = $"confirm-ready:{member.Character}";
                        return false;
                    }
                SubjugationPartyReadyState? ready = partyIntents.ReadyState(
                    player.AccountId, player.Id, runId);
                SubjugationPartyIntent? intent = partyIntents.Find(player.AccountId, player.Id, runId);
                if (ready is not { AllReady: true } || intent == null)
                {
                    LastPayFailureStage = ready is not { AllReady: true } ? "ready-state" : "intent-missing";
                    return false;
                }

                SpecialDungeonOwner actor = new(player.AccountId, player.Id);
                SpecialDungeonOwner[] roster = partyQuotes
                    .Select(q => new SpecialDungeonOwner(q.Account, q.Character)).ToArray();
                SpecialDungeonEconomy[] economy = partyQuotes.Select(q =>
                    new SpecialDungeonEconomy(new(q.Account, q.Character), q.Payment.GoldBefore,
                        q.Payment.GoldCost, 0, q.Payment.Materials, q.Payment.Shared,
                        Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>(),
                        Array.Empty<SpecialDungeonUsage>()) { Fatigue = q.Fatigue }).ToArray();
                var checkpoint = new SpecialDungeonCheckpoint(runId,
                    partyIntents.ContentName(prepared.Progress.Content), partyIntents.RulesFingerprint,
                    ready.Revision, JsonSerializer.SerializeToUtf8Bytes(intent))
                {
                    ActivateMembers = true
                };
                bool committed = items.CommitSpecialDungeon(actor, checkpoint, roster,
                    "party-entry", prepared.Identity, [1], economy,
                    requireActiveReplay: true) != null;
                if (!committed)
                {
                    LastPayFailureStage = "commit-special-dungeon";
                    partyIntents.Abort(player.AccountId, player.Id, runId);
                }
                return committed;
            }
            bool paid = items.EnhanceOnce(player.AccountId, player.Id, "subjugation:" + runId + ":entry", prepared.Identity,
                null, null, p.Materials, p.GoldBefore, p.GoldCost, p.Shared, [1], fatigue: prepared.Fatigue, subjugation: prepared.Progress) != null;
            if (!paid) LastPayFailureStage = "enhance-once";
            return paid;
        }
        if (Parties == null) return Commit();
        if (prepared.Connection == null)
        {
            LastPayFailureStage = "guard:connection";
            return false;
        }
        if (!Parties.TryCommitSubjugationEntry(prepared.Connection, player.AccountId, player.Id, prepared.Party, Commit))
        {
            LastPayFailureStage ??= "guard:party-directory";
            return false;
        }
        return true;
    }
}
