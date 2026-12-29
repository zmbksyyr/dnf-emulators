using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentCraftPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment transfer protocol C1721 C271 C370 lengths, selectors, payment rows and profile options",EquipmentCraftTests.TransferPackets);
        yield return("Equipment craft native80 430 272 593 1734 complete request boundaries",Requests);
        yield return("Equipment craft independent success rejection and destruction tails",Responses);
        yield return("N86 equipment announcement templates, forge and modified magic-seal tails",NativeAnnouncements);
        yield return("Equipment craft inventory delta independent rows and clear boundaries",InventoryDelta);
        yield return("Equipment craft worn delta single slot and clear boundaries",WornDelta);
        yield return("Equipment craft C1538 texture change sends ACK then the converted armor, wallet and material deltas",TextureProjection);
    }
    private static Task NativeAnnouncements()
    {
        var row=new LocalBagItemView(11,0x12345678,9012,43,new byte[119],true,12,5);
        Check.Bytes(Convert.FromHexString("01013412785634120C000000000000"),
            LocalEquipmentNoticePackets.Upgrade(0x1234,row,0,12,true));
        Check.Bytes(Convert.FromHexString("01003412785634120C000100000000"),
            LocalEquipmentNoticePackets.Upgrade(0x1234,row,1,12,false));
        Check.Bytes(Convert.FromHexString("010134127856341205000600000000"),
            LocalEquipmentNoticePackets.Upgrade(0x1234,row,6,5,true));
        Check.Bytes(Convert.FromHexString("01013412785634120C0001EFCDAB09"),
            LocalEquipmentNoticePackets.Upgrade(0x1234,row with {Amalgamation=0x09ABCDEF},1,12,true));
        Check.Bytes(Convert.FromHexString("0E003412785634120C050000000000"),
            LocalEquipmentNoticePackets.Forge(0x1234,row,5,false));
        var core=LocalMagicSealPackets.UnsealedCore(row.Raw119,[new(1,2,3),new(4,5,6),new(7,8,9)],10,new(1,11,new(12,13,14)));
        var magic=row with {Raw119=core};
        Check.Bytes(Convert.FromHexString("01013412785634120C030102030405060708090A010B0C0D0E0000000000"),
            LocalEquipmentNoticePackets.Upgrade(0x1234,magic,0,12,true));
        Check.Bytes(Convert.FromHexString("0E013412785634120C06030102030405060708090A010B0C0D0E00000000"),
            LocalEquipmentNoticePackets.Forge(0x1234,magic,6,true));
        core[0x47]=4;
        Check.Throws<ProtocolException>(()=>LocalEquipmentNoticePackets.Forge(0x1234,magic,6,true));
        return Task.CompletedTask;
    }
    private sealed class TextureOwner:ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            var account=LocalAccountSnapshot.Empty(context.SessionId);
            if(command is not LocalEquipmentCraftCommand {Method:LocalEquipmentCraftMethod.TextureChange,
                Sequence:2391,List:0,Slot:25,TemplateId:0,TextureType:0,TextureDeviceId:uint.MaxValue})
                return ValueTask.FromResult(new CommandEffect("Craft",new LocalEquipmentCraftOutcome(account,null)));
            var armor=new LocalItemTemplate(100090536,LocalItemKind.Equipment,9,64,14,1,60,100,1,new('A',64));
            var cloth=new LocalItemTemplate(3137,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,1,new('B',64));
            var source=new LocalItemAsset(Guid.NewGuid(),armor,1,0,25,new(123456,45,7),[..new byte[119]],[]);
            var before=new LocalAssetsSnapshot(context.SessionId,1,1,1,[]){Gold=1000000,Items=[
                source,new(Guid.NewGuid(),cloth,80,0,121,new(0,0),[..new byte[119]],[]),
                new(Guid.NewGuid(),cloth with {TemplateId=10099775},1,0,373,new(0,0),[..new byte[119]],[])]};
            var after=before with {Revision=2,Gold=500000,Items=[source with {Template=armor with {TemplateId=100050897}}]};
            return ValueTask.FromResult(new CommandEffect("Craft",new LocalEquipmentCraftOutcome(account,after,new(true,0,0,0,-1,0,0))
                {BeforeAssets=before}));
        }
    }
    private static async Task TextureProjection()
    {
        await using var session=new GameSession(4,new TextureOwner());
        var handler=LocalEquipmentCraftModule.Routes().Single(p=>p.Key.Opcode==1538).Value;
        var sent=new List<WirePacket>();
        var context=new RouteContext(session,(bytes,_)=>{
            sent.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        WirePacket Request(byte[] body)=>new(TransportKind.Game,PacketDirection.ClientToServer,1,1538,2391,false,body,[]);
        await handler.HandleAsync(Request(Convert.FromHexString("190000FFFFFFFF")),context,default);
        Check.True(sent.Count==2&&sent[0] is {Class:1,Opcode:1538,Sequence:2391}&&sent[1] is {Class:0,Opcode:14,Sequence:2391});
        Check.Bytes([1],sent[0].Body);
        var expected=new byte[479];expected[1]=4;
        Convert.FromHexString("20A10700").CopyTo(expected,9);
        Convert.FromHexString("1900D1A7F60540E20100072D00").CopyTo(expected,122);
        Convert.FromHexString("7900FFFFFFFF").CopyTo(expected,241);
        Convert.FromHexString("7501FFFFFFFF").CopyTo(expected,360);
        Check.Bytes(expected,sent[1].Body);
        foreach(var (request,response) in new[]{("","001500"),("00000000000000","000300"),("190005FFFFFFFF","001300")})
        {
            sent.Clear();
            await handler.HandleAsync(Request(Convert.FromHexString(request)),context,default);
            Check.Bytes(Convert.FromHexString(response),sent.Single().Body);
        }
    }
    private static Task Requests()
    {
        // Independent synthetic bytes, grounded in native sender widths; not a captured game operation.
        const string upgrade="01030900785634120B00FFFF02000000B2E20100FFFF";
        Check.Equal(new LocalEquipmentUpgradeRequest(1,3,9,0x12345678,11,-1,"测",1,-1),
            LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(upgrade)));
        Check.Equal(new LocalEquipmentForgeRequest(3,12,0x12345678,11,"测",0),
            LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B0002000000B2E200")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,3,12,259),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100030C0003010000")));
        Check.Equal(new LocalEquipmentBeadRequest(0,65,0,9,-1),LocalEquipmentCraftPackets.ReadBead(Convert.FromHexString("004100000900FFFFFFFF")));
        Check.Equal(new LocalEquipmentExpertEnchantRequest(17,10015129,2,0,9,0,233),
            LocalEquipmentCraftPackets.ReadExpertEnchant(Convert.FromHexString("110099D198000200090000E900")));
        // Native1734 pads the nine application bytes to the cipher block.
        Check.Equal(new LocalEquipmentRemodelRequest(0,12,0x12345678,11),
            LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString("000C00785634120B00")));
        Check.Equal(new LocalEquipmentRemodelRequest(3,12,0x12345678,11),
            LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString("030C00785634120B00000000")));
        // Both the short request and a request with a name occur on all three actions.
        Check.Equal(new LocalEquipmentAmplifyBookRequest(0,26,100390336,73,1286,3,""),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("001A00C0D5FB0549000605000003")));
        Check.Equal(new LocalEquipmentAmplifyBookRequest(1,25,100050903,74,1284,2,""),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("011900D7A7F6054A000405000002")));
        Check.Equal(new LocalEquipmentAmplifyBookRequest(2,26,100390336,73,1286,5,"测"),
            LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("021A00C0D5FB054900060500000502000000B2E2")));
        foreach(byte action in new byte[]{0,1,2})
        {
            string prefix=$"{action:X2}1A00C0D5FB0549000605000000";
            var core=new LocalEquipmentAmplifyBookRequest(action,26,100390336,73,1286,0,"");
            foreach(string suffix in new[]{"","0000","00000000"})
                Check.Equal(core,LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString(prefix+suffix)));
            foreach(string suffix in new[]{"02000000B2E2","02000000B2E2"+new string('0',24)})
                Check.Equal(core with {DisplayName="测"},LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString(prefix+suffix)));
            foreach(string suffix in new[]{"01","0001","010000","02000000B2","020000000000","02000000B2E201","02000000B2E2"+new string('0',56)})
                Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString(prefix+suffix)));
        }
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadAmplifyBook(Convert.FromHexString("001A00C0D5FB05490006050000")));
        foreach(var parser in new Func<byte[],object>[]
        {
            b=>LocalEquipmentCraftPackets.ReadUpgrade(b),b=>LocalEquipmentCraftPackets.ReadForge(b),
            b=>LocalEquipmentCraftPackets.ReadBead(b),b=>LocalEquipmentCraftPackets.ReadExpertEnchant(b),
            b=>LocalEquipmentCraftPackets.ReadRemodel(b)
        })Check.Throws<ProtocolException>(()=>parser([]));
        foreach(string hex in new[]{upgrade[..^2],upgrade+"00",upgrade[..24]+"FFFFFFFF"+upgrade[32..],
            upgrade[..32]+"0000"+upgrade[36..],upgrade[..32]+"81FF"+upgrade[36..]})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadUpgrade(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadForge(Convert.FromHexString("030C00785634120B00000000000000")));
        foreach(string hex in new[]{"010C00785634120B00","000C00000000000B00","000C00785634120B00010000","000C0078563412"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadRemodel(Convert.FromHexString(hex)));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadBead(new byte[16]));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ReadExpertEnchant(new byte[16]));
        return Task.CompletedTask;
    }
    private static Task Responses()
    {
        var result=new LocalEquipmentUpgradeView(1,3,12,11,500,-1,0,7,0,8);
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070008030C00FFFFFFFF000000000000"),LocalEquipmentCraftPackets.Upgraded(result));
        var kept=new LocalEquipmentUpgradeView(0,0,48,367,255,153,0,13,2,0){ProtectionRemaining=99};
        Check.Bytes(Convert.FromHexString("01006F01FF000000FFFF000D0200003000FFFF9900630000000000"),LocalEquipmentCraftPackets.Upgraded(kept));
        Check.Bytes(Convert.FromHexString("01006F01FF000000FFFF000D0200003000FFFF9900000000000000"),
            LocalEquipmentCraftPackets.Upgraded(kept with {ProtectionRemaining=0}));
        Check.Bytes(Convert.FromHexString("01010B00F4010000FFFF00070300030C00FFFF010A007856341202000000FFFF000000000000"),
            LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,NewLevel=0,Rewards=[new(10,0x12345678,2)]}));
        Check.Bytes(Convert.FromHexString("010B00F4010000070008030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,true,8));
        Check.Bytes(Convert.FromHexString("010B00F4010000070107030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,7));
        Check.Bytes(Convert.FromHexString("010B00F4010000010008030C00"),LocalEquipmentCraftPackets.Forged(3,12,11,500,1,true,8,true));
        Check.Bytes(Convert.FromHexString("01010B00F40100000C00033412"),LocalEquipmentCraftPackets.AmplifyBooked(1,11,500,12,3,0x1234,8));
        Check.Bytes(Convert.FromHexString("01020B00F40100000C0003341208"),LocalEquipmentCraftPackets.AmplifyBooked(2,11,500,12,3,0x1234,8));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(3,12,11,500,1,true,8));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(3,12,11,500,1,false,8,true));
        Check.Bytes(Convert.FromHexString("01030C00"),LocalEquipmentCraftPackets.BeadSucceeded(3,12));
        Check.Bytes(Convert.FromHexString("01012B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(true,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("01002B03000000F90000000900000003000000"),LocalEquipmentCraftPackets.ExpertEnchanted(false,811,0,249,9,3));
        Check.Bytes(Convert.FromHexString("001300"),LocalEquipmentCraftPackets.Rejected());
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {Rewards=[new(10,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Upgraded(result with {ResultCode=3,Rewards=[new(-1,1,1)]}));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(3,12,11,500,7,false,8));
        return Task.CompletedTask;
    }
    private static Task InventoryDelta()
    {
        // Independent synthetic119 rows: wallet, surviving weapon, two cleared material slots.
        var item=new LocalBagItemView(9,0x12345678,0x23456789,0x3456,new byte[119],true,7);
        var expected=new byte[479];expected[1]=4;
        Convert.FromHexString("78563412").CopyTo(expected,9);
        Convert.FromHexString("09007856341289674523075634").CopyTo(expected,122);
        Convert.FromHexString("4100FFFFFFFF").CopyTo(expected,241);
        Convert.FromHexString("6E01FFFFFFFF").CopyTo(expected,360);
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryBagDelta(0x12345678,[item],[366,65]));
        var empty=new byte[241];empty[1]=2;
        Convert.FromHexString("0300FFFFFFFF").CopyTo(empty,3);
        Convert.FromHexString("7601FFFFFFFF").CopyTo(empty,122);
        Check.Bytes(empty,LocalAssetsPackets.OrdinaryBagDelta(null,[],[374,3]));
        Check.Bytes([0,0,0],LocalAssetsPackets.OrdinaryBagDelta(null,[],[]));
        foreach(ushort slot in new ushort[]{3,360,363,374})
        {
            var row=LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot]);
            Check.Equal(122,row.Length);Check.Equal((byte)1,row[1]);
        }
        foreach(ushort slot in new ushort[]{0,1,2,361,362,375,ushort.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],[65,65]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item],[9]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item,item],[]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[item with {Slot=2}],[]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,[],Enumerable.Repeat((ushort)65,371).ToArray()));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryBagDelta(null,Enumerable.Repeat(item,370).ToArray(),[65]));
        return Task.CompletedTask;
    }
    private static Task WornDelta()
    {
        var item=new LocalBagItemView(12,0x12345678,0x23456789,0x3456,new byte[119],true,7);
        var expected=new byte[122];expected[0]=3;expected[1]=1;
        Convert.FromHexString("0C007856341289674523075634").CopyTo(expected,3);
        Check.Bytes(expected,LocalAssetsPackets.OrdinaryWornUpdate(12,item));
        var empty=new byte[122];empty[0]=3;empty[1]=1;
        Convert.FromHexString("1900FFFFFFFF").CopyTo(empty,3);
        Check.Bytes(empty,LocalAssetsPackets.OrdinaryWornUpdate(25,null));
        foreach(ushort slot in new ushort[]{12,13,14,15,16,17,18,19,20,21,22,23,24,25,32})
            Check.Equal(122,LocalAssetsPackets.OrdinaryWornUpdate(slot,null).Length);
        foreach(ushort slot in new ushort[]{0,11,26,31,33,ushort.MaxValue})
            Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(slot,null));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(13,item));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.OrdinaryWornUpdate(12,item with {Equipment=false}));
        return Task.CompletedTask;
    }
}
