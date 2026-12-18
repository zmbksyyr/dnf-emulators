namespace Dnf100.ClientNetwork;

public static class NativePilotNetwork
{
    public const int TcpPort=27122;
    public const int ProbeFirstPort=12315;
    public const int ProbeSecondPort=12316;
    public const int RelayPortBase=30500;
    public const int RelayPortCount=64;

    public static int? RaidPort(int nativePort)=>nativePort switch
    {
        10045=>27123,
        10050=>27124,
        10067=>27125,
        10076=>27126,
        _=>null
    };

    public static IEnumerable<int> UdpPorts()=>Enumerable.Range(RelayPortBase,RelayPortCount)
        .Append(ProbeFirstPort).Append(ProbeSecondPort);
}
