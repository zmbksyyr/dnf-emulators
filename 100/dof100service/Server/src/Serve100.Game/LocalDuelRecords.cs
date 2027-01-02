namespace Serve100.Game;

public readonly record struct LocalDuelRecord(long Wins,long Losses);
public readonly record struct LocalDuelResult(LocalAccountSnapshot Account,bool Won);

public interface ILocalDuelRecordStore
{
    Task<LocalDuelRecord?> ReadDuelRecordAsync(ushort actor,CancellationToken token);
    Task RecordDuelAsync(IReadOnlyList<LocalDuelResult> results,CancellationToken token);
}
