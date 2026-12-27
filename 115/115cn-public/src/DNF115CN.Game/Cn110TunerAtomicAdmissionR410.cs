#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110TunerAtomicAdmissionR410(
        Cn110RestoredTunerR167 Cohort,
        IReadOnlyList<SqliteAdventureStore.TunerCheckpointR167> Checkpoints);

    private Cn110TunerAtomicAdmissionR410? PrepareTunerAtomicAdmissionR410(
        IReadOnlyList<Cn110TunerBattle.Participant> participants,
        byte[] selection)
    {
        if (participants.Count == 0 || TunerAdventureStoreR167 == null ||
            TunerAdmissionStoreR167 == null || string.IsNullOrWhiteSpace(TunerPvfFingerprintR167))
            return null;

        string runId = participants[0].State.RunId;
        if (participants.Any(member => member.State.RunId != runId || member.State.TunerBattle == null))
            throw new InvalidOperationException("Invalid tuner atomic admission cohort");

        string rules = TunerRulesHashR167(participants[0].State.Profile);
        var roster = participants.Select(member => new QuestAdventureState.Cn110TunerOwnerR167(
            member.Player.AccountId, member.Player.Id, member.State.PartySeat))
            .OrderBy(owner => owner.Seat).ToArray();
        var cohort = new Cn110RestoredTunerR167(runId, participants[0].State.TunerBattle!,
            (byte[])selection.Clone(), TunerPvfFingerprintR167!, rules, roster);
        foreach (Cn110TunerBattle.Participant member in participants)
            cohort.States.Add((member.Player.AccountId, member.Player.Id), member.State);

        long touchedMs = Clock.GetUtcNow().ToUnixTimeMilliseconds();
        var checkpoints = new List<SqliteAdventureStore.TunerCheckpointR167>(participants.Count);
        foreach (Cn110TunerBattle.Participant member in participants)
        {
            byte[] payload = CaptureTunerR167(member.State, cohort, member.Player.AccountId,
                member.Player.Id, member.State.PartySeat, touchedMs);
            checkpoints.Add(new(new(member.Player.AccountId, member.Player.Id),
                new AdventureCheckpoint(runId, -1, payload)));
        }
        return new(cohort, checkpoints);
    }

    private void BindTunerAtomicAdmissionR410(
        IReadOnlyList<Cn110TunerBattle.Participant> participants,
        Cn110TunerAtomicAdmissionR410 admission)
    {
        if (TunerAdventureStoreR167 == null)
            throw new InvalidOperationException("Tuner adventure store disappeared after admission");
        IReadOnlyList<SqliteAdventureStore.TunerSavedR167> saved =
            TunerAdventureStoreR167.FindTunerR167(admission.Cohort.RunId);
        if (saved.Count != admission.Checkpoints.Count || admission.Checkpoints.Any(expected =>
        {
            SqliteAdventureStore.TunerSavedR167? row = saved.FirstOrDefault(actual =>
                actual.Account == expected.Owner.Account && actual.Character == expected.Owner.Character);
            return row == null || row.Saved.Closed || row.Saved.Revision != 0 ||
                row.Saved.RunId != expected.Checkpoint.RunId ||
                !row.Saved.Payload.AsSpan().SequenceEqual(expected.Checkpoint.Payload);
        }))
            throw new InvalidOperationException("Tuner atomic admission checkpoint verification failed");

        Cn110TunerCohortsR167[admission.Cohort.RunId] = admission.Cohort;
        foreach (Cn110TunerBattle.Participant member in participants)
        {
            Cn110TunerPersistenceR167.Remove(member.State);
            Cn110TunerPersistenceR167.Add(member.State, new(TunerAdventureStoreR167,
                admission.Cohort, member.Player.AccountId, member.Player.Id, member.State.PartySeat, 0, Clock));
            member.State.Revision = 0;
        }
    }
}
