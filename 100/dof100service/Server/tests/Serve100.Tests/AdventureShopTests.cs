using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class AdventureShopTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Adventure shop C1406 reads native padded bodies and keeps the ruby on the mercenary path",Read);
        yield return("Adventure shop spends valor, honor or coins with level, monthly limit and balance checks",Plan);
    }

    private static readonly LocalItemTemplate Ticket=new(10303908,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('A',64));
    private static readonly LocalItemTemplate Box=new(10316425,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('B',64));
    private static readonly LocalItemTemplate Crystal=new(10312670,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new('C',64));
    private static readonly LocalMercenaryRules Rules=new([new(6,7,4)],[10000,0,0,0],[1,3,5,7],[400,800,1200,1600],
        [[11],[22],[33],[44]],1,1000,1,2000,1,10,100,10000,100,150)
    {
        // PVF 原值：骁勇 10303908 L4/1/7，硬币 10316425 L1/60/10，荣耀 10312670 L1/16/12。
        Shop=[new(0,10303908,4,1,7,Ticket),new(3,10316425,1,60,10,Box),new(1,10312670,1,16,12,Crystal)]
    };
    private static readonly DateTimeOffset Now=new(2026,12,22,1,30,40,TimeSpan.FromHours(8));

    private static Task Read()
    {
        // 成品服 #590：00 7A3A9D00 01000000，补齐到 16 字节。
        Check.Equal(((byte)0,10304122u,1),LocalAdventureShop.Read(Convert.FromHexString("007A3A9D000100000000000000000000"))!.Value);
        Check.True(LocalAdventureShop.Read(Convert.FromHexString("007A3A9D000100000000000000000001")) is null);
        Check.True(LocalAdventureShop.Read([0,1,2]) is null);
        // 东八区 06:00 换日：12 月 1 日 05:59 仍算 11 月。
        Check.Equal(202611,LocalAdventureShop.Month(new(2026,12,1,5,59,0,TimeSpan.FromHours(8))));
        Check.Equal(202612,LocalAdventureShop.Month(Now));
        return Task.CompletedTask;
    }

    private static byte[] Body(byte shop,uint template,int count)
    {
        var body=new byte[16];body[0]=shop;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1),template);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5),count);
        return body;
    }

    private static Task Plan()
    {
        var owner=Guid.NewGuid();
        var c=new LocalCharacter(1,0,"shop",0,100,0,7,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[c],c);
        var assets=new LocalAssetsSnapshot(owner,1,c.Id,c.Revision,[]);
        // 冒险团经验 3193146384 = 6 级（成品服账号），骁勇 212，冒险硬币 100，荣耀 20。
        var profile=new LocalAdventureProfile("t",20261201,3193146384,0,new LocalMercenaryState{Tokens=100})
            {Valor=212,Honor=20,PurchaseMonth=202612,Purchases=ImmutableDictionary<uint,uint>.Empty.Add(10303908,5)};

        var valor=LocalAdventureShop.Plan(account,profile,assets,Body(0,10303908,2),Rules,Now)??throw new InvalidDataException("valor");
        Check.Equal(210u,valor.Change.Valor);
        Check.Equal(7u,valor.Change.Purchases[10303908]);
        Check.Equal(202612,valor.Change.Month);
        Check.Equal(2u,LocalItemRules.All(valor.Assets).Where(i=>i.Template.TemplateId==10303908).Aggregate(0u,(n,i)=>n+i.Count));
        // 本月已买 5，限购 7：再买 3 超限。
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(0,10303908,3),Rules,Now) is null);
        // 换月清零。
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(0,10303908,3),Rules,new(2027,1,2,12,0,0,TimeSpan.FromHours(8))) is not null);
        // 冒险团等级不足（低于 4 级）。
        Check.True(LocalAdventureShop.Plan(account,profile with {Experience=0},assets,Body(0,10303908,1),Rules,Now) is null);

        var coin=LocalAdventureShop.Plan(account,profile,assets,Body(3,10316425,1),Rules,Now)??throw new InvalidDataException("coin");
        Check.Equal(40,coin.Mercenary.Tokens);
        Check.Equal(212u,coin.Change.Valor);
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(3,10316425,2),Rules,Now) is null);

        var honor=LocalAdventureShop.Plan(account,profile,assets,Body(1,10312670,1),Rules,Now)??throw new InvalidDataException("honor");
        Check.Equal(4u,honor.Change.Honor);
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(1,10312670,2),Rules,Now) is null);
        // 失败码与客户端提示对应：19 限购、235 等级、22 余额，其余 1。
        Check.Equal((ushort)19,LocalAdventureShop.FailureCode(profile,Body(0,10303908,3),Rules,Now));
        Check.Equal((ushort)235,LocalAdventureShop.FailureCode(profile with {Experience=0},Body(0,10303908,1),Rules,Now));
        Check.Equal((ushort)22,LocalAdventureShop.FailureCode(profile,Body(3,10316425,2),Rules,Now));
        Check.Equal((ushort)22,LocalAdventureShop.FailureCode(profile,Body(1,10312670,2),Rules,Now));
        Check.Equal((ushort)204,LocalAdventureShop.FailureCode(profile,Body(0,10303908,1),Rules,Now));
        Check.Equal((ushort)1,LocalAdventureShop.FailureCode(profile,Body(0,10316425,1),Rules,Now));
        // 货架上没有的模板、商店号不对、数量非法都拒绝。
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(0,10316425,1),Rules,Now) is null);
        Check.True(LocalAdventureShop.Plan(account,profile,assets,Body(0,10303908,0),Rules,Now) is null);
        return Task.CompletedTask;
    }
}
