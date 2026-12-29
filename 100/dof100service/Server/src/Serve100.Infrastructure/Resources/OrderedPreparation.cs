using System.Runtime.ExceptionServices;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Runs pure per-row work on several threads and hands the results to one owner in source order.
/// The owner alone changes catalog state, and a failed row surfaces only when its turn comes,
/// so the outcome equals a plain loop.
/// </summary>
internal static class OrderedPreparation
{
    // Bounds the texts alive at once.
    private const int BatchSize=512;
    private readonly record struct Slot<T>(T Value,ExceptionDispatchInfo? Error);
    internal static IEnumerable<(TSource Source,TResult Result)> Ahead<TSource,TResult>(this IEnumerable<TSource> rows,Func<TSource,TResult> prepare)
    {
        foreach(var batch in rows.Chunk(BatchSize))
        {
            var slots=new Slot<TResult>[batch.Length];
            void Run(int i)
            {
                try{slots[i]=new(prepare(batch[i]),null);}
                catch(Exception error){slots[i]=new(default!,ExceptionDispatchInfo.Capture(error));}
            }
            if(batch.Length<8)
            {
                for(int i=0;i<batch.Length;i++)
                {
                    Run(i);slots[i].Error?.Throw();
                    yield return(batch[i],slots[i].Value);
                }
                continue;
            }
            Parallel.For(0,batch.Length,new ParallelOptions{MaxDegreeOfParallelism=8},Run);
            for(int i=0;i<batch.Length;i++)
            {
                slots[i].Error?.Throw();
                yield return(batch[i],slots[i].Value);
            }
        }
    }
}
