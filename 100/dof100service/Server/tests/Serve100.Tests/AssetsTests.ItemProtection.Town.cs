using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private static async Task ItemProtectionTownRecovery()
    {
        await using var f=await NewProtectionFixture("town-recovery");
        byte[] gear=Convert.FromHexString("0013000000000000");
        await SendProtection(f,HttpCommand.EquipmentLock,gear,1);
        await SendProtection(f,HttpCommand.PositionLock,gear,2);
        await SendProtection(f,HttpCommand.PositionLock,Convert.FromHexString("0015000000000000"),3);

        // Reload the committed locks and enter the same C35 barrier as a dungeon return.
        await f.Store.ReleaseOwnerAsync(f.Session.Id,default);
        await using var owner=new GameSession(8,new LocalRevivalExecutor(f.Store,
            new LocalAssetsExecutor(f.Store,new LocalEntryExecutor(f.Store,new CommerceIntegrationTests.Characters()))));
        await Ready(owner);
        Check.Equal("Returned",(await owner.SubmitAsync(new LocalDungeonSelectionReturnCommand())).Status);
        using var entry=new LocalEntryModule(f.Store,[1],()=>0);
        var position=LocalRevivalModule.Routes(entry.Routes()).Single(r=>r.Key.Opcode==35).Value;
        var context=new RouteContext(owner,f.Send,f.Record);
        f.Sent.Clear();
        var packet=ProtectionPacket(35,Convert.FromHexString("62042901056800"),1497);
        await position.HandleAsync(packet,context,default);
        Check.True(f.Records.Contains("TownStateRestored"));
        var projection=f.Sent.Where(p=>p is {Class:0,Opcode:13,Body:[0,..]} or {Class:0,Opcode:251} or {Class:1,Opcode:705}).ToArray();
        Check.True(projection.Select(p=>p.Opcode).SequenceEqual(new ushort[]{13,251,705,705}));
        Check.True(projection.All(p=>p.Sequence==1497));
        Check.Bytes(Convert.FromHexString("0100001300010000"),projection[1].Body);
        Check.Bytes(Convert.FromHexString("0100130000000000"),projection[2].Body);
        Check.Bytes(Convert.FromHexString("0100150000000000"),projection[3].Body);

        f.Sent.Clear();
        await position.HandleAsync(packet with {Sequence=1498},context,default);
        Check.True(!f.Sent.Any(p=>p.Opcode is 13 or 251 or 705));
    }
}
