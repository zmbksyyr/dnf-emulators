#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Stable wire identities for existing durable utility transactions.</summary>
public static class Cn110GeneralDurableWireReplayR400
{
    public static string AvatarCapacity(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "avatar-capacity", sequence, request);
    public static string AvatarPresetCapacity(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "avatar-preset-capacity", sequence, request);
    public static string BakalCraft(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "bakal-craft", sequence, request);
    public static string ExpertMachine(long account, long character, ushort opcode, ushort sequence, byte[] request) => Resolve(account, character, $"expert-machine-{opcode}", sequence, request);
    public static string MonsterGrade(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "monster-grade", sequence, request);
    public static string StoryBook(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "story-book", sequence, request);
    public static string TrainingItem(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "training-item", sequence, request);
    public static string QuestTravel(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "quest-travel", sequence, request);
    public static string AvatarConversion(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "avatar-conversion", sequence, request);
    public static string NpcFavor(long account, long character, ushort sequence, byte[] request) => Resolve(account, character, "npc-favor", sequence, request);

    private static string Resolve(long account, long character, string family, ushort sequence, byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account, character, family, sequence, request);
}
