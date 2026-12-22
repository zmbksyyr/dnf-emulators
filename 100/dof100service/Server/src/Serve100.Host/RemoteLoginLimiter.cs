using System.Net;

namespace Serve100.Host;

/// <summary>
/// 登录与注册的来源限流，只在内存里。同一来源对同一账号 10 分钟内错 8 次、对全部账号错 30 次就暂停；
/// 同一来源 10 分钟最多注册 5 个账号。本机来源（控制台）只按单个账号计。
/// </summary>
public sealed class RemoteLoginLimiter(TimeProvider clock)
{
    public static readonly TimeSpan Window=TimeSpan.FromMinutes(10);
    public const int PerAccount=8,PerAddress=30,Registrations=5;
    private readonly Dictionary<string,List<long>> _events=new(StringComparer.OrdinalIgnoreCase);

    private static string Key(IPAddress? from)=>from is null?"?":(from.IsIPv4MappedToIPv6?from.MapToIPv4():from).ToString();
    private static bool Local(IPAddress? from)=>from is not null&&IPAddress.IsLoopback(from.IsIPv4MappedToIPv6?from.MapToIPv4():from);
    private int Recent(string key)
    {
        if(!_events.TryGetValue(key,out var times))return 0;
        times.RemoveAll(t=>clock.GetElapsedTime(t)>=Window);
        if(times.Count==0)_events.Remove(key);
        return times.Count;
    }
    private void Add(string key)
    {
        // 顺手清掉过期来源，避免大量不同来源把表撑大。
        if(_events.Count>=4096)foreach(var old in _events.Keys.ToArray())Recent(old);
        if(!_events.TryGetValue(key,out var times))_events[key]=times=[];
        times.Add(clock.GetTimestamp());
    }

    public bool Allows(IPAddress? from,string account)
    {
        lock(_events)return Recent($"login|{Key(from)}|{account}")<PerAccount&&(Local(from)||Recent("login|"+Key(from))<PerAddress);
    }
    public void Record(IPAddress? from,string account,bool accepted)
    {
        lock(_events)
        {
            if(accepted){_events.Remove($"login|{Key(from)}|{account}");return;}
            Add($"login|{Key(from)}|{account}");Add("login|"+Key(from));
        }
    }
    public bool TryRegister(IPAddress? from)
    {
        if(Local(from))return true;
        lock(_events)
        {
            string key="register|"+Key(from);
            if(Recent(key)>=Registrations)return false;
            Add(key);return true;
        }
    }
}
