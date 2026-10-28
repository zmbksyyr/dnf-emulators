namespace Serve100.Tests;

internal static class LocalPreparationGateTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Local preparation gate shares one task across concurrent requests", SharesOneTask);
        yield return ("Local preparation gate keeps a failed task for all callers", KeepsFailure);
        yield return ("Local preparation gate runs the core snapshot before heavy resources", CorePrecedesHeavy);
    }

    private static async Task SharesOneTask()
    {
        var gate=new Serve100.Host.LocalPreparationGate();
        int calls=0;
        gate.Configure(async _ =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(20);
        });
        await Task.WhenAll(Enumerable.Range(0,16).Select(_=>gate.EnsureAsync()));
        Check.Equal(1,calls);
    }

    private static async Task KeepsFailure()
    {
        var gate=new Serve100.Host.LocalPreparationGate();
        int calls=0;
        gate.Configure(_ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromException(new InvalidOperationException("synthetic preparation failure"));
        });
        Exception? first=null;
        try { await gate.EnsureAsync(); }
        catch(Exception error) { first=error; }
        Exception? second=null;
        try { await gate.EnsureAsync(); }
        catch(Exception error) { second=error; }
        Check.True(first is InvalidOperationException);
        Check.True(second is InvalidOperationException);
        Check.Equal(1,calls);
    }

    private static async Task CorePrecedesHeavy()
    {
        var gate=new Serve100.Host.LocalPreparationGate();
        var order=new List<string>();
        gate.Configure(async _ => { order.Add("core"); await Task.Delay(5); },
            async _ => { order.Add("heavy"); await Task.Delay(5); });
        await Task.WhenAll(gate.EnsureCoreAsync(),gate.EnsureHeavyAsync());
        Check.Equal(2,order.Count);Check.Equal("core",order[0]);Check.Equal("heavy",order[1]);
        await gate.EnsureHeavyAsync();Check.Equal(2,order.Count);
    }
}
