#nullable enable

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Exposes the existing in-process content-completion receipt to the raid clear
/// delivery path.  The clear packet and the activity bridge need independent
/// cursors because either operation may succeed without the other.
/// </summary>
public sealed partial class Cn115QuestAdventure
{
    private bool HasRaidClearCompletionR76(RaidBattle.Participant participant)
    {
        string run = string.IsNullOrWhiteSpace(participant.State.RunId)
            ? $"profile-{participant.State.Profile.Id}"
            : participant.State.RunId;
        string receipt = $"raid:{participant.Account}:{participant.Character}:{run}";
        return cn110ContentCompletions.ContainsKey(receipt);
    }
}
