using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Host;

// "机智的畅玩探索" 0/2035 page snapshot (376 bytes). The official capture is the
// baseline from 20261219-020727 conn3 index 231; every later state differs only
// by the byte positions below and the unix time at 105..108.
public static class LocalWiseDnfLifeModule
{
    private const string Baseline="0100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000A77256B00000000010000000000000000000000000000000100000000000000000000000000000001000000000000000100000000000000000000000000000001000000000000000000000000000000000000000000000000000000000000000200000000000000000000000000000000000000000000002D010000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000";
    public static byte[] Bootstrap(LocalAccountSnapshot? account,LocalAssetsSnapshot? assets,byte[] template,uint now)
    {
        // Keep the original town template for a new character. Returning players
        // receive the same committed page as the following C1873 query.
        if(account?.Selected is not null&&assets?.Current(account)==true&&LocalWiseDnfLifeRules.Flags(assets) is >0 and var flags)
            return State(flags,now);
        return NativeEventClock.Project(2035,template,now);
    }
    public static byte[] State(byte flags,uint now)
    {
        var body=Convert.FromHexString(Baseline);
        if((flags&LocalWiseDnfLifeRules.OpenFlag)!=0)
        {body[129]=100;body[169]=100;body[225]=144;body[357]=8;}
        if((flags&LocalWiseDnfLifeRules.DailyFlag)!=0)
        {body[1]=10;body[109]=10;body[117]=1;body[129]=117;body[169]=117;body[225]=161;}
        if((flags&LocalWiseDnfLifeRules.LevelFlag)!=0)
        {body[5]=1;body[129]=123;body[169]=123;body[225]=167;body[362]=1;}
        if((flags&LocalWiseDnfLifeRules.FinishFlag)!=0)body[357]=9;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(105),now);
        return body;
    }
}
