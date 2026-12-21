using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Serve100.Host;

/// <summary>开服模式的来源 IP 白名单。规则为空时全部放行；回环来源始终放行。</summary>
public sealed class RemoteAddressFilter
{
    private readonly (uint Network,uint Mask)[] _rules;
    public RemoteAddressFilter(IEnumerable<string> rules)
    {
        _rules=rules.Select(r=>TryParse(r,out var rule)?rule:throw new ArgumentException("Invalid remote address rule: "+r)).ToArray();
    }
    public bool IsEmpty => _rules.Length==0;

    public bool Allows(EndPoint? remote)
    {
        if(_rules.Length==0)return true;
        if(remote is not IPEndPoint ep)return false;
        var ip=ep.Address.IsIPv4MappedToIPv6?ep.Address.MapToIPv4():ep.Address;
        if(IPAddress.IsLoopback(ip))return true;
        if(ip.AddressFamily!=AddressFamily.InterNetwork)return false;
        uint value=BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        return _rules.Any(r=>(value&r.Mask)==r.Network);
    }

    public static bool TryParse(string? text,out (uint Network,uint Mask) rule)
    {
        rule=default;
        if(string.IsNullOrWhiteSpace(text))return false;
        var parts=text.Trim().Split('/');
        if(parts.Length>2||!IPAddress.TryParse(parts[0],out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork)return false;
        int bits=32;
        if(parts.Length==2&&(!int.TryParse(parts[1],out bits)||bits is <0 or >32))return false;
        uint mask=bits==0?0u:uint.MaxValue<<(32-bits);
        rule=(BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes())&mask,mask);
        return true;
    }
}
