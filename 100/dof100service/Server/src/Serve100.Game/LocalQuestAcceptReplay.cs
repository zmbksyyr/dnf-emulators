using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalQuestReply { FullProjection, AckOnly, Suppressed }

// Transient policy owned by GameSession, never a durable acceptance receipt or
// proof that an ACK reached the client. Retain at most the 20 active quest IDs.
public sealed record LocalQuestAcceptReplay(Guid OwnerGuid,long Epoch,ushort CharacterId,
    ImmutableHashSet<ushort> SuppressedIds) : IModuleState
{
    public static LocalQuestAcceptReplay Empty { get; }=new(Guid.Empty,0,0,ImmutableHashSet<ushort>.Empty);
    public bool Current(LocalAccountSnapshot account)=>OwnerGuid==account.OwnerGuid && Epoch==account.Epoch
        && account.Selected is {} character && CharacterId==character.Id;

    internal static LocalQuestAcceptReplay For(LocalAccountSnapshot account,LocalQuestAcceptReplay? previous)
    {
        var character=account.Selected??throw new InvalidDataException("Quest replay policy requires a selected character");
        if(character.Gameplay.Quests.Active.Count>20)throw new InvalidDataException("Active quest capacity is exceeded");
        var ids=previous?.Current(account)==true
            ? previous.SuppressedIds.Intersect(character.Gameplay.Quests.Active.Keys) : ImmutableHashSet<ushort>.Empty;
        return new(account.OwnerGuid,account.Epoch,character.Id,ids);
    }
}
