using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed record LocalPreparationOptions(string Mode);

/// <summary>
/// Publishes one complete local-resource preparation task to all gameplay
/// entry points.  The task is deliberately started only on first use in the
/// default lazy mode; callers share the same task so no half-prepared catalog
/// can be observed and concurrent requests cannot parse the PVF twice.
/// </summary>
internal sealed class LocalPreparationGate
{
    private readonly object _sync = new();
    private Func<CancellationToken, Task>? _prepare;
    private Task? _task;

    public void Configure(Func<CancellationToken, Task> prepare)
    {
        ArgumentNullException.ThrowIfNull(prepare);
        lock (_sync)
        {
            if (_prepare is not null && !ReferenceEquals(_prepare, prepare))
                throw new InvalidOperationException("Local resource preparation was configured more than once");
            _prepare = prepare;
        }
    }

    public Task EnsureAsync(CancellationToken cancellationToken = default)
    {
        Task task;
        lock (_sync)
        {
            if (_task is null)
            {
                if (_prepare is null)
                    throw new InvalidOperationException("Local resource preparation has not been configured");
                // Preparation must survive a disconnect from the first client.
                // The task is shared and is never cancelled by a request token.
                _task = Task.Run(() => _prepare(CancellationToken.None), CancellationToken.None);
            }
            task = _task;
        }
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }
}

internal static class LocalPreparationModule
{
    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> routes,
        LocalPreparationGate preparation)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(preparation);
        // Channel discovery is a transport handshake, not gameplay.  It must
        // remain available even when a later business catalog fails validation;
        // only game requests are allowed to trigger the lazy PVF preparation.
        return routes.Select(route => route.Key.Transport==TransportKind.Channel
            ? route
            : new KeyValuePair<RouteKey, IFrameHandler>(route.Key, new Handler(route.Value, preparation)));
    }

    private sealed class Handler(IFrameHandler inner, LocalPreparationGate preparation) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(
            WirePacket packet, RouteContext context, CancellationToken cancellationToken)
        {
            await preparation.EnsureAsync(cancellationToken);
            return await inner.HandleAsync(packet, context, cancellationToken);
        }
    }
}
