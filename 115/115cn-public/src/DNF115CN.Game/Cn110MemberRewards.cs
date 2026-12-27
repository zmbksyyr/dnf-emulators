using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ContentRewards
{
    public Func<long, long, CharacterRecord?>? FindRewardCharacter { get; set; }

    // Read the award recipient, never the party leader or the connection that
    // triggered settlement. The caller freezes these draws before delivery.
    public Draw[] ResolveOwned(long account, long character, IReadOnlyList<Request> requests,
        Random random, uint dungeon, byte difficulty, bool cards = true)
    {
        if (requests.Count == 0) return [];
        CharacterRecord? recipient = null;
        if (FindRewardCharacter != null)
        {
            recipient = FindRewardCharacter(account, character);
            if (recipient == null || recipient.AccountId != account || recipient.Id != character)
                throw new InvalidDataException("Reward recipient is missing or changed");
        }
        return Resolve(requests, random, dungeon, difficulty, cards, recipient);
    }

    // Native 10080d0: append dungeon-specific material draws before the single
    // GM clear-material replacement, using the same ordinary-free category.
    public Draw[] MergeOrdinaryFree(QuestAdventureState run, IReadOnlyList<Draw> ordinary,
        Cn110SubjugationRewards? specific, Random random, CharacterRecord? character)
    {
        Draw[] combined = specific == null ? ordinary.ToArray()
            : ResolveSelections(specific.Roll(run.Profile, random), "ordinary-free", random, character)
                .Concat(ordinary).ToArray();
        if (!run.Profile.DisableCardReward && !run.Profile.IsWeiyang)
            combined = ReplaceMaterials(combined,
                (run.FrozenAccess?.DropRates ?? GmDrops?.Snapshot)?.Profile(run.Profile.Id, run.Profile.Difficulty),
                cards: true, random, "ordinary-free", applyTrigger: false);
        Validate(combined);
        return combined;
    }
}
