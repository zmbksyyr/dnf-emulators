using System.Threading.Channels;
using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>The only owner of this session's state. Executors return effects, never mutable state.</summary>
public sealed class GameSession : IAsyncDisposable
{
    private sealed record Pending(SessionCommand Command, CancellationToken Token, TaskCompletionSource<SessionResult> Completion);
    private readonly object _gate = new();
    private readonly Channel<Pending> _commands;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ICommandExecutor _executor;
    private readonly Task _worker;
    private volatile SessionSnapshot _state = new(true, 0, null);
    private sealed record FlushDungeon(LocalDungeonSaveWindow Window):SessionCommand;
    private LocalDungeonSaveWindow? _dungeon;
    private Task? _disposeTask;
    private CommitUncertainty? _uncertainCommit;
    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>本会话所属账号，见 <see cref="LocalAccountContext"/>。游戏登录前为 local。</summary>
    public string Account { get; set; } = LocalAccountSnapshot.LocalAccount;
    /// <summary>每次提交后在会话锁内调用，只能做入队这类立即返回的事。</summary>
    public Action<SessionSnapshot,SessionSnapshot>? Published { get; set; }
    public Action<SessionCommand,SessionSnapshot,IModuleOutcome?,LocalDungeonSaveWindow?>? RecordEvent {get;init;}
    public GameSession(int queueCapacity, ICommandExecutor executor)
    {
        if (queueCapacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(queueCapacity));
        _executor = executor;
        _commands = Channel.CreateBounded<Pending>(new BoundedChannelOptions(queueCapacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        _worker = ProcessAsync();
    }
    // Immutable snapshot. A world broadcast must not wait for another player's COMMIT.
    public SessionSnapshot Snapshot => _state;
    public Task Completion => _worker;
    public CommitUncertainty? UncertainCommit { get { lock(_gate) return _uncertainCommit; } }
    public int QueuedCommands => _commands.Reader.Count;
    public async Task<SessionResult> SubmitAsync(SessionCommand command, CancellationToken cancellationToken = default)
    {
        lock (_gate) if (!_state.Active) throw new OperationCanceledException("Session closed");
        var completion = new TaskCompletionSource<SessionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await _commands.Writer.WriteAsync(new(command, cancellationToken, completion), linked.Token);
            return await completion.Task.WaitAsync(linked.Token);
        }
        catch(OperationCanceledException) when(completion.Task.IsFaulted)
        {
            // A commit fault was completed before retirement canceled the linked wait.
            // Preserve the original exception for this request instead of its cancellation race.
            return await completion.Task;
        }
        catch (ChannelClosedException) { throw new OperationCanceledException("Session closed"); }
    }
    private async Task WakeDungeonAsync(LocalDungeonSaveWindow window)
    {
        await Task.Delay(LocalDungeonSaveWindow.DelayMilliseconds);
        // Do not lose the only wakeup when the queue contains cancelled requests.
        var tick=new Pending(new FlushDungeon(window),default,new(TaskCreationOptions.RunContinuationsAsynchronously));
        while(await _commands.Writer.WaitToWriteAsync())
            if(_commands.Writer.TryWrite(tick))break;
    }
    private async Task ProcessAsync()
    {
        LocalAccountContext.Attach(this);
        try
        {
            await foreach (var pending in _commands.Reader.ReadAllAsync(_lifetime.Token))
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(pending.Token, _lifetime.Token);
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    if(pending.Command is FlushDungeon tick)
                    {
                        if(tick.Window==_dungeon){await tick.Window.FlushAsync();_dungeon=null;}
                        continue;
                    }
                    var snapshot=Snapshot;
                    bool merge=pending.Command is LocalDungeonDeathCommand or LocalDungeonPickupCommand
                        &&LocalDungeonSaveWindow.Ordinary(pending.Command,snapshot);
                    // GM edits, takeover, replay, transitions and settlement see the durable prefix.
                    if(_dungeon is {} batch&&(!merge||batch.Due||!batch.Pending))
                    {
                        await batch.FlushAsync();
                        _dungeon=null;
                    }
                    if(merge)_dungeon??=new(window=>_ = WakeDungeonAsync(window));
                    CommandEffect effect = await _executor.ExecuteAsync(pending.Command, new(Id,snapshot){DungeonSaves=_dungeon}, linked.Token);
                    using var prepared = effect.Prepared;
                    IModuleOutcome? outcome;
                    lock (_gate)
                    {
                        // Closing invalidates state before cancellation: late effects cannot commit.
                        if (!_state.Active || linked.IsCancellationRequested) throw new OperationCanceledException(linked.Token);
                        long processed = checked(_state.ProcessedCommands + 1);
                        // Validate getters, types and allocate the entire snapshot/result BEFORE COMMIT.
                        var publication = Materialize(prepared?.Success ?? effect, processed, allowChanges:true);
                        if(prepared!=null)
                        {
                            CommandEffect? failure;
                            try {failure=prepared.Commit();}
                            catch(Exception ex)
                            {
                                // Save the original cause and command before retirement wakes callers.
                                _uncertainCommit=new(Id,pending.Command,effect.Name,ex);
                                pending.Completion.TrySetException(ex);
                                Cancel();throw;
                            }
                            if(failure!=null)
                            {
                                try {publication=Materialize(failure,processed,allowChanges:false);}
                                catch {Cancel();throw;}
                            }
                        }
                        // One reference publication; no module getters or snapshot construction after success.
                        var previous = _state;
                        _state = publication.State;
                        Published?.Invoke(previous, _state);
                        outcome=publication.Result.Outcome;
                        pending.Completion.TrySetResult(publication.Result);
                    }
                    RecordEvent?.Invoke(pending.Command,_state,outcome,_dungeon);
                }
                catch(DungeonSaveException error)
                {
                    RetireDungeonOwner(error,pending.Command);
                    if(pending.Command is not FlushDungeon)pending.Completion.TrySetException(error);
                    break;
                }
                catch (OperationCanceledException) { pending.Completion.TrySetCanceled(); }
                catch (Exception ex) { pending.Completion.TrySetException(ex); }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            while (_commands.Reader.TryRead(out var pending)) pending.Completion.TrySetCanceled();
            // ReleaseOwner and the replacing login both wait for Completion.
            if(_dungeon is {} last)
                try{await last.FlushAsync();}
                catch(DungeonSaveException error){RetireDungeonOwner(error,new FlushDungeon(last));}
        }
    }
    private void RetireDungeonOwner(DungeonSaveException error,SessionCommand command)
    {
        // A stale lease or failed save must never be retried over a GM edit.
        lock(_gate){_uncertainCommit=new(Id,command,"DungeonSave",error);Cancel();}
    }
    private (SessionSnapshot State,SessionResult Result) Materialize(CommandEffect effect,long processed,bool allowChanges)
    {
        if(effect.Prepared!=null)throw new InvalidOperationException("Publication cannot contain a nested prepared transaction");
        var changes=effect.Outcome?.StateChanges ?? ImmutableArray<IModuleState>.Empty;
        if(!allowChanges && !changes.IsDefaultOrEmpty)throw new InvalidOperationException("Failed commit cannot publish state changes");
        var modules=_state.Modules ?? ImmutableDictionary<Type,IModuleState>.Empty;
        var types=new HashSet<Type>();
        if(!changes.IsDefaultOrEmpty)
            foreach(var next in changes)
            {
                if(next==null || !types.Add(next.GetType()))throw new InvalidOperationException("Publication contains null or duplicate state types");
                modules=modules.SetItem(next.GetType(),next);
            }
        string status=effect.Outcome?.Status ?? "ObservedOnly";
        return (new(true,processed,effect.Name,modules),new(status,processed,effect.Outcome));
    }
    public void Cancel()
    {
        lock (_gate)
        {
            if (!_state.Active) return;
            _state = _state with { Active = false };
            _commands.Writer.TryComplete();
            _lifetime.Cancel();
        }
    }
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource? completion=null;Task task;
        lock(_gate)
        {
            if(_disposeTask==null){completion=new(TaskCreationOptions.RunContinuationsAsynchronously);_disposeTask=completion.Task;}
            task=_disposeTask;
        }
        if(completion!=null)_=CompleteDisposeAsync(completion);
        return new(task);
    }
    private async Task CompleteDisposeAsync(TaskCompletionSource completion)
    {
        try {Cancel();await _worker;_lifetime.Dispose();completion.TrySetResult();}
        catch(Exception ex){completion.TrySetException(ex);}
    }
}
