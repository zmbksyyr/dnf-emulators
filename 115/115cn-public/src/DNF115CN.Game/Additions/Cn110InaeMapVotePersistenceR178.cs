#nullable enable
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidPreparation
{
    private ModernRaidRun.InaeMapVoteR178 SnapshotInaeVoteR178(
        ModernRaidRun run, InaeMapConsent vote, long proposer)
    {
        return new ModernRaidRun.InaeMapVoteR178(
            vote.Key, run.PhaseIndex, proposer, vote.Rule.Id, vote.Rule.Dungeon,
            vote.Rule.Source[0], vote.Rule.Source[1], vote.Rule.Target[0], vote.Rule.Target[1],
            vote.Request.Map, vote.Deadline, vote.Request.Body.ToArray(),
            vote.Members.OrderBy(pair => pair.Key).Select(pair =>
            {
                RaidBattle.Participant member = pair.Value;
                return new ModernRaidRun.InaeMapVoteMemberR178(
                    pair.Key, member.Account, member.Character, vote.Serials[pair.Key],
                    vote.Choices[pair.Key]);
            }).ToArray());
    }

    private bool PersistInaeVoteStartR178(ModernRaidRun run, string id,
        InaeMapConsent vote, RaidBattle.Participant actor)
    {
        ModernRaidRun.InaeMapVoteR178 saved = SnapshotInaeVoteR178(run, vote, actor.Character);
        var owner = new SpecialDungeonOwner(actor.Account, actor.Character);
        byte[] identity = JsonSerializer.SerializeToUtf8Bytes(saved);
        return runs.Execute(owner, id, vote.Key + ":start", identity, Clock.GetUtcNow(), next =>
        {
            if (!next.StartInaeMapVoteR178(saved, actor.Account, actor.Character,
                    actor.Connection.ConnectionId))
                throw new InvalidDataException("Inae map vote generation changed");
            return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        }) is not null;
    }

    private bool PersistInaeBallotR178(ModernRaidRun run, string id,
        InaeMapConsent vote, RaidBattle.Participant actor, bool choice)
    {
        var owner = new SpecialDungeonOwner(actor.Account, actor.Character);
        byte[] identity = Encoding.UTF8.GetBytes(
            $"{id}|{vote.Key}|{run.PhaseIndex}|{actor.Account}|{actor.Character}|{choice}");
        return runs.Execute(owner, id, vote.Key + $":cast:{actor.Character}", identity,
            Clock.GetUtcNow(), next =>
            {
                if (!next.CastInaeMapVoteR178(vote.Key, actor.Account, actor.Character,
                        actor.Connection.ConnectionId, choice))
                    throw new InvalidDataException("Inae map ballot generation changed");
                return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
            }) is not null;
    }

    private bool CompleteInaeVoteWithoutMoveR178(ModernRaidRun run, string id,
        InaeMapConsent vote)
    {
        RaidBattle.Participant actor = vote.Members.Values.OrderBy(member => member.Seat).First();
        var owner = new SpecialDungeonOwner(actor.Account, actor.Character);
        byte[] identity = Encoding.UTF8.GetBytes($"{id}|{vote.Key}|{run.PhaseIndex}|complete");
        return runs.Execute(owner, id, vote.Key + ":complete", identity, Clock.GetUtcNow(), next =>
        {
            if (!next.CompleteInaeMapVoteR178(vote.Key, run.PhaseIndex))
                throw new InvalidDataException("Inae map vote completion changed");
            return new ModernRaidRunStore.Transition([1], Array.Empty<SpecialDungeonEconomy>());
        }) is not null;
    }

    private void HydrateInaeMapVotesR178(ModernRaidRun run)
    {
        string id = run.Id.ToString("N");
        foreach (ModernRaidRun.InaeMapVoteR178 saved in run.InaeMapVotesR178)
        {
            InaeMapConsent? current = inaeMapVotes.SingleOrDefault(vote =>
                vote.Run == id && vote.Key == saved.Key);
            if (current is not null) continue;
            RaidBattle? battle = rooms.Values.SingleOrDefault(candidate =>
                candidate.RunId == id && candidate.Profile.Id == saved.Dungeon &&
                saved.Members.All(member => candidate.Members.Any(peer =>
                    peer.Account == member.Account && peer.Character == member.Character &&
                    peer.Seat == member.Seat)));
            if (battle is null) continue;
            InaeCn115.MapVote request = InaeCn115.ParseMapVote(saved.RequestBody);
            if (!run.InaeRules.MapVotes.TryGetValue(saved.Rule, out var rule))
                throw new InvalidDataException("Missing persisted Inae map vote rule");
            var restored = new InaeMapConsent(id, request, rule, saved.Deadline) { Key = saved.Key };
            bool valid = true;
            foreach (ModernRaidRun.InaeMapVoteMemberR178 member in saved.Members)
            {
                RaidBattle.Participant peer = battle.Members.Single(candidate =>
                    candidate.Account == member.Account && candidate.Character == member.Character &&
                    candidate.Seat == member.Seat);
                if (!OwnsInaeVoter(peer) || !run.Owns(peer.Account, peer.Character,
                        peer.Connection.ConnectionId) ||
                    !run.InaeVisits.TryGetValue(peer.Character, out ModernRaidRun.InaeVisit? visit) ||
                    visit.Serial != member.VisitSerial)
                {
                    valid = false;
                    break;
                }
                restored.Members.Add(member.Seat, peer);
                restored.Serials.Add(member.Seat, member.VisitSerial);
                restored.Choices.Add(member.Seat, member.Choice);
            }
            if (valid) inaeMapVotes.Add(restored);
        }
    }
}
