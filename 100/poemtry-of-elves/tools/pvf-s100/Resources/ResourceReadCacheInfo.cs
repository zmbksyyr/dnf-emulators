namespace Serve100.GameWorld.Resources;

internal readonly record struct ResourceReadCacheInfo(long Loads, long Hits, int Entries, long Size, int Loading, int Waiting, bool Closed);
