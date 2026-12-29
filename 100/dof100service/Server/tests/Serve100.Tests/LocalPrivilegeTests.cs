using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

// 优享礼遇（商城 105879）：购买、登录天数、每日/累计礼盒、个人传送、副本增益。
internal static class LocalPrivilegeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Privilege purchase refuses renewal while active and counts one login per 06:00 day",Rules);
        yield return("Privilege packets keep the native panel claim teleport and buff layouts",Wire);
        yield return("Privilege shop purchase daily and login rewards persist once and survive reload",Flow);
    }
    private static readonly DateTimeOffset Noon=new(2026,12,22,12,0,0,TimeSpan.FromHours(8));
    private static Task Rules()
    {
        var bought=LocalPremiumRules.Extend(LocalAccountPremium.Empty,LocalPrivilegeRules.Offer.Premium!,Noon);
        Check.Equal(Noon.ToUnixTimeSeconds()+30*86400,bought.Privilege.ExpiresAt);Check.Equal(1,bought.Privilege.Days);
        try{LocalPremiumRules.Extend(bought,LocalPrivilegeRules.Offer.Premium!,Noon.AddDays(29));throw new InvalidOperationException("Active privilege was renewed");}
        catch(InvalidDataException ex){Check.Equal((ushort)20,(ushort)ex.Data["CashError"]!);}
        var again=LocalPremiumRules.Extend(bought with {Privilege=bought.Privilege with {Days=30,Claimed=7}},LocalPrivilegeRules.Offer.Premium!,Noon.AddDays(30));
        Check.Equal(1,again.Privilege.Days);Check.Equal((byte)0,again.Privilege.Claimed);
        Check.Throws<InvalidDataException>(()=>LocalPremiumRules.Extend(LocalAccountPremium.Empty,LocalPrivilegeRules.Offer.Premium! with {Seconds=1},Noon));
        var six=new DateTimeOffset(2026,12,23,6,0,0,TimeSpan.FromHours(8));
        Check.Equal(LocalPrivilegeRules.Day(Noon),LocalPrivilegeRules.Day(six.AddSeconds(-1)));Check.Equal(LocalPrivilegeRules.Day(Noon)+1,LocalPrivilegeRules.Day(six));
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        byte[] panel=LocalPrivilegePackets.Panel(true,0x01020304,true,5,1,8,30);
        Check.Bytes(Convert.FromHexString("000000000403020101050000000100000008000000"+"1E000000"+"00"),panel);Check.Equal(26,panel.Length);
        // N1632 末字节是今日可租资格：符合 Renter==0||Renter==actor 时由模块传 true。
        Check.Equal((byte)1,LocalPrivilegePackets.Panel(true,0x01020304,true,5,1,8,30,eligible:true)[25]);
        Check.Equal((byte)0,LocalPrivilegePackets.Panel(false,0x01020304,true,5,1,8,30,eligible:true)[25]);
        Check.Bytes(Convert.FromHexString("02000000"+"00000000"+"00"+"00000000"+"00000000"+"08000000"+"00000000"+"00"),LocalPrivilegePackets.Panel(false,9,true,5,1,8,30));
        Check.Equal((1,15),LocalPrivilegePackets.ReadClaim(Claim(1,15)));Check.Throws<ProtocolException>(()=>LocalPrivilegePackets.ReadClaim(new byte[20]));
        Check.Equal((39U,(byte)2,(ushort)582,(ushort)177),LocalPrivilegePackets.ReadTeleport(Teleport(39,2,582,177)));
        Check.Equal(9,LocalPrivilegePackets.Teleported(true).Length);Check.Equal(11,LocalPrivilegePackets.Teleported(false).Length);
        Check.Bytes(Convert.FromHexString("0112050000"+"04030201"+"00000000"+"01000000"),LocalPrivilegePackets.BuffAdd(1298,0x01020304));
        return Task.CompletedTask;
    }
    private static byte[] Claim(int group,int key)
    {var body=new byte[21];BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(13),group);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(17),key);return body;}
    private static byte[] Teleport(uint town,byte area,ushort x,ushort y)
    {
        var body=new byte[22];BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(13),town);body[17]=area;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(18),x);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(20),y);return body;
    }
    private sealed class Shop:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==LocalPrivilegeRules.Commodity
            ?LocalPrivilegeRules.Offer:throw new InvalidDataException("Unknown product");
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class Pass:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult("accepted"));
    }
    private static async Task Flow()
    {
        var templates=new ActivityFixture.Templates(_=>false);
        await using var f=await ActivityFixture.New("privilege",(store,inner,clock)=>new LocalCommerceExecutor(store,new Shop(),templates,
            new LocalPrivilegeExecutor(store,templates,new LocalTeleportExecutor(store,new LocalTeleportTests.Catalog(),new LocalTeleportTests.Towns(),inner,
                ()=>clock.Now.ToUnixTimeMilliseconds()),()=>clock.Now),clock:()=>clock.Now));
        var prepared=new List<uint>();
        var routes=LocalPrivilegeModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,38),new Pass())],prepared.Add,()=>f.Time.Now)
            .ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        ushort sequence=1;
        async Task<WirePacket[]> Send(ushort opcode,byte[] body)
        {
            f.Frames.Clear();
            await routes[opcode].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence++,body),
                TransportKind.Game,PacketDirection.ClientToServer),f.Context,default);
            return f.Frames.ToArray();
        }
        uint Count(uint template)=>(uint)LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId==template).Sum(x=>x.Count);
        // 没买过：普通请求不多发包，领取被拒。
        Check.Equal(0,(await Send(38,[])).Length);
        var refused=await Send(1632,Claim(0,0));Check.Bytes(LocalPrivilegePackets.Claimed(false),refused.Single(x=>x.Class==1).Body);

        var rich=f.Assets with {Cera=20000};
        using(var wallet=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:20000-f.Assets.Cera)),default))
        {wallet.Commit();await f.Reseed(wallet.ProposedAccount);}
        Check.Equal(rich.Cera,f.Assets.Cera);
        var buy=(LocalCommerceOutcome)(await f.Session.SubmitAsync(new LocalCashBuyCommand(900,LocalPrivilegeRules.Commodity)
            {Selections=[new(LocalPrivilegeRules.Commodity,0,255,255)]})).Outcome!;
        Check.True(buy.Result==LocalCommerceStatus.CashBought,buy.Reason??buy.Status);
        Check.Equal(rich.Cera-4900,f.Assets.Cera);Check.True(f.Account.Premium.Privilege.Active(f.Time.Now));Check.Equal(0U,Count(LocalPrivilegeRules.TemplateId));
        var second=(LocalCommerceOutcome)(await f.Session.SubmitAsync(new LocalCashBuyCommand(901,LocalPrivilegeRules.Commodity)
            {Selections=[new(LocalPrivilegeRules.Commodity,0,255,255)]})).Outcome!;
        Check.True(second.Result!=LocalCommerceStatus.CashBought);Check.Equal(rich.Cera-4900,f.Assets.Cera);

        var panel=(await Send(38,[])).Single(x=>x.Opcode==1632);
        // 刚开通时 Renter==0，今日可租；面板末字节为 1。
        Check.Bytes(LocalPrivilegePackets.Panel(true,(uint)f.Account.Premium.Privilege.ExpiresAt,true,1,0,8,30,eligible:true),panel.Body);
        Check.Equal(0,(await Send(38,[])).Length);
        var daily=await Send(1632,Claim(0,0));Check.Bytes([1,0,0,0,0],daily.Single(x=>x.Class==1).Body);Check.Equal(1U,Count(LocalPrivilegeRules.DailyBox));
        Check.True(daily.Any(x=>x.Class==0&&x.Opcode==13));Check.Equal(LocalPrivilegeRules.DailyBox,prepared.Distinct().Single());
        Check.Bytes(LocalPrivilegePackets.Claimed(false),(await Send(1632,Claim(0,0))).Single(x=>x.Class==1).Body);Check.Equal(1U,Count(LocalPrivilegeRules.DailyBox));
        Check.Bytes(LocalPrivilegePackets.Claimed(false),(await Send(1632,Claim(1,5))).Single(x=>x.Class==1).Body);
        for(int i=0;i<4;i++){f.Time.Now=f.Time.Now.AddDays(1);await Send(38,[]);}
        Check.Equal(5,f.Account.Premium.Privilege.Days);
        Check.Bytes([1,0,0,0,0],(await Send(1632,Claim(1,5))).Single(x=>x.Class==1).Body);Check.Equal(1U,Count(490708182));
        Check.Bytes(LocalPrivilegePackets.Claimed(false),(await Send(1632,Claim(1,5))).Single(x=>x.Class==1).Body);
        var saved=f.Account.Premium.Privilege;Check.Equal((byte)1,saved.Claimed);
        Check.Equal(saved,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.Privilege);
        // 普通玩法写入不能顺带改特权。
        try{using var forged=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            f.Assets with {Premium=f.Assets.Premium with {Privilege=saved with {Claimed=7}}},default);throw new InvalidOperationException("Forged privilege accepted");}
        catch(InvalidDataException){ }
        f.Time.Now=f.Time.Now.AddDays(40);
        var expired=await Send(38,[]);Check.Bytes(LocalPrivilegePackets.Panel(false,0,false,0,0,8,0),expired.Single(x=>x.Opcode==1632).Body);
        var moved=await Send(1633,Teleport(39,0,582,177));Check.Bytes(LocalPrivilegePackets.Teleported(false),moved.Single(x=>x.Class==1).Body);
        f.Time.Now=f.Time.Now.AddDays(-40);
        moved=await Send(1633,Teleport(39,0,582,177));
        Check.Bytes([1,0,0,0,0,0,0,0,0],moved.Single(x=>x.Class==1).Body);Check.True(moved.Any(x=>x.Class==0&&x.Opcode==24));
        Check.Equal(LocalTeleportTests.Arrival,LocalTownRules.Point(f.Account.Selected!));
    }
}
