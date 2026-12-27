using System;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115AsrahanPrePreparation
{
    public Cn110SpiralQuest? SpiralQuest { get; set; }

    // Native 0x9e97f0 passes source (11, 0) after the ordinary claim has succeeded.
    // Return to the waiting area even if the quest bag is full so the player can free a slot.
    public static async Task<bool> PrepareMistClaimAsync(AsrahanPreRunStore runs, Cn115ContentRewards rewards,
        Cn110SpiralQuest? quest, SqliteCharacterStore characters, SpecialDungeonOwner owner, string id,
        DateTimeOffset now, Func<bool> stillOwns, Func<Task> enterWaiting)
    {
        if (!stillOwns() || runs.Claim(owner, id, rewards, now) == null) return false;
        await enterWaiting();
        if (!stillOwns()) return false;
        if (quest == null) return true;
        var character = characters.Find(owner.Account, owner.Character);
        return character != null && quest.Grant(character, 11, 0, id);
    }
}
