using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalGoldenDustTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Golden dust C1443 slots, N1565 total, retry and milestone mail in SQLite",Prayer);
        yield return("Golden dust C160 multi-material costs and C21 account weekly exchange",Exchange);
    }
    private static readonly ActivityFixture.Templates Items=new(_=>false);
    private static async Task Seed(ActivityFixture f,params (uint Id,uint Count)[] grants)
    {
        var actor=f.Account.Selected!;
        if(!LocalSideEvents.InEventInn(actor))
        {
            using var move=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=actor with {Town=38,Area=1}},false,default);
            move.Commit();await f.Reseed(move.Proposed);
        }
        var after=LocalAssetMutations.PlanGrant(f.Account,f.Assets,
            grants.Select(row=>LocalGiftBoxRules.Grant(Items.Get(row.Id)!,row.Count,f.Time.Now)).ToArray());
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,after,default);
        write.Commit();await f.Reseed(write.ProposedAccount);
    }
    private static async Task Prayer()
    {
        await using var f=await ActivityFixture.New("golden-dust",(store,inner,clock)=>
            new LocalGoldenDustExecutor(store,Items,inner,clock.GetUtcNow));
        await Seed(f,(490009250,10),(490009254,1));
        var handler=LocalGoldenDustModule.Routes([]).Single().Value;
        int a=f.Assets.Items.Single(r=>r.Template.TemplateId==490009250).Slot;
        int b=f.Assets.Items.Single(r=>r.Template.TemplateId==490009254).Slot;
        async Task Pray(ushort sequence,int first,int second,uint expected)
        {
            f.Frames.Clear();
            byte[] body=[..new byte[13],..BitConverter.GetBytes(first),..BitConverter.GetBytes(second)];
            var reply=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,1443,sequence,false,body,[]),f.Context,default);
            Check.True(reply.Outcome==(expected>0?"LocalGoldenDustSaved":"LocalGoldenDustRejected"),reply.Outcome+" "+reply.Detail);
            var ack=f.Frames.Single(row=>row.Opcode==1443);
            Check.Bytes([(byte)(expected>0?1:0),..BitConverter.GetBytes(expected>0?expected:uint.MaxValue),0,0,0,0],ack.Body);
        }
        Check.Equal(78,LocalGoldenDustRules.RewardTemplates.Distinct().Count());
        var prizes=new HashSet<uint>();
        for(uint x=490009250;x<=490009254;x++)for(uint y=490009250;y<=490009254;y++)
        {
            uint prize=LocalGoldenDustRules.Prize(x,y);
            Check.Equal(prize,LocalGoldenDustRules.Prize(y,x));prizes.Add(prize);
        }
        Check.Equal(15,prizes.Count);
        await Pray(1,-1,a,0);await Pray(2,b,b,0);await Pray(3,b,a,490009740);
        await Pray(4,a,a,490009736);await Pray(4,a,a,0);
        await Pray(5,a,a,490009736);
        await Pray(4,a,a,0);
        Check.Equal(3,(await f.Store.ReadGoldenDustAsync(f.Account,default)).Prayers);
        for(ushort seq=6;seq<=7;seq++)await Pray(seq,a,a,490009736);
        Check.Bytes([5,0,0,0,0,0,0,0],f.Frames.Single(row=>row.Opcode==1565).Body);
        Check.Equal(5,(await f.Store.ReadGoldenDustAsync(f.Account,default)).Prayers);
        Check.Equal(1u,f.Assets.Items.Single(r=>r.Template.TemplateId==490009250).Count);
        Check.Equal(490009802u,f.Account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Template.TemplateId);
        await Pray(8,a,a,0);
        Check.Equal(5,(await f.Store.ReadGoldenDustAsync(f.Account,default)).Prayers);
    }

    private sealed class Catalog:ILocalCommerceCatalog
    {
        public System.Collections.Immutable.ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
            =>npc==20472?[ResolveNpc(character,npc,400000030,490009755)]:[];
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>new(template,0,false)
        {
            Purchase=new(Items.Get(template)!,[new(Items.Get(490009751)!,10)],new(true,LocalCashPurchasePeriod.Weekly,1),1)
        };
        public LocalGiftBoxDefinition? FindGiftBox(uint template)
        {
            uint id=template==490009248?490009250u:490009787u;
            return new(Items.Get(template)!,-1,[]){RandomUse=true,RandomPools=[new(1,[new(1,new(id,1,Items.Get(id)))])]};
        }
        public void RequireNpc(LocalCharacter character,uint npc){}
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }

    private static async Task Exchange()
    {
        await using var f=await ActivityFixture.New("golden-shop",(store,inner,clock)=>
            new LocalCommerceExecutor(store,new Catalog(),Items,inner,clock:clock.GetUtcNow));
        await Seed(f,(490009248,26),(490009772,4),(490009751,30));
        LocalItemAsset Item(uint id)=>f.Assets.Items.Single(r=>r.Template.TemplateId==id);
        async Task Request(LocalCommerceCommand command,LocalCommerceStatus status)
        {
            var reply=(LocalCommerceOutcome)(await f.Session.SubmitAsync(command)).Outcome!;
            Check.True(reply.Result==status,reply.Status+" "+reply.Reason);
        }
        var sand=new LocalCashPackageOpenCommand(1,Item(490009248).Slot){RequestOpcode=160,OpenCount=2,RandomRequest=true};
        await Request(sand,LocalCommerceStatus.PackageOpened);
        Check.Equal(8u,Item(490009248).Count);Check.Equal(2u,Item(490009250).Count);
        await Request(sand with {Sequence=2,OpenCount=1},LocalCommerceStatus.Rejected);
        Check.Equal(8u,Item(490009248).Count);
        await Request(new LocalCashPackageOpenCommand(3,Item(490009772).Slot){RequestOpcode=160,RandomRequest=true},LocalCommerceStatus.PackageOpened);
        Check.Equal(1u,Item(490009787).Count);
        Check.True(!f.Assets.Items.Any(i=>i.Template.TemplateId==490009772));
        var buy=new LocalNpcBuyCommand(4,490009755,1,20472,400000030);
        await Request(buy with {Npc=2},LocalCommerceStatus.Rejected);
        await Request(buy,LocalCommerceStatus.Bought);
        await Request(buy with {Sequence=5},LocalCommerceStatus.Rejected);
        Check.Equal(20u,Item(490009751).Count);
        f.Time.Now=f.Time.Now.AddDays(7);
        await Request(buy with {Sequence=6},LocalCommerceStatus.Bought);
        Check.Equal(10u,Item(490009751).Count);Check.Equal(2u,Item(490009755).Count);
    }
}
