namespace DNF115CN.Protocol.Game;

public static partial class LegionInfoCn115
{
    public sealed partial record State
    {
        public ushort ReentryGeneration { get; set; }
        public uint FirstBossEnteredAt { get; set; }
    }
}
