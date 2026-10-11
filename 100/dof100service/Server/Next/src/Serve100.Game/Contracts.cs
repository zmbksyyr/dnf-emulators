using System.Collections.Immutable;

namespace Serve100.Game;

public interface IStateStore
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task WriteBatchAsync(IReadOnlyList<StateValue> values, CancellationToken cancellationToken);
    Task<string?> ReadAsync(string key, CancellationToken cancellationToken);
}
public sealed record StateValue(string Key, string Value);
public interface IResourceProvider : IDisposable
{
    ResourceProbe Probe(string path);
    byte[] Read(string path, int maximumBytes);
}
public sealed record ResourceProbe(string Format, int FileCount, string Path, int Bytes, string Sha256);
/// <summary>Exact wire body and confirmed binary plaintext, including any protocol padding.
/// DecodeStatus is Decoded, Unavailable, Invalid or NotApplicable; ParseError preserves a later route rejection.</summary>
public sealed record FramePayload(string DecodeStatus, ushort? Sequence = null, bool? Compressed = null,
    byte[]? Body = null, byte[]? PlainBody = null, string? PlainBodyEncoding = null,
    string? DecodeError = null, string? ParseError = null);
public sealed record FrameTrace(DateTimeOffset Time, string Connection, string Transport, string Direction,
    byte? Class, ushort? Opcode, byte[] Raw, string Outcome, string? Detail = null, FramePayload? Payload = null);
public interface IDiagnosticSink
{
    ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken);
}
public abstract record SessionCommand;
public sealed record ObserveFrameCommand(string Name) : SessionCommand;
public interface IModuleState;
public interface IModuleOutcome
{
    string Status { get; }
    ImmutableArray<IModuleState> StateChanges { get; }
}
public sealed record CommandEffect(string Name, IModuleOutcome? Outcome = null, IPreparedCommandEffect? Prepared = null);
/// <summary>Terminal evidence for this owner's uncertain durable commit, never a business success/failure.</summary>
public sealed record CommitUncertainty(Guid SessionId, SessionCommand Command, string EffectName, Exception Cause)
{
    public string Phase => "Commit";
    public string Result => "Unknown";
}
public interface IPreparedCommandEffect : IDisposable
{
    // Owner materializes this complete publication before durable COMMIT.
    CommandEffect Success { get; }
    // null = definitely committed; non-null = definitely not committed, no state changes.
    // Unexpected exceptions mean an uncertain commit and retire the session.
    CommandEffect? Commit();
}
public sealed record SessionResult(string Status, long ProcessedCommands, IModuleOutcome? Outcome = null);
public sealed record SessionSnapshot(bool Active, long ProcessedCommands, string? LastCommand,
    ImmutableDictionary<Type,IModuleState>? Modules = null)
{
    public T? Get<T>() where T : class, IModuleState => Modules?.GetValueOrDefault(typeof(T)) as T;
}
public readonly record struct CommandContext(Guid SessionId, SessionSnapshot Snapshot);
public interface ICommandExecutor
{
    ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken);
}
public sealed class FoundationExecutor : ICommandExecutor
{
    public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return command is ObserveFrameCommand observation ? ValueTask.FromResult(new CommandEffect(observation.Name))
            : throw new NotSupportedException("Gameplay command is PENDING");
    }
}
