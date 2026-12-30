using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class MiningAreasTests
{
    public static void Verify()
    {
        var start=new DateTimeOffset(2026,12,20,12,0,0,TimeSpan.FromHours(8));
        int stamp=checked((int)start.ToUnixTimeSeconds());
        var state=new LocalMiningState {TotalOre=2000000,Stored=0.5};
        state.Settle(start);
        Check.Throws<InvalidDataException>(()=>state.UnlockArea(2));
        Check.Throws<InvalidDataException>(()=>state.CollectOre(1));
        Check.Throws<InvalidDataException>(()=>state.BuyBuff(1,1));
        Check.Throws<InvalidDataException>(()=>state.ClaimSpecial(0));
        Check.True(!LocalMiningUpgrades.TryUpgrade(state,3,1,0));
        state.UnlockArea(1);
        Check.Equal(1996000,state.TotalOre);
        Check.Throws<InvalidDataException>(()=>state.UnlockArea(1));
        state.BuyBuff(1,1);
        Check.Throws<InvalidDataException>(()=>state.BuyBuff(1,1));
        Check.Throws<InvalidDataException>(()=>state.BuyBuff(1,0));
        Check.Equal(1995975,state.TotalOre);
        byte[] body=new byte[952];
        LocalMiningUpgrades.Project(state,body);
        Check.Equal((byte)1,body[88]);
        Check.Equal((byte)1,body[89]);
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(88+48)));
        Check.Equal(stamp+600,BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(88+52)));
        Check.Equal((byte)0,body[160]);
        Check.Equal((byte)2,body[161]);
        state=JsonSerializer.Deserialize<LocalMiningState>(JsonSerializer.Serialize(state))!;
        state.Settle(start.AddSeconds(1080));
        Check.Equal(432,state.CollectOre(0));
        Check.Equal(0.5,state.Stored);
        Check.Equal(444,state.CollectOre(1)); // +5% for only the first 600 seconds
        Check.Equal(0,state.BuffEnds[1][0]);
        Check.Equal((490023731u,2u),state.ClaimSpecial(1));
        Check.Throws<InvalidDataException>(()=>state.ClaimSpecial(1));
        var rows=state.TimerRows();
        Check.Equal((byte)1,rows[1]);
        Check.Equal((byte)1,rows[6]);
        Check.Equal((byte)0,rows[7]);
        Check.Equal(stamp+2160,BinaryPrimitives.ReadInt32LittleEndian(rows.AsSpan(8)));
        Check.True(LocalMiningUpgrades.TryUpgrade(state,3,1,0));
        Check.True(LocalMiningUpgrades.TryUpgrade(state,4,1,4));
        Check.True(!LocalMiningUpgrades.TryUpgrade(state,4,1,5));
        LocalMiningUpgrades.Project(state,body);
        Check.Equal((byte)1,body[90]);
        Check.Equal((byte)1,body[88+13+4]);
        Check.Bytes(rows[6..12],body[95..101]);
        for(int i=2;i<5;i++)state.UnlockArea(i);
        state.FurnaceCount=5;
        Check.Equal(0u,LocalMiningFurnace.Draw(state));
        state.UnlockArea(5);
        Check.True(LocalMiningFurnace.RewardIds.Contains(LocalMiningFurnace.Draw(state)));
        state.FurnaceCount=10;
        Check.Equal(0u,LocalMiningFurnace.Draw(state));
        for(int i=6;i<10;i++)state.UnlockArea(i);
        Check.Throws<InvalidDataException>(()=>state.UnlockArea(10));
        state.Settle(start.AddHours(4));
        Check.Equal((490023732u,1u),state.ClaimSpecial(5));
        Check.Equal((490023732u,3u),state.ClaimSpecial(9));
        for(int i=0;i<5;i++)Check.Equal((490023731u,1u),state.ClaimSpecial(0));
        Check.Throws<InvalidDataException>(()=>state.ClaimSpecial(0));
        Check.Equal(0,state.SpecialDue[0]);
        Check.Equal(2880,state.CollectOre(0));
        state.Settle(start.AddHours(18));
        Check.Equal((byte)0,state.SpecialClaimed[0]);
        Check.Equal((byte)0,state.SpecialReady[0]);
        Check.Equal(stamp+18*3600+1080,state.SpecialDue[0]);
        state.Apply(new(7,0));
        state.FurnaceCount=3;
        double stored=state.Stored;
        state.Settle(start.AddHours(18).AddSeconds(-60));
        Check.Throws<InvalidDataException>(()=>state.Apply(new(7,0)));
        Check.Equal(3,state.FurnaceCount);
        Check.Equal((long)stamp+18*3600,state.LastSettled);
        state.Settle(start.AddHours(18));
        Check.Equal(stored,state.Stored);
        Check.Throws<InvalidDataException>(()=>state.Apply(new(7,0)));
        var old=new LocalMiningState {Day=state.Day,LastSettled=state.LastSettled,Stored=2.5};
        old.Settle(start.AddHours(18).AddSeconds(1081));
        Check.Equal((byte)1,old.SpecialReady[0]);
        Check.Equal(434,old.CollectOre(0));
        Check.Throws<InvalidDataException>(()=>old.UnlockArea(1));
    }
}
