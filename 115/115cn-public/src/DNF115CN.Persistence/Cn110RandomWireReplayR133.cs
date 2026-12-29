#nullable enable
namespace DNF115CN.Persistence;
public static class Cn110RandomWireReplayR133
{
 public static string Sealed(long a,long c,ushort op,ushort seq,byte[] body)=>Cn110EconomicWireReplayR130.Resolve(a,c,$"sealed:{op}",seq,body);
 public static string Package(long a,long c,ushort op,ushort seq,byte[] body)=>Cn110EconomicWireReplayR130.Resolve(a,c,$"package:{op}",seq,body);
}
