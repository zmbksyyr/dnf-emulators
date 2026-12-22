using System.Net;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// TCP 中继的登记依据：路由键只在 <see cref="LocalPartyWorld"/> 发给某个游戏连接后才有效，
/// 并记下那个连接的来源地址与当前队友。中继据此拒绝冒用别人的键，也只在同队成员之间转发。
/// </summary>
public sealed class LocalRelayDirectory(bool requireSameAddress=true)
{
    private sealed class Entry
    {
        public IPAddress? Address;
        public uint[] Mates=[];
    }
    private readonly object _sync=new();
    private readonly Dictionary<uint,Entry> _entries=[];

    /// <summary>键被收回时通知中继断开对应连接。</summary>
    public Action<uint>? Released {get;set;}

    public void Bind(uint key,IPAddress? address)
    {
        if(key is 0 or LocalEntryPackets.DefaultRoutingKey)return;
        lock(_sync)_entries[key]=new(){Address=address};
    }
    public void Release(uint key)
    {
        lock(_sync)
        {
            if(!_entries.Remove(key,out var entry))return;
            foreach(uint mate in entry.Mates)
                if(_entries.TryGetValue(mate,out var other))other.Mates=other.Mates.Where(k=>k!=key).ToArray();
        }
        Released?.Invoke(key);
    }
    /// <summary>一队的完整成员键；队伍变化时整组覆盖，离队者另用 <see cref="Leave"/>。</summary>
    public void Team(IReadOnlyCollection<uint> keys)
    {
        lock(_sync)
            foreach(uint key in keys)
                if(_entries.TryGetValue(key,out var entry))entry.Mates=keys.Where(k=>k!=key).ToArray();
    }
    public void Leave(uint key)
    {
        lock(_sync)
        {
            if(!_entries.TryGetValue(key,out var entry))return;
            foreach(uint mate in entry.Mates)
                if(_entries.TryGetValue(mate,out var other))other.Mates=other.Mates.Where(k=>k!=key).ToArray();
            entry.Mates=[];
        }
    }
    public bool Admits(uint key,IPAddress? remote)
    {
        lock(_sync)return _entries.TryGetValue(key,out var entry)&&(!requireSameAddress||entry.Address is null||Same(entry.Address,remote));
    }
    public bool Mates(uint from,uint to)
    {
        lock(_sync)return _entries.TryGetValue(from,out var entry)&&Array.IndexOf(entry.Mates,to)>=0;
    }
    public uint[] MatesOf(uint key)
    {
        lock(_sync)return _entries.TryGetValue(key,out var entry)?entry.Mates:[];
    }

    private static bool Same(IPAddress expected,IPAddress? actual)
    {
        if(actual is null)return false;
        var a=expected.IsIPv4MappedToIPv6?expected.MapToIPv4():expected;
        var b=actual.IsIPv4MappedToIPv6?actual.MapToIPv4():actual;
        return a.Equals(b)||IPAddress.IsLoopback(a)&&IPAddress.IsLoopback(b);
    }
}
