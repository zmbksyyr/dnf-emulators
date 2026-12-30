using System;
using System.Threading;

namespace DNF115CN.Game.Protocol;

/// <summary>One async operation's isolated QA time. Ordinary requests keep their supplied system clock.</summary>
internal sealed class Cn115ActivityTimeContext
{
    private readonly AsyncLocal<DateTimeOffset?> instant = new();
    public DateTimeOffset? Current => instant.Value;
    public IDisposable Enter(Func<long,long,DateTimeOffset?>? resolve,long account,long character)
    {
        var before=instant.Value;
        instant.Value=resolve?.Invoke(account,character);
        return new Restore(instant,before);
    }
    private sealed class Restore(AsyncLocal<DateTimeOffset?> slot,DateTimeOffset? before) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)==0)slot.Value=before;
        }
    }
}
