using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private const long SeasonEpochUnix = 1797958170;
    internal static byte[] SeasonRaidState(DateTimeOffset now)
    {
        byte[] state=new byte[78];
        BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(42),
            (int)Math.Clamp(now.ToUnixTimeSeconds()-SeasonEpochUnix,0,int.MaxValue));
        return state;
    }

    internal static byte[] SeasonRaidData()
    {
        byte[] data=new byte[37];
        BinaryPrimitives.WriteUInt32LittleEndian(data,4179);
        return data;
    }

    private async Task PublishSeasonEventAsync(Stream stream,GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town") return;
        await SendAsync(stream,s,0,1785,SeasonRaidState(DateTimeOffset.UtcNow),"season-raid-state");
        await SendAsync(stream,s,0,1198,SeasonRaidData(),"season-raid-data");
    }
}
