#nullable enable
namespace DNF115CN.Persistence;

public static class Cn110EconomicWireReplayR131
{
    public static string Inheritance(long account,long character,ushort sequence,byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account,character,"inheritance",sequence,request);
    public static string Forging(long account,long character,ushort sequence,byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account,character,"forging",sequence,request);
    public static string Fusion(long account,long character,ushort opcode,ushort sequence,byte[] request) =>
        Cn110EconomicWireReplayR130.Resolve(account,character,$"fusion:{opcode}",sequence,request);
}
