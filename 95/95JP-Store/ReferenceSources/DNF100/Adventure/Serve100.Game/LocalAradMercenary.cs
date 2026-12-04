namespace Serve100.Game;

public sealed record LocalAradMercenary(uint Id, byte Grade, byte Job, byte Grow, byte Level, uint Power, string Name, int Experience = 0);
