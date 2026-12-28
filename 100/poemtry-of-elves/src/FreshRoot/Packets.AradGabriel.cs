#nullable enable
using System.Collections.Generic;

namespace FreshRoot;

public static partial class Packets
{
    // Notification 1884 has its own reader, separate from the team profile.
    // Each row is the box ID, its purchase count and the adventure coin cost.
    internal static byte[] AradGabrielShop(AradGabrielState state)
    {
        var offer=AradGabriel.Current(state);
        var bytes=new List<byte>(24);
        Wire.PutU32(bytes,offer==null ? 0u : 1u);
        Wire.PutU32(bytes,state.Day==CharStore.AdventureServiceDay() ? (uint)state.Opens : 0u);
        Wire.PutU32(bytes,offer==null ? 0u : 1u);
        if (offer!=null)
        {
            Wire.PutU32(bytes,offer.Item);
            Wire.PutU32(bytes,state.Sold ? 1u : 0u);
            Wire.PutU32(bytes,(uint)offer.Price);
        }
        return bytes.ToArray();
    }
}

public sealed partial class GameServer
{
    private async System.Threading.Tasks.Task PublishGabrielAsync(System.IO.Stream stream,GameSession s,AdventureLedger ledger)
    {
        var bytes=Packets.AradGabrielShop(ledger.Gabriel??new());
        await SendAsync(stream,s,0,1884,bytes,"gabriel-shop1884");
        await AdventureTokenAsync(stream,s,ledger.Points[3]);
        foreach(var p in SixPeers(s))
        {
            await SendToSessionAsync(p,0,1884,bytes,"gabriel-shop-peer1884");
            try { if(p.Stream!=null)await AdventureTokenAsync(p.Stream,p,ledger.Points[3]); }
            catch(System.Exception ex) when(ex is System.IO.IOException or System.ObjectDisposedException or System.Net.Sockets.SocketException)
            { _log.Write("gabriel peer offline"); }
        }
    }
}
