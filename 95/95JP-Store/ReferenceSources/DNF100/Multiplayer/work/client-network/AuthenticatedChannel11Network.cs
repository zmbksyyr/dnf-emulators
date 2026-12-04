namespace Dnf100.ClientNetwork;

public static class AuthenticatedChannel11Network
{
    public const int TcpPort = 27127;
    public const int ProbeFirstPort = 12317;
    public const int ProbeSecondPort = 12318;
    public const int RelayPortBase = 30600;
    public const int RelayPortCount = 192;

    public static int? RaidPort(int nativePort) => nativePort switch
    {
        10045 => 27128,
        10050 => 27129,
        10067 => 27130,
        10076 => 27131,
        _ => null
    };

    public static IEnumerable<int> UdpPorts() => Enumerable.Range(RelayPortBase, RelayPortCount)
        .Append(ProbeFirstPort).Append(ProbeSecondPort);

    public sealed record RaidTransport(int RelayBase,int ProbeFirst,int ProbeSecond)
    {
        public int RelayLast=>RelayBase+RelayPortCount-1;
        public IEnumerable<int> Ports()=>Enumerable.Range(RelayBase,RelayPortCount).Append(ProbeFirst).Append(ProbeSecond);
    }
    public sealed record ChannelRoute(int NativePort,int TcpPort,RaidTransport Udp);

    public static RaidTransport FiendwarPartyTransport {get;}=new(35200,12363,12364);

    private static readonly int[] additionalPorts=[
        10006,10015,10020,10023,10024,10039,10053,10054,10056,10063,
        10068,10069,10072,10073,10074,10075,10078,10115,11011
    ];
    public static IReadOnlyList<ChannelRoute> AdditionalChannels {get;}=Array.AsReadOnly(additionalPorts.Select((port,index)=>
        new ChannelRoute(port,27132+index,new(31400+200*index,12325+2*index,12326+2*index))).ToArray());

    public static RaidTransport? CombatTransport(int nativePort)=>nativePort switch
    {
        10050=>new(31200,12323,12324),
        10067=>new(30800,12319,12320),
        10076=>new(31000,12321,12322),
        _=>null
    };
}
