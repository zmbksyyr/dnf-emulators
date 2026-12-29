#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    public sealed record InaeMapVoteMemberR178(byte Seat, long Account, long Character, long VisitSerial, bool? Choice);

    public sealed record InaeMapVoteR178(
        string Key, int Phase, long Proposer, int Rule, int Dungeon,
        int SourceX, int SourceY, int TargetX, int TargetY, int Map,
        DateTimeOffset Deadline, byte[] RequestBody, InaeMapVoteMemberR178[] Members);

    private readonly Dictionary<string, InaeMapVoteR178> inaeMapVotesR178 =
        new(StringComparer.Ordinal);

    public IReadOnlyCollection<InaeMapVoteR178> InaeMapVotesR178 =>
        inaeMapVotesR178.Values.ToArray();

    internal static void ValidateInaeMapVotesR178(Checkpoint saved)
    {
        if (saved.InaeMapVotesR178.Length == 0) return;
        if (saved.Phase.Inae is null || saved.State != RunState.Fighting)
            throw new InvalidDataException("Inae map vote exists outside a fighting Inae run");
        if (saved.InaeMapVotesR178.Select(vote => vote.Key).Distinct(StringComparer.Ordinal).Count() !=
            saved.InaeMapVotesR178.Length)
            throw new InvalidDataException("Duplicate Inae map vote generation");
        foreach (InaeMapVoteR178 vote in saved.InaeMapVotesR178)
        {
            if (!vote.Key.StartsWith("inae-map-vote:", StringComparison.Ordinal) ||
                vote.Key.Length != 46 || vote.Key.AsSpan(14).ToString().Any(ch => !Uri.IsHexDigit(ch)) ||
                vote.Phase != saved.PhaseIndex || vote.Deadline == default ||
                vote.RequestBody.Length != 57 || vote.Members.Length is < 1 or > 8 ||
                vote.Members.Select(member => member.Seat).Distinct().Count() != vote.Members.Length ||
                vote.Members.Select(member => member.Account).Distinct().Count() != vote.Members.Length ||
                vote.Members.Select(member => member.Character).Distinct().Count() != vote.Members.Length ||
                !vote.Members.Any(member => member.Character == vote.Proposer && member.Choice == true))
                throw new InvalidDataException("Invalid Inae map vote checkpoint");
            foreach (InaeMapVoteMemberR178 member in vote.Members)
            {
                Member? roster = saved.Members.SingleOrDefault(candidate =>
                    candidate.Account == member.Account && candidate.Character == member.Character &&
                    candidate.Seat == member.Seat && !candidate.Withdrawn);
                InaeVisit? visit = saved.InaeVisits.SingleOrDefault(candidate =>
                    candidate.Character == member.Character && candidate.Serial == member.VisitSerial);
                if (roster is null || visit is null || member.Seat >= 8)
                    throw new InvalidDataException("Inae map vote roster generation changed");
            }
        }
    }

    private void RestoreInaeMapVotesR178(Checkpoint saved)
    {
        if (saved.InaeMapVotesR178.Length == 0) return;
        foreach (InaeMapVoteR178 vote in saved.InaeMapVotesR178)
        {
            InaeCn115.MapVote request = InaeCn115.ParseMapVote(vote.RequestBody);
            if (request.Id != vote.Rule || request.Map != vote.Map ||
                request.X != vote.TargetX || request.Y != vote.TargetY ||
                !InaeRules.MapVotes.TryGetValue(vote.Rule, out var rule) ||
                rule.Dungeon != vote.Dungeon || rule.Source.Length != 2 || rule.Target.Length != 2 ||
                rule.Source[0] != vote.SourceX || rule.Source[1] != vote.SourceY ||
                rule.Target[0] != vote.TargetX || rule.Target[1] != vote.TargetY)
                throw new InvalidDataException("Inae map vote rules changed");
            inaeMapVotesR178.Add(vote.Key, vote with
            {
                RequestBody = vote.RequestBody.ToArray(),
                Members = vote.Members.ToArray()
            });
        }
    }

    internal bool StartInaeMapVoteR178(
        InaeMapVoteR178 vote, long account, long character, long connection)
    {
        if (!IsInae || State != RunState.Fighting || vote.Phase != phaseIndex ||
            !Owns(account, character, connection) || character != vote.Proposer ||
            inaeMapVotesR178.ContainsKey(vote.Key) || vote.RequestBody.Length != 57 ||
            vote.Members.Length is < 1 or > 8 ||
            inaeMapVotesR178.Values.SelectMany(saved => saved.Members)
                .Any(saved => vote.Members.Any(member => member.Character == saved.Character)))
            return false;
        InaeCn115.MapVote request = InaeCn115.ParseMapVote(vote.RequestBody);
        if (request.Id != vote.Rule || request.Map != vote.Map || request.X != vote.TargetX ||
            request.Y != vote.TargetY || !InaeRules.MapVotes.TryGetValue(vote.Rule, out var rule) ||
            rule.Dungeon != vote.Dungeon || rule.Source[0] != vote.SourceX ||
            rule.Source[1] != vote.SourceY || rule.Target[0] != vote.TargetX ||
            rule.Target[1] != vote.TargetY || vote.Members.Select(member => member.Seat).Distinct().Count() != vote.Members.Length ||
            vote.Members.Select(member => member.Character).Distinct().Count() != vote.Members.Length)
            return false;
        foreach (InaeMapVoteMemberR178 eligible in vote.Members)
        {
            if (!members.TryGetValue(eligible.Character, out Member? roster) ||
                roster.Account != eligible.Account || roster.Seat != eligible.Seat || roster.Withdrawn ||
                !inaeVisits.TryGetValue(eligible.Character, out InaeVisit? visit) ||
                visit.Serial != eligible.VisitSerial || (eligible.Character == character) != (eligible.Choice == true) ||
                (eligible.Character != character && eligible.Choice.HasValue))
                return false;
        }
        inaeMapVotesR178.Add(vote.Key, vote with
        {
            RequestBody = vote.RequestBody.ToArray(),
            Members = vote.Members.ToArray()
        });
        return true;
    }

    internal bool CastInaeMapVoteR178(string key, long account, long character,
        long connection, bool choice)
    {
        if (!IsInae || State != RunState.Fighting || !Owns(account, character, connection) ||
            !inaeMapVotesR178.TryGetValue(key, out InaeMapVoteR178? vote) ||
            vote.Phase != phaseIndex)
            return false;
        int index = Array.FindIndex(vote.Members, member =>
            member.Account == account && member.Character == character);
        if (index < 0) return false;
        InaeMapVoteMemberR178 eligible = vote.Members[index];
        if (!inaeVisits.TryGetValue(character, out InaeVisit? visit) ||
            visit.Serial != eligible.VisitSerial ||
            (eligible.Choice.HasValue && eligible.Choice != choice))
            return false;
        InaeMapVoteMemberR178[] updated = vote.Members.ToArray();
        updated[index] = eligible with { Choice = choice };
        inaeMapVotesR178[key] = vote with { Members = updated };
        return true;
    }

    internal bool CompleteInaeMapVoteR178(string key, int expectedPhase)
    {
        return IsInae && phaseIndex == expectedPhase && inaeMapVotesR178.Remove(key);
    }

    internal void ClearInaeMapVotesR178()
    {
        inaeMapVotesR178.Clear();
    }

    internal void PruneInaeMapVotesR178()
    {
        if (inaeMapVotesR178.Count == 0)
            return;
        if (!IsInae || State != RunState.Fighting)
        {
            inaeMapVotesR178.Clear();
            return;
        }
        foreach (string key in inaeMapVotesR178.Keys.ToArray())
        {
            InaeMapVoteR178 vote = inaeMapVotesR178[key];
            if (vote.Phase != phaseIndex ||
                vote.Members.Any(member =>
                    !members.TryGetValue(member.Character, out Member? roster) ||
                    roster.Account != member.Account ||
                    roster.Seat != member.Seat ||
                    roster.Withdrawn ||
                    !inaeVisits.TryGetValue(member.Character, out InaeVisit? visit) ||
                    visit.Serial != member.VisitSerial))
            {
                inaeMapVotesR178.Remove(key);
            }
        }
    }
}
