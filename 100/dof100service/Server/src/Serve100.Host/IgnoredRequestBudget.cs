namespace Serve100.Host;

/// <summary>一条连接在一段时间内最多忽略多少个看不懂的请求，超过就按异常客户端断开。单线程使用。</summary>
public sealed class IgnoredRequestBudget(int limit=60,int windowMilliseconds=10_000,Func<long>? clock=null)
{
    private readonly Func<long> _clock=clock??(()=>Environment.TickCount64);
    private long _started;
    private int _count;
    /// <summary>账号归属已失效的连接再也存不了档，必须断开重登；其余协议错误只是看不懂这一个请求。</summary>
    public static bool Recoverable(string message)=>!message.Contains("retired",StringComparison.OrdinalIgnoreCase)
        &&!message.Contains("lease",StringComparison.OrdinalIgnoreCase)&&!message.Contains("owner",StringComparison.OrdinalIgnoreCase);
    public bool Allow()
    {
        long now=_clock();
        if(_count==0||now-_started>=windowMilliseconds){_started=now;_count=0;}
        return ++_count<=limit;
    }
}
