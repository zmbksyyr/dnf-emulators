#nullable enable
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

// Each listener owns its sessions. Only shutdown waits for them as a group.
internal sealed class ConnectionTasks(Action<string> log, string scope)
{
    private readonly HashSet<Task> _active = new();
    private TaskCompletionSource? _drained;

    internal int Count { get { lock (_active) return _active.Count; } }

    internal async Task AcceptAsync(TcpListener listener, Func<TcpClient, CancellationToken, Task> handle, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                Track(handle(client, lifetime.Token));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            await DrainAsync(TimeSpan.FromSeconds(5));
        }
    }

    internal void Track(Task task)
    {
        if (task.IsCompletedSuccessfully) return;
        lock (_active)
        {
            if (!_active.Add(task)) return;
        }
        _ = ObserveAsync(task);
    }

    private async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) when (task.IsCanceled) { }
        catch (Exception ex) { Report(log, $"DIAG {scope} session failed: {ex}"); }
        finally
        {
            lock (_active)
            {
                _active.Remove(task);
                if (_active.Count == 0)
                {
                    _drained?.TrySetResult();
                    _drained = null;
                }
            }
        }
    }

    internal async Task DrainAsync(TimeSpan timeout)
    {
        Task done;
        lock (_active)
        {
            if (_active.Count == 0) return;
            _drained ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done = _drained.Task;
        }
        try { await done.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { Report(log, $"DIAG {scope} session drain timeout pending={Count}"); }
    }

    // A failed log sink must not fault the observer or interrupt disconnect cleanup.
    internal static void Report(Action<string> write, string message)
    {
        try { write(message); }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine($"{message} (logging failed: {ex})"); }
            catch { }
        }
    }
}
