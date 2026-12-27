#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class TournamentBindingR254(
        SqliteAdventureStore store, long account, long character,
        Cn115DungeonEntry selection, string rules, long revision)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal Cn115DungeonEntry Selection { get; } = selection;
        internal string Rules { get; } = rules;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, TournamentBindingR254>
        TournamentPersistenceR254 = new();

    private void RememberTournamentR254(CharacterRecord character, QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        if (run.Tournament == null || PaidDungeonStoreR159 is not { } store) return;
        string rules = TournamentRulesR254(run.Profile);
        var binding = new TournamentBindingR254(store, character.AccountId, character.Id,
            selection, rules, -1);
        TournamentPersistenceR254.Remove(run);
        TournamentPersistenceR254.Add(run, binding);
        long? revision = store.CreatePaidDungeonR159(character.AccountId, character.Id,
            new AdventureCheckpoint(run.RunId, -1,
                run.CaptureTournamentR254(character.AccountId, character.Id, selection, rules)));
        if (!revision.HasValue) { binding.Writable = false; return; }
        binding.Revision = revision.Value;
        run.Revision = revision.Value;
    }

    private static void SaveTournamentR254(QuestAdventureState run)
    {
        if (!TournamentPersistenceR254.TryGetValue(run, out var binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureTournamentR254(binding.Account, binding.Character,
            binding.Selection, binding.Rules);
        if (binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload)))
        { binding.Revision++; run.Revision = binding.Revision; }
        else binding.Writable = false;
    }

    private static void CloseTournamentR254(QuestAdventureState run)
    {
        if (!TournamentPersistenceR254.TryGetValue(run, out var binding) ||
            !binding.Writable || binding.Revision < 0) return;
        byte[] payload = run.CaptureTournamentR254(binding.Account, binding.Character,
            binding.Selection, binding.Rules);
        binding.Store.Save(binding.Account, binding.Character,
            new AdventureCheckpoint(run.RunId, binding.Revision, payload, Closed: true));
        binding.Writable = false;
    }

    private async Task<bool> ResumeTournamentR254Async(GameConnectionState connection,
        CharacterRecord character, QuestAdventureProfile source,
        Cn115DungeonEntry selection, CancellationToken ct)
    {
        if (source.Tournament?.Admission == null || PaidDungeonStoreR159 is not { } store) return false;
        SavedAdventure? saved = store.Find(character.AccountId, character.Id);
        if (saved == null || saved.Closed || !QuestAdventureState.IsTournamentR254(saved.Payload)) return false;
        string rules = TournamentRulesR254(source.SelectDifficulty(selection.Difficulty));
        QuestAdventureState.TournamentIdentityR254 identity;
        try { identity = QuestAdventureState.InspectTournamentR254(saved.Payload); }
        catch { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        if (identity.Account != character.AccountId || identity.Character != character.Id ||
            identity.Selection != selection || identity.RulesHash != rules)
        { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        QuestAdventureState run;
        try { run = QuestAdventureState.RestoreTournamentR254(saved, character.AccountId,
            character.Id, selection, rules); }
        catch { store.RejectPaidDungeonR159(character.AccountId, character.Id, saved.RunId); return false; }
        TournamentPersistenceR254.Remove(run);
        TournamentPersistenceR254.Add(run, new(store, character.AccountId, character.Id,
            selection, rules, saved.Revision));
        connection.QuestAdventure = run;
        connection.QuestDungeonMenu = false;
        connection.PendingQuestContinuation = null;
        connection.PreviousQuestSettlement = null;
        connection.QuestContinuationRetryRequested = false;
        connection.ReturnedQuestCinematic = null;
        connection.PendingNpcRangeCallbacks.Clear();
        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        ushort[] deaths = run.Dead.ToArray();
        await InstallRoom(connection, run, ct, layered: run.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
        run.Dead.UnionWith(deaths);
        await SendDungeonUserStateAsync(connection, character.Id, ct);
        if (run.Settled)
        {
            await Send(connection, 0, 374, Cn110TournamentRounds.Rewards(run.Tournament!), ct);
            if (run.Tournament!.CardsOpened) await SendTournamentSelection(connection, run.Tournament, ct);
        }
        return true;
    }

    private static string TournamentRulesR254(QuestAdventureProfile profile)
    {
        QuestTournament tournament = profile.Tournament
            ?? throw new InvalidOperationException("Tournament rules are missing");
        var text = new StringBuilder($"cn110-tournament-r254-v1/{profile.Id}/{profile.Difficulty}/{profile.Quest}/{tournament.GoldRate}/{tournament.X}/{tournament.Y}");
        foreach (TournamentParticipant enemy in tournament.Enemies) text.Append('/').Append(enemy.Code).Append(':').Append(enemy.Strength);
        foreach (TournamentItem reward in tournament.Rewards) text.Append('/').Append(reward.Item).Append(':').Append(reward.Count).Append(':').Append(reward.Weight);
        if (tournament.Admission is { } admission)
            text.Append('/').Append(admission.Ticket).Append(':').Append(admission.Count).Append(':').Append(admission.Fatigue);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
