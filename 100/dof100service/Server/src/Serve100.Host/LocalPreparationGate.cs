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
    private Func<CancellationToken, Task>? _prepareCore;
    private Func<CancellationToken, Task>? _prepareHeavy;
    private Task? _coreTask;
    private Task? _heavyTask;
    private bool _singleStage;

    public void Configure(Func<CancellationToken, Task> prepareCore, Func<CancellationToken, Task>? prepareHeavy = null)
    {
        ArgumentNullException.ThrowIfNull(prepareCore);
        bool singleStage=prepareHeavy is null;
        prepareHeavy ??= prepareCore;
        lock (_sync)
        {
            if (_prepareCore is not null && (!ReferenceEquals(_prepareCore, prepareCore) || !ReferenceEquals(_prepareHeavy, prepareHeavy)))
                throw new InvalidOperationException("Local resource preparation was configured more than once");
            _prepareCore = prepareCore;
            _prepareHeavy = prepareHeavy;
            _singleStage = singleStage;
        }
    }

    public Task EnsureCoreAsync(CancellationToken cancellationToken = default)
    {
        Task task;
        lock (_sync)
        {
            if (_coreTask is null)
            {
                if (_prepareCore is null)
                    throw new InvalidOperationException("Local resource preparation has not been configured");
                // Preparation must survive a disconnect from the first client.
                // The task is shared and is never cancelled by a request token.
                _coreTask = Task.Run(() => _prepareCore(CancellationToken.None), CancellationToken.None);
            }
            task = _coreTask;
        }
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    public Task EnsureAsync(CancellationToken cancellationToken = default) => EnsureHeavyAsync(cancellationToken);

    public Task EnsureHeavyAsync(CancellationToken cancellationToken = default)
    {
        if (_singleStage) return EnsureCoreAsync(cancellationToken);
        Task task;
        lock (_sync)
        {
            if (_heavyTask is null)
            {
                if (_prepareHeavy is null)
                    throw new InvalidOperationException("Local resource preparation has not been configured");
                // Heavy preparation always follows the core snapshot.  It is
                // shared across sessions and cannot be cancelled by a request.
                _heavyTask = Task.Run(async () =>
                {
                    await EnsureCoreAsync().ConfigureAwait(false);
                    await _prepareHeavy(CancellationToken.None).ConfigureAwait(false);
                }, CancellationToken.None);
            }
            task = _heavyTask;
        }
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }
}

/// <summary>
/// Keeps the account/roster commands available while the full gameplay
/// executor is still being built.  The executor graph captures prepared
/// catalog snapshots, so constructing it before the heavy task would either
/// force the old startup stall or permanently omit late-loaded policies.
/// </summary>
internal sealed class DeferredGameplayExecutor(
    ICommandExecutor core,
    LocalPreparationGate preparation,
    Func<ICommandExecutor> heavyFactory) : ICommandExecutor
{
    private readonly object _sync = new();
    private ICommandExecutor? _heavy;

    private static bool IsCore(SessionCommand command) => command is
        LocalLoginCommand or LocalListCommand or LocalEmptyRosterProbeCommand or
        LocalNameCheckCommand or LocalHeartbeatCommand or LocalAccountInfoCommand or
        LocalCreateCommand or LocalSelectCommand or
        ObserveFrameCommand;

    public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context,
        CancellationToken cancellationToken)
    {
        if (IsCore(command)) return core.ExecuteAsync(command, context, cancellationToken);
        return ExecuteHeavyAsync(command, context, cancellationToken);
    }

    private async ValueTask<CommandEffect> ExecuteHeavyAsync(SessionCommand command, CommandContext context,
        CancellationToken cancellationToken)
    {
        await preparation.EnsureHeavyAsync(cancellationToken).ConfigureAwait(false);
        ICommandExecutor executor;
        lock (_sync) executor = _heavy ??= heavyFactory();
        return await executor.ExecuteAsync(command, context, cancellationToken).ConfigureAwait(false);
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
            : new KeyValuePair<RouteKey, IFrameHandler>(route.Key, new Handler(route.Key, route.Value, preparation)));
    }

    private sealed class Handler(RouteKey key, IFrameHandler inner, LocalPreparationGate preparation) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(
            WirePacket packet, RouteContext context, CancellationToken cancellationToken)
        {
            // Keep every request made before a character is selected on the
            // core path.  The client sends auxiliary activity/telemetry
            // reports (including opcode 1930) while it is still on the
            // character list; treating those reports as gameplay would block
            // the list for the full PVF parse and can make the client time
            // out before a character can be selected.  Heavy resources are
            // only needed once the account has entered the selected/town
            // lifecycle.
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            bool rosterPhase=account is null || account.Phase is LocalEntryPhase.Authenticated or LocalEntryPhase.CharacterList;
            if (rosterPhase || key.Class==1 && key.Direction==PacketDirection.ClientToServer && key.Opcode is 4 or 5 or 8 or 679 or 692 or 63 or 1715)
                await preparation.EnsureCoreAsync(cancellationToken);
            else
                await preparation.EnsureHeavyAsync(cancellationToken);
            return await inner.HandleAsync(packet, context, cancellationToken);
        }
    }
}
