#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class PvfQuestChain
{
    public Func<long, long, ushort, bool>? StoryBookUnlocked { get; set; }

    // Native aaef60: both normalized path prefix and account synchronization tag.
    public bool IsStoryBook(ushort quest) => quests.TryGetValue(quest, out var record) &&
        record.Path.Replace('\\', '/').StartsWith("n_quest/storybook/", StringComparison.OrdinalIgnoreCase) &&
        record.Sections.TryGetProperty("[synchronization server group account quest]", out _);

    public bool CanReadStoryBook(DNF115CN.Persistence.CharacterRecord character, ushort quest,
        IReadOnlyList<uint> completed, IReadOnlyList<DNF115CN.Persistence.QuestRecord> active) =>
        IsStoryBook(quest) && !active.Any(q => q.Id == quest) && CanAccept(character, quest, completed, active, readingStoryBook: true);
}
